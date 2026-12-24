using System;
using System.Globalization;
using WinSW.Gui.Localization;

namespace WinSW.Gui.Services
{
    /// <summary>Amounts of traffic as the page writes them.</summary>
    internal static class TrafficText
    {
        private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB" };

        /// <summary>
        /// "512 B", "1.4 MB". The unit changes at 1000 and not at 1024, so that no figure is wider
        /// than "999.9 KB" and a column of them keeps its width.
        /// </summary>
        public static string Size(double bytes)
        {
            int unit = 0;
            while (bytes >= 999.95 && unit < Units.Length - 1)
            {
                bytes /= 1024;
                unit++;
            }

            return bytes.ToString(unit == 0 ? "0" : "0.0", CultureInfo.CurrentCulture) + " " + Units[unit];
        }

        public static string Rate(double bytesPerSecond) => Size(bytesPerSecond) + "/s";

        /// <summary>The unit <see cref="Size"/> would write an amount in, and how many bytes it is.</summary>
        public static (double Bytes, string Name) UnitOf(double bytes)
        {
            int unit = 0;
            double size = 1;
            while (bytes / size >= 999.95 && unit < Units.Length - 1)
            {
                size *= 1024;
                unit++;
            }

            return (size, Units[unit]);
        }

        /// <summary>"45 minutes", "3.5 hours", "12 days": a length of time, near enough for a sentence.</summary>
        public static string Duration(TimeSpan span)
        {
            var (count, one, many) =
                span < TimeSpan.FromMinutes(1) ? (Math.Floor(span.TotalSeconds), "M.Recovery.Second", "M.Recovery.Seconds") :
                span < TimeSpan.FromHours(1) ? (Math.Floor(span.TotalMinutes), "M.Recovery.Minute", "M.Recovery.Minutes") :
                span < TimeSpan.FromDays(2) ? (Math.Round(span.TotalHours, 1), "M.Recovery.Hour", "M.Recovery.Hours") :
                (Math.Round(span.TotalDays, 1), "M.Recovery.Day", "M.Recovery.Days");

            return count == 1 ? Localizer.Get(one) : Localizer.Format(many, count.ToString("0.#", CultureInfo.CurrentCulture));
        }
    }
}
