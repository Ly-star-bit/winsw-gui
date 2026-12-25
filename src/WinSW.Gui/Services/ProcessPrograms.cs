using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace WinSW.Gui.Services
{
    /// <summary>What a process runs.</summary>
    /// <param name="File">
    /// The full path of the script an interpreter was given, or else of the executable; empty when
    /// it is not known, as for <c>python -c</c>.
    /// </param>
    /// <param name="Arguments">What came after it; without a file, everything the interpreter was given.</param>
    /// <param name="CommandLine">All of it, as it was started.</param>
    /// <param name="Directory">Its working directory; empty when it is not known, or was not asked for.</param>
    public sealed record RunningProgram(string File, string Arguments, string CommandLine, string Directory)
    {
        public static readonly RunningProgram Unknown = new(string.Empty, string.Empty, string.Empty, string.Empty);

        /// <summary>The last part of <see cref="File"/>.</summary>
        public string FileName => this.File[(this.File.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];
    }

    /// <summary>
    /// Which file each process runs, for telling one <c>python.exe</c> from the next. Each process
    /// is asked once, since the answer does not change while it runs.
    /// </summary>
    /// <remarks>
    /// Command lines are for the screen alone, and with the secrets masked that can be seen for one:
    /// a list with everybody's command line in it is just what ends up in a screenshot. The file and
    /// the directory are kept in the traffic history too.
    /// </remarks>
    public sealed class ProcessPrograms
    {
        /// <summary>A Java class path can run to thousands of characters, which no row or tooltip has any use for.</summary>
        internal const int MaxLength = 400;

        /// <summary>How far up an interpreter's parents its script is looked for.</summary>
        private const int MostParents = 8;

        /// <summary>Interpreters whose file is of less interest than the one they were given. Every Python is one besides.</summary>
        private static readonly HashSet<string> Interpreters = new(StringComparer.OrdinalIgnoreCase)
        {
            "node", "bun", "deno", "java", "javaw", "dotnet", "php", "php-cgi", "ruby", "perl", "powershell", "pwsh", "wscript", "cscript",
        };

        /// <summary>What an ASGI or WSGI server is given for a program: <c>main:app</c>, <c>shop.api:create()</c>.</summary>
        private static readonly Regex ModuleAttribute = new(@"^(?<module>[A-Za-z_][\w.]*):[A-Za-z_][\w.()]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly Source source;

        /// <summary>Replaced as a whole, so that it can be looked into while it is being brought up to date.</summary>
        private volatile Dictionary<int, (DateTime? StartedAt, RunningProgram Program)> known = new();

        public ProcessPrograms()
            : this(new Source(NativeMethods.CommandLineOf, NativeMethods.ImagePathOf, NativeMethods.DirectoryOf, FindFile, Environment.GetFolderPath(Environment.SpecialFolder.Windows)))
        {
        }

        internal ProcessPrograms(Source source) => this.source = source;

        /// <summary>Asks the processes that are new, and forgets those not among <paramref name="processIds"/>. For a worker.</summary>
        /// <param name="processIds">The processes wanted.</param>
        /// <param name="processOf">Any process, from one snapshot of them all; null when it is not in there.</param>
        public void Update(IEnumerable<int> processIds, Func<int, ProcessRecord?> processOf)
        {
            var before = this.known;
            var now = new Dictionary<int, (DateTime? StartedAt, RunningProgram Program)>();
            foreach (int processId in processIds)
            {
                if (processOf(processId) is { } process)
                {
                    now[processId] = before.TryGetValue(processId, out var entry) && entry.StartedAt == process.StartedAt
                        ? entry
                        : (process.StartedAt, Shown(this.Find(process, processOf, MostParents)));
                }
            }

            this.known = now;
        }

        public RunningProgram Of(int processId) => this.known.TryGetValue(processId, out var entry) ? entry.Program : RunningProgram.Unknown;

        /// <summary>A command line without the program at its head.</summary>
        /// <param name="line">The command line.</param>
        /// <param name="name">The process's executable.</param>
        internal static string ArgumentsOf(string line, string name)
        {
            int end;
            if (line.StartsWith('"'))
            {
                end = line.IndexOf('"', 1);
            }
            else
            {
                end = line.IndexOf(' ');
                string first = end < 0 ? line : line[..end];

                // A path with spaces and no quotes, which Windows puts up with.
                if (!Path.GetFileNameWithoutExtension(first.Replace('\\', '/')).Equals(Path.GetFileNameWithoutExtension(name), StringComparison.OrdinalIgnoreCase)
                    && line.IndexOf(name, StringComparison.OrdinalIgnoreCase) is >= 0 and var at)
                {
                    end = at + name.Length;
                }
            }

            return end < 0 || end + 1 >= line.Length ? string.Empty : line[(end + 1)..].Trim();
        }

        /// <summary>The full path of a file that is there, given as an interpreter was; null when there is none.</summary>
        internal static string? FindFile(string directory, string path)
        {
            try
            {
                string? full =
                    Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) :
                    directory.Length > 0 ? Path.GetFullPath(path, directory) :
                    null;

                // A share is taken at its word: one that does not answer holds the caller up for
                // the better part of a minute.
                bool there = full != null && (full.StartsWith(@"\\", StringComparison.Ordinal) ? Path.HasExtension(full) : File.Exists(full));
                return there ? full : null;
            }
            catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException)
            {
                return null;
            }
        }

        private static bool IsPython(string name) =>
            name.StartsWith("python", StringComparison.OrdinalIgnoreCase) || name.StartsWith("pypy", StringComparison.OrdinalIgnoreCase);

        /// <summary>What a process interprets, "python" or "node"; null for a program of its own.</summary>
        private static string? InterpreterOf(string name)
        {
            string bare = Path.GetFileNameWithoutExtension(name);
            return IsPython(name) ? "python" : Interpreters.Contains(bare) ? bare.ToLowerInvariant() : null;
        }

        private static RunningProgram Shown(RunningProgram program)
        {
            return program with { Arguments = Safe(program.Arguments), CommandLine = Safe(program.CommandLine) };

            static string Safe(string text)
            {
                string masked = ConfigRedactor.RedactText(text);
                return masked.Length > MaxLength ? masked[..MaxLength] + "…" : masked;
            }
        }

        private RunningProgram Find(ProcessRecord process, Func<int, ProcessRecord?> processOf, int parentsLeft)
        {
            string line = this.source.CommandLineOf(process.ProcessId)?.Trim() ?? string.Empty;
            string arguments = ArgumentsOf(line, process.Name);

            string? interpreter = InterpreterOf(process.Name);
            if (interpreter is null || arguments.Length == 0)
            {
                string image = this.source.ImagePathOf(process.ProcessId) ?? string.Empty;

                // The directory is read out of the process's own memory, and doing so to lsass.exe is
                // what a password thief looks like: nothing of Windows' own is asked but an interpreter.
                string where = interpreter != null || this.IsNotOfWindows(image) ? this.source.DirectoryOf(process.ProcessId) ?? string.Empty : string.Empty;
                return new RunningProgram(image, arguments, line, where);
            }

            string directory = this.source.DirectoryOf(process.ProcessId) ?? string.Empty;
            if (this.ScriptIn(arguments, interpreter, directory) is { } script)
            {
                return new RunningProgram(script.File, script.After, line, directory);
            }

            // One of Python's multiprocessing workers, say, whose command line names no script: it
            // works for the one that started it. Not for whoever has had that one's ID since.
            if (parentsLeft > 0
                && processOf(process.ParentProcessId) is { } parent
                && InterpreterOf(parent.Name) == interpreter
                && parent.StartedAt <= process.StartedAt
                && this.Find(parent, processOf, parentsLeft - 1) is { File.Length: > 0 } theirs
                && !theirs.FileName.Equals(parent.Name, StringComparison.OrdinalIgnoreCase))
            {
                return theirs with { CommandLine = line, Directory = directory.Length > 0 ? directory : theirs.Directory };
            }

            return new RunningProgram(string.Empty, arguments, line, directory);
        }

        /// <summary>An executable known to be somewhere else than in the Windows directory.</summary>
        private bool IsNotOfWindows(string image)
        {
            string windows = this.source.WindowsDirectory.TrimEnd('\\');
            return windows.Length > 0 && image.Length > 0 && !image.StartsWith(windows + '\\', StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The first of an interpreter's arguments that is a file, and what comes after it.</summary>
        private (string File, string After)? ScriptIn(string arguments, string interpreter, string directory)
        {
            (string File, string After)? launcher = null;
            string before = string.Empty;

            foreach (var (text, end) in Split(arguments))
            {
                string? found = null;
                if (interpreter == "python" && (before is "-m" or "-A" or "--app" ? text : ModuleAttribute.Match(text).Groups["module"].Value) is { Length: > 0 } module)
                {
                    string path = module.Replace('.', Path.DirectorySeparatorChar);
                    found = this.source.FindFile(directory, path + ".py")
                        ?? this.source.FindFile(directory, Path.Combine(path, "__main__.py"))
                        ?? this.source.FindFile(directory, Path.Combine(path, "__init__.py"));
                }
                else if (launcher is null && text.Length > 0 && text[0] != '-')
                {
                    found = this.source.FindFile(directory, text) ?? (interpreter == "node" ? this.source.FindFile(directory, text + ".js") : null);
                }

                if (found != null)
                {
                    var script = (found, arguments[end..].Trim());

                    // pip's uvicorn.exe and its like start Python with themselves for the script;
                    // the program they are to run may follow.
                    if (!found.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        return script;
                    }

                    launcher = script;
                }

                before = text;
            }

            return launcher;
        }

        /// <summary>The arguments without their quotes, each with where it ends.</summary>
        private static IEnumerable<(string Text, int End)> Split(string arguments)
        {
            int at = 0;
            while (at < arguments.Length)
            {
                if (char.IsWhiteSpace(arguments[at]))
                {
                    at++;
                    continue;
                }

                int start = at;
                for (bool quoted = false; at < arguments.Length && (quoted || !char.IsWhiteSpace(arguments[at])); at++)
                {
                    quoted ^= arguments[at] == '"';
                }

                yield return (arguments[start..at].Replace("\"", string.Empty), at);
            }
        }

        /// <summary>Where the answers come from: Windows, or a test.</summary>
        /// <param name="CommandLineOf">What a process was started with.</param>
        /// <param name="ImagePathOf">Its executable.</param>
        /// <param name="DirectoryOf">Its working directory.</param>
        /// <param name="FindFile">The full path of a file, given a directory and a path that may be relative to it; null when there is none.</param>
        /// <param name="WindowsDirectory">"C:\Windows".</param>
        internal sealed record Source(Func<int, string?> CommandLineOf, Func<int, string?> ImagePathOf, Func<int, string?> DirectoryOf, Func<string, string, string?> FindFile, string WindowsDirectory);
    }
}
