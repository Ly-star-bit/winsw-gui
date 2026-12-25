using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using WinSW.Gui.Services;
using Xunit;

namespace WinSW.Gui.Tests
{
    /// <summary>What tells one python.exe on the Traffic page from the next: the file it runs.</summary>
    public class ProcessProgramsTests
    {
        private static readonly DateTime Start = new(2026, 12, 24, 13, 40, 0);

        private readonly Dictionary<int, ProcessRecord> machine = new();
        private readonly Dictionary<int, (string? Line, string? Directory)> started = new();
        private readonly HashSet<string> files = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<int> asked = new();
        private readonly List<int> askedForDirectory = new();
        private readonly Dictionary<int, string?> images = new();
        private readonly ProcessPrograms programs;

        public ProcessProgramsTests()
        {
            this.programs = new ProcessPrograms(new ProcessPrograms.Source(
                processId =>
                {
                    this.asked.Add(processId);
                    return this.started[processId].Line;
                },
                processId => this.images.TryGetValue(processId, out var image) ? image : @"C:\bin\" + this.machine[processId].Name,
                processId =>
                {
                    this.askedForDirectory.Add(processId);
                    return this.started[processId].Directory;
                },
                this.Find,
                @"C:\Windows"));
        }

        /// <summary>
        /// The structures are read by hand out of the kernel's buffer and the process's memory: what
        /// this process is told about itself is the check. Not the runtime's word for the command
        /// line, which is put together anew.
        /// </summary>
        [Fact]
        public void WindowsKnowsWhatThisProcessWasStartedWithAndWhere()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            Assert.Equal(Marshal.PtrToStringUni(GetCommandLineW()), NativeMethods.CommandLineOf(Environment.ProcessId));
            Assert.Equal(Environment.CurrentDirectory.TrimEnd('\\'), NativeMethods.DirectoryOf(Environment.ProcessId));

            // Windows hands out process IDs in multiples of four; 1 is never one.
            Assert.Null(NativeMethods.CommandLineOf(1));
            Assert.Null(NativeMethods.DirectoryOf(1));
        }

        [Theory]
        [InlineData(@"python D:\apps\main.py --port 80", @"D:\apps\main.py", "--port 80")]
        [InlineData("python main.py", @"D:\apps\main.py", "")]
        [InlineData(@"""C:\Python 39\python.exe"" -u -X utf8 ""main.py"" a b", @"D:\apps\main.py", "a b")]
        [InlineData(@"python ""D:\my apps\sync job.py"" now", @"D:\my apps\sync job.py", "now")]
        [InlineData("python -m jobs.export daily", @"D:\apps\jobs\export.py", "daily")]
        [InlineData("python -m shop", @"D:\apps\shop\__main__.py", "")]
        [InlineData("python -m uvicorn main:app --port 80", @"D:\apps\main.py", "--port 80")]
        [InlineData(@"python ""C:\Python39\Scripts\uvicorn.exe"" main:app --reload", @"D:\apps\main.py", "--reload")]
        [InlineData(@"python ""C:\Python39\Scripts\uvicorn.exe"" gone:app", @"C:\Python39\Scripts\uvicorn.exe", "gone:app")]
        [InlineData(@"python C:\Python39\Scripts\celery.exe -A main worker", @"D:\apps\main.py", "worker")]
        public void ThePythonFileIsFound(string line, string file, string arguments)
        {
            this.files.UnionWith(new[] { @"D:\apps\main.py", @"D:\my apps\sync job.py", @"D:\apps\jobs\export.py", @"D:\apps\shop\__main__.py", @"C:\Python39\Scripts\uvicorn.exe", @"C:\Python39\Scripts\celery.exe" });
            this.Run(10, "python.exe", line, @"D:\apps");

            var program = this.Of(10);

            Assert.Equal(file, program.File);
            Assert.Equal(file[(file.LastIndexOf('\\') + 1)..], program.FileName);
            Assert.Equal(arguments, program.Arguments);
            Assert.Equal(line, program.CommandLine);
        }

        [Theory]
        [InlineData("node.exe", "node --inspect dist/server", @"D:\apps\dist\server.js")]
        [InlineData("java.exe", "java -Xmx1g -jar app.jar --spring", @"D:\apps\app.jar")]
        [InlineData("dotnet.exe", @"""C:\Program Files\dotnet\dotnet.exe"" Api.dll", @"D:\apps\Api.dll")]
        [InlineData("powershell.exe", "powershell -NoProfile -File sync.ps1", @"D:\apps\sync.ps1")]
        public void SoIsThatOfOtherInterpreters(string name, string line, string file)
        {
            this.files.UnionWith(new[] { @"D:\apps\dist\server.js", @"D:\apps\app.jar", @"D:\apps\Api.dll", @"D:\apps\sync.ps1" });
            this.Run(10, name, line, @"D:\apps");

            Assert.Equal(file, this.Of(10).File);
        }

        /// <summary>Neither the module's name nor a word of the code is passed off as the file.</summary>
        [Theory]
        [InlineData("python -m http.server 8080", "-m http.server 8080")]
        [InlineData(@"python -c ""import main; main.run()""", @"-c ""import main; main.run()""")]
        [InlineData("python gone.py", "gone.py")]
        public void WithoutAFileThereAreTheArgumentsAndTheDirectory(string line, string arguments)
        {
            this.files.Add(@"D:\apps\main.py");
            this.Run(10, "python.exe", line, @"D:\apps");

            Assert.Equal(new RunningProgram(string.Empty, arguments, line, @"D:\apps"), this.Of(10));
        }

        /// <summary>The program itself is the file then, whatever files it was given.</summary>
        [Fact]
        public void AProgramOfItsOwnIsTheFile()
        {
            this.files.Add(@"D:\apps\conf.yaml");
            this.Run(10, "mongod.exe", @"C:\bin\mongod.exe --config D:\apps\conf.yaml", @"D:\data");
            this.Run(11, "python.exe", "python", @"D:\apps");

            Assert.Equal((@"C:\bin\mongod.exe", @"--config D:\apps\conf.yaml", @"D:\data"), (this.Of(10).File, this.Of(10).Arguments, this.Of(10).Directory));
            Assert.Equal((@"C:\bin\python.exe", @"D:\apps"), (this.Of(11).File, this.Of(11).Directory));
        }

        /// <summary>
        /// Reading another process's memory is what a password thief does: none of Windows' own is
        /// asked, nor one whose executable cannot be told. An interpreter among them is.
        /// </summary>
        [Fact]
        public void WindowsOwnProgramsAreNotAskedForTheirDirectory()
        {
            this.Run(12, "lsass.exe", null, null);
            this.Run(13, "svchost.exe", "svchost.exe -k netsvcs", @"C:\Windows\system32");
            this.Run(14, "guarded.exe", "guarded.exe", @"D:\apps");
            this.images[12] = @"C:\Windows\System32\lsass.exe";
            this.images[13] = @"c:\windows\system32\svchost.exe";
            this.images[14] = null;

            Assert.All(new[] { 12, 13, 14 }, processId => Assert.Equal(string.Empty, this.Of(processId).Directory));
            Assert.Empty(this.askedForDirectory);

            this.Run(15, "powershell.exe", "powershell", @"D:\apps");
            this.images[15] = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";
            this.Run(16, "agent.exe", "agent.exe", @"D:\agent");
            this.images[16] = @"C:\WindowsApps\agent.exe";

            Assert.Equal(@"D:\apps", this.Of(15).Directory);
            Assert.Equal(@"D:\agent", this.Of(16).Directory);
        }

        /// <summary>multiprocessing starts its workers with a line of code, and they do their parent's work.</summary>
        [Fact]
        public void AWorkerGoesByItsParentsScript()
        {
            const string Worker = @"""C:\Python39\python.exe"" ""-c"" ""from multiprocessing.spawn import spawn_main; spawn_main(parent_pid=10, pipe_handle=3)"" ""--multiprocessing-fork""";
            this.files.Add(@"D:\apps\main.py");
            this.Run(10, "python.exe", "python main.py --all", @"D:\apps");
            this.Run(11, "python.exe", Worker, @"D:\apps", parent: 10, after: 1);
            this.Run(12, "python.exe", Worker, @"D:\apps", parent: 11, after: 2);

            // Its parent's ID was given to another process since, and another's to a program of another kind.
            this.Run(20, "python.exe", "python main.py", @"D:\apps", after: 9);
            this.Run(21, "python.exe", Worker, @"D:\apps", parent: 20, after: 5);
            this.Run(22, "python.exe", Worker, @"D:\apps", parent: 23, after: 5);
            this.Run(23, "node.exe", "node main.py", @"D:\apps");

            Assert.Equal(new RunningProgram(@"D:\apps\main.py", "--all", Worker, @"D:\apps"), this.Of(12));
            Assert.Equal(string.Empty, this.Of(21).File);
            Assert.Equal(string.Empty, this.Of(22).File);
        }

        [Fact]
        public void EachProcessIsAskedOnceUnlessItsIdIsAnothers()
        {
            this.Run(4, "System", null, null);
            this.Run(10, "python.exe", "python old.py", null);
            this.Run(11, "python.exe", "python 11.py", null);

            this.Update(4, 10);
            this.Update(4, 10, 11);
            Assert.Equal(new[] { 4, 10, 11 }, this.asked);

            this.Run(10, "python.exe", "python new.py", null, after: 2);
            this.Update(10, 11);
            Assert.Equal("new.py", this.programs.Of(10).Arguments);

            this.Update(11);
            Assert.Same(RunningProgram.Unknown, this.programs.Of(10));
        }

        [Fact]
        public void SecretsAreMaskedAndLongLinesCut()
        {
            this.files.Add(@"D:\apps\sync.py");
            this.Run(10, "python.exe", "python sync.py --password hunter2 --db postgresql://app:pw@db/app", @"D:\apps");
            this.Run(11, "java.exe", "java -cp " + new string('x', 9000), null);

            Assert.Equal("--password ******** --db postgresql://********@db/app", this.Of(10).Arguments);
            Assert.Equal("python sync.py --password ******** --db postgresql://********@db/app", this.Of(10).CommandLine);
            Assert.Equal(ProcessPrograms.MaxLength + 1, this.Of(11).CommandLine.Length);
            Assert.Equal(ProcessPrograms.MaxLength + 1, this.Of(11).Arguments.Length);
        }

        [Theory]
        [InlineData(@"""C:\Python 39\python.exe"" D:\apps\main.py --port 80", @"D:\apps\main.py --port 80")]
        [InlineData(@"C:\Python39\python.exe  main.py", "main.py")]
        [InlineData("python main.py", "main.py")]
        [InlineData("python run.py --with python.exe", "run.py --with python.exe")]
        [InlineData(@"C:\Program Files\Python\PYTHON.EXE main.py", "main.py")]
        [InlineData(@"C:\Program Files\Python\python.exe", "")]
        [InlineData(@"""C:\Python39\python.exe""", "")]
        [InlineData(@"""C:\Python39\python.exe", "")]
        [InlineData("python", "")]
        [InlineData("", "")]
        public void TheProgramAtTheHeadIsLeftOut(string line, string expected)
        {
            Assert.Equal(expected, ProcessPrograms.ArgumentsOf(line, "python.exe"));
        }

        [Fact]
        public void AFileIsLookedForWhereTheProcessRuns()
        {
            string directory = Path.Combine(Path.GetTempPath(), "winsw-programs-" + Guid.NewGuid().ToString("N"));
            string script = Path.Combine(directory, "main.py");
            Directory.CreateDirectory(directory);
            try
            {
                File.WriteAllText(script, string.Empty);

                Assert.Equal(script, ProcessPrograms.FindFile(directory, "main.py"));
                Assert.Equal(script, ProcessPrograms.FindFile(directory, Path.Combine(".", "x", "..", "main.py")));
                Assert.Equal(script, ProcessPrograms.FindFile(string.Empty, script));
                Assert.Null(ProcessPrograms.FindFile(directory, "other.py"));
                Assert.Null(ProcessPrograms.FindFile(directory, "."));
                Assert.Null(ProcessPrograms.FindFile(string.Empty, "main.py"));
                Assert.Null(ProcessPrograms.FindFile("not a full path", "main.py"));
                Assert.Null(ProcessPrograms.FindFile(directory, "a\0b"));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCommandLineW();

        private void Run(int processId, string name, string? line, string? directory, int parent = 0, int after = 0)
        {
            this.machine[processId] = new ProcessRecord(processId, parent, name, Start.AddSeconds(after), default, 0, 0);
            this.started[processId] = (line, directory);
        }

        private RunningProgram Of(int processId)
        {
            this.Update(processId);
            return this.programs.Of(processId);
        }

        private void Update(params int[] processIds) =>
            this.programs.Update(processIds, processId => this.machine.TryGetValue(processId, out var process) ? process : null);

        /// <summary>Windows paths, on whatever system the tests run.</summary>
        private string? Find(string directory, string path)
        {
            path = path.Replace('/', '\\');
            string full = path.Length > 1 && path[1] == ':' ? path : directory + "\\" + path;
            return this.files.SingleOrDefault(file => file.Equals(full, StringComparison.OrdinalIgnoreCase));
        }
    }
}
