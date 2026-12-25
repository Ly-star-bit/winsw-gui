using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using WinSW.Gui.Services;
using Xunit;

namespace WinSW.Gui.Tests
{
    /// <summary>Whose traffic is whose, where the events and the process snapshot do not quite line up.</summary>
    public class TrafficLedgerTests
    {
        private readonly TrafficLedger ledger = new();

        [Fact]
        public void AServiceIsCountedWithEverythingUnderIt()
        {
            this.Post(new[] { Service("web", 10, 11, 12), Service("db", 20) }, exists: new[] { 10, 11, 12, 20, 4 }, (10, 1), (11, 100), (12, 1000), (20, 7), (4, 50));

            Assert.Equal(1101, this.ledger.TotalOf(TrafficKey.Service("web")).Network.Sent);
            Assert.Equal(7, this.ledger.TotalOf(TrafficKey.Service("DB")).Network.Sent);
            Assert.Equal(50, this.ledger.Others.Network.Sent);
        }

        [Fact]
        public void SumsGrowAndTheLatestIsTheLastReadingsAlone()
        {
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 }, (10, 100));
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 }, (10, 5));

            Assert.Equal(105, this.ledger.TotalOf(TrafficKey.Service("web")).Network.Sent);
            Assert.Equal(5, this.ledger.LatestOf(TrafficKey.Service("web")).Network.Sent);

            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 });

            Assert.Equal(105, this.ledger.TotalOf(TrafficKey.Service("web")).Network.Sent);
            Assert.Equal(0, this.ledger.LatestOf(TrafficKey.Service("web")).Network.Sent);
        }

        /// <summary>The last events of a process arrive after it has gone.</summary>
        [Fact]
        public void AProcessThatHasGoneKeepsItsServiceForAWhile()
        {
            this.Post(new[] { Service("web", 10, 11) }, exists: new[] { 10, 11 });
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 }, (11, 30));
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 }, (11, 4));

            Assert.Equal(34, this.ledger.TotalOf(TrafficKey.Service("web")).Network.Sent);
        }

        /// <summary>But not for ever: by then the ID belongs to nobody known, or to another process.</summary>
        [Fact]
        public void AnIdIsNotTheServicesOnceItIsAnotherProcess()
        {
            this.Post(new[] { Service("web", 10, 11) }, exists: new[] { 10, 11 });
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10, 11 }, (11, 30));

            Assert.Equal(0, this.ledger.TotalOf(TrafficKey.Service("web")).Network.Sent);
            Assert.Equal(30, this.ledger.Others.Network.Sent);
        }

        /// <summary>A process that began after the snapshot was taken is the next one's to name.</summary>
        [Fact]
        public void AProcessNotSeenYetIsHeldUntilTheNextReading()
        {
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 }, (11, 30));

            Assert.Equal(0, this.ledger.TotalOf(TrafficKey.Service("web")).Network.Sent);
            Assert.Equal(0, this.ledger.Others.Network.Sent);

            this.Post(new[] { Service("web", 10, 11) }, exists: new[] { 10, 11 }, (11, 2));

            Assert.Equal(32, this.ledger.TotalOf(TrafficKey.Service("web")).Network.Sent);
        }

        [Fact]
        public void AProcessNoReadingEverSawGoesToTheOthers()
        {
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 }, (11, 30));
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 });
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 });

            Assert.Equal(30, this.ledger.Others.Network.Sent);
        }

        /// <summary>Two copies of a program are one row, and a service that has its name is another.</summary>
        [Fact]
        public void ProgramsAreAddedUpByNameApartFromServices()
        {
            this.Post(new[] { Service("Python.exe", 10) }, exists: new[] { 4, 5, 10, 20, 21 }, (4, 3), (5, 4), (10, 100), (20, 26), (21, 27));

            Assert.Equal(53, this.ledger.TotalOf(TrafficKey.Program("PYTHON.EXE")).Network.Sent);
            Assert.Equal(7, this.ledger.TotalOf(TrafficKey.Program("nomad.exe")).Network.Sent);
            Assert.Equal(100, this.ledger.TotalOf(TrafficKey.Service("python.exe")).Network.Sent);
            Assert.Equal(60, this.ledger.Others.Network.Sent);
        }

        [Fact]
        public void AProgramNoReadingEverSawHasNoName()
        {
            this.Post(Array.Empty<ServiceProcesses>(), exists: Array.Empty<int>(), (11, 30));
            this.Post(Array.Empty<ServiceProcesses>(), exists: Array.Empty<int>());

            Assert.Equal(30, this.ledger.TotalOf(TrafficKey.Program(string.Empty)).Network.Sent);
        }

        /// <summary>Each process's own share, which stays once it has ended.</summary>
        [Fact]
        public void TheProcessesBehindASumAreKnown()
        {
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10, 20, 21 }, (10, 1), (20, 26), (21, 27));
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10, 20 }, (20, 4));

            Assert.Equal(
                new[]
                {
                    new ProcessTraffic(10, "python.exe", TrafficKey.Service("web"), Sent(1), default),
                    new ProcessTraffic(20, "python.exe", TrafficKey.Program("python.exe"), Sent(30), Sent(4)),
                    new ProcessTraffic(21, "python.exe", TrafficKey.Program("python.exe"), Sent(27), default, HasEnded: true),
                },
                this.ledger.Processes.OrderBy(process => process.ProcessId).Select(process => process with { Program = null }));
        }

        [Fact]
        public void AProcessCanBeAskedForByItself()
        {
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10, 20, 21 }, (10, 1), (20, 26), (21, 27));
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10, 20, 21 }, (20, 4));

            var one = new TrafficKey(false, "python.exe", 20);
            Assert.Equal(30, this.ledger.TotalOf(one).Network.Sent);
            Assert.Equal(4, this.ledger.LatestOf(one).Network.Sent);
            Assert.Equal(57, this.ledger.TotalOf(TrafficKey.Program("python.exe")).Network.Sent);
            Assert.Equal(1, this.ledger.TotalOf(new TrafficKey(true, "python.exe", 10)).Network.Sent);

            // Another program's by now, though the number is the same.
            Assert.Null(this.ledger.ProcessOf(new TrafficKey(false, "node.exe", 20)));

            this.Post(new[] { Service("web", 10) }, exists: new[] { 10, 21 });
            Assert.True(this.ledger.ProcessOf(one)!.Value.HasEnded);
            Assert.Equal(30, this.ledger.TotalOf(one).Network.Sent);
            Assert.Equal(0, this.ledger.LatestOf(one).Network.Sent);
            Assert.Equal(57, this.ledger.TotalOf(TrafficKey.Program("python.exe")).Network.Sent);
        }

        /// <summary>Its last events are its own, though it is no longer there to be named.</summary>
        [Fact]
        public void WhatArrivesAfterAProcessHasEndedIsStillItsOwn()
        {
            this.Post(Array.Empty<ServiceProcesses>(), exists: new[] { 20 }, (20, 26));
            this.Post(Array.Empty<ServiceProcesses>(), exists: Array.Empty<int>(), (20, 4));

            var one = new TrafficKey(false, "python.exe", 20);
            Assert.Equal(30, this.ledger.TotalOf(one).Network.Sent);
            Assert.Equal(4, this.ledger.LatestOf(one).Network.Sent);
            Assert.Equal(30, this.ledger.TotalOf(TrafficKey.Program("python.exe")).Network.Sent);

            this.Post(Array.Empty<ServiceProcesses>(), exists: Array.Empty<int>(), (20, 1));
            Assert.Equal(31, this.ledger.TotalOf(one).Network.Sent);

            // Two readings on, the number is anybody's.
            this.Post(Array.Empty<ServiceProcesses>(), exists: Array.Empty<int>(), (20, 100));
            Assert.Equal(31, this.ledger.TotalOf(one).Network.Sent);
        }

        [Fact]
        public void AnIdUsedAgainIsAnotherProcess()
        {
            this.Post(Array.Empty<ServiceProcesses>(), exists: new[] { 20 }, (20, 26));
            this.Post(Array.Empty<ServiceProcesses>(), exists: Array.Empty<int>());
            this.Post(Array.Empty<ServiceProcesses>(), exists: new[] { 20 }, (20, 5));
            this.Post(Array.Empty<ServiceProcesses>(), exists: Array.Empty<int>());

            var processes = this.ledger.Processes.OrderBy(process => process.Use).ToList();
            Assert.Equal(new long[] { 26, 5 }, processes.Select(process => process.Total.Network.Sent));
            Assert.NotEqual(processes[0].OwnKey, processes[1].OwnKey);
            Assert.Equal(26, this.ledger.TotalOf(processes[0].OwnKey).Network.Sent);
            Assert.Equal(5, this.ledger.TotalOf(processes[1].OwnKey).Network.Sent);
        }

        /// <summary>A machine that starts a script every minute does not fill the list; the big ones stay.</summary>
        [Fact]
        public void OnlySoManyEndedProcessesAreKept()
        {
            this.Post(Array.Empty<ServiceProcesses>(), exists: new[] { 1000 }, (1000, 1_000_000));
            for (int processId = 1001; processId <= 1000 + TrafficLedger.MostEnded + 5; processId++)
            {
                this.Post(Array.Empty<ServiceProcesses>(), exists: new[] { processId }, (processId, processId));
            }

            this.Post(Array.Empty<ServiceProcesses>(), exists: Array.Empty<int>());

            var kept = this.ledger.Processes.Select(process => process.ProcessId).ToHashSet();
            Assert.Equal(TrafficLedger.MostEnded, kept.Count);
            Assert.Contains(1000, kept);
            Assert.DoesNotContain(1001, kept);
            Assert.Contains(1000 + TrafficLedger.MostEnded + 5, kept);
        }

        /// <summary>What the history is given: the sums, and file by file the same bytes again.</summary>
        [Fact]
        public void TheFilesAddUpToTheSums()
        {
            var programs = new Dictionary<int, RunningProgram>
            {
                [20] = new(@"D:\a\main.py", "--x", "python main.py --x", @"D:\a"),
                [21] = new(@"d:\A\MAIN.PY", "--y", "python main.py --y", @"d:\a"),
            };
            this.ledger.Post(
                new Dictionary<int, TrafficCount> { [20] = Sent(1), [21] = Sent(10), [22] = Sent(100), [99] = Sent(1000) },
                Array.Empty<ServiceProcesses>(),
                processId => processId < 99 ? "python.exe" : null,
                processId => programs.GetValueOrDefault(processId, RunningProgram.Unknown));

            var python = TrafficKey.Program("python.exe");
            var both = this.ledger.LatestWithFiles();

            Assert.Equal(111, both[python].Network.Sent);
            Assert.Equal(11, both[python with { File = new RunningFile(@"D:\a\main.py", @"D:\a") }].Network.Sent);
            Assert.Equal(100, both[python with { File = RunningFile.Unknown }].Network.Sent);
            Assert.All(this.ledger.Latest.Keys, key => Assert.True(key.IsWhole));
        }

        /// <summary>The history is given the sums alone: with the processes among them everything would be there twice.</summary>
        [Fact]
        public void TheProcessesAreNotAmongTheSums()
        {
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10, 20, 21 }, (10, 1), (20, 26), (21, 27));

            Assert.All(this.ledger.Latest.Keys.Concat(this.ledger.Totals.Keys), key => Assert.Null(key.ProcessId));

            var both = this.ledger.LatestWithProcesses();
            Assert.Equal(this.ledger.Latest, both.Where(entry => entry.Key.ProcessId is null).ToDictionary(entry => entry.Key, entry => entry.Value));
            Assert.Equal(new int?[] { 10, 20, 21 }, both.Keys.Where(key => key.ProcessId != null).Select(key => key.ProcessId).OrderBy(id => id));
        }

        /// <summary>The history writes a reading while the next one may be on its way.</summary>
        [Fact]
        public void AReadingHandedOutDoesNotChangeAfterwards()
        {
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 }, (10, 1));
            var first = this.ledger.Latest;
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 }, (10, 50));
            this.ledger.Clear();

            Assert.Equal(1, Assert.Single(first).Value.Network.Sent);
        }

        [Fact]
        public void ClearStartsTheSumsOverAndStillKnowsTheProcesses()
        {
            this.Post(new[] { Service("web", 10, 11) }, exists: new[] { 10, 11, 4 }, (10, 100), (4, 9), (99, 1));
            this.ledger.Clear();

            Assert.Equal(default, this.ledger.TotalOf(TrafficKey.Service("web")));
            Assert.Equal(default, this.ledger.LatestOf(TrafficKey.Service("web")));
            Assert.Equal(default, this.ledger.Others);

            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 }, (11, 5));

            Assert.Equal(5, this.ledger.TotalOf(TrafficKey.Service("web")).Network.Sent);
            Assert.Equal(0, this.ledger.Others.Network.Sent);
        }

        private static TrafficCount Sent(long bytes) => new(new TrafficBytes(bytes, 0), default);

        private static ServiceProcesses Service(string name, params int[] processIds) =>
            new(name, processIds.Length > 0, processIds.ToImmutableArray());

        private void Post(IReadOnlyList<ServiceProcesses> services, int[] exists, params (int ProcessId, long Sent)[] counts) =>
            this.ledger.Post(
                counts.ToDictionary(count => count.ProcessId, count => new TrafficCount(new TrafficBytes(count.Sent, 0), default)),
                services,
                processId => Array.IndexOf(exists, processId) >= 0 ? NameOf(processId) : null);

        private static string NameOf(int processId) => processId < 10 ? "nomad.exe" : "python.exe";
    }
}
