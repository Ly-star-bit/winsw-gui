using System;
using System.Collections.Generic;

namespace WinSW.Gui.Services
{
    /// <summary>One point of the traffic chart: what went through between two moments.</summary>
    /// <param name="From">UTC, as every time on this side of the page is.</param>
    /// <param name="To">The end of the stretch the point stands for.</param>
    /// <param name="Bytes">What was counted in it.</param>
    /// <param name="Seconds">For how much of it traffic was being counted; 0 when it was not, which is not the same as none.</param>
    public readonly record struct TrafficPoint(DateTime From, DateTime To, TrafficBytes Bytes, double Seconds)
    {
        public bool IsKnown => this.Seconds > 0;

        /// <summary>Bytes a second over the time that was counted.</summary>
        public double SendRate => this.IsKnown ? this.Bytes.Sent / this.Seconds : 0;

        public double ReceiveRate => this.IsKnown ? this.Bytes.Received / this.Seconds : 0;

        /// <summary>Where the point stands on the time axis.</summary>
        public DateTime Middle => this.From + ((this.To - this.From) / 2);
    }

    /// <summary>
    /// The traffic of one stretch of time, cut into steps: per service and program, and with how much
    /// of each step was counted at all.
    /// </summary>
    public sealed class TrafficSlice
    {
        private readonly IReadOnlyList<(DateTime From, DateTime To)> steps;
        private readonly double[] seconds;
        private readonly Dictionary<TrafficKey, TrafficCount[]> counts = new();

        /// <param name="from">Where the time axis begins, which may be before the first step.</param>
        /// <param name="to">Where it ends.</param>
        /// <param name="steps">In order, and not overlapping.</param>
        public TrafficSlice(DateTime from, DateTime to, IReadOnlyList<(DateTime From, DateTime To)> steps)
        {
            this.From = from;
            this.To = to;
            this.steps = steps;
            this.seconds = new double[steps.Count];
        }

        public DateTime From { get; }

        public DateTime To { get; }

        public IReadOnlyCollection<TrafficKey> Keys => this.counts.Keys;

        /// <summary>For how long traffic was being counted.</summary>
        public TimeSpan Covered
        {
            get
            {
                double sum = 0;
                foreach (double part in this.seconds)
                {
                    sum += part;
                }

                return TimeSpan.FromSeconds(sum);
            }
        }

        /// <summary>The window cut into equal steps, from its beginning.</summary>
        public static TrafficSlice Of(TrafficWindow window)
        {
            var steps = new List<(DateTime, DateTime)>();
            for (var at = window.From; at < window.To; at += window.Step)
            {
                var end = at + window.Step;
                steps.Add((at, end < window.To ? end : window.To));
            }

            return new TrafficSlice(window.From, window.To, steps);
        }

        /// <summary>The step <paramref name="at"/> falls into, or -1.</summary>
        public int IndexOf(DateTime at)
        {
            int low = 0;
            int high = this.steps.Count - 1;
            while (low <= high)
            {
                int middle = (low + high) / 2;
                if (at < this.steps[middle].From)
                {
                    high = middle - 1;
                }
                else if (at >= this.steps[middle].To)
                {
                    low = middle + 1;
                }
                else
                {
                    return middle;
                }
            }

            return -1;
        }

        /// <summary>Notes that so much of a step was counted, whether or not there was any traffic.</summary>
        public void Cover(int step, double counted) => this.seconds[step] += counted;

        public void Add(int step, TrafficKey key, TrafficCount count)
        {
            if (!this.counts.TryGetValue(key, out var series))
            {
                series = new TrafficCount[this.steps.Count];
                this.counts.Add(key, series);
            }

            series[step] += count;
        }

        public void Add(int step, IReadOnlyDictionary<TrafficKey, TrafficCount> reading)
        {
            foreach (var (key, count) in reading)
            {
                this.Add(step, key, count);
            }
        }

        /// <summary>
        /// Puts what a service or a program has beyond its files' parts down to the unknown file — what
        /// was recorded before files were — so that the files add up to it.
        /// </summary>
        public void FillUnknownFiles()
        {
            var named = new Dictionary<TrafficKey, TrafficCount[]>();
            foreach (var (key, series) in this.counts)
            {
                if (key.File is null)
                {
                    continue;
                }

                var whole = key with { File = null };
                if (!named.TryGetValue(whole, out var sums))
                {
                    named.Add(whole, sums = new TrafficCount[this.steps.Count]);
                }

                for (int i = 0; i < series.Length; i++)
                {
                    sums[i] += series[i];
                }
            }

            foreach (var (key, series) in new List<KeyValuePair<TrafficKey, TrafficCount[]>>(this.counts))
            {
                if (!key.IsWhole)
                {
                    continue;
                }

                var sums = named.GetValueOrDefault(key);
                for (int i = 0; i < series.Length; i++)
                {
                    var rest = sums is null ? series[i] : series[i].Beyond(sums[i]);
                    if (rest != default)
                    {
                        this.Add(i, key with { File = RunningFile.Unknown }, rest);
                    }
                }
            }
        }

        public TrafficCount TotalOf(TrafficKey key)
        {
            var total = default(TrafficCount);
            if (this.counts.TryGetValue(key, out var series))
            {
                foreach (var count in series)
                {
                    total += count;
                }
            }

            return total;
        }

        /// <summary>The chart's points, for everything <paramref name="wanted"/> says yes to together.</summary>
        public IReadOnlyList<TrafficPoint> Points(Func<TrafficKey, bool> wanted, bool includeLocal)
        {
            var sums = new TrafficBytes[this.steps.Count];
            foreach (var (key, series) in this.counts)
            {
                if (!wanted(key))
                {
                    continue;
                }

                for (int i = 0; i < series.Length; i++)
                {
                    sums[i] += series[i].Shown(includeLocal);
                }
            }

            var points = new TrafficPoint[this.steps.Count];
            for (int i = 0; i < points.Length; i++)
            {
                points[i] = new TrafficPoint(this.steps[i].From, this.steps[i].To, sums[i], this.seconds[i]);
            }

            return points;
        }
    }

    /// <summary>
    /// The readings of the last few minutes, each as it was taken, for a chart that moves while it is
    /// looked at. The history knows whole minutes only.
    /// </summary>
    public sealed class RecentTraffic
    {
        public static readonly TimeSpan Length = TimeSpan.FromMinutes(5);

        private readonly Queue<(DateTime From, DateTime To, IReadOnlyDictionary<TrafficKey, TrafficCount> Counts)> readings = new();

        public void Post(DateTime from, DateTime to, IReadOnlyDictionary<TrafficKey, TrafficCount> counts)
        {
            this.readings.Enqueue((from, to, counts));
            while (this.readings.Peek().To < to - Length)
            {
                this.readings.Dequeue();
            }
        }

        /// <summary>The readings up to <paramref name="now"/>, one step each.</summary>
        public TrafficSlice Slice(DateTime now)
        {
            var from = now - Length;
            var shown = new List<(DateTime From, DateTime To, IReadOnlyDictionary<TrafficKey, TrafficCount> Counts)>();
            foreach (var reading in this.readings)
            {
                if (reading.To > from && reading.To <= now)
                {
                    shown.Add(reading);
                }
            }

            var slice = new TrafficSlice(from, now, shown.ConvertAll(reading => (reading.From, reading.To)));
            for (int i = 0; i < shown.Count; i++)
            {
                slice.Cover(i, (shown[i].To - shown[i].From).TotalSeconds);
                slice.Add(i, shown[i].Counts);
            }

            return slice;
        }
    }
}
