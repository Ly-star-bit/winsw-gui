using System;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace WinSW.Gui.Services
{
    /// <summary>A service's wrapper and everything running under it; none while it is stopped.</summary>
    public readonly record struct ServiceProcesses(string Name, bool IsRunning, ImmutableArray<int> ProcessIds);

    /// <summary>
    /// Whose traffic it is: a service's, or that of a program no service on the list started, which
    /// goes by the name of its executable. The two are told apart, since a service may be called
    /// "python.exe" as well. Case does not matter in either.
    /// </summary>
    /// <param name="IsService">A service's; a program's otherwise.</param>
    /// <param name="Name">Empty for programs that had ended before their name was known.</param>
    /// <param name="ProcessId">
    /// One process by itself, whose executable <paramref name="Name"/> then is; null for all of the
    /// service's or the program's. The history knows only the latter.
    /// </param>
    public readonly record struct TrafficKey(bool IsService, string Name, int? ProcessId = null)
    {
        public static TrafficKey Service(string name) => new(true, name);

        public static TrafficKey Program(string name) => new(false, name);

        public bool Equals(TrafficKey other) =>
            this.IsService == other.IsService && this.ProcessId == other.ProcessId && string.Equals(this.Name, other.Name, StringComparison.OrdinalIgnoreCase);

        public override int GetHashCode() => HashCode.Combine(this.IsService, this.ProcessId, StringComparer.OrdinalIgnoreCase.GetHashCode(this.Name));
    }

    /// <summary>A process that is running and has sent or received something since counting began.</summary>
    /// <param name="Key">The service or the program it is part of.</param>
    public readonly record struct ProcessTraffic(int ProcessId, string Name, TrafficKey Key, TrafficCount Total, TrafficCount Latest)
    {
        /// <summary>The process by itself.</summary>
        public TrafficKey OwnKey => new(this.Key.IsService, this.Name, this.ProcessId);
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
    /// A process that started and ended between two snapshots is in neither, and nothing says whose
    /// it was or what it was called: its traffic goes to the program without a name.
    /// </para>
    /// </remarks>
    public sealed class TrafficLedger
    {
        /// <summary>For how many readings a process that has gone still has its service.</summary>
        private const int KeepOwner = 2;

        private readonly Dictionary<TrafficKey, TrafficCount> totals = new();
        private readonly Dictionary<int, (string Service, int Missed)> owners = new();
        private readonly Dictionary<int, ProcessTraffic> processes = new();
        private Dictionary<TrafficKey, TrafficCount> latest = new();
        private Dictionary<int, TrafficCount> held = new();

        /// <summary>What each service and program sent and received since the last <see cref="Clear"/>.</summary>
        public IReadOnlyDictionary<TrafficKey, TrafficCount> Totals => this.totals;

        /// <summary>The part of it the last reading added. A dictionary of its own for each reading, which nothing changes afterwards.</summary>
        public IReadOnlyDictionary<TrafficKey, TrafficCount> Latest => this.latest;

        /// <summary>The processes behind the sums, those still running.</summary>
        public IReadOnlyCollection<ProcessTraffic> Processes => this.processes.Values;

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

        /// <summary>The process a key is of; null when it has ended, or the key is of no single one.</summary>
        public ProcessTraffic? ProcessOf(TrafficKey key) =>
            key.ProcessId is { } id && this.processes.TryGetValue(id, out var process) && process.OwnKey == key ? process : null;

        /// <summary>
        /// <see cref="Latest"/>, and beside it the same bytes once more process by process. Whoever
        /// adds these up has to pick the one kind of key or the other.
        /// </summary>
        public IReadOnlyDictionary<TrafficKey, TrafficCount> LatestWithProcesses()
        {
            var both = new Dictionary<TrafficKey, TrafficCount>(this.latest);
            foreach (var process in this.processes.Values)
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
        public void Post(IReadOnlyDictionary<int, TrafficCount> counts, IReadOnlyList<ServiceProcesses> services, Func<int, string?> nameOf)
        {
            this.UpdateOwners(services, nameOf);
            this.UpdateProcesses(nameOf);
            this.latest = new Dictionary<TrafficKey, TrafficCount>();

            var waited = this.held;
            this.held = new Dictionary<int, TrafficCount>();

            foreach (var (processId, count) in waited)
            {
                this.Credit(processId, count, nameOf);
            }

            foreach (var (processId, count) in counts)
            {
                if (this.owners.ContainsKey(processId) || nameOf(processId) != null)
                {
                    this.Credit(processId, count, nameOf);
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
            this.latest = new Dictionary<TrafficKey, TrafficCount>();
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
            foreach (var process in new List<ProcessTraffic>(this.processes.Values))
            {
                // Gone, or the ID is another process's by now.
                if (nameOf(process.ProcessId) is not { } name || name != process.Name || this.KeyOf(process.ProcessId, name) != process.Key)
                {
                    this.processes.Remove(process.ProcessId);
                }
                else
                {
                    this.processes[process.ProcessId] = process with { Latest = default };
                }
            }
        }

        private TrafficKey KeyOf(int processId, string? name) =>
            this.owners.TryGetValue(processId, out var owner) ? TrafficKey.Service(owner.Service) : TrafficKey.Program(name ?? string.Empty);

        private void Credit(int processId, TrafficCount count, Func<int, string?> nameOf)
        {
            string? name = nameOf(processId);
            var key = this.KeyOf(processId, name);
            this.totals[key] = this.TotalOf(key) + count;
            this.latest[key] = this.LatestOf(key) + count;

            if (name != null)
            {
                var known = this.processes.GetValueOrDefault(processId);
                this.processes[processId] = new ProcessTraffic(processId, name, key, known.Total + count, known.Latest + count);
            }
        }
    }
}
