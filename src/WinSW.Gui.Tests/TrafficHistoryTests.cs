using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using WinSW.Gui.Services;
using Xunit;

namespace WinSW.Gui.Tests
{
    /// <summary>What is written of the traffic comes back as it was, minute by minute, from one run to the next.</summary>
    public sealed class TrafficHistoryTests : IDisposable
    {
        private static readonly DateTime Start = new(2026, 3, 10, 8, 0, 0, DateTimeKind.Utc);
        private static readonly TrafficKey Web = TrafficKey.Service("web");
        private static readonly TrafficKey Python = TrafficKey.Program("python.exe");

        private readonly string folder = Path.Combine(Path.GetTempPath(), "winsw-traffic-" + Guid.NewGuid().ToString("N"));
        private readonly TrafficHistory history;

        public TrafficHistoryTests()
        {
            this.history = new TrafficHistory(this.folder);
            Assert.True(this.history.Open());
        }

        public void Dispose()
        {
            this.history.Close();
            Directory.Delete(this.folder, recursive: true);
        }

        [Fact]
        public void WhatOneRunRecordsTheNextOneReads()
        {
            this.history.Post(Start, Start.AddSeconds(2), Reading((Web, 100), (Python, 7)));
            this.history.Post(Start.AddSeconds(2), Start.AddSeconds(4), Reading((Web, 11)));
            this.history.Post(Start.AddMinutes(1), Start.AddMinutes(1).AddSeconds(2), Reading((Web, 5)));
            this.history.Close();

            var slice = new TrafficHistory(this.folder).Read(Minutes(Start, 3));

            Assert.Equal(116, slice.TotalOf(Web).Network.Sent);
            Assert.Equal(7, slice.TotalOf(Python).Network.Sent);
            Assert.Equal(new long[] { 111, 5, 0 }, Sent(slice, Web));
            Assert.Equal(new double[] { 4, 2, 0 }, Seconds(slice));
        }

        /// <summary>What has not been written yet is as much a part of it.</summary>
        [Fact]
        public void TheMinuteUnderWayIsReadAsWell()
        {
            this.history.Post(Start, Start.AddSeconds(2), Reading((Web, 100)));

            Assert.Empty(Directory.GetFiles(this.folder, "*.tsv"));
            Assert.Equal(100, this.history.Read(Minutes(Start, 1)).TotalOf(Web).Network.Sent);
        }

        [Fact]
        public void AllFourFiguresAreKept()
        {
            var count = new TrafficCount(new TrafficBytes(1, 2), new TrafficBytes(3, 4));
            this.history.Post(Start, Start.AddSeconds(2), new Dictionary<TrafficKey, TrafficCount> { [Web] = count });
            this.history.Close();

            Assert.Equal(count, this.history.Read(Minutes(Start, 1)).TotalOf(Web));
        }

        /// <summary>By time, and not a byte is lost to rounding.</summary>
        [Fact]
        public void AReadingAcrossAMinuteIsDivided()
        {
            this.history.Post(Start.AddSeconds(58), Start.AddSeconds(63), Reading((Web, 101)));

            var slice = this.history.Read(Minutes(Start, 2));

            Assert.Equal(new long[] { 40, 61 }, Sent(slice, Web));
            Assert.Equal(new double[] { 2, 3 }, Seconds(slice).Select(seconds => Math.Round(seconds, 6)));
        }

        /// <summary>A quiet minute was counted; one the console was not running in was not.</summary>
        [Fact]
        public void AMinuteWithoutTrafficIsNotAMinuteNotCounted()
        {
            this.history.Post(Start, Start.AddSeconds(5), Reading());
            this.history.Close();

            var points = this.history.Read(Minutes(Start, 2)).Points(_ => true, includeLocal: true);

            Assert.True(points[0].IsKnown);
            Assert.Equal(0, points[0].SendRate);
            Assert.False(points[1].IsKnown);
        }

        [Fact]
        public void TwoRunsInOneMinuteAddUp()
        {
            this.history.Post(Start, Start.AddSeconds(2), Reading((Web, 100)));
            this.history.Close();
            Assert.True(this.history.Open());
            this.history.Post(Start.AddSeconds(10), Start.AddSeconds(12), Reading((Web, 1)));
            this.history.Close();

            var slice = this.history.Read(Minutes(Start, 1));

            Assert.Equal(101, slice.TotalOf(Web).Network.Sent);
            Assert.Equal(TimeSpan.FromSeconds(4), slice.Covered);
        }

        /// <summary>A second console would count the same traffic again.</summary>
        [Fact]
        public void OnlyOneConsoleWrites()
        {
            var second = new TrafficHistory(this.folder);

            Assert.False(second.Open());
            second.Post(Start, Start.AddSeconds(2), Reading((Web, 100)));
            second.Close();
            Assert.Empty(this.history.Read(Minutes(Start, 1)).Keys);

            this.history.Close();
            Assert.True(second.Open());
            second.Close();
        }

        /// <summary>A line cut off by a power cut, or written by something else, costs that line alone.</summary>
        [Fact]
        public void ADamagedLineIsPassedOver()
        {
            this.history.Post(Start, Start.AddSeconds(2), Reading((Web, 100)));
            this.history.Close();

            string file = Assert.Single(Directory.GetFiles(this.folder, "*.tsv"));
            long minute = Start.Ticks / TimeSpan.TicksPerMinute;
            File.AppendAllText(file, $"nonsense\n\n{minute}\n{minute}\tS\n{minute}\tT\tmany\n{minute}\tX\tweb\t1\t1\t1\t1\n99999999999999999\tT\t1\n{minute}\tS\tweb\t5\t-6\t0\t0\n{minute}\tS\tweb\t1");

            Assert.True(this.history.Open());
            this.history.Post(Start.AddMinutes(1), Start.AddMinutes(1).AddSeconds(2), Reading((Web, 5)));
            this.history.Close();

            var slice = this.history.Read(Minutes(Start, 2));

            Assert.Equal(new long[] { 100, 5 }, Sent(slice, Web));
            Assert.Equal(new double[] { 2, 2 }, Seconds(slice));
        }

        [Fact]
        public void NamesComeBackWhateverIsInThem()
        {
            var tab = TrafficKey.Service("a\tb");
            var chinese = TrafficKey.Program("数据 同步.exe");
            var unnamed = TrafficKey.Program(string.Empty);
            this.history.Post(Start, Start.AddSeconds(2), Reading((tab, 1), (chinese, 2), (unnamed, 3)));
            this.history.Close();

            var slice = this.history.Read(Minutes(Start, 1));

            Assert.Equal(1, slice.TotalOf(TrafficKey.Service("a b")).Network.Sent);
            Assert.Equal(2, slice.TotalOf(chinese).Network.Sent);
            Assert.Equal(3, slice.TotalOf(unnamed).Network.Sent);
        }

        /// <summary>After a week a day is kept by the hour, and its sums do not change.</summary>
        [Fact]
        public void OldMinutesAreAddedUpIntoHours()
        {
            for (int minute = 0; minute < 180; minute++)
            {
                var at = Start.AddMinutes(minute);
                this.history.Post(at, at.AddSeconds(2), Reading((Web, 10)));
            }

            // Eight days on: the day of the readings is more than seven days over.
            var later = Start.AddDays(9);
            this.history.Post(later, later.AddSeconds(2), Reading((Web, 1)));
            this.history.Close();

            Assert.Equal(
                new[] { "2026-03-10.hours.tsv", "2026-03-19.minutes.tsv" },
                Directory.GetFiles(this.folder, "*.tsv").Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal));

            var slice = this.history.Read(new TrafficWindow(Start, Start.AddHours(4), TimeSpan.FromHours(1)));
            Assert.Equal(new long[] { 600, 600, 600, 0 }, Sent(slice, Web));
            Assert.Equal(new double[] { 120, 120, 120, 0 }, Seconds(slice));
        }

        [Fact]
        public void NothingIsKeptForEver()
        {
            string old = Path.Combine(this.folder, "2025-01-01.hours.tsv");
            string recent = Path.Combine(this.folder, "2025-06-01.hours.tsv");
            string foreign = Path.Combine(this.folder, "notes.tsv");
            foreach (string file in new[] { old, recent, foreign })
            {
                File.WriteAllText(file, string.Empty);
            }

            this.history.Post(Start, Start.AddSeconds(2), Reading((Web, 1)));

            Assert.False(File.Exists(old));
            Assert.True(File.Exists(recent));
            Assert.True(File.Exists(foreign));
        }

        /// <summary>The figures wait while the disk refuses them, and are written once it does not.</summary>
        [Fact]
        public void AFailedWriteIsMadeUpFor()
        {
            string file = Path.Combine(this.folder, Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".minutes.tsv");
            Directory.CreateDirectory(file);
            this.history.Post(Start, Start.AddSeconds(2), Reading((Web, 100)));
            this.history.Post(Start.AddMinutes(1), Start.AddMinutes(1).AddSeconds(2), Reading((Web, 5)));

            Assert.NotNull(this.history.Failure);
            Assert.Equal(105, this.history.Read(Minutes(Start, 2)).TotalOf(Web).Network.Sent);

            Directory.Delete(file);
            this.history.Post(Start.AddMinutes(2), Start.AddMinutes(2).AddSeconds(2), Reading((Web, 1)));

            Assert.Null(this.history.Failure);
            this.history.Close();
            Assert.Equal(106, new TrafficHistory(this.folder).Read(Minutes(Start, 3)).TotalOf(Web).Network.Sent);
        }

        /// <summary>German writes 1,5: the file is the same whatever the machine is set to.</summary>
        [Fact]
        public void TheFileDoesNotDependOnTheLanguage()
        {
            var before = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            try
            {
                this.history.Post(Start, Start.AddSeconds(1.5), Reading((Web, 1)));
                this.history.Close();
                Assert.Equal(1.5, this.history.Read(Minutes(Start, 1)).Covered.TotalSeconds);
                Assert.Contains("\tT\t1.5\n", File.ReadAllText(Assert.Single(Directory.GetFiles(this.folder, "*.tsv"))), StringComparison.Ordinal);
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
        }

        [Fact]
        public void TheFilesComeBackBesideTheSums()
        {
            var main = Python with { File = new RunningFile(@"D:\拉森 回填\main.py", @"D:\拉森 回填") };
            var other = Python with { File = RunningFile.Unknown };
            this.history.Post(Start, Start.AddSeconds(2), Reading((Python, 110), (main, 100), (other, 10)));
            this.history.Close();

            var slice = new TrafficHistory(this.folder).Read(Minutes(Start, 1));

            Assert.Equal(110, slice.TotalOf(Python).Network.Sent);
            Assert.Equal(100, slice.TotalOf(main).Network.Sent);
            Assert.Equal(10, slice.TotalOf(other).Network.Sent);
            Assert.Equal(new[] { @"D:\拉森 回填\main.py" }, slice.Keys.Where(key => key.File?.Path.Length > 0).Select(key => key.File!.Path));
        }

        /// <summary>Dividing each file's figure by time rounds down, and the whole must not be left over for it.</summary>
        [Fact]
        public void AReadingAcrossAMinuteLeavesNothingOverBesideTheFiles()
        {
            var first = Python with { File = new RunningFile(@"D:\a.py", @"D:\") };
            var second = Python with { File = new RunningFile(@"D:\b.py", @"D:\") };
            this.history.Post(Start.AddSeconds(58), Start.AddSeconds(63), Reading((Python, 102), (first, 51), (second, 51)));

            var slice = this.history.Read(Minutes(Start, 2));

            Assert.Equal(102, slice.TotalOf(Python).Network.Sent);
            Assert.Equal(51, slice.TotalOf(first).Network.Sent);
            Assert.DoesNotContain(slice.Keys, key => key.File == RunningFile.Unknown);
        }

        /// <summary>What was recorded before files were has no file, and the files still add up.</summary>
        [Fact]
        public void WhatHasNoFileIsPutDownAsUnknown()
        {
            var main = Python with { File = new RunningFile(@"D:\a.py", @"D:\") };
            this.history.Post(Start, Start.AddSeconds(2), Reading((Python, 7), (Web, 3)));
            this.history.Post(Start.AddMinutes(1), Start.AddMinutes(1).AddSeconds(2), Reading((Python, 100), (main, 100)));

            var slice = this.history.Read(Minutes(Start, 2));

            Assert.Equal(new long[] { 7, 0 }, Sent(slice, Python with { File = RunningFile.Unknown }));
            Assert.Equal(new long[] { 0, 100 }, Sent(slice, main));
            Assert.Equal(3, slice.TotalOf(Web with { File = RunningFile.Unknown }).Network.Sent);
            Assert.Equal(107, slice.TotalOf(Python).Network.Sent);
        }

        [Fact]
        public void TheFilesAreStillThereByTheHour()
        {
            var main = Python with { File = new RunningFile(@"D:\a.py", @"D:\") };
            for (int minute = 0; minute < 3; minute++)
            {
                var at = Start.AddMinutes(minute);
                this.history.Post(at, at.AddSeconds(2), Reading((Python, 10), (main, 10)));
            }

            var later = Start.AddDays(9);
            this.history.Post(later, later.AddSeconds(2), Reading((Web, 1)));

            var slice = this.history.Read(new TrafficWindow(Start, Start.AddHours(1), TimeSpan.FromHours(1)));

            Assert.Equal(30, slice.TotalOf(main).Network.Sent);
            Assert.Equal(30, slice.TotalOf(Python).Network.Sent);
        }

        private static TrafficWindow Minutes(DateTime from, int count) => new(from, from.AddMinutes(count), TimeSpan.FromMinutes(1));

        private static Dictionary<TrafficKey, TrafficCount> Reading(params (TrafficKey Key, long Sent)[] counts) =>
            counts.ToDictionary(count => count.Key, count => new TrafficCount(new TrafficBytes(count.Sent, 0), default));

        private static IEnumerable<long> Sent(TrafficSlice slice, TrafficKey key) =>
            slice.Points(other => other == key, includeLocal: false).Select(point => point.Bytes.Sent);

        private static IEnumerable<double> Seconds(TrafficSlice slice) =>
            slice.Points(_ => true, includeLocal: false).Select(point => point.Seconds);
    }
}
