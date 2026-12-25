using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace WinSW.Gui.Services
{
    /// <summary>
    /// What each service and program sent and received, minute by minute, kept from one run of the
    /// console to the next, under <c>%LOCALAPPDATA%\WinSW.Gui\traffic</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One text file per UTC day, only ever added to, a line for everything that had traffic in a
    /// minute: the minute, whose it is, and four figures. A minute with none still has a line saying
    /// that it was counted, so that a time the console was not running can be told from a quiet one.
    /// Beside each service's and program's line are those of the files its processes ran, which add
    /// up to it. The names are those of services and executables, and the paths those of the files
    /// and working directories; no addresses are kept, and no command lines.
    /// </para>
    /// <para>
    /// A busy machine makes a few megabytes of it a day. After a week a day's minutes are added up
    /// into hours, a fiftieth of the size, and those are kept for a year.
    /// </para>
    /// <para>
    /// One console writes at a time. A second one of the same user, in another Windows session, would
    /// count the same traffic, and it would all be there twice; it finds the folder taken and only
    /// reads. Every member takes a lock: readings are posted by workers, and the last is written as
    /// the console closes.
    /// </para>
    /// </remarks>
    public sealed class TrafficHistory
    {
        /// <summary>How long a day is kept to the minute.</summary>
        internal static readonly TimeSpan MinutesKept = TimeSpan.FromDays(7);

        /// <summary>How long it is kept at all.</summary>
        internal static readonly TimeSpan HoursKept = TimeSpan.FromDays(366);

        /// <summary>How many minutes wait to be written while the disk refuses them.</summary>
        internal const int MaxPending = 120;

        private const string MinuteFile = ".minutes.tsv";
        private const string HourFile = ".hours.tsv";
        private const string DayFormat = "yyyy-MM-dd";

        private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

        private readonly object gate = new();
        private readonly string folder;
        private readonly SortedDictionary<long, Tally> pending = new();

        /// <summary>Held open for as long as this console is the one that writes.</summary>
        private FileStream? claim;
        private DateTime compactedOn;

        public TrafficHistory(string folder) => this.folder = folder;

        public static string DefaultFolder { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinSW.Gui",
            "traffic");

        /// <summary>Why the last write failed; null when it did not.</summary>
        public Exception? Failure { get; private set; }

        /// <summary>Makes this console the one that writes. False when another one is, or when the folder cannot be written to.</summary>
        public bool Open()
        {
            lock (this.gate)
            {
                if (this.claim != null)
                {
                    return true;
                }

                try
                {
                    Directory.CreateDirectory(this.folder);
                    this.claim = new FileStream(Path.Combine(this.folder, "writer.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
                    this.Failure = null;
                    return true;
                }
                catch (UnauthorizedAccessException e)
                {
                    this.Failure = e;
                    return false;
                }
                catch (IOException e)
                {
                    // Taken by another console, which is no failure: the figures are being kept.
                    const int SharingViolation = unchecked((int)0x80070020);
                    this.Failure = e.HResult == SharingViolation ? null : e;
                    return false;
                }
            }
        }

        /// <summary>
        /// Takes in one reading, and writes the minutes that are over. A reading across the end of a
        /// minute is divided between the two by time.
        /// </summary>
        public void Post(DateTime from, DateTime to, IReadOnlyDictionary<TrafficKey, TrafficCount> counts)
        {
            lock (this.gate)
            {
                if (this.claim is null || to <= from)
                {
                    return;
                }

                long current = MinuteOf(to);
                double length = (to - from).TotalSeconds;
                double before = 0;
                var detailed = counts.Keys.Where(key => key.File != null).Select(key => key with { File = null }).ToHashSet();

                for (long minute = MinuteOf(from); minute <= current; minute++)
                {
                    var end = TimeOf(minute + 1) < to ? TimeOf(minute + 1) : to;
                    double after = (end - from).TotalSeconds / length;
                    if (after <= before)
                    {
                        continue;
                    }

                    if (!this.pending.TryGetValue(minute, out var tally))
                    {
                        this.pending.Add(minute, tally = new Tally());
                    }

                    tally.Seconds += (after - before) * length;
                    foreach (var (key, count) in counts)
                    {
                        if (key.File != null)
                        {
                            // The whole is made up of the files' parts, or rounding would have them
                            // fall a byte short of it.
                            var part = Part(count, before, after);
                            tally.Add(key, part);
                            tally.Add(key with { File = null }, part);
                        }
                        else if (!detailed.Contains(key))
                        {
                            tally.Add(key, Part(count, before, after));
                        }
                    }

                    before = after;
                }

                this.Write(current);

                if (this.compactedOn != to.Date)
                {
                    this.compactedOn = to.Date;
                    this.Compact(to);
                }
            }
        }

        /// <summary>Reads a window, up to what was posted last.</summary>
        public TrafficSlice Read(TrafficWindow window)
        {
            var slice = TrafficSlice.Of(window);

            lock (this.gate)
            {
                for (var day = window.From.Date; day < window.To; day = day.AddDays(1))
                {
                    this.ReadDay(day, (minute, key, count, seconds) =>
                    {
                        int step = slice.IndexOf(TimeOf(minute));
                        if (step >= 0)
                        {
                            Put(slice, step, key, count, seconds);
                        }
                    });
                }

                foreach (var (minute, tally) in this.pending)
                {
                    int step = slice.IndexOf(TimeOf(minute));
                    if (step >= 0)
                    {
                        slice.Cover(step, tally.Seconds);
                        slice.Add(step, tally.Counts);
                    }
                }
            }

            slice.FillUnknownFiles();
            return slice;
        }

        /// <summary>
        /// Writes what is left, the minute under way included, and lets another console write.
        /// <see cref="Open"/> takes it up again.
        /// </summary>
        public void Close()
        {
            lock (this.gate)
            {
                if (this.claim != null)
                {
                    this.Write(long.MaxValue);
                    this.claim.Dispose();
                    this.claim = null;
                }
            }
        }

        private static void Put(TrafficSlice slice, int step, TrafficKey? key, TrafficCount count, double seconds)
        {
            if (key is { } whose)
            {
                slice.Add(step, whose, count);
            }
            else
            {
                slice.Cover(step, seconds);
            }
        }

        private static long MinuteOf(DateTime at) => at.Ticks / TimeSpan.TicksPerMinute;

        private static DateTime TimeOf(long minute) => new(minute * TimeSpan.TicksPerMinute, DateTimeKind.Utc);

        /// <summary>The part of a reading between two fractions of its time. The parts add up to the whole, to the byte.</summary>
        private static TrafficCount Part(in TrafficCount count, double before, double after)
        {
            return new TrafficCount(Bytes(count.Network), Bytes(count.Local));

            TrafficBytes Bytes(TrafficBytes whole) => new(Of(whole.Sent), Of(whole.Received));

            long Of(long whole) => (long)(whole * after) - (long)(whole * before);
        }

        /// <summary>Writes the minutes before <paramref name="limit"/>. What cannot be written waits, up to a limit.</summary>
        private void Write(long limit)
        {
            var over = this.pending.Keys.TakeWhile(minute => minute < limit).ToList();

            foreach (var day in over.GroupBy(minute => TimeOf(minute).Date))
            {
                var text = new StringBuilder();
                foreach (long minute in day)
                {
                    AppendLines(text, minute, this.pending[minute]);
                }

                try
                {
                    Append(this.PathOf(day.Key, MinuteFile), text.ToString());
                    this.Failure = null;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    this.Failure = e;
                    break;
                }

                foreach (long minute in day)
                {
                    this.pending.Remove(minute);
                }
            }

            while (this.pending.Count > MaxPending)
            {
                this.pending.Remove(this.pending.Keys.First());
            }
        }

        private static void AppendLines(StringBuilder text, long minute, Tally tally)
        {
            var culture = CultureInfo.InvariantCulture;
            text.Append(culture, $"{minute}\tT\t{tally.Seconds:0.###}\n");
            foreach (var (key, count) in tally.Counts)
            {
                string kind = key.IsService ? "S" : "P";
                string whose = Field(key.Name);
                if (key.File is { } file)
                {
                    kind += "F";
                    whose += "\t" + Field(file.Path) + "\t" + Field(file.Directory);
                }

                text.Append(culture, $"{minute}\t{kind}\t{whose}\t{count.Network.Sent}\t{count.Network.Received}\t{count.Local.Sent}\t{count.Local.Received}\n");
            }

            // A tab in a name would be taken for the end of it.
            static string Field(string text) => text.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
        }

        private static void Append(string path, string text)
        {
            using var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

            // A console that was cut off in the middle of a line leaves that line alone unreadable,
            // rather than the one that would otherwise be written on to the end of it as well.
            if (file.Length > 0)
            {
                file.Seek(-1, SeekOrigin.End);
                if (file.ReadByte() != '\n')
                {
                    text = "\n" + text;
                }
            }

            file.Seek(0, SeekOrigin.End);
            file.Write(Utf8.GetBytes(text));
        }

        private string PathOf(DateTime day, string kind) => Path.Combine(this.folder, day.ToString(DayFormat, CultureInfo.InvariantCulture) + kind);

        private delegate void LineReader(long minute, TrafficKey? key, TrafficCount count, double seconds);

        /// <summary>
        /// Reads a day's file: the minutes while there are any, otherwise the hours. Both are there
        /// only when adding the minutes up was cut short, and the hours may be a part of them.
        /// </summary>
        private void ReadDay(DateTime day, LineReader read)
        {
            string path = this.PathOf(day, MinuteFile);
            if (!File.Exists(path))
            {
                path = this.PathOf(day, HourFile);
                if (!File.Exists(path))
                {
                    return;
                }
            }

            try
            {
                ReadFile(path, read);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Shown as a time nothing was counted in, with the reason in the error log.
                ErrorLog.Record("traffic history", e);
            }
        }

        private static void ReadFile(string path, LineReader read)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file, Utf8);

            // The same few names on every line.
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            var known = names.GetAlternateLookup<ReadOnlySpan<char>>();

            string Text(ref ReadOnlySpan<char> rest)
            {
                var found = Next(ref rest);
                if (!known.TryGetValue(found, out string? text))
                {
                    text = found.ToString();
                    names.Add(text, text);
                }

                return text;
            }

            while (reader.ReadLine() is { } line)
            {
                var rest = line.AsSpan();
                if (!long.TryParse(Next(ref rest), NumberStyles.None, CultureInfo.InvariantCulture, out long minute)
                    || minute > DateTime.MaxValue.Ticks / TimeSpan.TicksPerMinute)
                {
                    continue;
                }

                var kind = Next(ref rest);
                if (kind is "T")
                {
                    if (double.TryParse(rest, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double seconds) && double.IsFinite(seconds))
                    {
                        read(minute, null, default, seconds);
                    }
                }
                else if (kind is "S" or "P" or "SF" or "PF")
                {
                    string name = Text(ref rest);
                    var ran = kind.Length == 2 ? new RunningFile(Text(ref rest), Text(ref rest)) : null;

                    if (Figure(ref rest, out long sent) && Figure(ref rest, out long received) && Figure(ref rest, out long localSent) && Figure(ref rest, out long localReceived))
                    {
                        read(minute, new TrafficKey(kind[0] == 'S', name, File: ran), new TrafficCount(new TrafficBytes(sent, received), new TrafficBytes(localSent, localReceived)), 0);
                    }
                }
            }

            static bool Figure(ref ReadOnlySpan<char> rest, out long value) =>
                long.TryParse(Next(ref rest), NumberStyles.None, CultureInfo.InvariantCulture, out value);

            static ReadOnlySpan<char> Next(ref ReadOnlySpan<char> rest)
            {
                int end = rest.IndexOf('\t');
                var field = end < 0 ? rest : rest[..end];
                rest = end < 0 ? default : rest[(end + 1)..];
                return field;
            }
        }

        /// <summary>Adds the minutes of days gone by up into hours, and drops the days too old to be kept.</summary>
        private void Compact(DateTime now)
        {
            try
            {
                foreach (string path in Directory.GetFiles(this.folder, "*.tsv"))
                {
                    string file = Path.GetFileName(path);
                    if (file.Length < DayFormat.Length
                        || !DateTime.TryParseExact(file[..DayFormat.Length], DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var day))
                    {
                        continue;
                    }

                    string kind = file[DayFormat.Length..];
                    if (kind == MinuteFile && day.AddDays(1) <= now - MinutesKept)
                    {
                        this.AddUp(day, path);
                    }
                    else if (kind == HourFile && day.AddDays(1) <= now - HoursKept)
                    {
                        File.Delete(path);
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Tried again tomorrow, or by the next console.
                ErrorLog.Record("traffic history", e);
            }
        }

        private void AddUp(DateTime day, string minutes)
        {
            var hours = new SortedDictionary<long, Tally>();
            ReadFile(minutes, (minute, key, count, seconds) =>
            {
                long hour = minute - (minute % 60);
                if (!hours.TryGetValue(hour, out var tally))
                {
                    hours.Add(hour, tally = new Tally());
                }

                tally.Seconds += seconds;
                if (key is { } whose)
                {
                    tally.Add(whose, count);
                }
            });

            var text = new StringBuilder();
            foreach (var (hour, tally) in hours)
            {
                AppendLines(text, hour, tally);
            }

            // Whole before it takes its name, and the minutes go only once it has.
            string path = this.PathOf(day, HourFile);
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, text.ToString(), Utf8);
            File.Move(temporary, path, overwrite: true);
            File.Delete(minutes);
        }

        /// <summary>A minute's figures, or an hour's.</summary>
        private sealed class Tally
        {
            public double Seconds { get; set; }

            public Dictionary<TrafficKey, TrafficCount> Counts { get; } = new();

            public void Add(TrafficKey key, TrafficCount count)
            {
                if (count != default)
                {
                    this.Counts[key] = this.Counts.GetValueOrDefault(key) + count;
                }
            }
        }
    }
}
