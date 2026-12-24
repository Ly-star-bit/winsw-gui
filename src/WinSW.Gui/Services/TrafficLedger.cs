using System;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace WinSW.Gui.Services
{
    /// <summary>A service's wrapper and everything running under it; none while it is stopped.</summary>
    public readonly record struct ServiceProcesses(string Name, bool IsRunning, ImmutableArray<int> ProcessIds);

    /// <summary>
    /// Puts what processes sent and received down to the services they belong to, and keeps the sums.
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
    /// it was: its traffic goes to <see cref="Others"/>, with that of every process that belongs to
    /// no service.
    /// </para>
    /// </remarks>
    public sealed class TrafficLedger
    {
        /// <summary>For how many readings a process that has gone still has its service.</summary>
        private const int KeepOwner = 2;

        private readonly Dictionary<string, TrafficCount> totals = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, TrafficCount> latest = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, (string Service, int Missed)> owners = new();
        private Dictionary<int, TrafficCount> held = new();

        /// <summary>Everything that went to no service since the last <see cref="Clear"/>.</summary>
        public TrafficCount Others { get; private set; }

        /// <summary>What the service sent and received since the last <see cref="Clear"/>.</summary>
        public TrafficCount TotalOf(string service) => this.totals.GetValueOrDefault(service);

        /// <summary>The part of it the last reading added.</summary>
        public TrafficCount LatestOf(string service) => this.latest.GetValueOrDefault(service);

        /// <summary>Takes in one reading.</summary>
        /// <param name="counts">What each process sent and received since the reading before.</param>
        /// <param name="services">The services and their processes, as of this reading.</param>
        /// <param name="exists">Whether a process is in the snapshot the services' were taken from.</param>
        public void Post(IReadOnlyDictionary<int, TrafficCount> counts, IReadOnlyList<ServiceProcesses> services, Func<int, bool> exists)
        {
            this.UpdateOwners(services, exists);
            this.latest.Clear();

            var waited = this.held;
            this.held = new Dictionary<int, TrafficCount>();

            foreach (var (processId, count) in waited)
            {
                this.Credit(processId, count);
            }

            foreach (var (processId, count) in counts)
            {
                if (this.owners.ContainsKey(processId) || exists(processId))
                {
                    this.Credit(processId, count);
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
            this.latest.Clear();
            this.held.Clear();
            this.Others = default;
        }

        private void UpdateOwners(IReadOnlyList<ServiceProcesses> services, Func<int, bool> exists)
        {
            foreach (int processId in new List<int>(this.owners.Keys))
            {
                var (service, missed) = this.owners[processId];

                // Still there, and it says below whose it is now: the ID may have been given to
                // another process, and a program that outlived its wrapper is no longer the service's.
                if (exists(processId) || missed == KeepOwner)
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

        private void Credit(int processId, TrafficCount count)
        {
            if (this.owners.TryGetValue(processId, out var owner))
            {
                this.totals[owner.Service] = this.TotalOf(owner.Service) + count;
                this.latest[owner.Service] = this.LatestOf(owner.Service) + count;
            }
            else
            {
                this.Others += count;
            }
        }
    }
}
