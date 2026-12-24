using System.Globalization;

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
    }
}
