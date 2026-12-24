using System;
using System.Collections.Generic;
using System.Globalization;
using WinSW.Gui.Services;

namespace WinSW.Gui.Controls
{
    /// <summary>What the traffic chart draws: a stretch of time and the points known in it.</summary>
    /// <param name="From">UTC, as the points are; the axis is labelled in local time.</param>
    public sealed record TrafficChartData(DateTime From, DateTime To, IReadOnlyList<TrafficPoint> Points);

    /// <summary>A label on an axis and the line that belongs to it.</summary>
    public readonly record struct ChartTick(double Position, string Text);

    /// <summary>
    /// Where everything on the traffic chart goes. Kept from the drawing, so that it can be checked
    /// without a window.
    /// </summary>
    public sealed class TrafficChartLayout
    {
        /// <summary>Room for the widest label of the rates, "1000 KB/s".</summary>
        internal const double LeftMargin = 66;

        internal const double RightMargin = 18;
        internal const double TopMargin = 10;
        internal const double BottomMargin = 22;

        private const int MaxRateSteps = 4;

        /// <summary>How far apart the labels of the time axis are at least.</summary>
        private const double MinTimeSpacing = 72;

        /// <summary>Readings are not taken to the instant; two this close together have nothing missing between them.</summary>
        private static readonly TimeSpan Touching = TimeSpan.FromSeconds(1);

        private static readonly double[] RateSteps = { 0.25, 0.5, 1, 2, 2.5, 5, 10, 20, 25, 50, 100, 200, 250 };

        private static readonly TimeSpan[] TimeSteps =
        {
            TimeSpan.FromMinutes(1),
            TimeSpan.FromMinutes(5),
            TimeSpan.FromMinutes(10),
            TimeSpan.FromMinutes(15),
            TimeSpan.FromMinutes(30),
            TimeSpan.FromHours(1),
            TimeSpan.FromHours(2),
            TimeSpan.FromHours(3),
            TimeSpan.FromHours(6),
            TimeSpan.FromHours(12),
            TimeSpan.FromDays(1),
            TimeSpan.FromDays(2),
            TimeSpan.FromDays(5),
            TimeSpan.FromDays(10),
            TimeSpan.FromDays(30),
            TimeSpan.FromDays(60),
            TimeSpan.FromDays(120),
            TimeSpan.FromDays(365),
        };

        private readonly TrafficChartData data;

        private TrafficChartLayout(TrafficChartData data, double width, double height, TimeZoneInfo zone)
        {
            this.data = data;
            this.Left = LeftMargin;
            this.Top = TopMargin;
            this.Right = Math.Max(LeftMargin + 1, width - RightMargin);
            this.Bottom = Math.Max(TopMargin + 1, height - BottomMargin);

            double highest = 0;
            foreach (var point in data.Points)
            {
                highest = Math.Max(highest, Math.Max(point.SendRate, point.ReceiveRate));
            }

            var (step, count, unit, name) = RateScale(highest);
            this.Highest = step * count * unit;

            var rates = new List<ChartTick>();
            for (int i = 0; i <= count; i++)
            {
                string text = i == 0 ? "0" : (step * i).ToString("0.##", CultureInfo.CurrentCulture) + " " + name + "/s";
                rates.Add(new ChartTick(this.Y(step * i * unit), text));
            }

            this.RateTicks = rates;
            this.TimeTicks = this.TicksOfTime(zone);
            this.Runs = RunsOf(data.Points);
        }

        public double Left { get; }

        public double Top { get; }

        public double Right { get; }

        public double Bottom { get; }

        /// <summary>The rate at the top of the chart.</summary>
        public double Highest { get; }

        public IReadOnlyList<ChartTick> RateTicks { get; }

        public IReadOnlyList<ChartTick> TimeTicks { get; }

        /// <summary>
        /// The points in stretches with nothing missing in between, by first and last index: each is a
        /// line of its own. A time nothing was counted in is a gap, since a line through it, or along
        /// the bottom, would say something about it.
        /// </summary>
        public IReadOnlyList<(int First, int Last)> Runs { get; }

        public static TrafficChartLayout Of(TrafficChartData data, double width, double height, TimeZoneInfo zone) => new(data, width, height, zone);

        public double X(DateTime at)
        {
            double length = Math.Max(1, (this.data.To - this.data.From).Ticks);
            return this.Left + (Math.Clamp((at - this.data.From).Ticks / length, 0, 1) * (this.Right - this.Left));
        }

        public double Y(double rate) => this.Bottom - (Math.Clamp(rate / this.Highest, 0, 1) * (this.Bottom - this.Top));

        /// <summary>The known point nearest to a place on the chart, or -1 when there is none.</summary>
        public int IndexAt(double x)
        {
            int nearest = -1;
            double least = double.MaxValue;
            for (int i = 0; i < this.data.Points.Count; i++)
            {
                var point = this.data.Points[i];
                double distance = Math.Abs(this.X(point.Middle) - x);
                if (point.IsKnown && distance < least)
                {
                    least = distance;
                    nearest = i;
                }
            }

            return nearest;
        }

        /// <summary>The next known point after <paramref name="index"/>, or before it; the same one when there is none.</summary>
        public int Next(int index, int direction)
        {
            for (int i = index + direction; i >= 0 && i < this.data.Points.Count; i += direction)
            {
                if (this.data.Points[i].IsKnown)
                {
                    return i;
                }
            }

            return index;
        }

        /// <summary>
        /// Round numbers up the side: at most four steps, in the unit the highest rate is written in.
        /// </summary>
        private static (double Step, int Count, double Unit, string Name) RateScale(double highest)
        {
            if (highest <= 0)
            {
                // An idle hour. One line, at a rate low enough for the first real traffic to be seen.
                return (1, 1, 1024, "KB");
            }

            var (unit, name) = TrafficText.UnitOf(highest);
            double amount = highest / unit;

            // No quarters of a byte.
            foreach (double step in RateSteps)
            {
                int count = (int)Math.Ceiling(amount / step);
                if (count <= MaxRateSteps && (unit > 1 || step >= 5))
                {
                    return (step, count, unit, name);
                }
            }

            // Terabytes a second, which only a clock set back can have made.
            return (Math.Ceiling(amount / MaxRateSteps), MaxRateSteps, unit, name);
        }

        private static List<(int First, int Last)> RunsOf(IReadOnlyList<TrafficPoint> points)
        {
            var runs = new List<(int First, int Last)>();
            int first = -1;
            for (int i = 0; i < points.Count; i++)
            {
                if (first >= 0 && (!points[i].IsKnown || points[i].From - points[i - 1].To > Touching))
                {
                    runs.Add((first, i - 1));
                    first = -1;
                }

                if (first < 0 && points[i].IsKnown)
                {
                    first = i;
                }
            }

            if (first >= 0)
            {
                runs.Add((first, points.Count - 1));
            }

            return runs;
        }

        /// <summary>
        /// Round times along the bottom, by the clock on the wall: 09:00 and 09:15, midnight and noon.
        /// Midnight is written as the date it begins.
        /// </summary>
        private List<ChartTick> TicksOfTime(TimeZoneInfo zone)
        {
            var ticks = new List<ChartTick>();
            var length = this.data.To - this.data.From;
            if (length <= TimeSpan.Zero)
            {
                return ticks;
            }

            double most = Math.Max(1, (this.Right - this.Left) / MinTimeSpacing);
            var step = TimeSteps[^1];
            foreach (var candidate in TimeSteps)
            {
                if (length / candidate <= most)
                {
                    step = candidate;
                    break;
                }
            }

            // The offset of the beginning for all of it: across a change to summer time the labels
            // after the change are an hour's distance further on, and still say the right time.
            var local = this.data.From + zone.GetUtcOffset(this.data.From);
            long first = ((local.Ticks + step.Ticks - 1) / step.Ticks) * step.Ticks;
            for (var at = this.data.From + TimeSpan.FromTicks(first - local.Ticks); at <= this.data.To; at += step)
            {
                var shown = at + zone.GetUtcOffset(at);
                string text = shown.TimeOfDay == TimeSpan.Zero || step >= TimeSpan.FromDays(1)
                    ? shown.ToString("MM-dd", CultureInfo.InvariantCulture)
                    : shown.ToString("HH:mm", CultureInfo.InvariantCulture);
                ticks.Add(new ChartTick(this.X(at), text));
            }

            return ticks;
        }
    }
}
