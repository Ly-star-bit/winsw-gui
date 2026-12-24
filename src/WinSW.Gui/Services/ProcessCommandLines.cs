using System;
using System.Collections.Generic;
using System.IO;

namespace WinSW.Gui.Services
{
    /// <summary>
    /// What processes were started with, for telling one <c>python.exe</c> from the next. Each is
    /// asked once, since the answer does not change while it runs.
    /// </summary>
    /// <remarks>
    /// For the screen alone, and with the secrets masked that can be seen for one: a list with
    /// everybody's command line in it is just what ends up in a screenshot.
    /// </remarks>
    public sealed class ProcessCommandLines
    {
        /// <summary>A Java class path can run to thousands of characters, which no row or tooltip has any use for.</summary>
        internal const int MaxLength = 400;

        private readonly Func<int, string?> read;

        /// <summary>Replaced as a whole, so that it can be looked into while it is being brought up to date.</summary>
        private volatile Dictionary<int, (DateTime? StartedAt, string Text)> known = new();

        public ProcessCommandLines()
            : this(processId => NativeMethods.CommandLineOf(processId) ?? NativeMethods.ImagePathOf(processId))
        {
        }

        internal ProcessCommandLines(Func<int, string?> read) => this.read = read;

        /// <summary>Asks the processes that are new, and forgets those not among <paramref name="processIds"/>. For a worker.</summary>
        public void Update(IEnumerable<int> processIds, Func<int, DateTime?> startedAtOf)
        {
            var before = this.known;
            var now = new Dictionary<int, (DateTime? StartedAt, string Text)>();
            foreach (int processId in processIds)
            {
                var startedAt = startedAtOf(processId);
                now[processId] = before.TryGetValue(processId, out var entry) && entry.StartedAt == startedAt
                    ? entry
                    : (startedAt, Shown(this.read(processId)));
            }

            this.known = now;
        }

        /// <summary>Empty when it is not known, or could not be read.</summary>
        public string TextOf(int processId) => this.known.TryGetValue(processId, out var entry) ? entry.Text : string.Empty;

        /// <summary>
        /// A command line without the program at its head, which the row names already: with the full
        /// path there, the script that matters would be past the end of the line.
        /// </summary>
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

        private static string Shown(string? line)
        {
            string text = ConfigRedactor.RedactText(line?.Trim() ?? string.Empty);
            return text.Length > MaxLength ? text[..MaxLength] + "…" : text;
        }
    }
}
