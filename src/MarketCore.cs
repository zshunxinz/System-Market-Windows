using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Globalization;
using System.Text;

namespace SystemMarket
{
    // 纯数据定义：测试直接注入快照，不调用 Windows API。
    internal sealed class ProcessPoint
    {
        public readonly int Pid;
        public readonly long StartFileTime;
        public readonly string Name;
        public readonly double Percent;
        public ProcessPoint(int pid, long startFileTime, string name, double percent)
        { Pid = pid; StartFileTime = startFileTime; Name = name; Percent = percent; }
    }

    internal sealed class ProcessCounter
    {
        public readonly int Pid;
        public readonly long StartFileTime;
        public readonly long Cpu100ns;
        public readonly string Name;
        public ProcessCounter(int pid, long startFileTime, long cpu100ns, string name)
        { Pid = pid; StartFileTime = startFileTime; Cpu100ns = cpu100ns; Name = name; }
    }

    internal enum ChartMetric { Cpu, Memory, Disk, Network }

    internal sealed class IoPoint
    {
        // First/second are read/write for disk and received/sent for network.
        public readonly double? First, Second;
        public IoPoint(double? first, double? second) { First = first; Second = second; }
        public double? Total { get { return First.HasValue && Second.HasValue ? First.Value + Second.Value : (double?)null; } }
    }

    internal sealed class AdapterTotals
    {
        public readonly long Received, Sent;
        public AdapterTotals(long received, long sent) { Received = received; Sent = sent; }
    }

    internal static class IoMath
    {
        public static bool IsRate(ChartMetric metric) { return metric == ChartMetric.Disk || metric == ChartMetric.Network; }

        public static IoPoint NetworkRate(IDictionary<string, AdapterTotals> before, IDictionary<string, AdapterTotals> current, double seconds)
        {
            if (before == null || current == null || current.Count == 0 || current.Count != before.Count ||
                !CpuMath.ValidInterval(seconds)) return null;
            double received = 0, sent = 0;
            bool receivedValid = true, sentValid = true;
            foreach (var pair in current)
            {
                AdapterTotals old;
                if (!before.TryGetValue(pair.Key, out old)) return null; // Adapter membership changed: do not report a false byte spike.
                var now = pair.Value;
                if (old.Received < 0 || now.Received < old.Received) receivedValid = false;
                else received += now.Received - old.Received;
                if (old.Sent < 0 || now.Sent < old.Sent) sentValid = false;
                else sent += now.Sent - old.Sent;
            }
            return new IoPoint(receivedValid ? received / seconds : (double?)null, sentValid ? sent / seconds : (double?)null);
        }

        // Axis follows the visible data; CPU (not RAM) also zooms low-usage values without clipping peaks.
        public static double Scale(ChartMetric metric, double maximum)
        {
            if (Double.IsNaN(maximum) || Double.IsInfinity(maximum) || maximum < 0) maximum = 0;
            if (IsRate(metric))
            {
                double ceiling = 1024;
                while (ceiling < maximum && ceiling < 1125899906842624.0) ceiling *= 2;
                return Math.Max(ceiling, maximum);
            }
            if (metric == ChartMetric.Memory) return 100;
            return maximum <= 10 ? 10 : maximum <= 25 ? 25 : maximum <= 50 ? 50 : maximum <= 75 ? 75 : 100;
        }
    }

    internal sealed class MemoryPoint
    {
        public readonly ulong UsedBytes, TotalBytes;
        private MemoryPoint(ulong used, ulong total) { UsedBytes = used; TotalBytes = total; }
        public double Percent { get { return 100.0 * UsedBytes / TotalBytes; } }
        // Physical used = installed/OS-visible total minus available; do not substitute commit or pagefile.
        public static MemoryPoint FromAvailable(ulong total, ulong available)
        { return total == 0 || available > total ? null : new MemoryPoint(total - available, total); }
    }

    internal sealed class TestIdentity
    {
        public readonly int Pid;
        public readonly long StartFileTime, StartedTick, EndedTick;
        public TestIdentity(int pid, long startFileTime, long startedTick, long endedTick = 0)
        { Pid = pid; StartFileTime = startFileTime; StartedTick = startedTick; EndedTick = endedTick; }
        public bool Matches(ProcessPoint point)
        { return point != null && point.Pid == Pid && point.StartFileTime == StartFileTime; }
        public TestIdentity Complete(long tick)
        { return new TestIdentity(Pid, StartFileTime, StartedTick, tick); }
    }

    internal static class TestReplay
    {
        public static ProcessPoint FindWatchedPoint(IEnumerable<ProcessPoint> points, TestIdentity expected, long tick)
        {
            if (expected == null || tick < expected.StartedTick ||
                (expected.EndedTick > 0 && tick > expected.EndedTick)) return null;
            // Record our one known test process before truncating the public Top 5.
            // No unrelated process samples are retained beyond the existing Top 5.
            return points.FirstOrDefault(expected.Matches);
        }

        public static Snapshot Peak(Snapshot[] records, TestIdentity expected)
        {
            if (expected == null) return null;
            return records.Where(x => x.Tick >= expected.StartedTick &&
                (expected.EndedTick == 0 || x.Tick <= expected.EndedTick) && expected.Matches(x.WatchedTest))
                .OrderByDescending(x => x.WatchedTest.Percent).ThenBy(x => x.Sequence).FirstOrDefault();
        }

        public static bool Expired(TestIdentity expected, long now)
        {
            return expected != null && expected.EndedTick > 0 &&
                now - expected.EndedTick >= Stopwatch.Frequency * MarketHistory.WindowSeconds;
        }
    }

    internal enum DiskReadState { Waiting, Unavailable, Failed, Partial, Ready }

    internal sealed class Snapshot
    {
        public readonly long Sequence;
        public readonly DateTime Utc;
        public readonly long Tick;
        public readonly double? Cpu;
        public readonly string Metric;
        public readonly ProcessPoint[] Top;
        public readonly int MeasuredProcessCount;
        public readonly MemoryPoint Memory;
        public readonly ProcessPoint WatchedTest;
        public readonly IoPoint Disk, Network;
        public readonly DiskReadState DiskState;
        public Snapshot(long sequence, DateTime utc, long tick, double? cpu, string metric, ProcessPoint[] top, int measured,
            MemoryPoint memory = null, ProcessPoint watchedTest = null, IoPoint disk = null, IoPoint network = null, DiskReadState? diskState = null)
        { Sequence = sequence; Utc = utc; Tick = tick; Cpu = cpu; Metric = metric; Top = top; MeasuredProcessCount = measured; Memory = memory; WatchedTest = watchedTest; Disk = disk; Network = network; DiskState = diskState ?? (disk == null ? DiskReadState.Waiting :
            disk.First.HasValue && disk.Second.HasValue ? DiskReadState.Ready : DiskReadState.Partial); }

        public double? Value(ChartMetric metric)
        {
            switch (metric)
            {
                case ChartMetric.Memory: return Memory != null ? (double?)Memory.Percent : null;
                case ChartMetric.Disk: return Disk == null ? null : Disk.Total;
                case ChartMetric.Network: return Network == null ? null : Network.Total;
                default: return Cpu;
            }
        }
    }

    internal sealed class Candle
    {
        public readonly long Slot;
        public readonly DateTime StartUtc, EndUtc;
        public readonly DateTime? PeakUtc;
        public readonly double? Open, High, Low, Close;
        public readonly Snapshot PeakSample;
        public readonly int ValidSamples;
        public Candle(long slot, DateTime startUtc, List<Snapshot> samples, ChartMetric metric)
        {
            Slot = slot; StartUtc = startUtc; EndUtc = startUtc.AddSeconds(MarketHistory.CandleSeconds);
            var valid = samples.Where(x => x.Value(metric).HasValue).ToArray();
            ValidSamples = valid.Length;
            if (valid.Length == 0) return;
            Open = valid[0].Value(metric); Close = valid[valid.Length - 1].Value(metric);
            Low = valid.Min(x => x.Value(metric).Value);
            // 峰值相同取先出现的真实样本。图表与详情不会用当前 Top 5 反推历史。
            PeakSample = valid.OrderByDescending(x => x.Value(metric).Value).ThenBy(x => x.Sequence).First();
            High = PeakSample.Value(metric); PeakUtc = PeakSample.Utc;
        }

        public Candle(DateTime start, DateTime end, BarAggregate aggregate, Snapshot exactPeak)
        {
            Slot = start.Ticks; StartUtc = start; EndUtc = end;
            if (aggregate == null || aggregate.Count == 0) return;
            Open = aggregate.Open; High = aggregate.High; Low = aggregate.Low; Close = aggregate.Close;
            ValidSamples = aggregate.Count; PeakUtc = new DateTime(aggregate.Peak, DateTimeKind.Utc);
            PeakSample = exactPeak; // May be null for a stored candle. Never substitute the current process list.
        }
    }

    internal static class CpuMath
    {
        public static bool ValidInterval(double seconds)
        { return seconds >= 0.20 && seconds <= 3.5; }

        public static double? ProcessShare(ProcessCounter before, ProcessCounter now, double seconds, int logical)
        {
            // A recycled PID is not the same process. CPU time uses 100 ns ticks.
            if (before == null || before.Pid != now.Pid || before.StartFileTime != now.StartFileTime ||
                before.Cpu100ns < 0 || now.Cpu100ns < before.Cpu100ns || !ValidInterval(seconds) || logical < 1)
                return null;
            double v = 100.0 * (now.Cpu100ns - before.Cpu100ns) / 10000000.0 / (seconds * logical);
            return v <= 105 ? (double?)Math.Min(100, v) : null;
        }

        public static ProcessPoint[] Rank(IEnumerable<ProcessPoint> points)
        { return points.Where(x => x.Percent > 0).OrderByDescending(x => x.Percent).ThenBy(x => x.Pid).Take(5).ToArray(); }

        public static double? BusyTime(long oldIdle, long oldKernel, long oldUser, long idle, long kernel, long user)
        {
            // GetSystemTimes kernel includes idle. Do not count it twice.
            if (idle < oldIdle || kernel < oldKernel || user < oldUser) return null;
            double total = (double)(kernel - oldKernel) + (user - oldUser);
            if (total <= 0 || idle - oldIdle > total) return null;
            return 100 * (total - (idle - oldIdle)) / total;
        }
    }

    internal sealed class MarketHistory
    {
        public const int CandleSeconds = 30;
        public const int WindowSeconds = 900;
        public const int ChartSlots = WindowSeconds / CandleSeconds;
        private readonly object gate = new object();
        private readonly Queue<Snapshot> values = new Queue<Snapshot>();

        public static long SlotFor(long tick)
        { return tick / (Stopwatch.Frequency * CandleSeconds); }

        public void Add(Snapshot snapshot)
        {
            lock (gate)
            {
                values.Enqueue(snapshot);
                long oldest = snapshot.Tick - Stopwatch.Frequency * WindowSeconds;
                while (values.Count > 0 && (values.Count > 1000 || values.Peek().Tick <= oldest))
                    values.Dequeue();
            }
        }

        public Snapshot[] Copy()
        { lock (gate) { return values.ToArray(); } }

        public static Candle[] BuildCandles(Snapshot[] records, ChartMetric metric = ChartMetric.Cpu, bool fitStartup = false)
        {
            if (records.Length == 0) return new Candle[0];
            var last = records[records.Length - 1];
            long end = SlotFor(last.Tick);
            var groups = records.GroupBy(x => SlotFor(x.Tick)).ToDictionary(x => x.Key, x => x.ToList());
            int visible = ChartSlots;
            if (fitStartup)
            {
                // Shorten only the leading pre-session area. Actual gaps within the session remain.
                long observed = Math.Max(1, end - SlotFor(records[0].Tick) + 1);
                visible = (int)Math.Min(ChartSlots, Math.Max(10, observed));
            }
            var bars = new Candle[visible];
            for (int i = 0; i < bars.Length; i++)
            {
                long slot = end - bars.Length + 1 + i;
                long tick = slot * Stopwatch.Frequency * CandleSeconds;
                DateTime derived = last.Utc.AddSeconds((double)(tick - last.Tick) / Stopwatch.Frequency);
                List<Snapshot> group;
                if (!groups.TryGetValue(slot, out group)) group = new List<Snapshot>();
                // Derive each populated bucket from its own UTC anchor, preserving old samples
                // even if the user changes the wall clock. The slot key is monotonic.
                if (group.Count > 0)
                    derived = group[0].Utc.AddSeconds((double)(tick - group[0].Tick) / Stopwatch.Frequency);
                bars[i] = new Candle(slot, derived, group, metric);
            }
            return bars;
        }
    }
    internal static class HistoryExport
    {
        // Aggregate-only CSV: nothing that can expose a process name, disk path or command line.
        // Missing data is empty, not 0. Fixed decimal/ISO conventions even on non-English Windows.
        public static string Csv(Snapshot[] records)
        {
            CultureInfo invariant = CultureInfo.InvariantCulture;
            var output = new StringBuilder("timestamp_utc,cpu_busy_pct,physical_memory_used_bytes,physical_memory_total_bytes,physical_memory_used_pct,disk_read_bytes_per_s,disk_write_bytes_per_s,net_received_bytes_per_s,net_sent_bytes_per_s\r\n");
            foreach (var row in records)
            {
                output.Append(row.Utc.ToUniversalTime().ToString("o", invariant)).Append(',');
                if (row.Cpu.HasValue) output.Append(row.Cpu.Value.ToString("0.###", invariant));
                output.Append(',');
                if (row.Memory == null) output.Append(",,");
                else output.Append(row.Memory.UsedBytes.ToString(invariant)).Append(',')
                    .Append(row.Memory.TotalBytes.ToString(invariant)).Append(',')
                    .Append(row.Memory.Percent.ToString("0.###", invariant));
                AppendRate(output, row.Disk);
                AppendRate(output, row.Network);
                output.Append("\r\n");
            }
            return output.ToString();
        }
        private static void AppendRate(StringBuilder output, IoPoint pair)
        {
            output.Append(',');
            if (pair != null && pair.First.HasValue) output.Append(pair.First.Value.ToString("0.###", CultureInfo.InvariantCulture));
            output.Append(',');
            if (pair != null && pair.Second.HasValue) output.Append(pair.Second.Value.ToString("0.###", CultureInfo.InvariantCulture));
        }
    }
}
