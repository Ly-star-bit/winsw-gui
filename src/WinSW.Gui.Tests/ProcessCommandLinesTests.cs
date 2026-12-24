using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using WinSW.Gui.Services;
using Xunit;

namespace WinSW.Gui.Tests
{
    /// <summary>What tells one python.exe on the Traffic page from the next.</summary>
    public class ProcessCommandLinesTests
    {
        private static readonly DateTime Start = new(2026, 12, 24, 13, 40, 0);

        /// <summary>
        /// The structure is read by hand out of a buffer of the kernel's: what this process is told
        /// about itself is the check. Not the runtime's word for it, which is put together anew.
        /// </summary>
        [Fact]
        public void WindowsKnowsWhatThisProcessWasStartedWith()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            Assert.Equal(Marshal.PtrToStringUni(GetCommandLineW()), NativeMethods.CommandLineOf(Environment.ProcessId));

            // Windows hands out process IDs in multiples of four; 1 is never one.
            Assert.Null(NativeMethods.CommandLineOf(1));
        }

        [Fact]
        public void EachProcessIsAskedOnce()
        {
            var asked = new List<int>();
            var lines = new ProcessCommandLines(processId =>
            {
                asked.Add(processId);
                return processId == 4 ? null : "python " + processId + ".py";
            });

            lines.Update(new[] { 4, 10 }, _ => Start);
            lines.Update(new[] { 4, 10, 11 }, _ => Start);

            Assert.Equal(new[] { 4, 10, 11 }, asked);
            Assert.Equal("python 10.py", lines.TextOf(10));
            Assert.Equal(string.Empty, lines.TextOf(4));
            Assert.Equal(string.Empty, lines.TextOf(99));
        }

        [Fact]
        public void AnIdGivenToAnotherProcessIsAskedAgain()
        {
            string line = "python old.py";
            var lines = new ProcessCommandLines(_ => line);

            lines.Update(new[] { 10 }, _ => Start);
            line = "python new.py";
            lines.Update(new[] { 10 }, _ => Start.AddSeconds(2));
            Assert.Equal("python new.py", lines.TextOf(10));

            lines.Update(Array.Empty<int>(), _ => Start);
            Assert.Equal(string.Empty, lines.TextOf(10));
        }

        [Fact]
        public void SecretsAreMaskedAndLongLinesCut()
        {
            var lines = new ProcessCommandLines(processId => processId == 10
                ? "python sync.py --password hunter2 --db postgresql://app:pw@db/app"
                : "java -cp " + new string('x', 9000));

            lines.Update(new[] { 10, 11 }, _ => Start);

            Assert.Equal("python sync.py --password ******** --db postgresql://********@db/app", lines.TextOf(10));
            Assert.Equal(ProcessCommandLines.MaxLength + 1, lines.TextOf(11).Length);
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
            Assert.Equal(expected, ProcessCommandLines.ArgumentsOf(line, "python.exe"));
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCommandLineW();
    }
}
