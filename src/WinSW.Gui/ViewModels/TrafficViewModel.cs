using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using WinSW.Gui.Controls;
using WinSW.Gui.Localization;
using WinSW.Gui.Model;
using WinSW.Gui.Mvvm;
using WinSW.Gui.Services;

namespace WinSW.Gui.ViewModels
{
    /// <summary>
    /// What each service, and every other program, sends and receives over the network: now, or over
    /// a stretch of time gone by, as a chart and as a list in an order of the user's choosing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Counting starts when the page is first opened and not before: it traces every send and
    /// receive on the machine, which nobody who never opens the page has asked for. From then on it
    /// goes on behind other pages and in the tray, and from the start of every later run of the
    /// console, since a record with holes wherever nobody looked would be of little use, until
    /// Stop.
    /// </para>
    /// <para>
    /// The live range shows the readings as they are taken and the sums since counting began, which
    /// are kept in memory. Every other range is read back from <see cref="TrafficHistory"/>, and
    /// goes on by the readings that come in after that, until its next step begins.
    /// </para>
    /// </remarks>
    public sealed class TrafficViewModel : ObservableObject, IDisposable
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

        /// <summary>
        /// While nobody sees the page. Readings are still needed then: they are how a process that
        /// comes and goes in the meantime is known for the service's.
        /// </summary>
        private static readonly TimeSpan BackgroundInterval = TimeSpan.FromSeconds(5);

        private readonly AppSettings settings;
        private readonly DispatcherTimer timer = new() { Interval = PollInterval };
        private readonly TrafficLedger ledger = new();
        private readonly TrafficHistory history;
        private readonly ProcessPrograms programs;
        private readonly RecentTraffic recent = new();
        private readonly Dictionary<TrafficKey, TrafficItem> rows = new();

        /// <summary>The services running at the last reading.</summary>
        private readonly HashSet<string> running = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Null while nothing is being counted.</summary>
        private TrafficTrace? trace;

        /// <summary>
        /// What is under way with the figures — a reading, or looking up the history — or was last;
        /// there is never a second beside it, so neither can miss what the other is adding.
        /// </summary>
        private Task reading = Task.CompletedTask;

        /// <summary>The figures on screen, when they are the history's; null while they are the live ones.</summary>
        private TrafficSlice? slice;

        /// <summary>The time <see cref="slice"/> covers.</summary>
        private TrafficWindow window;

        /// <summary>The history has to be looked up, or looked up again.</summary>
        private bool stale;

        /// <summary>UTC: up to when the last reading counted.</summary>
        private DateTime? readTo;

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
        /// Counting was stopped, by the user — in this run of the console or an earlier one — or by
        /// another console taking the trace over. Opening the page does not start it then; the button does.
        /// </summary>
        private bool stopped;
        private bool needsAdministrator;
        private string? problemKey;
        private string problemDetail = string.Empty;
        private string filter = string.Empty;
        private string filterNeedle = string.Empty;
        private bool includeLocal;
        private bool showPrograms;
        private bool byProcess;
        private TrafficRange range;
        private DateTime? customFromDate;
        private DateTime? customToDate;
        private string customFromTime = string.Empty;
        private string customToTime = string.Empty;
        private (DateTime From, DateTime To) custom;
        private bool customInvalid;
        private TrafficKey? selected;
        private bool arranging;
        private TrafficChartData? chart;
        private string? historyProblemKey;
        private string historyProblemDetail = string.Empty;
        private TrafficColumn sortColumn = TrafficColumn.Total;
        private bool sortDescending = true;
        private IReadOnlyList<TrafficFact> facts = Array.Empty<TrafficFact>();
        private TrafficBytes chartTotal;
        private double chartSendRate;
        private double chartReceiveRate;

        public TrafficViewModel()
            : this(AppSettings.Current, new TrafficHistory(TrafficHistory.DefaultFolder), new ProcessPrograms())
        {
        }

        internal TrafficViewModel(AppSettings settings, TrafficHistory history, ProcessPrograms programs)
        {
            this.settings = settings;
            this.history = history;
            this.programs = programs;
            this.stopped = settings.TrafficRecording == false;
            this.includeLocal = settings.TrafficLocal;
            this.showPrograms = settings.TrafficPrograms;
            this.byProcess = settings.TrafficProcesses;

            this.timer.Tick += (_, _) => ErrorLog.Observe(this.ReadAsync(), "traffic");

            this.StartCommand = new AsyncRelayCommand(this.StartAsync, () => !this.IsCounting && !this.starting);
            this.StopCommand = new AsyncRelayCommand(this.StopAsync, () => this.IsCounting);
            this.ResetCommand = new AsyncRelayCommand(this.ResetAsync, () => this.IsCounting);
            this.SortCommand = new RelayCommand(column => this.SortBy(Enum.Parse<TrafficColumn>((string)column!)));
            this.RangeCommand = new RelayCommand(wanted => this.ShowRange(Enum.Parse<TrafficRange>((string)wanted!)));
            this.CustomCommand = new RelayCommand(this.ShowCustom);
            this.ShowAllCommand = new RelayCommand(() => this.SelectedRow = null);
            this.RevealCommand = new RelayCommand(() => SystemShell.Reveal(this.SelectedFile));
            this.OpenDirectoryCommand = new RelayCommand(() => SystemShell.OpenFolder(this.SelectedDirectory));
            this.CopyCommand = new RelayCommand(() => SystemShell.TryCopy(string.Join(Environment.NewLine, this.facts.Select(fact => fact.Label + ": " + fact.Value))));

            // The rows' own texts too, not only the page's.
            Localizer.Changed += this.ShowFigures;
        }

        /// <summary>The Services page's list, which this page's rows follow.</summary>
        public ObservableCollection<ServiceEntry> Services { get; set; } = new();

        /// <summary>The rows on screen: filtered, and in order.</summary>
        public ObservableCollection<TrafficItem> Rows { get; } = new();

        /// <summary>Starts counting, from zero.</summary>
        public AsyncRelayCommand StartCommand { get; }

        /// <summary>Stops counting. The sums stay on screen.</summary>
        public AsyncRelayCommand StopCommand { get; }

        /// <summary>Starts the sums over without interrupting the trace.</summary>
        public AsyncRelayCommand ResetCommand { get; }

        /// <summary>Sorts by the <see cref="TrafficColumn"/> named, or turns the order round when it already does.</summary>
        public RelayCommand SortCommand { get; }

        /// <summary>Shows the <see cref="TrafficRange"/> named.</summary>
        public RelayCommand RangeCommand { get; }

        /// <summary>Shows the time between the two moments entered.</summary>
        public RelayCommand CustomCommand { get; }

        /// <summary>Goes back from the chart of one row to that of all of them.</summary>
        public RelayCommand ShowAllCommand { get; }

        /// <summary>Shows <see cref="SelectedFile"/> in its folder.</summary>
        public RelayCommand RevealCommand { get; }

        /// <summary>Opens <see cref="SelectedDirectory"/>.</summary>
        public RelayCommand OpenDirectoryCommand { get; }

        /// <summary>Copies <see cref="Facts"/>.</summary>
        public RelayCommand CopyCommand { get; }

        public bool IsCounting => this.trace != null;

        public TrafficRange Range
        {
            get => this.range;
            private set
            {
                if (this.Set(ref this.range, value))
                {
                    this.Raise(nameof(this.IsLive));
                    this.Raise(nameof(this.IsCustom));
                    this.Raise(nameof(this.ShowsNotice));
                    this.Raise(nameof(this.ByProcessText));
                    this.Raise(nameof(this.ByProcessTip));
                }
            }
        }

        public bool IsLive => this.range == TrafficRange.Live;

        public bool IsCustom => this.range == TrafficRange.Custom;

        public DateTime? CustomFromDate
        {
            get => this.customFromDate;
            set => this.Set(ref this.customFromDate, value);
        }

        public DateTime? CustomToDate
        {
            get => this.customToDate;
            set => this.Set(ref this.customToDate, value);
        }

        /// <summary>A time of day, "08:30".</summary>
        public string CustomFromTime
        {
            get => this.customFromTime;
            set => this.Set(ref this.customFromTime, value ?? string.Empty);
        }

        public string CustomToTime
        {
            get => this.customToTime;
            set => this.Set(ref this.customToTime, value ?? string.Empty);
        }

        /// <summary>What was entered is not two moments, one after the other.</summary>
        public bool CustomInvalid
        {
            get => this.customInvalid;
            private set => this.Set(ref this.customInvalid, value);
        }

        /// <summary>The row the chart is of; null for all of them together.</summary>
        public TrafficItem? SelectedRow
        {
            get => this.selected is { } key ? this.rows.GetValueOrDefault(key) : null;
            set
            {
                // Moving the rows about is not the user's doing, whatever the list makes of it.
                if (this.arranging || value?.Key == this.selected)
                {
                    return;
                }

                this.selected = value?.Key;
                this.ShowFigures();
                this.Raise();
                this.Raise(nameof(this.HasSelection));
            }
        }

        public bool HasSelection => this.selected != null;

        /// <summary>The file of the selected process or file row; empty when it is not known, or the row is of more than one.</summary>
        public string SelectedFile => this.SelectedRow?.File ?? string.Empty;

        /// <summary>The working directory beside <see cref="SelectedFile"/>.</summary>
        public string SelectedDirectory => this.SelectedRow?.Directory ?? string.Empty;

        /// <summary>What is known of the selected process or file, written out over the chart; nothing for other rows.</summary>
        public IReadOnlyList<TrafficFact> Facts => this.facts;

        public bool HasFacts => this.facts.Count > 0;

        /// <summary>List the programs that are no service's as well, and count them in.</summary>
        public bool ShowPrograms
        {
            get => this.showPrograms;
            set
            {
                if (this.Set(ref this.showPrograms, value))
                {
                    this.settings.TrafficPrograms = value;
                    this.settings.Save();
                    this.ShowFigures();
                }
            }
        }

        /// <summary>
        /// A row for each process, as Resource Monitor has them, rather than for each service and
        /// program: among eight processes of one name, which is the one with the traffic. The history
        /// keeps no processes apart, so over a time gone by it is a row for each file they ran.
        /// </summary>
        public bool ByProcess
        {
            get => this.byProcess;
            set
            {
                if (this.Set(ref this.byProcess, value))
                {
                    this.settings.TrafficProcesses = value;
                    this.settings.Save();
                    this.ShowFigures();
                }
            }
        }

        public string ByProcessText => Localizer.Get(this.IsLive ? "M.Traffic.ByProcess" : "M.Traffic.ByFile");

        public string ByProcessTip => Localizer.Get(this.IsLive ? "M.Traffic.ByProcessTip" : "M.Traffic.ByFileTip");

        /// <summary>This user may not trace.</summary>
        public bool NeedsAdministrator
        {
            get => this.needsAdministrator;
            private set
            {
                if (this.Set(ref this.needsAdministrator, value))
                {
                    this.Raise(nameof(this.ShowsNotice));
                }
            }
        }

        /// <summary>The page says so in place of the live figures. What was recorded before can still be looked at.</summary>
        public bool ShowsNotice => this.needsAdministrator && this.IsLive;

        /// <summary>Why nothing is being counted, when that was not asked for; blank otherwise.</summary>
        public string Problem => this.problemKey is null ? string.Empty : Localizer.Format(this.problemKey, this.problemDetail);

        /// <summary>Why what is counted now is not being kept; blank when it is, or when nothing is counted.</summary>
        public string HistoryProblem => this.historyProblemKey is null || !this.IsCounting ? string.Empty : Localizer.Format(this.historyProblemKey, this.historyProblemDetail);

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
                    this.settings.TrafficLocal = value;
                    this.settings.Save();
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

        // The chart and what is written over it: the row selected, or every row in the list.
        public TrafficChartData? Chart
        {
            get => this.chart;
            private set => this.Set(ref this.chart, value);
        }

        public string ChartTitle =>
            this.SelectedRow is { } row ? row.DisplayName :
            this.filterNeedle.Length > 0 ? Localizer.Format("M.Traffic.ChartMatching", this.filterNeedle) :
            Localizer.Get(this.showPrograms ? "M.Traffic.ChartAll" : "M.Traffic.ChartServices");

        public string ChartSendRateText => TrafficText.Rate(this.chartSendRate);

        public string ChartReceiveRateText => TrafficText.Rate(this.chartReceiveRate);

        public string ChartSentText => Localizer.Format("M.Traffic.ChartSums", TrafficText.Size(this.chartTotal.Sent), TrafficText.Rate(this.Highest(point => point.SendRate)));

        public string ChartReceivedText => Localizer.Format("M.Traffic.ChartSums", TrafficText.Size(this.chartTotal.Received), TrafficText.Rate(this.Highest(point => point.ReceiveRate)));

        /// <summary>Said over a chart with nothing in it; blank otherwise.</summary>
        public string ChartEmptyText =>
            this.chart is null || this.chart.Points.Any(point => point.IsKnown) ? string.Empty :
            Localizer.Get(this.slice != null ? "M.Traffic.NoHistory" : this.IsCounting ? "M.Traffic.FirstReading" : "M.Traffic.NotCounting");

        public string NameHeading => Localizer.Get(this.ListsProcesses ? "M.Traffic.ProcessHeading" : this.ListsFiles ? "M.Traffic.FileHeading" : "M.Traffic.Service");

        // A rate is the last reading's in the live figures and an average in the others.
        public string SendRateHeading => Localizer.Get(this.slice is null ? "M.Traffic.SendRate" : "M.Traffic.SendAverage");

        public string ReceiveRateHeading => Localizer.Get(this.slice is null ? "M.Traffic.ReceiveRate" : "M.Traffic.ReceiveAverage");

        /// <summary>The time the figures are of.</summary>
        public string StatusText
        {
            get
            {
                if (this.slice is { } shown)
                {
                    // Up to now, where the window reaches further: its last step is still under way.
                    var now = DateTime.UtcNow;
                    var to = shown.To < now ? shown.To : now;
                    string text = Localizer.Format("M.Traffic.Window", Minute(shown.From.ToLocalTime()), Minute(to.ToLocalTime()), TrafficText.Duration(this.window.Step));

                    // A minute here and there goes missing between two runs of the console.
                    return shown.Covered > TimeSpan.Zero && shown.Covered < (to - shown.From) * 0.98
                        ? text + " " + Localizer.Format("M.Traffic.Covered", TrafficText.Duration(shown.Covered))
                        : text;
                }

                if (this.since is not { } from)
                {
                    return string.Empty;
                }

                return this.until is { } until
                    ? Localizer.Format("M.Traffic.Stopped", Second(from), Second(until))
                    : Localizer.Format("M.Traffic.Since", Second(from));

                static string Minute(DateTime at) => at.ToString("yyyy-MM-dd HH:mm");

                static string Second(DateTime at) => at.ToString("yyyy-MM-dd HH:mm:ss");
            }
        }

        /// <summary>What went to programs that are no service's while they are not listed, for a figure that looks too small.</summary>
        public string OthersText
        {
            get
            {
                if (this.showPrograms || (this.slice is null && this.since is null))
                {
                    return string.Empty;
                }

                var others = default(TrafficBytes);
                foreach (var key in this.KnownKeys)
                {
                    others += key.IsService ? default : this.TotalOf(key);
                }

                return Localizer.Format("M.Traffic.Others", TrafficText.Size(others.Sent), TrafficText.Size(others.Received));
            }
        }

        /// <summary>Events were lost since the sums last started over, which are lower than the truth for it.</summary>
        public bool HasDropped => this.dropped > this.droppedBefore;

        /// <summary>Why the list is empty; blank when it is not.</summary>
        public string EmptyText =>
            this.Rows.Count > 0 ? string.Empty :
            this.filterNeedle.Length > 0 ? Localizer.Get("M.Traffic.NoMatch") :
            this.Services.Count == 0 ? Localizer.Get("M.Empty.Title") :
            string.Empty;

        private bool OnScreen => this.pageShown && !this.inTray;

        /// <summary>Everything the figures on screen know any traffic of: services and programs, not their processes or files.</summary>
        private IEnumerable<TrafficKey> KnownKeys => this.slice?.Keys.Where(key => key.IsWhole) ?? this.ledger.Totals.Keys;

        /// <summary>The rows are of single processes.</summary>
        private bool ListsProcesses => this.byProcess && this.slice is null;

        /// <summary>The rows are of the files that were run, in the history.</summary>
        private bool ListsFiles => this.byProcess && this.slice != null;

        /// <summary>The time the rates on screen are over.</summary>
        private double MeasuredSeconds => this.slice?.Covered.TotalSeconds ?? this.elapsed.TotalSeconds;

        /// <summary>
        /// Goes on counting from where the last run of the console left off, if it was counting then.
        /// For the shell to call once the services are known, or the first readings would put their
        /// traffic down to other programs.
        /// </summary>
        public void ResumeRecording()
        {
            if (this.settings.TrafficRecording == true && !this.stopped && this.StartCommand.CanExecute(null))
            {
                this.StartCommand.Execute(null);
            }
        }

        public void Activate()
        {
            this.pageShown = true;
            this.Resume();
        }

        public void Deactivate()
        {
            this.pageShown = false;
            this.SetPace();
        }

        /// <summary>The window went to the tray.</summary>
        public void KeepWatching()
        {
            this.inTray = true;
            this.SetPace();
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
            this.history.Close();
        }

        private void SetPace() => this.timer.Interval = this.OnScreen ? PollInterval : BackgroundInterval;

        /// <summary>The page is on screen, for the first time or again.</summary>
        private void Resume()
        {
            this.SetPace();
            this.ShowFigures();

            // It was not kept up while nobody looked.
            if (!this.IsLive)
            {
                this.LookUp();
            }

            if (this.IsCounting)
            {
                ErrorLog.Observe(this.ReadAsync(), "traffic");
            }
            else if (!this.stopped && this.StartCommand.CanExecute(null))
            {
                this.StartCommand.Execute(null);
            }
        }

        private void ShowRange(TrafficRange wanted)
        {
            this.Range = wanted;
            this.CustomInvalid = false;

            switch (wanted)
            {
                case TrafficRange.Live:
                    this.stale = false;
                    this.slice = null;
                    this.ShowFigures();
                    break;
                case TrafficRange.Custom:
                    // Today so far, to begin with.
                    var now = DateTime.Now;
                    this.CustomFromDate ??= now.Date;
                    this.CustomToDate ??= now.Date;
                    this.CustomFromTime = this.customFromTime.Length > 0 ? this.customFromTime : "00:00";
                    this.CustomToTime = this.customToTime.Length > 0 ? this.customToTime : now.ToString("HH:mm", CultureInfo.InvariantCulture);
                    this.ShowCustom();
                    break;
                default:
                    this.LookUp();
                    break;
            }
        }

        private void ShowCustom()
        {
            this.CustomInvalid = !TryMoment(this.customFromDate, this.customFromTime, out var from)
                | !TryMoment(this.customToDate, this.customToTime, out var to)
                || to <= from
                || from >= DateTime.UtcNow;

            if (!this.customInvalid)
            {
                this.custom = (from, to);
                this.LookUp();
            }

            static bool TryMoment(DateTime? date, string time, out DateTime at)
            {
                at = default;
                if (date is not { } day || !ScheduledRestart.TryParseTime(time, out var ofDay))
                {
                    return false;
                }

                at = DateTime.SpecifyKind(day.Date + ofDay, DateTimeKind.Local).ToUniversalTime();
                return true;
            }
        }

        private async Task StartAsync()
        {
            this.starting = true;
            this.SetProblem(null);
            try
            {
                var (started, kept) = await Task.Run(() => (TrafficTrace.Start(), this.history.Open())).ConfigureAwait(true);
                if (this.disposed)
                {
                    // The console closed meanwhile, and the session would outlive it.
                    started.Dispose();
                    this.history.Close();
                    return;
                }

                this.trace = started;
                this.readTo = null;
                this.SetHistoryProblem(kept, this.history.Failure);
                this.SetRecording(true);
                this.stopped = false;
                this.NeedsAdministrator = false;
                this.StartOver();
                this.dropped = 0;
                this.droppedBefore = 0;
                this.SetPace();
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
            this.SetRecording(false);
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
            while (!this.reading.IsCompleted)
            {
                await this.reading.ConfigureAwait(true);
            }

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

            // Which file each runs, asked while they are there to be asked, whether or not anybody
            // is looking: the history keeps the traffic apart by it.
            var wanted = this.ledger.Wanted(taken.Drain.Counts.Keys);
            try
            {
                await Task.Run(() => this.programs.Update(wanted, taken.ProcessOf)).ConfigureAwait(true);
            }
            catch (Exception e)
            {
                // The files go unnamed; the traffic of this reading must not go uncounted with them.
                ErrorLog.Record("traffic programs", e);
            }

            if (!ReferenceEquals(this.trace, current))
            {
                return;
            }

            var (from, to) = this.CountIn(taken);
            var counted = this.ledger.LatestWithFiles();
            await Task.Run(() => this.history.Post(from, to, counted)).ConfigureAwait(true);
            this.NoteHistoryFailure();
            this.Follow(from, to, counted);

            if (taken.Drain.Ended)
            {
                this.timer.Stop();
                this.stopped = true;
                this.SetProblem("M.Traffic.Ended");
                this.EndTrace();
            }
            else if (this.OnScreen)
            {
                await this.ShowLatestAsync().ConfigureAwait(true);
            }
        }

        /// <summary>Adds a reading to the live figures, and returns the time it is of.</summary>
        internal (DateTime From, DateTime To) CountIn(TrafficReading taken)
        {
            this.ledger.Post(taken.Drain.Counts, taken.Services, taken.NameOf, this.programs.Of);
            this.elapsed = taken.Drain.Elapsed;

            // Where the last reading ended, so that no two overlap — unless the clock was set, and
            // then as long ago as it really was.
            var to = taken.At;
            var from = to - this.elapsed;
            if (this.readTo is { } last && (last - from).Duration() < TimeSpan.FromSeconds(1))
            {
                from = last;
            }

            this.readTo = to;
            this.recent.Post(from, to, this.ledger.LatestWithProcesses());
            this.dropped = Math.Max(this.dropped, taken.Drain.Dropped);

            this.running.Clear();
            this.running.UnionWith(taken.Services.Where(service => service.IsRunning).Select(service => service.Name));
            return (from, to);
        }

        /// <summary>Has the history looked up for the range chosen, at once or as soon as the reading under way is done with.</summary>
        private void LookUp()
        {
            this.stale = true;
            if (this.reading.IsCompleted)
            {
                this.reading = this.ShowLatestAsync();
                ErrorLog.Observe(this.reading, "traffic history");
            }
        }

        /// <summary>
        /// Shows the figures as they are now, looking the history up first where it has to be. Those
        /// of the range before stay on screen until then.
        /// </summary>
        private async Task ShowLatestAsync()
        {
            // Again, when another range was chosen meanwhile.
            while (this.stale && !this.IsLive)
            {
                this.stale = false;
                var now = DateTime.UtcNow;
                var wanted = this.IsCustom ? TrafficWindow.Between(this.custom.From, this.custom.To, now) : TrafficWindow.Of(this.range, now);
                var found = await Task.Run(() => this.history.Read(wanted)).ConfigureAwait(true);

                if (!this.stale && !this.IsLive)
                {
                    this.window = wanted;
                    this.slice = found;
                }
            }

            this.ShowFigures();
        }

        /// <summary>Adds a reading to the history on screen, or has that looked up again when a new step of it has begun.</summary>
        private void Follow(DateTime from, DateTime to, IReadOnlyDictionary<TrafficKey, TrafficCount> counted)
        {
            if (this.slice is not { } shown || this.stale)
            {
                return;
            }

            int step = shown.IndexOf(to);
            if (step < 0)
            {
                // Past the end: a range up to now has moved on, one the user set stays where it is.
                this.stale = !this.IsCustom && to >= shown.To;
            }
            else if (shown.IndexOf(from) != step)
            {
                this.stale = true;
            }
            else
            {
                shown.Cover(step, (to - from).TotalSeconds);
                shown.Add(step, counted);
            }
        }

        private void EndTrace()
        {
            // On this thread: it is a matter of milliseconds, and a session left to a worker that a
            // closing console does not wait for would outlive it.
            this.trace?.Dispose();
            this.trace = null;
            this.history.Close();
            this.until = DateTime.Now;
            this.elapsed = TimeSpan.Zero;
            this.RaiseCounting();
            this.ShowFigures();
        }

        /// <summary>A key's sums in the figures on screen.</summary>
        private TrafficBytes TotalOf(TrafficKey key) =>
            (this.slice?.TotalOf(key) ?? this.ledger.TotalOf(key)).Shown(this.includeLocal);

        /// <summary>What a key's rates are worked out from, over <see cref="MeasuredSeconds"/>.</summary>
        private TrafficBytes MeasuredOf(TrafficKey key) =>
            this.slice is null ? this.ledger.LatestOf(key).Shown(this.includeLocal) : this.TotalOf(key);

        /// <summary>Brings the rows, the chart and the lines below up to the last reading.</summary>
        internal void ShowFigures()
        {
            var services = new Dictionary<TrafficKey, string>();
            foreach (var service in this.Services)
            {
                services.TryAdd(TrafficKey.Service(service.ServiceName), service.DisplayName);
            }

            // The services on the list always, with nothing beside them if there was nothing; and
            // whatever else had traffic, services since uninstalled among it. Of the processes and
            // the files, only those that had any.
            bool single = this.ListsProcesses || this.ListsFiles;
            var names = single ? new Dictionary<TrafficKey, string>() : new Dictionary<TrafficKey, string>(services);
            var candidates =
                this.ListsProcesses ? this.ledger.Processes.Select(process => process.OwnKey) :
                this.ListsFiles ? this.slice!.Keys.Where(key => key.File != null) :
                this.KnownKeys;
            foreach (var key in candidates)
            {
                if (this.IsListed(key) && this.TotalOf(key) != default)
                {
                    names.TryAdd(key, NameOf(key));
                }
            }

            if (this.selected is { } chosen)
            {
                // Not when the rows are of another kind by now.
                bool stays = this.ListsProcesses ? this.ledger.ProcessOf(chosen) != null :
                    this.ListsFiles ? chosen.File != null :
                    chosen.IsWhole;
                if (stays && this.IsListed(chosen))
                {
                    names.TryAdd(chosen, NameOf(chosen));
                }
                else
                {
                    this.selected = null;
                    this.Raise(nameof(this.HasSelection));
                }
            }

            var running = this.ledger.Processes.Where(process => !process.HasEnded).ToList();
            var processes = running.ToLookup(process => process.Key);
            var files = running.ToLookup(process => process.FileKey);

            foreach (var (key, name) in names)
            {
                if (!this.rows.TryGetValue(key, out var row))
                {
                    row = new TrafficItem(key, name);
                    this.rows.Add(key, row);
                }

                if (this.ledger.ProcessOf(key) is { } process)
                {
                    this.Describe(row, name, process, OwnerOf(process.Key));
                }
                else if (key.File is { } file)
                {
                    this.DescribeFile(row, name, file, OwnerOf(key with { File = null }), files[key].Select(one => one.ProcessId).OrderBy(id => id).ToList());
                }
                else
                {
                    var own = processes[key].OrderBy(one => one.ProcessId).ToList();
                    row.DisplayName = name;
                    row.IsRunning = key.IsService ? this.running.Contains(key.Name) : own.Count > 0 && this.IsCounting;
                    row.Detail = key.IsService ? key.Name : ProgramDetail(own);
                    row.ProcessIds = own.ConvertAll(one => one.ProcessId);
                    row.Processes = this.ProcessesText(row, own);
                }

                row.Update(this.TotalOf(key), this.MeasuredOf(key), this.MeasuredSeconds);
            }

            // Whose a process or a file is: the service, or that it is a program's and which.
            string OwnerOf(TrafficKey whole) =>
                whole.IsService ? services.GetValueOrDefault(whole, whole.Name) :
                whole.Name.Length > 0 ? Localizer.Get("M.Traffic.Program") + " " + whole.Name :
                Localizer.Get("M.Traffic.Program");

            foreach (var gone in this.rows.Keys.Where(key => !names.ContainsKey(key)).ToList())
            {
                this.rows.Remove(gone);
            }

            this.Arrange();
            this.RaiseTexts();

            string NameOf(TrafficKey key)
            {
                if (key.ProcessId is { } processId)
                {
                    return $"{key.Name} ({processId})";
                }

                if (key.File is { } file)
                {
                    return file.Path.Length > 0 ? file.FileName : Localizer.Format("M.Traffic.UnknownFile", key.Name.Length > 0 ? key.Name : Localizer.Get("M.Traffic.Unnamed"));
                }

                return key.Name.Length > 0 ? key.Name : Localizer.Get("M.Traffic.Unnamed");
            }
        }

        private bool IsListed(TrafficKey key) => key.IsService || this.showPrograms;

        /// <summary>
        /// The texts of a single process: whose it is, which file it runs and where. The script's name
        /// is in the first line as well, the end of a long path being the part that is cut off.
        /// </summary>
        private void Describe(TrafficItem row, string name, ProcessTraffic process, string owner)
        {
            var program = process.Program ?? RunningProgram.Unknown;
            string ended = process.HasEnded ? Localizer.Get("M.Traffic.Exited") : string.Empty;

            row.DisplayName = IsScript(program, process) ? name + " · " + program.FileName : name;
            row.Owner = owner;
            row.File = program.File;
            row.Directory = program.Directory;
            row.CommandLine = program.CommandLine;
            row.IsRunning = this.IsCounting && !process.HasEnded;
            row.Detail = Join(" · ", ended, owner, (program.File + " " + program.Arguments).Trim());
            row.ProcessIds = new[] { process.ProcessId };
            row.Processes = Join(Environment.NewLine, row.DisplayName, ended, owner, program.File, program.CommandLine, row.DirectoryText);
        }

        /// <summary>The texts of a file's row in the history: its path, whose it is and where it was run.</summary>
        /// <param name="running">The processes running it now.</param>
        private void DescribeFile(TrafficItem row, string name, RunningFile file, string owner, List<int> running)
        {
            row.DisplayName = name;
            row.Owner = owner;
            row.File = file.Path;
            row.Directory = file.Directory;
            row.IsRunning = this.IsCounting && running.Count > 0;
            row.Detail = Join(" · ", owner, file.Path);
            row.ProcessIds = running;
            row.Processes = Join(Environment.NewLine, name, owner, file.Path, row.DirectoryText);
        }

        private static string Join(string between, params string[] parts) => string.Join(between, parts.Where(part => part.Length > 0));

        /// <summary>Writes out the selected process or file. Left alone while it says the same, so that text selected in it stays selected.</summary>
        private void UpdateFacts()
        {
            var found = new List<TrafficFact>();
            if (this.SelectedRow is { Key.IsWhole: false } row)
            {
                // A file's row is of the history, and the processes are those running it now.
                Add(Localizer.Get(row.Key.File is null ? "M.Traffic.Id" : "M.Traffic.RunningIds"), string.Join(", ", row.ProcessIds));
                Add(Localizer.Get("M.Traffic.Owner"), row.Owner);
                Add(Localizer.Get("M.Traffic.File"), row.File);
                Add(Localizer.Get("M.Traffic.WorkingDirectory"), row.Directory);
                Add(Localizer.Get("M.Traffic.CommandLine"), row.CommandLine);
            }

            if (!found.SequenceEqual(this.facts))
            {
                this.facts = found;
                this.Raise(nameof(this.Facts));
                this.Raise(nameof(this.HasFacts));
            }

            void Add(string label, string value)
            {
                if (value.Length > 0)
                {
                    found.Add(new TrafficFact(label, value));
                }
            }
        }

        /// <summary>The file is one the process was given to run, and not its executable.</summary>
        private static bool IsScript(RunningProgram program, ProcessTraffic process) =>
            program.File.Length > 0 && !program.FileName.Equals(process.Name, StringComparison.OrdinalIgnoreCase);

        /// <summary>A program's second line: that it is no service's, and which processes it is.</summary>
        private static string ProgramDetail(List<ProcessTraffic> processes)
        {
            const int Most = 4;
            string text = Localizer.Get("M.Traffic.Program");
            return processes.Count == 0
                ? text
                : text + " · PID " + string.Join(", ", processes.Take(Most).Select(process => process.ProcessId)) + (processes.Count > Most ? " …" : string.Empty);
        }

        private string ProcessesText(TrafficItem row, List<ProcessTraffic> processes)
        {
            double seconds = this.elapsed.TotalSeconds;
            if (processes.Count == 0 || seconds <= 0)
            {
                return row.DisplayName;
            }

            const int Most = 12;
            var lines = processes
                .Select(process => (process.ProcessId, Name: NameOf(process), Latest: process.Latest.Shown(this.includeLocal)))
                .OrderByDescending(process => process.Latest.Total)
                .Take(Most)
                .Select(process => Localizer.Format("M.Traffic.Process", process.Name, process.ProcessId, TrafficText.Rate(process.Latest.Received / seconds), TrafficText.Rate(process.Latest.Sent / seconds)));
            return row.DisplayName + Environment.NewLine + string.Join(Environment.NewLine, lines) + (processes.Count > Most ? Environment.NewLine + "…" : string.Empty);

            string NameOf(ProcessTraffic process) =>
                process.Program is { } program && IsScript(program, process) ? process.Name + " " + program.File : process.Name;
        }

        /// <summary>The chart, and the figures over it, of the row selected or of every row in the list.</summary>
        private void ShowChart()
        {
            // All of the processes or files is all of the services and programs, which have traffic as
            // well that no process could be named for.
            var keys = (this.SelectedRow is { } row ? new[] { row.Key } :
                (this.ListsProcesses || this.ListsFiles) && this.filterNeedle.Length == 0 ? this.KnownKeys.Where(this.IsListed) :
                this.Rows.Select(item => item.Key)).ToHashSet();
            var source = this.slice ?? this.recent.Slice(this.readTo ?? DateTime.UtcNow);

            this.Chart = new TrafficChartData(source.From, source.To, source.Points(keys.Contains, this.includeLocal));
            this.chartTotal = keys.Aggregate(default(TrafficBytes), (sum, key) => sum + this.TotalOf(key));

            var measured = keys.Aggregate(default(TrafficBytes), (sum, key) => sum + this.MeasuredOf(key));
            double seconds = this.MeasuredSeconds;
            this.chartSendRate = seconds > 0 ? measured.Sent / seconds : 0;
            this.chartReceiveRate = seconds > 0 ? measured.Received / seconds : 0;

            this.Raise(nameof(this.ChartTitle));
            this.Raise(nameof(this.SelectedFile));
            this.Raise(nameof(this.SelectedDirectory));
            this.UpdateFacts();
            this.Raise(nameof(this.ChartSendRateText));
            this.Raise(nameof(this.ChartReceiveRateText));
            this.Raise(nameof(this.ChartSentText));
            this.Raise(nameof(this.ChartReceivedText));
            this.Raise(nameof(this.ChartEmptyText));
        }

        private double Highest(Func<TrafficPoint, double> rate) =>
            this.chart?.Points.Select(rate).DefaultIfEmpty().Max() ?? 0;

        private void SortBy(TrafficColumn column)
        {
            // Names from A, figures from the largest: what each is looked through for.
            this.SortDescending = column == this.sortColumn ? !this.sortDescending : column != TrafficColumn.Name;
            this.SortColumn = column;
            this.Arrange();
        }

        private void Arrange()
        {
            this.arranging = true;
            try
            {
                TrafficRows.Apply(this.Rows, TrafficRows.Arrange(this.rows.Values, this.filterNeedle, this.sortColumn, this.sortDescending));
            }
            finally
            {
                this.arranging = false;
            }

            // The search has left the selected row out: the chart is of what is in the list.
            if (this.selected is { } key && !this.Rows.Any(row => row.Key == key))
            {
                this.selected = null;
                this.Raise(nameof(this.HasSelection));
            }

            this.Raise(nameof(this.SelectedRow));
            this.Raise(nameof(this.EmptyText));
            this.ShowChart();
        }

        /// <summary>Remembered, so that the next run of the console goes on counting by itself.</summary>
        private void SetRecording(bool on)
        {
            if (this.settings.TrafficRecording != on)
            {
                this.settings.TrafficRecording = on;
                this.settings.Save();
            }
        }

        private void SetHistoryProblem(bool kept, Exception? failure)
        {
            this.historyProblemKey = kept ? null : failure is null ? "M.Traffic.HistoryTaken" : "M.Traffic.HistoryFailed";
            this.historyProblemDetail = failure?.Message ?? string.Empty;
            if (failure != null)
            {
                ErrorLog.Record("traffic history", failure);
            }

            this.Raise(nameof(this.HistoryProblem));
        }

        /// <summary>Says when writing the history begins to fail, and when it is over. Logged once, not at every reading.</summary>
        private void NoteHistoryFailure()
        {
            var failure = this.history.Failure;
            bool shown = this.historyProblemKey == "M.Traffic.HistoryFailed";
            if (failure != null != shown)
            {
                this.SetHistoryProblem(failure is null, failure);
            }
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
            this.UpdateFacts();
            this.Raise(nameof(this.ByProcessText));
            this.Raise(nameof(this.ByProcessTip));
            this.Raise(nameof(this.ChartTitle));
            this.Raise(nameof(this.ChartSentText));
            this.Raise(nameof(this.ChartReceivedText));
            this.Raise(nameof(this.ChartEmptyText));
            this.Raise(nameof(this.NameHeading));
            this.Raise(nameof(this.SendRateHeading));
            this.Raise(nameof(this.ReceiveRateHeading));
            this.Raise(nameof(this.StatusText));
            this.Raise(nameof(this.OthersText));
            this.Raise(nameof(this.HasDropped));
            this.Raise(nameof(this.EmptyText));
            this.Raise(nameof(this.Problem));
            this.Raise(nameof(this.HistoryProblem));
        }
    }
}
