using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using WinSW.Gui.Model;

namespace WinSW.Gui.ViewModels
{
    /// <summary>What the Traffic page's rows can be ordered by: its column headings.</summary>
    public enum TrafficColumn
    {
        Name,
        SendRate,
        ReceiveRate,
        Sent,
        Received,
        Total,
    }

    /// <summary>
    /// Which rows the Traffic page shows, and in what order.
    /// </summary>
    /// <remarks>
    /// Worked out here rather than by a collection view. The figures the rows are ordered by change
    /// at every reading, and a view that is told to sort again starts over: every row on screen is
    /// made anew every two seconds. Here the rows that did change places are moved.
    /// </remarks>
    internal static class TrafficRows
    {
        /// <summary>
        /// The rows with <paramref name="needle"/> in one of their lines, or that have the process
        /// whose ID it is, in order. Rows with the same figure — every idle service, by rate — stay in
        /// order of name whichever way the column is sorted, so that they do not change places from
        /// one reading to the next.
        /// </summary>
        public static List<TrafficItem> Arrange(IEnumerable<TrafficItem> rows, string needle, TrafficColumn column, bool descending)
        {
            int? processId = int.TryParse(needle, NumberStyles.None, CultureInfo.InvariantCulture, out int id) ? id : null;
            var matching = needle.Length == 0
                ? rows
                : rows.Where(row => row.DisplayName.Contains(needle, StringComparison.CurrentCultureIgnoreCase)
                    || row.Key.Name.Contains(needle, StringComparison.CurrentCultureIgnoreCase)
                    || row.Detail.Contains(needle, StringComparison.CurrentCultureIgnoreCase)
                    || row.Directory.Contains(needle, StringComparison.CurrentCultureIgnoreCase)
                    || (processId is { } wanted && row.ProcessIds.Contains(wanted)));

            if (column == TrafficColumn.Name)
            {
                return (descending
                    ? matching.OrderByDescending(row => row.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                    : matching.OrderBy(row => row.DisplayName, StringComparer.CurrentCultureIgnoreCase))
                    .ThenByDescending(row => row.Key.IsService)
                    .ThenBy(row => row.Key.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(row => row.Detail, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(row => row.Directory, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            Func<TrafficItem, double> figure = column switch
            {
                TrafficColumn.SendRate => row => row.SendRate,
                TrafficColumn.ReceiveRate => row => row.ReceiveRate,
                TrafficColumn.Sent => row => row.Sent,
                TrafficColumn.Received => row => row.Received,
                _ => row => row.Total,
            };

            return (descending ? matching.OrderByDescending(figure) : matching.OrderBy(figure))
                .ThenBy(row => row.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ThenByDescending(row => row.Key.IsService)
                .ThenBy(row => row.Key.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Detail, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Directory, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>Makes <paramref name="shown"/> hold <paramref name="wanted"/>, touching only the rows that differ.</summary>
        public static void Apply(ObservableCollection<TrafficItem> shown, IReadOnlyList<TrafficItem> wanted)
        {
            var keep = new HashSet<TrafficItem>(wanted);
            for (int i = shown.Count - 1; i >= 0; i--)
            {
                if (!keep.Contains(shown[i]))
                {
                    shown.RemoveAt(i);
                }
            }

            for (int i = 0; i < wanted.Count; i++)
            {
                if (i < shown.Count && ReferenceEquals(shown[i], wanted[i]))
                {
                    continue;
                }

                int at = shown.IndexOf(wanted[i]);
                if (at < 0)
                {
                    shown.Insert(i, wanted[i]);
                }
                else
                {
                    shown.Move(at, i);
                }
            }
        }
    }
}
