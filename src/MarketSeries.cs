using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace SystemMarket
{
    internal enum KPeriod { Second = 1, FiveSeconds = 5, Minute = 60, Hour = 3600, Day = 86400 }

    internal static class KClock
    {
        public static string Label(KPeriod p)
        {
            switch (p)
            {
                case KPeriod.Second: return "1秒";
                case KPeriod.FiveSeconds: return "5秒";
                case KPeriod.Hour: return "1时";
                case KPeriod.Day: return "日K";
                default: return "1分";
            }
        }

        public static string Axis(DateTime utc, KPeriod p)
        {
            var local = utc.ToLocalTime();
            return local.ToString(p == KPeriod.Day ? "MM-dd" : p == KPeriod.Hour ? "MM-dd HH:mm"
                : p == KPeriod.Minute ? "HH:mm" : "HH:mm:ss", CultureInfo.InvariantCulture);
        }

        // Intraday alignment is absolute UTC, so a repeated local clock hour never
        // merges two buckets. Daily alignment follows the configured Windows local day.
        public static DateTime Start(DateTime utc, KPeriod p, TimeZoneInfo zone)
        {
            utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            if (p == KPeriod.Day) return LocalStart(TimeZoneInfo.ConvertTimeFromUtc(utc, zone).Date, zone);
            long step = (long)p * TimeSpan.TicksPerSecond;
            return new DateTime(utc.Ticks - utc.Ticks % step, DateTimeKind.Utc);
        }
        public static DateTime Next(DateTime start, KPeriod p, TimeZoneInfo zone)
        {
            if (p != KPeriod.Day) return start.AddSeconds((int)p);
            return LocalStart(TimeZoneInfo.ConvertTimeFromUtc(start, zone).Date.AddDays(1), zone);
        }
        public static DateTime Previous(DateTime start, KPeriod p, TimeZoneInfo zone)
        {
            if (p != KPeriod.Day) return start.AddSeconds(-(int)p);
            DateTime day = TimeZoneInfo.ConvertTimeFromUtc(start, zone).Date.AddDays(-1);
            DateTime candidate = LocalStart(day, zone);
            // Some timezone transitions have skipped a whole local day.
            if (candidate >= start) candidate = LocalStart(day.AddDays(-1), zone);
            return candidate;
        }
        private static DateTime LocalStart(DateTime date, TimeZoneInfo zone)
        {
            var time = DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified);
            while (zone.IsInvalidTime(time)) time = time.AddMinutes(1);
            if (zone.IsAmbiguousTime(time))
                return new DateTimeOffset(time, zone.GetAmbiguousTimeOffsets(time).Max()).UtcDateTime;
            return TimeZoneInfo.ConvertTimeToUtc(time, zone);
        }
    }

    internal sealed class BarAggregate
    {
        public int Count;
        public double Open, High, Low, Close;
        public long Earliest, Latest, Peak;

        public void Add(DateTime utc, double? sample)
        {
            if (!sample.HasValue || sample.Value < 0 || Double.IsNaN(sample.Value) || Double.IsInfinity(sample.Value)) return;
            double v = sample.Value;
            long t = utc.Ticks;
            if (Count == 0)
            {
                Count = 1; Open = High = Low = Close = v; Earliest = Latest = Peak = t; return;
            }
            if (t < Earliest) { Earliest = t; Open = v; }
            if (t >= Latest) { Latest = t; Close = v; }
            if (v > High || (v == High && t < Peak)) { High = v; Peak = t; }
            if (v < Low) Low = v;
            Count++;
        }
    }

    internal sealed class MarketSeries
    {
        private static readonly KPeriod[] LongPeriods = { KPeriod.Minute, KPeriod.Hour, KPeriod.Day };
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private readonly Dictionary<KPeriod, SortedDictionary<long, BarAggregate[]>> periods =
            new Dictionary<KPeriod, SortedDictionary<long, BarAggregate[]>>();
        private readonly object mutex = new object();
        private readonly string file;
        private readonly TimeZoneInfo zone;
        private long nextWrite, nextTrim;
        private bool dirty;

        public MarketSeries(string file, TimeZoneInfo zone, DateTime current)
        {
            this.file = file; this.zone = zone;
            foreach (var p in LongPeriods) periods[p] = new SortedDictionary<long, BarAggregate[]>();
            if (file != null) ReadDisk(current);
        }

        private static BarAggregate[] Empty()
        { return new[] { new BarAggregate(), new BarAggregate(), new BarAggregate(), new BarAggregate() }; }

        public void Add(Snapshot snapshot)
        {
            // Aggregate on the single sample worker. Persist market data only, in fixed-size buckets.
            lock (mutex)
            {
                foreach (var period in LongPeriods)
                {
                    var rows = periods[period];
                    long key = KClock.Start(snapshot.Utc, period, zone).Ticks;
                    BarAggregate[] row;
                    if (!rows.TryGetValue(key, out row)) rows[key] = row = Empty();
                    for (int m = 0; m < 4; m++) row[m].Add(snapshot.Utc, snapshot.Value((ChartMetric)m));
                }
                dirty = true;
                if (snapshot.Tick >= nextTrim)
                {
                    Trim(snapshot.Utc);
                    nextTrim = snapshot.Tick + Stopwatch.Frequency * 300;
                }
            }
        }

        public void MaybeFlush(long tick)
        {
            if (file == null || tick < nextWrite) return;
            nextWrite = tick + Stopwatch.Frequency * 20;
            Flush();
        }

        private static int Limit(KPeriod p) { return p == KPeriod.Minute ? 2880 : p == KPeriod.Hour ? 720 : 90; }

        private void Trim(DateTime now)
        {
            foreach (var period in LongPeriods)
            {
                var rows = periods[period];
                DateTime cutoff = now.AddDays(period == KPeriod.Minute ? -2 : period == KPeriod.Hour ? -30 : -90);
                long oldest = KClock.Start(cutoff, period, zone).Ticks;
                while (rows.Count > 0 && (rows.Count > Limit(period) || rows.First().Key < oldest))
                    rows.Remove(rows.First().Key);
            }
        }

        public Candle[] View(Snapshot[] raw, ChartMetric metric, KPeriod period, DateTime now)
        {
            if (raw.Length == 0 && (period == KPeriod.Second || period == KPeriod.FiveSeconds)) return new Candle[0];
            var exact = new Dictionary<long, Snapshot>();
            foreach (var s in raw) exact[s.Utc.Ticks] = s;
            var recent = new Dictionary<long, BarAggregate>();
            bool liveOnly = period == KPeriod.Second || period == KPeriod.FiveSeconds;
            if (liveOnly)
            {
                // Seconds use the existing in-memory raw sample ring. Do not upsample or interpolate.
                foreach (var s in raw)
                {
                    long key = KClock.Start(s.Utc, period, zone).Ticks;
                    BarAggregate a;
                    if (!recent.TryGetValue(key, out a)) recent[key] = a = new BarAggregate();
                    a.Add(s.Utc, s.Value(metric));
                }
            }

            // Latest elapsed buckets, including real gaps, not a compressed list of only valid bars.
            int max = period == KPeriod.Second || period == KPeriod.FiveSeconds ? 64 :
                period == KPeriod.Day ? 35 : period == KPeriod.Hour ? 48 : 64;
            int min = period == KPeriod.Day ? 8 : 14;
            var result = new List<Candle>(max);
            int validExtent = -1;
            DateTime end = KClock.Start(now, period, zone);
            lock (mutex)
            {
                for (int i = 0; i < max; i++)
                {
                    BarAggregate a = null;
                    if (liveOnly) recent.TryGetValue(end.Ticks, out a);
                    else
                    {
                        BarAggregate[] row;
                        if (periods[period].TryGetValue(end.Ticks, out row)) a = row[(int)metric];
                    }
                    Snapshot peak = null;
                    if (a != null && a.Count > 0)
                    { exact.TryGetValue(a.Peak, out peak); validExtent = i; }
                    result.Add(new Candle(end, KClock.Next(end, period, zone), a, peak));
                    end = KClock.Previous(end, period, zone);
                }
            }
            int count = Math.Min(max, Math.Max(min, validExtent + 1));
            result.RemoveRange(count, result.Count - count);
            result.Reverse();
            return result.ToArray();
        }

        public void Flush()
        {
            if (file == null) return;
            string payload;
            lock (mutex)
            {
                if (!dirty) return;
                var buffer = new StringBuilder("SM4\n");
                foreach (var p in LongPeriods)
                foreach (var row in periods[p])
                for (int i = 0; i < 4; i++)
                {
                    var b = row.Value[i];
                    if (b.Count <= 0) continue;
                    buffer.Append((int)p).Append('\t').Append(row.Key).Append('\t').Append(i).Append('\t').Append(b.Count)
                        .Append('\t').Append(b.Earliest).Append('\t').Append(b.Latest).Append('\t').Append(b.Peak)
                        .Append('\t').Append(b.Open.ToString("R", Inv)).Append('\t').Append(b.High.ToString("R", Inv))
                        .Append('\t').Append(b.Low.ToString("R", Inv)).Append('\t').Append(b.Close.ToString("R", Inv)).Append('\n');
                }
                dirty = false;
                payload = buffer.ToString();
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                string temp = file + ".tmp";
                File.WriteAllText(temp, payload, new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
            }
            catch (IOException) { lock (mutex) dirty = true; }
            catch (UnauthorizedAccessException) { lock (mutex) dirty = true; }
        }

        private void ReadDisk(DateTime now)
        {
            try
            {
                if (!File.Exists(file) || new FileInfo(file).Length > 8L * 1024 * 1024) return;
                using (var reader = new StreamReader(file, Encoding.UTF8))
                {
                    if (reader.ReadLine() != "SM4") return;
                    string line;
                    for (int i = 0; i < 17000 && (line = reader.ReadLine()) != null; i++)
                        if (line.Length <= 512) MaybeRead(line, now);
                }
                Trim(now);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void MaybeRead(string line, DateTime now)
        {
            string[] f = line.Split('\t');
            int period, metric, count;
            long key, first, last, highTime;
            double open, high, low, close;
            if (f.Length != 11 || !Int32.TryParse(f[0], out period) || !Int64.TryParse(f[1], out key) ||
                !Int32.TryParse(f[2], out metric) || !Int32.TryParse(f[3], out count) ||
                !Int64.TryParse(f[4], out first) || !Int64.TryParse(f[5], out last) || !Int64.TryParse(f[6], out highTime) ||
                !Number(f[7], out open) || !Number(f[8], out high) || !Number(f[9], out low) || !Number(f[10], out close) ||
                metric < 0 || metric >= 4 || count < 1 || count > 1000000 || key <= 0 || key > now.AddDays(1).Ticks ||
                first < key || last > now.AddDays(1).Ticks || last < first || highTime < first || highTime > last ||
                high < open || high < close || low > open || low > close || (metric < 2 && high > 100.01)) return;

            SortedDictionary<long, BarAggregate[]> rows;
            var p = (KPeriod)period;
            if (!periods.TryGetValue(p, out rows)) return;
            var date = new DateTime(key, DateTimeKind.Utc);
            if (KClock.Start(date, p, zone).Ticks != key || last >= KClock.Next(date, p, zone).Ticks) return;
            BarAggregate[] row;
            if (!rows.TryGetValue(key, out row)) rows[key] = row = Empty();
            row[metric] = new BarAggregate { Count = count, Earliest = first, Latest = last, Peak = highTime,
                Open = open, High = high, Low = low, Close = close };
        }

        private static bool Number(string s, out double value)
        {
            return Double.TryParse(s, NumberStyles.Float, Inv, out value) &&
                !Double.IsInfinity(value) && !Double.IsNaN(value) && value >= 0;
        }
    }
}
