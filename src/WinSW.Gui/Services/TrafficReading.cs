using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;

namespace WinSW.Gui.Services
{
    /// <summary>
    /// One look at the traffic: what was counted since the last, and which processes were each
    /// service's at that moment. Taken on a worker; what comes back is plain values.
    /// </summary>
    public sealed class TrafficReading
    {
        /// <summary>How long flushed events are given to reach the counter; see <see cref="TrafficTrace.Flush"/>.</summary>
        private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(100);

        private readonly ProcessSnapshot? processes;

        /// <summary>From values already in hand; the tests describe a reading with it.</summary>
        internal TrafficReading(DateTime at, TrafficDrain drain, IReadOnlyList<ServiceProcesses> services, ProcessSnapshot? processes)
        {
            this.At = at;
            this.Drain = drain;
            this.Services = services;
            this.processes = processes;
        }

        /// <summary>UTC: up to when the traffic was counted.</summary>
        public DateTime At { get; }

        public TrafficDrain Drain { get; }

        public IReadOnlyList<ServiceProcesses> Services { get; }

        /// <summary>The executable of a process, "python.exe"; null when it was not running.</summary>
        public string? NameOf(int processId) => this.processes?.TryGet(processId, out var process) == true ? process.Name : null;

        /// <summary>When a process began, which tells it from an earlier one of the same ID.</summary>
        public DateTime? StartedAtOf(int processId) => this.processes?.TryGet(processId, out var process) == true ? process.StartedAt : null;

        /// <summary>
        /// The services are asked for here rather than taken from the Services page's rows, whose
        /// process IDs are not kept up while that page is behind this one.
        /// </summary>
        public static TrafficReading Take(TrafficTrace trace, IReadOnlyList<string> serviceNames)
        {
            trace.Flush();
            var at = DateTime.UtcNow;

            using var status = new StatusReading();
            var services = serviceNames.Select(name => ProcessesOf(status, name)).ToList();

            Thread.Sleep(Settle);
            return new TrafficReading(at, trace.Drain(), services, status.Processes);
        }

        private static ServiceProcesses ProcessesOf(StatusReading status, string name)
        {
            var sample = status.Sample(name);
            return sample.HasProcess
                ? new ServiceProcesses(name, true, status.DescendantsOf(sample.ProcessId).Select(process => process.ProcessId).Prepend(sample.ProcessId).ToImmutableArray())
                : new ServiceProcesses(name, false, ImmutableArray<int>.Empty);
        }
    }
}
