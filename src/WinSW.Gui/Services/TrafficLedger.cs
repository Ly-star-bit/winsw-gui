using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace WinSW.Gui.Services
{
    /// <summary>A service's wrapper and everything running under it; none while it is stopped.</summary>
    public readonly record struct ServiceProcesses(string Name, bool IsRunning, ImmutableArray<int> ProcessIds);

    /// <summary>
    /// The file a process runs and where it runs it: what tells a service's or a program's traffic
    /// apart once the processes themselves are gone. Case does not matter in either.
    /// </summary>
    /// <param name="Path">The full path of the script or the executable; empty when it is not known.</param>
    /// <param name="Directory">The working directory; empty when it is not known.</param>
    public sealed record RunningFile(string Path, string Directory)
    {
        public static readonly RunningFile Unknown = new(string.Empty, string.Empty);

        /// <summary>The last part of <see cref="Path"/>.</summary>
        public string FileName => this.Path[(this.Path.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];

        public bool Equals(RunningFile? other) =>
            other != null && string.Equals(this.Path, other.Path, StringComparison.OrdinalIgnoreCase) && string.Equals(this.Directory, other.Directory, StringComparison.OrdinalIgnoreCase);

        public override int GetHashCode() =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(this.Path), StringComparer.OrdinalIgnoreCase.GetHashCode(this.Directory));
    }

    /// <summary>
    /// Whose traffic it is: a service's, or that of a program no service on the list started, which
    /// goes by the name of its executable. The two are told apart, since a service may be called
    /// "python.exe" as well. Case does not matter in either.
    /// </summary>
    /// <param name="IsService">A service's; a program's otherwise.</param>
    /// <param name="Name">Empty for programs that had ended before their name was known.</param>
    /// <param name="ProcessId">
    /// One process by itself, whose executable <paramref name="Name"/> then is; null otherwise. The
    /// history keeps no processes apart.
    /// </param>
    /// <param name="File">One file's part of the service's or the program's; null otherwise.</param>
    /// <param name="Use">Tells processes apart that had the same ID one after the other.</param>
    public readonly record struct TrafficKey(bool IsService, string Name, int? ProcessId = null, RunningFile? File = null, int Use = 0)
    {
        public static TrafficKey Service(string name) => new(true, name);

        public static TrafficKey Program(string name) => new(false, name);

        /// <summary>All of a service's or a program's, not one process's or one file's part of it.</summary>
        public bool IsWhole => this.ProcessId is null && this.File is null;

        public bool Equals(TrafficKey other) =>
            this.IsService == other.IsService && this.ProcessId == other.ProcessId && this.Use == other.Use
            && string.Equals(this.Name, other.Name, StringComparison.OrdinalIgnoreCase) && Equals(this.File, other.File);

        public override int GetHashCode() =>
            HashCode.Combine(this.IsService, this.ProcessId, StringComparer.OrdinalIgnoreCase.GetHashCode(this.Name), this.File, this.Use);
    }

    /// <summary>A process that has sent or received something since counting began.</summary>
    /// <param name="Key">The service or the program it is part of.</param>
    /// <param name="Program">What it runs, as far as that was known while it ran.</param>
    /// <param name="Use">See <see cref="TrafficKey"/>.</param>
    /// <param name="HasEnded">It is gone; what it sent and received is kept.</param>
    public readonly record struct ProcessTraffic(int ProcessId, string Name, TrafficKey Key, TrafficCount Total, TrafficCount Latest, RunningProgram? Program = null, int Use = 0, bool HasEnded = false)
    {
        /// <summary>The process by itself.</summary>
        public TrafficKey OwnKey => new(this.Key.IsService, this.Name, this.ProcessId, null, this.Use);

        /// <summary>The part of <see cref="Key"/> that is the file's it runs.</summary>
        public TrafficKey FileKey => this.Key with { File = TrafficLedger.FileOf(this.Program) };
    }

    /// <summary>
    /// Puts what processes sent and received down to the services they belong to, or else to the
    /// programs they are, and keeps the sums.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A service's traffic is that of its wrapper and of every process under it, so a program that
    /// hands its work to child processes is counted whole. The events name a process by its ID alone,
    /// and who that is comes from the process snapshot taken at each reading; the two do not line up
    /// exactly, and the ledger allows for it both ways. A process that has gone since the last
    /// reading keeps its service for two more, since its last events arrive after it. A process the
    /// snapshot does not know yet has its traffic held until the next one, which does.
    /// </para>
    /// <para>
    /// A process that has ended stays among <see cref="Processes"/>, with what it sent and received,
    /// until the next <see cref="Clear"/>: a script that downloaded a lot and finished is as much
    /// the answer to where the traffic went as one still running.
    /// </para>
    /// <para>
    /// A process that started and ended between two snapshots is in neither, and nothing says whose
    /// it was or what it was called: its traffic goes to the program without a name.
    /// </para>
    /// </remarks>
    public sealed class TrafficLedger
    {
        /// <summary>For how many readings a process that has gone still has its service.</summary>
        private const int KeepOwner = 2;

        /// <summary>
        /// How many ended processes are kept, those with the most traffic: a machine that starts a
        /// script every minute would otherwise have a list without end.
        /// </summary>
        internal const int MostEnded = 200;

        private readonly Dictionary<TrafficKey, TrafficCount> totals = new();
        private readonly Dictionary<int, (string Service, int Missed)> owners = new();
        private readonly Dictionary<int, ProcessTraffic> processes = new();
        private readonly Dictionary<TrafficKey, ProcessTraffic> ended = new();

        /// <summary>The processes that ended too recently for their last events to be all in.</summary>
        private readonly Dictionary<int, (TrafficKey Key, int Missed)> lately = new();

        /// <summary>How many processes have had an ID and ended.</summary>
        private readonly Dictionary<int, int> uses = new();
        private Dictionary<TrafficKey, TrafficCount> latest = new();
        private Dictionary<TrafficKey, TrafficCount> latestFiles = new();
        private Dictionary<int, TrafficCount> held = new();

        /// <summary>What each service and program sent and received since the last <see cref="Clear"/>.</summary>
        public IReadOnlyDictionary<TrafficKey, TrafficCount> Totals => this.totals;

        /// <summary>The part of it the last reading added. A dictionary of its own for each reading, which nothing changes afterwards.</summary>
        public IReadOnlyDictionary<TrafficKey, TrafficCount> Latest => this.latest;

        /// <summary>The processes behind the sums: those running, and those that have ended.</summary>
        public IReadOnlyCollection<ProcessTraffic> Processes => this.processes.Values.Concat(this.ended.Values).ToList();

        /// <summary>Everything that went to no service since the last <see cref="Clear"/>.</summary>
        public TrafficCount Others
        {
            get
            {
                var others = default(TrafficCount);
                foreach (var (key, count) in this.totals)
                {
                    others += key.IsService ? default : count;
                }

                return others;
            }
        }

        public TrafficCount TotalOf(TrafficKey key) =>
            key.ProcessId is null ? this.totals.GetValueOrDefault(key) : this.ProcessOf(key)?.Total ?? default;

        public TrafficCount LatestOf(TrafficKey key) =>
            key.ProcessId is null ? this.latest.GetValueOrDefault(key) : this.ProcessOf(key)?.Latest ?? default;

        /// <summary>The process a key is of; null when it is not kept, or the key is of no single one.</summary>
        public ProcessTraffic? ProcessOf(TrafficKey key)
        {
            if (key.ProcessId is not { } id)
            {
                return null;
            }

            if (this.processes.TryGetValue(id, out var process) && process.OwnKey == key)
            {
                return process;
            }

            return this.ended.TryGetValue(key, out var gone) ? gone : null;
        }

        /// <summary>What of a program the history keeps traffic apart by.</summary>
        internal static RunningFile FileOf(RunningProgram? program) =>
            program is null || (program.File.Length == 0 && program.Directory.Length == 0)
                ? RunningFile.Unknown
                : new RunningFile(program.File, program.Directory);

        /// <summary>
        /// <see cref="Latest"/>, and beside it the same bytes once more file by file, for the history.
        /// </summary>
        public IReadOnlyDictionary<TrafficKey, TrafficCount> LatestWithFiles()
        {
            var both = new Dictionary<TrafficKey, TrafficCount>(this.latest);
            foreach (var (key, count) in this.latestFiles)
            {
                both.Add(key, count);
            }

            return both;
        }

        /// <summary>The processes whose program <see cref="Post"/> will want to know, given who had traffic.</summary>
        public IReadOnlyCollection<int> Wanted(IEnumerable<int> counted) =>
            counted.Concat(this.held.Keys).Concat(this.processes.Keys).Distinct().ToList();

        /// <summary>
        /// <see cref="Latest"/>, and beside it the same bytes once more process by process. Whoever
        /// adds these up has to pick the one kind of key or the other.
        /// </summary>
        public IReadOnlyDictionary<TrafficKey, TrafficCount> LatestWithProcesses()
        {
            var both = new Dictionary<TrafficKey, TrafficCount>(this.latest);
            foreach (var process in this.Processes)
            {
                if (process.Latest != default)
                {
                    both.Add(process.OwnKey, process.Latest);
                }
            }

            return both;
        }

        /// <summary>Takes in one reading.</summary>
        /// <param name="counts">What each process sent and received since the reading before.</param>
        /// <param name="services">The services and their processes, as of this reading.</param>
        /// <param name="nameOf">A process's executable, from the snapshot the services' processes were taken from; null when it is not in there.</param>
        /// <param name="programOf">What a process in that snapshot runs.</param>
        public void Post(IReadOnlyDictionary<int, TrafficCount> counts, IReadOnlyList<ServiceProcesses> services, Func<int, string?> nameOf, Func<int, RunningProgram>? programOf = null)
        {
            this.UpdateOwners(services, nameOf);
            this.UpdateProcesses(nameOf);
            this.latest = new Dictionary<TrafficKey, TrafficCount>();
            this.latestFiles = new Dictionary<TrafficKey, TrafficCount>();

            var waited = this.held;
            this.held = new Dictionary<int, TrafficCount>();

            foreach (var (processId, count) in waited)
            {
                this.Credit(processId, count, nameOf, programOf);
            }

            foreach (var (processId, count) in counts)
            {
                if (this.owners.ContainsKey(processId) || this.lately.ContainsKey(processId) || nameOf(processId) != null)
                {
                    this.Credit(processId, count, nameOf, programOf);
                }
                else
                {
                    this.held[processId] = count;
                }
            }
        }

        /// <summary>Starts the sums over. Which process belongs to which service is kept.</summary>
        public void Clear()
        {
            this.totals.Clear();
            this.processes.Clear();
            this.ended.Clear();
            this.lately.Clear();
            this.uses.Clear();
            this.latest = new Dictionary<TrafficKey, TrafficCount>();
            this.latestFiles = new Dictionary<TrafficKey, TrafficCount>();
            this.held.Clear();
        }

        private void UpdateOwners(IReadOnlyList<ServiceProcesses> services, Func<int, string?> nameOf)
        {
            foreach (int processId in new List<int>(this.owners.Keys))
            {
                var (service, missed) = this.owners[processId];

                // Still there, and it says below whose it is now: the ID may have been given to
                // another process, and a program that outlived its wrapper is no longer the service's.
                if (nameOf(processId) != null || missed == KeepOwner)
                {
                    this.owners.Remove(processId);
                }
                else
                {
                    this.owners[processId] = (service, missed + 1);
                }
            }

            foreach (var service in services)
            {
                foreach (int processId in service.ProcessIds)
                {
                    this.owners[processId] = (service.Name, 0);
                }
            }
        }

        private void UpdateProcesses(Func<int, string?> nameOf)
        {
            foreach (int processId in new List<int>(this.lately.Keys))
            {
                var (key, missed) = this.lately[processId];
                if (nameOf(processId) != null || missed + 1 >= KeepOwner)
                {
                    this.lately.Remove(processId);
                }
                else
                {
                    this.lately[processId] = (key, missed + 1);
                }
            }

            foreach (var gone in this.ended.Values.Where(process => process.Latest != default).ToList())
            {
                this.ended[gone.OwnKey] = gone with { Latest = default };
            }

            foreach (var process in new List<ProcessTraffic>(this.processes.Values))
            {
                // Gone, or the ID is another program's by now.
                if (nameOf(process.ProcessId) is not { } name || name != process.Name)
                {
                    this.processes.Remove(process.ProcessId);
                    this.End(process);
                }
                else
                {
                    // It may have outlived its service's wrapper, and be a program's now.
                    this.processes[process.ProcessId] = process with { Latest = default, Key = this.KeyOf(process.ProcessId, name) };
                }
            }
        }

        private void End(ProcessTraffic process)
        {
            var gone = process with { Latest = default, HasEnded = true };
            this.uses[gone.ProcessId] = gone.Use + 1;
            this.ended[gone.OwnKey] = gone;
            this.lately[gone.ProcessId] = (gone.OwnKey, 0);

            if (this.ended.Count > MostEnded)
            {
                this.ended.Remove(this.ended.Values.MinBy(one => one.Total.Shown(includeLocal: true).Total).OwnKey);
            }
        }

        private TrafficKey KeyOf(int processId, string? name) =>
            this.owners.TryGetValue(processId, out var owner) ? TrafficKey.Service(owner.Service) : TrafficKey.Program(name ?? string.Empty);

        private void Credit(int processId, TrafficCount count, Func<int, string?> nameOf, Func<int, RunningProgram>? programOf)
        {
            string? name = nameOf(processId);

            // The last events of a process arrive after it has gone.
            if (name is null && this.lately.TryGetValue(processId, out var late) && this.ended.TryGetValue(late.Key, out var gone))
            {
                this.ended[late.Key] = gone with { Total = gone.Total + count, Latest = gone.Latest + count };
                this.Add(gone.Key, gone.Program, count);
                return;
            }

            var key = this.KeyOf(processId, name);
            RunningProgram? program = null;

            if (name != null)
            {
                bool before = this.processes.TryGetValue(processId, out var known);
                program = programOf?.Invoke(processId) ?? RunningProgram.Unknown;
                if (before && program == RunningProgram.Unknown)
                {
                    program = known.Program;
                }

                int use = before ? known.Use : this.uses.GetValueOrDefault(processId);
                this.processes[processId] = new ProcessTraffic(processId, name, key, known.Total + count, known.Latest + count, program, use);
            }

            this.Add(key, program, count);
        }

        private void Add(TrafficKey key, RunningProgram? program, TrafficCount count)
        {
            this.totals[key] = this.TotalOf(key) + count;
            this.latest[key] = this.LatestOf(key) + count;

            var file = key with { File = FileOf(program) };
            this.latestFiles[file] = this.latestFiles.GetValueOrDefault(file) + count;
        }
    }
}
