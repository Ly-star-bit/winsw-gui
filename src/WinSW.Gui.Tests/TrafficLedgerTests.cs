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

            Assert.Equal(1101, this.ledger.TotalOf("web").Network.Sent);
            Assert.Equal(7, this.ledger.TotalOf("DB").Network.Sent);
            Assert.Equal(50, this.ledger.Others.Network.Sent);
        }

        [Fact]
        public void SumsGrowAndTheLatestIsTheLastReadingsAlone()
        {
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 }, (10, 100));
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 }, (10, 5));

            Assert.Equal(105, this.ledger.TotalOf("web").Network.Sent);
            Assert.Equal(5, this.ledger.LatestOf("web").Network.Sent);

            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 });

            Assert.Equal(105, this.ledger.TotalOf("web").Network.Sent);
            Assert.Equal(0, this.ledger.LatestOf("web").Network.Sent);
        }

        /// <summary>The last events of a process arrive after it has gone.</summary>
        [Fact]
        public void AProcessThatHasGoneKeepsItsServiceForAWhile()
        {
            this.Post(new[] { Service("web", 10, 11) }, exists: new[] { 10, 11 });
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 }, (11, 30));
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 }, (11, 4));

            Assert.Equal(34, this.ledger.TotalOf("web").Network.Sent);
        }

        /// <summary>But not for ever: by then the ID belongs to nobody known, or to another process.</summary>
        [Fact]
        public void AnIdIsNotTheServicesOnceItIsAnotherProcess()
        {
            this.Post(new[] { Service("web", 10, 11) }, exists: new[] { 10, 11 });
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10, 11 }, (11, 30));

            Assert.Equal(0, this.ledger.TotalOf("web").Network.Sent);
            Assert.Equal(30, this.ledger.Others.Network.Sent);
        }

        /// <summary>A process that began after the snapshot was taken is the next one's to name.</summary>
        [Fact]
        public void AProcessNotSeenYetIsHeldUntilTheNextReading()
        {
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 }, (11, 30));

            Assert.Equal(0, this.ledger.TotalOf("web").Network.Sent);
            Assert.Equal(0, this.ledger.Others.Network.Sent);

            this.Post(new[] { Service("web", 10, 11) }, exists: new[] { 10, 11 }, (11, 2));

            Assert.Equal(32, this.ledger.TotalOf("web").Network.Sent);
        }

        [Fact]
        public void AProcessNoReadingEverSawGoesToTheOthers()
        {
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 }, (11, 30));
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 });
            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 });

            Assert.Equal(30, this.ledger.Others.Network.Sent);
        }

        [Fact]
        public void ClearStartsTheSumsOverAndStillKnowsTheProcesses()
        {
            this.Post(new[] { Service("web", 10, 11) }, exists: new[] { 10, 11, 4 }, (10, 100), (4, 9), (99, 1));
            this.ledger.Clear();

            Assert.Equal(default, this.ledger.TotalOf("web"));
            Assert.Equal(default, this.ledger.LatestOf("web"));
            Assert.Equal(default, this.ledger.Others);

            this.Post(new[] { Service("web", 10) }, exists: new[] { 10 }, (11, 5));

            Assert.Equal(5, this.ledger.TotalOf("web").Network.Sent);
            Assert.Equal(0, this.ledger.Others.Network.Sent);
        }

        private static ServiceProcesses Service(string name, params int[] processIds) =>
            new(name, processIds.Length > 0, processIds.ToImmutableArray());

        private void Post(IReadOnlyList<ServiceProcesses> services, int[] exists, params (int ProcessId, long Sent)[] counts) =>
            this.ledger.Post(
                counts.ToDictionary(count => count.ProcessId, count => new TrafficCount(new TrafficBytes(count.Sent, 0), default)),
                services,
                processId => Array.IndexOf(exists, processId) >= 0);
    }
}
