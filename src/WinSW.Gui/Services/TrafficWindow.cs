using System;
using System.Linq;

namespace WinSW.Gui.Services
{
    /// <summary>The stretches of time the Traffic page can be asked for.</summary>
    public enum TrafficRange
    {
        /// <summary>Now: the last five minutes, reading by reading, and the sums since counting began.</summary>
        Live,
        Hour,
        SixHours,
        Day,
        Week,
        Month,

        /// <summary>From one moment to another, both the user's.</summary>
        Custom,
    }

    /// <summary>A stretch of time and the steps it is shown in; UTC.</summary>
    public readonly record struct TrafficWindow(DateTime From, DateTime To, TimeSpan Step)
    {
        /// <summary>The most points a chart is given: about one for every five pixels of a narrow one.</summary>
        internal const int MaxSteps = 200;

        private static readonly TimeSpan[] Steps =
        {
            TimeSpan.FromMinutes(1),
            TimeSpan.FromMinutes(5),
            TimeSpan.FromMinutes(15),
            TimeSpan.FromHours(1),
            TimeSpan.FromHours(6),
            TimeSpan.FromDays(1),
        };

        /// <summary>The window of a range that ends now. Its end is the end of the step now is in, so that it moves a step at a time.</summary>
        public static TrafficWindow Of(TrafficRange range, DateTime now)
        {
            var (length, step) = range switch
            {
                TrafficRange.Hour => (TimeSpan.FromHours(1), TimeSpan.FromMinutes(1)),
                TrafficRange.SixHours => (TimeSpan.FromHours(6), TimeSpan.FromMinutes(5)),
                TrafficRange.Day => (TimeSpan.FromDays(1), TimeSpan.FromMinutes(15)),
                TrafficRange.Week => (TimeSpan.FromDays(7), TimeSpan.FromHours(1)),
                TrafficRange.Month => (TimeSpan.FromDays(30), TimeSpan.FromHours(6)),
                _ => throw new ArgumentOutOfRangeException(nameof(range)),
            };

            var to = Ceiling(now, step);
            return new TrafficWindow(to - length, to, step);
        }

        /// <summary>
        /// The window between two moments, widened to whole steps. The steps are the shortest that
        /// make a chart of it, though never shorter than an hour for a time only hours are kept of.
        /// </summary>
        public static TrafficWindow Between(DateTime from, DateTime to, DateTime now)
        {
            var shortest = from < now - TrafficHistory.MinutesKept ? TimeSpan.FromHours(1) : TimeSpan.Zero;
            var step = Steps.FirstOrDefault(s => s >= shortest && (to - from) / s <= MaxSteps, Steps[^1]);

            // To the minute, or the hour, that is kept, and not to the step: a day asked for from
            // 08:20 begins at 08:20.
            long kept = shortest > TimeSpan.Zero ? TimeSpan.TicksPerHour : TimeSpan.TicksPerMinute;
            var start = new DateTime(from.Ticks - (from.Ticks % kept), DateTimeKind.Utc);

            double count = Math.Max(1, Math.Ceiling((to - start) / step));
            return new TrafficWindow(start, start + (step * count), step);
        }

        private static DateTime Ceiling(DateTime now, TimeSpan step)
        {
            // By the clock on the wall: six-hour steps end at midnight, at six and at noon here,
            // wherever that is in UTC.
            var offset = TimeZoneInfo.Local.GetUtcOffset(now);
            long local = now.Ticks + offset.Ticks;
            long ceiling = ((local / step.Ticks) + 1) * step.Ticks;
            return new DateTime(ceiling - offset.Ticks, DateTimeKind.Utc);
        }
    }
}
