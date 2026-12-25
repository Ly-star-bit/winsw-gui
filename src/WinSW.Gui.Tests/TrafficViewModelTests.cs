using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using WinSW.Gui.Model;
using WinSW.Gui.Services;
using WinSW.Gui.ViewModels;
using Xunit;

namespace WinSW.Gui.Tests
{
    /// <summary>
    /// What the Traffic page lists of a reading, with a service that runs one python.exe on a
    /// machine that runs others. The settings and the history are the test's own.
    /// </summary>
    public sealed class TrafficViewModelTests : IDisposable
    {
        private const int Wrapper = 100;
        private const int Exports = 6124;
        private const int First = 15772;
        private const int Second = 18780;

        private static readonly Dictionary<int, string> Machine = new()
        {
            [Wrapper] = "WinSW.exe",
            [Exports] = "python.exe",
            [First] = "python.exe",
            [Second] = "python.exe",
            [1376] = "mongod.exe",
        };

        private readonly string directory = Path.Combine(Path.GetTempPath(), "winsw-traffic-" + Guid.NewGuid().ToString("N"));
        private readonly ProcessPrograms programs = new(new ProcessPrograms.Source(
            processId => processId == Second ? "python -m http.server" : $@"C:\Python39\python.exe D:\apps\{processId}\main.py --all",
            processId => @"C:\bin\" + Machine[processId],
            _ => @"D:\web",
            (_, path) => path.EndsWith("main.py", StringComparison.Ordinal) ? path : null,
            @"C:\Windows"));

        private readonly TrafficViewModel page;
        private DateTime at = new(2026, 12, 24, 5, 40, 0, DateTimeKind.Utc);

        public TrafficViewModelTests()
        {
            Directory.CreateDirectory(this.directory);
            this.page = this.Open();
        }

        public void Dispose()
        {
            this.page.Dispose();
            Directory.Delete(this.directory, recursive: true);
        }

        [Fact]
        public void ProcessesOfOneNameAreOneRowUntilTheyAreListedOneByOne()
        {
            this.Read(Machine, (Exports, 208_000, 2_000), (First, 50, 56_000), (Second, 68, 54_000), (1376, 2_000, 200));

            Assert.Equal(new[] { "EXPORTS", "python.exe", "mongod.exe", "Idle" }, this.Names);
            Assert.Equal(110_000, this.Row("python.exe").Received);

            this.page.ByProcess = true;

            Assert.Equal(new[] { "python.exe (6124)", "python.exe (15772)", "python.exe (18780)", "mongod.exe (1376)" }, this.Names);

            var row = this.Row("python.exe (15772)");
            Assert.Equal(28_000, row.ReceiveRate);
            Assert.Equal(25, row.SendRate);
            Assert.Equal(56_000, row.Received);
        }

        /// <summary>Resource Monitor gives a number; whose it is and which file it runs is what is wanted of it here.</summary>
        [Fact]
        public void AProcessSaysWhoseItIsAndWhichFileItRuns()
        {
            this.programs.Update(Machine.Keys, processId => Machine.TryGetValue(processId, out var name) ? new ProcessRecord(processId, 0, name, null, default, 0, 0) : null);
            this.page.ByProcess = true;
            this.Read(Machine, (Exports, 1, 1), (First, 1, 1), (Second, 1, 1), (1376, 1, 1));

            var row = this.Row("python.exe (6124) · main.py");
            Assert.Equal(@"EXPORTS · D:\apps\6124\main.py --all", row.Detail);
            Assert.Equal(@"D:\apps\6124\main.py", row.File);
            Assert.Contains(@"C:\Python39\python.exe D:\apps\6124\main.py --all", row.Processes);

            Assert.EndsWith(@" · D:\apps\15772\main.py --all", this.Row("python.exe (15772) · main.py").Detail);
            Assert.EndsWith(" · -m http.server", this.Row("python.exe (18780)").Detail);
            Assert.Equal(@"D:\web", this.Row("python.exe (18780)").Directory);
            Assert.EndsWith(@" · C:\bin\mongod.exe D:\apps\1376\main.py --all", this.Row("mongod.exe (1376)").Detail);

            this.page.SelectedRow = row;
            Assert.Equal(@"D:\apps\6124\main.py", this.page.SelectedFile);
            Assert.Equal(@"D:\web", this.page.SelectedDirectory);
            Assert.Equal(
                new[] { "6124", "EXPORTS", @"D:\apps\6124\main.py", @"D:\web", @"C:\Python39\python.exe D:\apps\6124\main.py --all" },
                this.page.Facts.Select(fact => fact.Value));

            var shown = this.page.Facts;
            this.Read(Machine, (Exports, 9, 9));
            Assert.Same(shown, this.page.Facts);

            this.page.ByProcess = false;
            Assert.Equal(string.Empty, this.page.SelectedFile);
            Assert.False(this.page.HasFacts);
        }

        [Fact]
        public void AnyProcessIdFindsItsRowEitherWay()
        {
            this.Read(Machine, (Exports, 1, 1), (First, 1, 1), (Second, 1, 1));

            this.page.Filter = "6124";
            Assert.Equal(new[] { "EXPORTS" }, this.Names);

            this.page.Filter = "18780";
            Assert.Equal(new[] { "python.exe" }, this.Names);

            this.page.ByProcess = true;
            Assert.Equal(new[] { "python.exe (18780)" }, this.Names);
        }

        [Fact]
        public void OnlyTheServicesProcessesAreListedWithoutTheOtherPrograms()
        {
            this.page.ByProcess = true;
            this.page.ShowPrograms = false;
            this.Read(Machine, (Wrapper, 5, 5), (Exports, 1, 1), (First, 1, 1));

            Assert.Equal(new[] { "WinSW.exe (100)", "python.exe (6124)" }, this.Names);
        }

        [Fact]
        public void TheChartIsOfTheProcessSelected()
        {
            this.page.ByProcess = true;
            this.Read(Machine, (Exports, 0, 2_000), (First, 0, 56_000));
            this.Read(Machine, (Exports, 0, 4_000), (First, 0, 20_000));

            this.page.SelectedRow = this.Row("python.exe (15772)");

            Assert.Equal("python.exe (15772)", this.page.ChartTitle);
            Assert.Equal(new[] { 28_000.0, 10_000 }, this.page.Chart!.Points.Select(point => point.ReceiveRate));

            this.page.SelectedRow = null;
            Assert.Equal(new[] { 29_000.0, 12_000 }, this.page.Chart!.Points.Select(point => point.ReceiveRate));
        }

        /// <summary>Which process used the traffic is asked as often after it has finished as before.</summary>
        [Fact]
        public void AProcessThatEndsStaysListedAndSelectedUntilTheSumsAreReset()
        {
            this.programs.Update(Machine.Keys, processId => Machine.TryGetValue(processId, out var name) ? new ProcessRecord(processId, 0, name, null, default, 0, 0) : null);
            this.page.ByProcess = true;
            this.Read(Machine, (Exports, 0, 2_000), (First, 0, 56_000));
            this.page.SelectedRow = this.Row("python.exe (15772) · main.py");

            this.Read(Machine.Where(process => process.Key != First).ToDictionary(process => process.Key, process => process.Value), (Exports, 0, 4_000));

            var row = this.Row("python.exe (15772) · main.py");
            Assert.Same(row, this.page.SelectedRow);
            Assert.False(row.IsRunning);
            Assert.Equal(56_000, row.Received);
            Assert.Equal(0, row.ReceiveRate);
            Assert.Equal(@"D:\apps\15772\main.py", this.page.SelectedFile);
            Assert.Equal(@"D:\web", this.page.SelectedDirectory);
            Assert.Equal(new[] { 28_000.0, 0 }, this.page.Chart!.Points.Select(point => point.ReceiveRate));

            // By the service, the process is not counted among those it has.
            this.page.ByProcess = false;
            Assert.Equal(new[] { Exports }, this.Row("EXPORTS").ProcessIds);
        }

        [Fact]
        public void ARowOfTheOtherKindDoesNotStaySelected()
        {
            this.Read(Machine, (First, 1, 1), (Second, 1, 1));
            this.page.SelectedRow = this.Row("python.exe");

            this.page.ByProcess = true;
            Assert.False(this.page.HasSelection);
            Assert.Equal(2, this.Names.Count());

            this.page.SelectedRow = this.Row("python.exe (15772)");
            this.page.ByProcess = false;
            Assert.False(this.page.HasSelection);
            Assert.Equal(new[] { "python.exe", "EXPORTS", "Idle" }, this.Names);
        }

        /// <summary>The history has no processes to show but the files they ran; live, the processes are back.</summary>
        [Fact]
        public async Task TheOtherRangesListTheFilesThatWereRun()
        {
            var history = new TrafficHistory(Path.Combine(this.directory, "traffic"));
            Assert.True(history.Open());
            var exports = TrafficKey.Service("exports");
            var python = TrafficKey.Program("python.exe");
            var sent = (long bytes) => new TrafficCount(new TrafficBytes(bytes, 0), default);
            var from = DateTime.UtcNow.AddMinutes(-5);
            history.Post(from, from.AddSeconds(2), new Dictionary<TrafficKey, TrafficCount>
            {
                [exports] = sent(300),
                [exports with { File = new RunningFile(@"D:\apps\export\main.py", @"D:\apps\export") }] = sent(300),
                [python] = sent(70),
                [python with { File = new RunningFile(@"D:\apps\sync\job.py", @"D:\apps\sync") }] = sent(70),
            });
            history.Close();

            this.page.ByProcess = true;
            this.page.RangeCommand.Execute(nameof(TrafficRange.Hour));
            for (int i = 0; i < 500 && this.page.Rows.Count == 0; i++)
            {
                await Task.Delay(10);
            }

            Assert.Equal(new[] { "main.py", "job.py" }, this.Names);
            Assert.Equal(300, this.Row("main.py").Sent);
            Assert.Equal(@"EXPORTS · D:\apps\export\main.py", this.Row("main.py").Detail);
            Assert.Equal(@"D:\apps\export", this.Row("main.py").Directory);

            this.page.SelectedRow = this.Row("job.py");
            Assert.Equal(@"D:\apps\sync\job.py", this.page.SelectedFile);
            Assert.Equal(@"D:\apps\sync", this.page.SelectedDirectory);
            Assert.Equal(70, this.page.Chart!.Points.Sum(point => point.Bytes.Sent));

            this.page.SelectedRow = null;
            Assert.Equal(370, this.page.Chart!.Points.Sum(point => point.Bytes.Sent));

            this.page.ShowPrograms = false;
            Assert.Equal(new[] { "main.py" }, this.Names);

            this.page.ByProcess = false;
            Assert.Equal(new[] { "EXPORTS", "Idle" }, this.Names);

            this.page.ByProcess = true;
            this.page.ShowPrograms = true;
            this.page.RangeCommand.Execute(nameof(TrafficRange.Live));
            this.Read(Machine, (Exports, 1, 1), (First, 1, 1));
            Assert.Equal(new[] { "python.exe (15772)", "python.exe (6124)" }, this.Names);
        }

        [Fact]
        public void TheChoiceIsRemembered()
        {
            this.page.ByProcess = true;

            using var next = this.Open();
            Assert.True(next.ByProcess);
        }

        private IEnumerable<string> Names => this.page.Rows.Select(row => row.DisplayName);

        private TrafficItem Row(string name) => Assert.Single(this.page.Rows, row => row.DisplayName == name);

        private TrafficViewModel Open()
        {
            var opened = new TrafficViewModel(AppSettings.Load(Path.Combine(this.directory, "settings.json")), new TrafficHistory(Path.Combine(this.directory, "traffic")), this.programs);
            opened.Services.Add(new ServiceEntry("exports", "EXPORTS", "C:/svc/WinSW.exe", null));
            opened.Services.Add(new ServiceEntry("idle", "Idle", "C:/svc/WinSW.exe", null));
            return opened;
        }

        /// <summary>A reading two seconds after the last, of what each process sent and received in them.</summary>
        private void Read(Dictionary<int, string> running, params (int ProcessId, long Sent, long Received)[] counts)
        {
            this.at += TimeSpan.FromSeconds(2);
            this.page.CountIn(new TrafficReading(
                this.at,
                new TrafficDrain(counts.ToDictionary(count => count.ProcessId, count => new TrafficCount(new TrafficBytes(count.Sent, count.Received), default)), TimeSpan.FromSeconds(2), 0, false),
                new[] { new ServiceProcesses("exports", true, ImmutableArray.Create(Wrapper, Exports)), new ServiceProcesses("idle", false, ImmutableArray<int>.Empty) },
                new ProcessSnapshot(running.Select(process => new ProcessRecord(process.Key, 0, process.Value, null, default, 0, 0)))));
            this.page.ShowFigures();
        }
    }
}
