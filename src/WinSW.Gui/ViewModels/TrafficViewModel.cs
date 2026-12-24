using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using WinSW.Gui.Localization;
using WinSW.Gui.Model;
using WinSW.Gui.Mvvm;
using WinSW.Gui.Services;

namespace WinSW.Gui.ViewModels
{
    /// <summary>
    /// What each service sends and receives over the network, by rate and in all, in an order of
    /// the user's choosing.
    /// </summary>
    /// <remarks>
    /// Counting starts when the page is first opened and not before: it traces every send and
    /// receive on the machine, which nobody who never opens the page has asked for. From then on it
    /// goes on behind other pages and in the tray, since a sum that skipped whatever was sent while
    /// nobody looked would be no sum, until Stop or the end of the console.
    /// </remarks>
    public sealed class TrafficViewModel : ObservableObject, IDisposable
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

        /// <summary>
        /// While nobody sees the page. Readings are still needed then: they are how a process that
        /// comes and goes in the meantime is known for the service's.
        /// </summary>
        private static readonly TimeSpan BackgroundInterval = TimeSpan.FromSeconds(5);

        private readonly DispatcherTimer timer = new() { Interval = PollInterval };
        private readonly TrafficLedger ledger = new();
        private readonly Dictionary<string, ServiceTraffic> rows = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The services running at the last reading.</summary>
        private readonly HashSet<string> running = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Null while nothing is being counted.</summary>
        private TrafficTrace? trace;

        /// <summary>The reading under way, or the last one; there is never a second beside it.</summary>
        private Task reading = Task.CompletedTask;

        /// <summary>What the last reading covered; zero when its rates no longer hold.</summary>
        private TimeSpan elapsed;
        private DateTime? since;
        private DateTime? until;

        /// <summary>What the session had dropped by now, and by the time the sums last started over.</summary>
        private long dropped;
        private long droppedBefore;

        private bool pageShown;
        private bool inTray;
        private bool starting;
        private bool disposed;

        /// <summary>
        /// Counting was stopped, by the user or by another console taking the trace over. Opening
        /// the page again does not start it then; the button does.
        /// </summary>
        private bool stopped;
        private bool needsAdministrator;
        private string? problemKey;
        private string problemDetail = string.Empty;
        private string filter = string.Empty;
        private string filterNeedle = string.Empty;
        private bool includeLocal;
        private TrafficColumn sortColumn = TrafficColumn.Total;
        private bool sortDescending = true;
        private TrafficBytes allTotal;
        private double allSendRate;
        private double allReceiveRate;

        public TrafficViewModel()
        {
            this.timer.Tick += (_, _) => ErrorLog.Observe(this.ReadAsync(), "traffic");

            this.StartCommand = new AsyncRelayCommand(this.StartAsync, () => !this.IsCounting && !this.starting);
            this.StopCommand = new AsyncRelayCommand(this.StopAsync, () => this.IsCounting);
            this.ResetCommand = new AsyncRelayCommand(this.ResetAsync, () => this.IsCounting);
            this.SortCommand = new RelayCommand(column => this.SortBy(Enum.Parse<TrafficColumn>((string)column!)));

            Localizer.Changed += this.RaiseTexts;
        }

        /// <summary>The Services page's list, which this page's rows follow.</summary>
        public ObservableCollection<ServiceEntry> Services { get; set; } = new();

        /// <summary>The rows on screen: filtered, and in order.</summary>
        public ObservableCollection<ServiceTraffic> Rows { get; } = new();

        /// <summary>Starts counting, from zero.</summary>
        public AsyncRelayCommand StartCommand { get; }

        /// <summary>Stops counting. The sums stay on screen.</summary>
        public AsyncRelayCommand StopCommand { get; }

        /// <summary>Starts the sums over without interrupting the trace.</summary>
        public AsyncRelayCommand ResetCommand { get; }

        /// <summary>Sorts by the <see cref="TrafficColumn"/> named, or turns the order round when it already does.</summary>
        public RelayCommand SortCommand { get; }

        public bool IsCounting => this.trace != null;

        /// <summary>This user may not trace: the page says so in place of its figures.</summary>
        public bool NeedsAdministrator
        {
            get => this.needsAdministrator;
            private set => this.Set(ref this.needsAdministrator, value);
        }

        /// <summary>Why nothing is being counted, when that was not asked for; blank otherwise.</summary>
        public string Problem => this.problemKey is null ? string.Empty : Localizer.Format(this.problemKey, this.problemDetail);

        public string Filter
        {
            get => this.filter;
            set
            {
                if (this.Set(ref this.filter, value ?? string.Empty))
                {
                    this.filterNeedle = this.filter.Trim();
                    this.Arrange();
                }
            }
        }

        /// <summary>
        /// Count what programs on this machine send each other as well. The two are kept apart
        /// throughout, so this changes the figures already on screen and not only those to come.
        /// </summary>
        public bool IncludeLocal
        {
            get => this.includeLocal;
            set
            {
                if (this.Set(ref this.includeLocal, value))
                {
                    this.ShowFigures();
                }
            }
        }

        public TrafficColumn SortColumn
        {
            get => this.sortColumn;
            private set => this.Set(ref this.sortColumn, value);
        }

        public bool SortDescending
        {
            get => this.sortDescending;
            private set => this.Set(ref this.sortDescending, value);
        }

        // Every service together, whatever the filter shows.
        public string AllSendRateText => TrafficText.Rate(this.allSendRate);

        public string AllReceiveRateText => TrafficText.Rate(this.allReceiveRate);

        public string AllSentText => TrafficText.Size(this.allTotal.Sent);

        public string AllReceivedText => TrafficText.Size(this.allTotal.Received);

        /// <summary>From when, and until when if it has stopped, the figures were counted.</summary>
        public string StatusText
        {
            get
            {
                if (this.since is not { } from)
                {
                    return string.Empty;
                }

                return this.until is { } to
                    ? Localizer.Format("M.Traffic.Stopped", Time(from), Time(to))
                    : Localizer.Format("M.Traffic.Since", Time(from));

                static string Time(DateTime at) => at.ToString("yyyy-MM-dd HH:mm:ss");
            }
        }

        /// <summary>What went to processes that are no service's, for a figure that looks too small.</summary>
        public string OthersText
        {
            get
            {
                if (this.since is null)
                {
                    return string.Empty;
                }

                var others = this.ledger.Others.Shown(this.includeLocal);
                return Localizer.Format("M.Traffic.Others", TrafficText.Size(others.Sent), TrafficText.Size(others.Received));
            }
        }

        /// <summary>Events were lost since the sums last started over, which are lower than the truth for it.</summary>
        public bool HasDropped => this.dropped > this.droppedBefore;

        /// <summary>Why the list is empty; blank when it is not.</summary>
        public string EmptyText =>
            this.Rows.Count > 0 ? string.Empty :
            this.Services.Count == 0 ? Localizer.Get("M.Empty.Title") :
            this.filterNeedle.Length > 0 ? Localizer.Get("M.Traffic.NoMatch") :
            string.Empty;

        private bool OnScreen => this.pageShown && !this.inTray;

        public void Activate()
        {
            this.pageShown = true;
            this.Resume();
        }

        public void Deactivate()
        {
            this.pageShown = false;
            this.timer.Interval = BackgroundInterval;
        }

        /// <summary>The window went to the tray.</summary>
        public void KeepWatching()
        {
            this.inTray = true;
            this.timer.Interval = BackgroundInterval;
        }

        /// <summary>The window is back from the tray.</summary>
        public void LeaveTray()
        {
            this.inTray = false;
            if (this.pageShown)
            {
                this.Resume();
            }
        }

        public void Dispose()
        {
            this.disposed = true;
            this.timer.Stop();
            this.trace?.Dispose();
            this.trace = null;
        }

        /// <summary>The page is on screen, for the first time or again.</summary>
        private void Resume()
        {
            this.timer.Interval = PollInterval;
            this.ShowFigures();

            if (this.IsCounting)
            {
                ErrorLog.Observe(this.ReadAsync(), "traffic");
            }
            else if (!this.stopped && this.StartCommand.CanExecute(null))
            {
                this.StartCommand.Execute(null);
            }
        }

        private async Task StartAsync()
        {
            this.starting = true;
            this.SetProblem(null);
            try
            {
                var started = await Task.Run(TrafficTrace.Start).ConfigureAwait(true);
                if (this.disposed)
                {
                    // The console closed meanwhile, and the session would outlive it.
                    started.Dispose();
                    return;
                }

                this.trace = started;
                this.stopped = false;
                this.NeedsAdministrator = false;
                this.StartOver();
                this.dropped = 0;
                this.droppedBefore = 0;
                this.timer.Start();
            }
            catch (Win32Exception e) when (e.NativeErrorCode == TraceNative.ERROR_ACCESS_DENIED && !Elevation.IsElevated)
            {
                this.NeedsAdministrator = true;
            }
            catch (Win32Exception e)
            {
                this.NeedsAdministrator = false;
                this.SetProblem("M.Traffic.StartFailed", e.Message);
                ErrorLog.Record("traffic trace", e);
            }
            finally
            {
                this.starting = false;
                this.RaiseCounting();
            }

            this.ShowFigures();
        }

        private async Task StopAsync()
        {
            this.timer.Stop();
            this.stopped = true;
            try
            {
                // One last reading, so that the sums hold everything up to now.
                await this.ReadToNowAsync().ConfigureAwait(true);
            }
            finally
            {
                this.EndTrace();
            }
        }

        private async Task ResetAsync()
        {
            // Read first, or what was sent before the reset would be counted after it.
            await this.ReadToNowAsync().ConfigureAwait(true);
            if (this.IsCounting)
            {
                this.StartOver();
                this.ShowFigures();
            }
        }

        private void StartOver()
        {
            this.ledger.Clear();
            this.droppedBefore = this.dropped;
            this.elapsed = TimeSpan.Zero;
            this.since = DateTime.Now;
            this.until = null;
        }

        /// <summary>A reading begun now: the one under way, if any, began earlier and is waited for.</summary>
        private async Task ReadToNowAsync()
        {
            await this.reading.ConfigureAwait(true);
            await this.ReadAsync().ConfigureAwait(true);
        }

        private Task ReadAsync()
        {
            if (this.reading.IsCompleted && this.trace is { } current)
            {
                this.reading = this.ReadAsync(current);
            }

            return this.reading;
        }

        private async Task ReadAsync(TrafficTrace current)
        {
            var names = this.Services.Select(service => service.ServiceName).ToArray();
            var taken = await Task.Run(() => TrafficReading.Take(current, names)).ConfigureAwait(true);
            if (!ReferenceEquals(this.trace, current))
            {
                return;
            }

            this.ledger.Post(taken.Drain.Counts, taken.Services, taken.Exists);
            this.elapsed = taken.Drain.Elapsed;
            this.dropped = Math.Max(this.dropped, taken.Drain.Dropped);

            this.running.Clear();
            this.running.UnionWith(taken.Services.Where(service => service.IsRunning).Select(service => service.Name));

            if (taken.Drain.Ended)
            {
                this.timer.Stop();
                this.stopped = true;
                this.SetProblem("M.Traffic.Ended");
                this.EndTrace();
            }
            else if (this.OnScreen)
            {
                this.ShowFigures();
            }
        }

        private void EndTrace()
        {
            // On this thread: it is a matter of milliseconds, and a session left to a worker that a
            // closing console does not wait for would outlive it.
            this.trace?.Dispose();
            this.trace = null;
            this.until = DateTime.Now;
            this.elapsed = TimeSpan.Zero;
            this.RaiseCounting();
            this.ShowFigures();
        }

        /// <summary>Brings the rows, the sums over them and the lines below up to the last reading.</summary>
        private void ShowFigures()
        {
            var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var total = default(TrafficBytes);
            var latest = default(TrafficBytes);

            foreach (var service in this.Services)
            {
                string name = service.ServiceName;
                if (!listed.Add(name))
                {
                    continue;
                }

                if (!this.rows.TryGetValue(name, out var row))
                {
                    row = new ServiceTraffic(name, service.DisplayName);
                    this.rows.Add(name, row);
                }

                var serviceTotal = this.ledger.TotalOf(name).Shown(this.includeLocal);
                var serviceLatest = this.ledger.LatestOf(name).Shown(this.includeLocal);
                row.DisplayName = service.DisplayName;
                row.Update(this.running.Contains(name), serviceTotal, serviceLatest, this.elapsed);

                total += serviceTotal;
                latest += serviceLatest;
            }

            foreach (string gone in this.rows.Keys.Where(name => !listed.Contains(name)).ToList())
            {
                this.rows.Remove(gone);
            }

            double seconds = this.elapsed.TotalSeconds;
            this.allTotal = total;
            this.allSendRate = seconds > 0 ? latest.Sent / seconds : 0;
            this.allReceiveRate = seconds > 0 ? latest.Received / seconds : 0;

            this.Arrange();
            this.RaiseTexts();
        }

        private void SortBy(TrafficColumn column)
        {
            // Names from A, figures from the largest: what each is looked through for.
            this.SortDescending = column == this.sortColumn ? !this.sortDescending : column != TrafficColumn.Name;
            this.SortColumn = column;
            this.Arrange();
        }

        private void Arrange()
        {
            TrafficRows.Apply(this.Rows, TrafficRows.Arrange(this.rows.Values, this.filterNeedle, this.sortColumn, this.sortDescending));
            this.Raise(nameof(this.EmptyText));
        }

        private void SetProblem(string? key, string detail = "")
        {
            this.problemKey = key;
            this.problemDetail = detail;
            this.Raise(nameof(this.Problem));
        }

        private void RaiseCounting()
        {
            this.Raise(nameof(this.IsCounting));
            this.StartCommand.RaiseCanExecuteChanged();
            this.StopCommand.RaiseCanExecuteChanged();
            this.ResetCommand.RaiseCanExecuteChanged();
        }

        private void RaiseTexts()
        {
            this.Raise(nameof(this.AllSendRateText));
            this.Raise(nameof(this.AllReceiveRateText));
            this.Raise(nameof(this.AllSentText));
            this.Raise(nameof(this.AllReceivedText));
            this.Raise(nameof(this.StatusText));
            this.Raise(nameof(this.OthersText));
            this.Raise(nameof(this.HasDropped));
            this.Raise(nameof(this.EmptyText));
            this.Raise(nameof(this.Problem));
        }
    }
}
