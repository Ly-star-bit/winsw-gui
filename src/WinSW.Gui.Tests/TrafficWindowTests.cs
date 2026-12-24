using System;
using System.Collections.Generic;
using System.Linq;
using WinSW.Gui.Services;
using Xunit;

namespace WinSW.Gui.Tests
{
    /// <summary>The stretches of time the Traffic page shows, and the steps they are cut into.</summary>
    public class TrafficWindowTests
    {
        private static readonly DateTime Now = new(2026, 3, 10, 8, 7, 30, DateTimeKind.Utc);
        private static readonly TrafficKey Web = TrafficKey.Service("web");
        private static readonly TrafficKey Python = TrafficKey.Program("python.exe");

        [Theory]
        [InlineData(TrafficRange.Hour, 1, 60)]
        [InlineData(TrafficRange.SixHours, 6, 72)]
        [InlineData(TrafficRange.Day, 24, 96)]
        [InlineData(TrafficRange.Week, 24 * 7, 168)]
        [InlineData(TrafficRange.Month, 24 * 30, 120)]
        public void ARangeUpToNowEndsWithTheStepUnderWay(TrafficRange range, int hours, int steps)
        {
            var window = TrafficWindow.Of(range, Now);

            Assert.Equal(TimeSpan.FromHours(hours), window.To - window.From);
            Assert.Equal(steps, (window.To - window.From) / window.Step);
            Assert.True(window.To > Now && window.To - window.Step <= Now);

            // By the clock on the wall, wherever this runs.
            Assert.Equal(0, window.To.ToLocalTime().TimeOfDay.Ticks % window.Step.Ticks);
        }

        [Theory]
        [InlineData(1, 1)]
        [InlineData(3, 1)]
        [InlineData(10, 5)]
        [InlineData(24, 15)]
        [InlineData(24 * 7, 60)]
        [InlineData(24 * 30, 360)]
        [InlineData(24 * 365, 1440 * 2)]
        public void ATimeEnteredIsCutAsFinelyAsAChartCanShow(int hours, int expectedMinutes)
        {
            var from = Now.AddHours(-hours);
            var window = TrafficWindow.Between(from, Now, Now);

            // A year in days is more than the chart has steps for, and there is nothing longer.
            Assert.Equal(Math.Min(expectedMinutes, 1440), window.Step.TotalMinutes);
            Assert.True(window.From <= from && window.To >= Now);
            Assert.True(from - window.From < TimeSpan.FromHours(1));
        }

        /// <summary>Only hours are kept of last month; an hour of it in minutes would be one point and 59 gaps.</summary>
        [Fact]
        public void ATimeOnlyHoursAreKeptOfIsShownInHours()
        {
            var from = Now.AddDays(-20);
            var window = TrafficWindow.Between(from, from.AddHours(2), Now);

            Assert.Equal(TimeSpan.FromHours(1), window.Step);
            Assert.Equal(0, window.From.Minute);
            Assert.Equal(3, TrafficSlice.Of(window).Points(_ => true, false).Count);
        }

        [Fact]
        public void AStepHasItsBeginningAndNotItsEnd()
        {
            var slice = TrafficSlice.Of(new TrafficWindow(Now, Now.AddMinutes(3), TimeSpan.FromMinutes(1)));

            Assert.Equal(-1, slice.IndexOf(Now.AddTicks(-1)));
            Assert.Equal(0, slice.IndexOf(Now));
            Assert.Equal(0, slice.IndexOf(Now.AddSeconds(59)));
            Assert.Equal(1, slice.IndexOf(Now.AddMinutes(1)));
            Assert.Equal(2, slice.IndexOf(Now.AddMinutes(3).AddTicks(-1)));
            Assert.Equal(-1, slice.IndexOf(Now.AddMinutes(3)));
        }

        [Fact]
        public void ARateIsOverTheTimeCountedAndNotTheWholeStep()
        {
            var slice = TrafficSlice.Of(new TrafficWindow(Now, Now.AddMinutes(1), TimeSpan.FromMinutes(1)));
            slice.Cover(0, 10);
            slice.Add(0, Web, new TrafficCount(new TrafficBytes(100, 20), new TrafficBytes(5, 0)));
            slice.Add(0, Python, new TrafficCount(new TrafficBytes(1000, 0), default));

            Assert.Equal(10, Assert.Single(slice.Points(key => key == Web, includeLocal: false)).SendRate);
            Assert.Equal(10.5, Assert.Single(slice.Points(key => key == Web, includeLocal: true)).SendRate);
            Assert.Equal(110, Assert.Single(slice.Points(_ => true, includeLocal: false)).SendRate);
            Assert.Equal(2, Assert.Single(slice.Points(_ => true, includeLocal: false)).ReceiveRate);
        }

        [Fact]
        public void TheLastMinutesAreKeptReadingByReading()
        {
            var recent = new RecentTraffic();
            var counted = new Dictionary<TrafficKey, TrafficCount> { [Web] = new(new TrafficBytes(10, 0), default) };
            for (int second = 0; second < 600; second += 2)
            {
                recent.Post(Now.AddSeconds(second), Now.AddSeconds(second + 2), counted);
            }

            var slice = recent.Slice(Now.AddSeconds(600));
            var points = slice.Points(_ => true, includeLocal: false);

            Assert.Equal(RecentTraffic.Length, slice.To - slice.From);
            Assert.InRange(points.Count, 149, 151);
            Assert.All(points, point => Assert.Equal(5, point.SendRate));
            Assert.Equal(Now.AddSeconds(600), points.Last().To);
        }
    }
}
