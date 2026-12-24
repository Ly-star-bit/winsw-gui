using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Linq;
using WinSW.Gui.Model;
using WinSW.Gui.Services;
using WinSW.Gui.ViewModels;
using Xunit;

namespace WinSW.Gui.Tests
{
    /// <summary>The order and the figures of the Traffic page's rows.</summary>
    public class TrafficRowsTests
    {
        private readonly TrafficItem alpha = Row("svc-a", "Alpha", total: new(10, 900), latest: new(8, 2));
        private readonly TrafficItem beta = Row("svc-b", "Beta", total: new(500, 20), latest: new(0, 0));
        private readonly TrafficItem gamma = Row("svc-c", "Gamma", total: new(300, 300), latest: new(4, 40));

        private TrafficItem[] All => new[] { this.gamma, this.alpha, this.beta };

        [Theory]
        [InlineData(TrafficColumn.Name, false, "Alpha,Beta,Gamma")]
        [InlineData(TrafficColumn.Name, true, "Gamma,Beta,Alpha")]
        [InlineData(TrafficColumn.SendRate, true, "Alpha,Gamma,Beta")]
        [InlineData(TrafficColumn.ReceiveRate, true, "Gamma,Alpha,Beta")]
        [InlineData(TrafficColumn.Sent, true, "Beta,Gamma,Alpha")]
        [InlineData(TrafficColumn.Sent, false, "Alpha,Gamma,Beta")]
        [InlineData(TrafficColumn.Received, true, "Alpha,Gamma,Beta")]
        [InlineData(TrafficColumn.Total, true, "Alpha,Gamma,Beta")]
        public void RowsAreOrderedByTheColumn(TrafficColumn column, bool descending, string expected)
        {
            Assert.Equal(expected, string.Join(",", TrafficRows.Arrange(this.All, string.Empty, column, descending).Select(row => row.DisplayName)));
        }

        /// <summary>Idle services all have the same rate, and must not change places among themselves.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void EqualFiguresStayInOrderOfName(bool descending)
        {
            var idle = new[] { Row("c", "C"), Row("a", "A"), Row("b", "B") };

            Assert.Equal("A,B,C", string.Join(",", TrafficRows.Arrange(idle, string.Empty, TrafficColumn.SendRate, descending).Select(row => row.DisplayName)));
        }

        [Theory]
        [InlineData("GAM", "Gamma")]
        [InlineData("svc-b", "Beta")]
        [InlineData("nothing", "")]
        public void TheSearchMatchesEitherName(string needle, string expected)
        {
            Assert.Equal(expected, string.Join(",", TrafficRows.Arrange(this.All, needle, TrafficColumn.Name, false).Select(row => row.DisplayName)));
        }

        /// <summary>A process ID seen in Resource Monitor finds the program it is.</summary>
        [Fact]
        public void TheSearchFindsAProgramByItsProcessId()
        {
            var program = new TrafficItem(TrafficKey.Program("python.exe"), "python.exe") { Detail = "Not a service · PID 11244, 1448" };

            Assert.Same(program, Assert.Single(TrafficRows.Arrange(this.All.Append(program), "11244", TrafficColumn.Name, false)));
        }

        /// <summary>Whichever of its processes it is, and not only one of those the second line has room for.</summary>
        [Fact]
        public void TheSearchFindsARowByAnyProcessOfIt()
        {
            this.beta.ProcessIds = new[] { 6124, 15772 };

            Assert.Same(this.beta, Assert.Single(TrafficRows.Arrange(this.All, "15772", TrafficColumn.Name, false)));
            Assert.Empty(TrafficRows.Arrange(this.All, "1577", TrafficColumn.Name, false));
        }

        [Fact]
        public void ApplyMovesRowsRatherThanRemakingThem()
        {
            var shown = new ObservableCollection<TrafficItem> { this.alpha, this.beta, this.gamma };
            var changes = new System.Collections.Generic.List<NotifyCollectionChangedAction>();
            shown.CollectionChanged += (_, e) => changes.Add(e.Action);

            TrafficRows.Apply(shown, new[] { this.alpha, this.beta, this.gamma });
            Assert.Empty(changes);

            TrafficRows.Apply(shown, new[] { this.gamma, this.alpha, this.beta });
            Assert.Equal(new[] { this.gamma, this.alpha, this.beta }, shown);
            Assert.Equal(new[] { NotifyCollectionChangedAction.Move }, changes);
        }

        [Fact]
        public void ApplyAddsAndRemovesWhatDiffers()
        {
            var shown = new ObservableCollection<TrafficItem> { this.alpha, this.beta };

            TrafficRows.Apply(shown, new[] { this.gamma, this.beta });
            Assert.Equal(new[] { this.gamma, this.beta }, shown);

            TrafficRows.Apply(shown, Array.Empty<TrafficItem>());
            Assert.Empty(shown);
        }

        [Fact]
        public void ARateIsTheLastReadingOverItsTime()
        {
            Assert.Equal(4, this.alpha.SendRate);
            Assert.Equal(1, this.alpha.ReceiveRate);
            Assert.Equal(910, this.alpha.Total);

            // Nothing is being counted any more: the sums stay, the rates do not.
            this.alpha.Update(new(10, 900), new(8, 2), 0);
            Assert.Equal(0, this.alpha.SendRate);
            Assert.Equal(910, this.alpha.Total);
        }

        [Theory]
        [InlineData(0, "0 B")]
        [InlineData(999, "999 B")]
        [InlineData(1000, "1.0 KB")]
        [InlineData(1536, "1.5 KB")]
        [InlineData(1023 * 1024, "1.0 MB")]
        [InlineData(5L * 1024 * 1024 * 1024, "5.0 GB")]
        [InlineData(3000L * 1024 * 1024 * 1024 * 1024, "3000.0 TB")]
        public void AmountsAreWrittenInTheUnitThatKeepsThemShort(long bytes, string expected)
        {
            var before = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            try
            {
                Assert.Equal(expected, TrafficText.Size(bytes));
                Assert.Equal(expected + "/s", TrafficText.Rate(bytes));
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
        }

        private static TrafficItem Row(string name, string displayName, TrafficBytes total = default, TrafficBytes latest = default)
        {
            var row = new TrafficItem(TrafficKey.Service(name), displayName) { Detail = name };
            row.Update(total, latest, 2);
            return row;
        }
    }
}
