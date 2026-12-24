using System;
using WinSW.Gui.Mvvm;
using WinSW.Gui.Services;

namespace WinSW.Gui.Model
{
    /// <summary>One service's row on the Traffic page.</summary>
    public sealed class ServiceTraffic : ObservableObject
    {
        private string displayName;
        private bool isRunning;
        private double sendRate;
        private double receiveRate;
        private TrafficBytes total;

        public ServiceTraffic(string serviceName, string displayName)
        {
            this.ServiceName = serviceName;
            this.displayName = displayName;
        }

        public string ServiceName { get; }

        public string DisplayName
        {
            get => this.displayName;
            set => this.Set(ref this.displayName, value);
        }

        public bool IsRunning
        {
            get => this.isRunning;
            private set => this.Set(ref this.isRunning, value);
        }

        /// <summary>Bytes a second over the last reading.</summary>
        public double SendRate => this.sendRate;

        public double ReceiveRate => this.receiveRate;

        /// <summary>Bytes since counting began.</summary>
        public long Sent => this.total.Sent;

        public long Received => this.total.Received;

        public long Total => this.total.Total;

        public string SendRateText => TrafficText.Rate(this.sendRate);

        public string ReceiveRateText => TrafficText.Rate(this.receiveRate);

        public string SentText => TrafficText.Size(this.total.Sent);

        public string ReceivedText => TrafficText.Size(this.total.Received);

        public string TotalText => TrafficText.Size(this.total.Total);

        /// <param name="total">Since counting began.</param>
        /// <param name="latest">The part the last reading added.</param>
        /// <param name="elapsed">What that reading covered; zero when nothing is being counted, and the rates with it.</param>
        public void Update(bool isRunning, TrafficBytes total, TrafficBytes latest, TimeSpan elapsed)
        {
            this.IsRunning = isRunning;

            double seconds = elapsed.TotalSeconds;
            if (this.Set(ref this.sendRate, seconds > 0 ? latest.Sent / seconds : 0, nameof(this.SendRate)))
            {
                this.Raise(nameof(this.SendRateText));
            }

            if (this.Set(ref this.receiveRate, seconds > 0 ? latest.Received / seconds : 0, nameof(this.ReceiveRate)))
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
