using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using WinSW.Gui.Controls;
using WinSW.Gui.Services;
using Xunit;

namespace WinSW.Gui.Tests
{
    /// <summary>Where the lines and labels of the traffic chart go.</summary>
    public class TrafficChartLayoutTests
    {
        private static readonly DateTime Start = new(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc);
        private static readonly TimeZoneInfo Shanghai = TimeZoneInfo.CreateCustomTimeZone("test+8", TimeSpan.FromHours(8), "test+8", "test+8");

        [Theory]
        [InlineData(0, "0|1 KB/s")]
        [InlineData(3, "0|5 B/s")]
        [InlineData(180, "0|50 B/s|100 B/s|150 B/s|200 B/s")]
        [InlineData(1.0 * 1024, "0|0.25 KB/s|0.5 KB/s|0.75 KB/s|1 KB/s")]
        [InlineData(27.3 * 1024, "0|10 KB/s|20 KB/s|30 KB/s")]
        [InlineData(990.0 * 1024, "0|250 KB/s|500 KB/s|750 KB/s|1000 KB/s")]
        [InlineData(3.2 * 1024 * 1024, "0|1 MB/s|2 MB/s|3 MB/s|4 MB/s")]
        public void TheSideIsLabelledWithRoundRates(double highest, string expected)
        {
            var before = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            try
            {
                var layout = Layout(TimeSpan.FromMinutes(1), highest);
                Assert.Equal(expected, string.Join("|", layout.RateTicks.Select(tick => tick.Text)));
                Assert.True(layout.Highest >= highest);
                Assert.Equal(layout.Bottom, layout.RateTicks[0].Position);
                Assert.Equal(layout.Top, layout.RateTicks[^1].Position, 6);
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
        }

        /// <summary>By the local clock, and midnight as the day it begins.</summary>
        [Fact]
        public void TheBottomIsLabelledWithRoundLocalTimes()
        {
            // 08:07 in Shanghai to 08:07 the day after.
            var from = Start.AddMinutes(7);
            var layout = TrafficChartLayout.Of(new TrafficChartData(from, from.AddDays(1), Array.Empty<TrafficPoint>()), 700, 190, Shanghai);

            Assert.Equal("09:00|12:00|15:00|18:00|21:00|03-11|03:00|06:00", string.Join("|", layout.TimeTicks.Select(tick => tick.Text)));
        }

        [Theory]
        [InlineData(5, 400)]
        [InlineData(60, 700)]
        [InlineData(60 * 24 * 7, 700)]
        [InlineData(60 * 24 * 30, 1500)]
        [InlineData(60 * 24 * 365, 300)]
        public void LabelsOfTimeDoNotRunIntoEachOther(int minutes, double width)
        {
            var layout = TrafficChartLayout.Of(new TrafficChartData(Start, Start.AddMinutes(minutes), Array.Empty<TrafficPoint>()), width, 190, Shanghai);

            Assert.InRange(layout.TimeTicks.Count, 1, 25);
            for (int i = 1; i < layout.TimeTicks.Count; i++)
            {
                Assert.True(layout.TimeTicks[i].Position - layout.TimeTicks[i - 1].Position >= 71);
            }
        }

        /// <summary>A time nothing was counted in is neither zero nor bridged.</summary>
        [Fact]
        public void TheLineStopsWhereNothingWasCounted()
        {
            var points = new[] { Point(0, 5), Point(1, 6), Point(2, null), Point(3, 7), Point(4, null), Point(5, 1), Point(6, 2) };
            var layout = TrafficChartLayout.Of(new TrafficChartData(Start, Start.AddMinutes(7), points), 700, 190, Shanghai);

            Assert.Equal(new[] { (0, 1), (3, 3), (5, 6) }, layout.Runs);
        }

        /// <summary>Live readings have no steps in between that say nothing was counted; the time between them does.</summary>
        [Fact]
        public void TheLineStopsBetweenReadingsThatDoNotTouch()
        {
            var points = new[] { Point(0, 5), Point(1, 6), Point(4, 7), Point(5, 7) };
            var layout = TrafficChartLayout.Of(new TrafficChartData(Start, Start.AddMinutes(7), points), 700, 190, Shanghai);

            Assert.Equal(new[] { (0, 1), (2, 3) }, layout.Runs);
        }

        [Fact]
        public void ThePointReadOutIsTheNearestKnownOne()
        {
            var points = new[] { Point(0, 5), Point(1, null), Point(2, null), Point(3, 7) };
            var layout = TrafficChartLayout.Of(new TrafficChartData(Start, Start.AddMinutes(4), points), 700, 190, Shanghai);

            Assert.Equal(0, layout.IndexAt(0));
            Assert.Equal(0, layout.IndexAt(layout.X(points[1].Middle)));
            Assert.Equal(3, layout.IndexAt(layout.X(points[2].Middle)));
            Assert.Equal(3, layout.IndexAt(5000));
            Assert.Equal(3, layout.Next(0, 1));
            Assert.Equal(3, layout.Next(3, 1));
            Assert.Equal(0, layout.Next(3, -1));
        }

        [Fact]
        public void AnEmptyChartHasNothingToReadOut()
        {
            var layout = TrafficChartLayout.Of(new TrafficChartData(Start, Start.AddMinutes(4), new[] { Point(0, null) }), 700, 190, Shanghai);

            Assert.Empty(layout.Runs);
            Assert.Equal(-1, layout.IndexAt(100));
        }

        private static TrafficChartLayout Layout(TimeSpan length, double rate)
        {
            var points = new List<TrafficPoint> { new(Start, Start + length, new TrafficBytes((long)Math.Ceiling(rate * length.TotalSeconds), 0), length.TotalSeconds) };
            return TrafficChartLayout.Of(new TrafficChartData(Start, Start + length, points), 700, 190, TimeZoneInfo.Utc);
        }

        private static TrafficPoint Point(int minute, int? rate) =>
            new(Start.AddMinutes(minute), Start.AddMinutes(minute + 1), new TrafficBytes((rate ?? 0) * 60, 0), rate is null ? 0 : 60);
    }
}
