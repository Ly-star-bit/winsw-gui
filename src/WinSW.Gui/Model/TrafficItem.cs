using System;
using System.Collections.Generic;
using WinSW.Gui.Localization;
using WinSW.Gui.Mvvm;
using WinSW.Gui.Services;

namespace WinSW.Gui.Model
{
    /// <summary>One thing known of the selected process or file, and what it is called.</summary>
    public sealed record TrafficFact(string Label, string Value);

    /// <summary>
    /// One row of the Traffic page: a service, a program no service on the list started, a single
    /// process of either, or one file they ran.
    /// </summary>
    public sealed class TrafficItem : ObservableObject
    {
        private string displayName;
        private string detail = string.Empty;
        private string processes = string.Empty;
        private string directory = string.Empty;
        private string directoryText = string.Empty;
        private bool isRunning;
        private double sendRate;
        private double receiveRate;
        private TrafficBytes total;

        public TrafficItem(TrafficKey key, string displayName)
        {
            this.Key = key;
            this.displayName = displayName;
        }

        public TrafficKey Key { get; }

        public string DisplayName
        {
            get => this.displayName;
            set => this.Set(ref this.displayName, value);
        }

        /// <summary>
        /// The second line: a service's name in Windows, a program's process IDs, or whose a single
        /// process is and which file it runs.
        /// </summary>
        public string Detail
        {
            get => this.detail;
            set => this.Set(ref this.detail, value);
        }

        /// <summary>Every process the row is of, for the search: the second line has room for a few.</summary>
        public IReadOnlyCollection<int> ProcessIds { get; set; } = Array.Empty<int>();

        /// <summary>The full path of the file of a single process or a file's row; empty when it is not known, or the row is of more than one.</summary>
        public string File { get; set; } = string.Empty;

        /// <summary>The working directory beside <see cref="File"/>.</summary>
        public string Directory
        {
            get => this.directory;
            set
            {
                this.directory = value;

                // Worked out at every setting, for the language may have changed since the last.
                this.Set(ref this.directoryText, value.Length > 0 ? Localizer.Format("M.Traffic.Directory", value) : string.Empty, nameof(this.DirectoryText));
            }
        }

        /// <summary>The row's third line; empty without a directory.</summary>
        public string DirectoryText => this.directoryText;

        /// <summary>The service or the program a single process or a file is part of.</summary>
        public string Owner { get; set; } = string.Empty;

        /// <summary>How a single process was started, with the secrets masked.</summary>
        public string CommandLine { get; set; } = string.Empty;

        /// <summary>The row's tooltip: each of its processes with its rates now, or a single one's command line.</summary>
        public string Processes
        {
            get => this.processes;
            set => this.Set(ref this.processes, value);
        }

        public bool IsRunning
        {
            get => this.isRunning;
            set => this.Set(ref this.isRunning, value);
        }

        /// <summary>Bytes a second: over the last reading, or on average over the time chosen.</summary>
        public double SendRate => this.sendRate;

        public double ReceiveRate => this.receiveRate;

        /// <summary>Bytes since counting began, or in the time chosen.</summary>
        public long Sent => this.total.Sent;

        public long Received => this.total.Received;

        public long Total => this.total.Total;

        public string SendRateText => TrafficText.Rate(this.sendRate);

        public string ReceiveRateText => TrafficText.Rate(this.receiveRate);

        public string SentText => TrafficText.Size(this.total.Sent);

        public string ReceivedText => TrafficText.Size(this.total.Received);

        public string TotalText => TrafficText.Size(this.total.Total);

        /// <param name="total">The sums shown.</param>
        /// <param name="measured">What the rates are worked out from: the last reading's part of it, or all of it.</param>
        /// <param name="seconds">The time that was counted over; zero when nothing is, and the rates with it.</param>
        public void Update(TrafficBytes total, TrafficBytes measured, double seconds)
        {
            if (this.Set(ref this.sendRate, seconds > 0 ? measured.Sent / seconds : 0, nameof(this.SendRate)))
            {
                this.Raise(nameof(this.SendRateText));
            }

            if (this.Set(ref this.receiveRate, seconds > 0 ? measured.Received / seconds : 0, nameof(this.ReceiveRate)))
            {
                this.Raise(nameof(this.ReceiveRateText));
            }

            if (this.Set(ref this.total, total, nameof(this.Total)))
            {
                this.Raise(nameof(this.SentText));
                this.Raise(nameof(this.ReceivedText));
                this.Raise(nameof(this.TotalText));
            }
        }
    }
}
