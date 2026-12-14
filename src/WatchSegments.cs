using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace SystemMarket
{
    // 本地对比只保留用户主动保存的区间指标，不保存时间序列、路径或 PID。
    internal sealed class WatchSegment
    {
        public DateTime StartUtc, EndUtc;
        public string Key, App, Name, AfterText;
        public WatchMemoryMetric Memory;
        public int Logical, Samples, MemorySamples, Restarts, Gaps, Unseen;
        public double Duration, Covered;
        public double? CpuSeconds;
        public long? Peak, NearEnd, Baseline, After;
        public long StartTick, EndTick;
        public double Coverage { get { return Duration <= 0 ? 0 : Math.Min(1, Covered / Duration); } }
        public string MemoryText { get { return WatchTrend.Caption(Memory); } }
        public static bool ComparableCpu(WatchSegment x, WatchSegment y)
        { return x.Key == y.Key && x.Logical == y.Logical && x.CpuSeconds.HasValue && y.CpuSeconds.HasValue && x.Coverage >= .9 && y.Coverage >= .9; }
        public static bool ComparableMemory(WatchSegment x, WatchSegment y)
        { return x.Key == y.Key && x.Memory == y.Memory && x.Peak.HasValue && y.Peak.HasValue; }
    }

    internal static class WatchSegmentBuilder
    {
        private static readonly double Frequency = Stopwatch.Frequency;
        private static double Span(long from, long to) { return (to - from) / Frequency; }
        private static long? Bytes(AppSample s, WatchMemoryMetric metric)
        { return metric == WatchMemoryMetric.Commit ? s.PrivateCommit : s.PrivateResident; }

        internal static string Identity(WatchTarget item)
        {
            string scope = item.Kind == WatchKind.Process ? item.Pid.ToString(CultureInfo.InvariantCulture) + ":" + item.Start.ToString(CultureInfo.InvariantCulture) : item.Root.ToUpperInvariant();
            using (var sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(((int)item.Kind).ToString(CultureInfo.InvariantCulture) + ":" + scope)));
        }

        public static WatchSegment Build(WatchDetail detail, long low, long high, WatchMemoryMetric? requested, int logical)
        {
            if (detail == null || detail.History.Length < 2) return null;
            var samples = detail.History;
            low = Math.Max(low, samples[0].Tick);
            high = Math.Min(high, samples[samples.Length - 1].Tick);
            if (high <= low) return null;
            var visible = samples.Where(s => s.Tick >= low && s.Tick <= high).ToArray();
            var memory = requested ?? WatchTrend.ChooseMemory(visible);
            var metric = new WatchSegment
            {
                StartTick = low, EndTick = high, Duration = Span(low, high), Logical = Math.Max(1, logical),
                StartUtc = samples[samples.Length - 1].Utc.AddSeconds(Span(samples[samples.Length - 1].Tick, low)),
                EndUtc = samples[samples.Length - 1].Utc.AddSeconds(Span(samples[samples.Length - 1].Tick, high)),
                Name = "", Key = Identity(detail.Target), App = detail.Target.Name, Memory = memory,
                Samples = visible.Length, Unseen = visible.Count(p => p.Members == 0)
            };
            // 进程 CPU 百分比是截至本次采样的时间差，不是瞬时漫游读数。
            // 只对有上下文且口径同一的相邻区间积分；不外推休眠、退出、未知或重启空白。
            double cpu = 0;
            for (int i = 1; i < samples.Length; i++)
            {
                var a = samples[i - 1]; var b = samples[i];
                long l = Math.Max(low, a.Tick), h = Math.Min(high, b.Tick);
                if (h <= l) continue;
                bool restart = a.Run != b.Run && b.Run > 1;
                if (restart) metric.Restarts++;
                if (b.Discontinuity || Span(a.Tick, b.Tick) > 3.5) metric.Gaps++;
                if (WatchTrend.Join(a, b) && a.Members > 0 && a.Members == b.Members && b.Cpu.HasValue)
                {
                    double covered = Span(l, h);
                    metric.Covered += covered;
                    cpu += Math.Max(0, Math.Min(100, b.Cpu.Value)) * .01 * metric.Logical * covered;
                }
            }
            if (metric.Covered > 0) metric.CpuSeconds = cpu;
            var used = visible.Where(p => p.Members > 0 && Bytes(p, memory).HasValue).ToArray();
            metric.MemorySamples = used.Length;
            var first = used.FirstOrDefault(); var last = used.LastOrDefault();
            if (first != null && Span(low, first.Tick) <= 3.5) metric.Baseline = Bytes(first, memory);
            if (last != null && Span(last.Tick, high) <= 3.5) metric.NearEnd = Bytes(last, memory);
            if (used.Length > 0) metric.Peak = used.Max(p => Bytes(p, memory));
            DescribeAfter(samples, visible.LastOrDefault(), high, memory, metric);
            return metric;
        }

        private static void DescribeAfter(AppSample[] samples, AppSample end, long high, WatchMemoryMetric memory, WatchSegment metric)
        {
            var afters = samples.Where(s => s.Tick > high && Span(high, s.Tick) <= 30).ToArray();
            if (afters.Length == 0) { metric.AfterText = "暂无后续样本。"; return; }
            if (end == null || end.Members == 0 || Span(end.Tick, high) > 3.5)
            { metric.AfterText = "段末未观测到应用，不能比较回落。"; return; }
            var observed = afters.LastOrDefault(s => s.Members > 0 && s.Run == end.Run && Bytes(s, memory).HasValue);
            if (afters.Any(s => s.Run != end.Run))
            { metric.AfterText = "段后观察到新运行段，不比较回落。"; return; }
            if (afters.Any(s => s.Discontinuity || s.Members == 0) ||
                (observed != null && Span(high, afters[0].Tick) > 3.5))
            { metric.AfterText = "段后有缺测或不再观测到该进程，不推定回落。"; return; }
            if (observed == null) { metric.AfterText = "段后没有有效内存数据。"; return; }
            metric.After = Bytes(observed, memory);
            if (!metric.Peak.HasValue) { metric.AfterText = "已取得段后内存读数。"; return; }
            var threshold = metric.Baseline.HasValue ? Math.Max(8 * 1048576d, metric.Baseline.Value * .05) : 8 * 1048576d;
            bool falls = metric.Peak.Value - metric.After.Value > threshold;
            bool back = metric.Baseline.HasValue && metric.After.Value <= metric.Baseline.Value + threshold;
            metric.AfterText = falls && back ? "段后读数已接近或低于起点。" :
                falls ? "段后低于峰值，未确认恢复至起点。" : "段后读数相对峰值无明显降低。";
        }
    }

    internal sealed class WatchSegmentStore
    {
        private readonly string path;
        private static readonly object Gate = new object();
        private static readonly CultureInfo F = CultureInfo.InvariantCulture;
        internal const int Limit = 20;
        public WatchSegmentStore(string path) { this.path = path; }

        public WatchSegment[] Load()
        {
            lock (Gate)
            {
                try
                {
                    var file = new FileInfo(path);
                    if (!file.Exists || file.Length > 32768) return new WatchSegment[0];
                    return File.ReadLines(path, Encoding.UTF8).Take(80).Select(Decode).Where(x => x != null).Take(Limit).ToArray();
                }
                catch (Exception e)
                { if (IsIo(e)) return new WatchSegment[0]; throw; }
            }
        }

        public bool Save(WatchSegment row, string name)
        {
            if (row == null || String.IsNullOrWhiteSpace(name) || name.Length > 36) return false;
            lock (Gate)
            {
                string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    row.Name = name.Trim();
                    var lines = new[] { Encode(row) }.Concat(Load().Where(x => x.Key != row.Key || x.StartUtc != row.StartUtc || x.EndUtc != row.EndUtc || x.Memory != row.Memory).Select(Encode))
                        .Take(Limit).ToArray();
                    File.WriteAllLines(tmp, lines, new UTF8Encoding(false));
                    if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
                    return true;
                }
                catch (Exception e)
                { if (IsIo(e)) return false; throw; }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            }
        }

        private static bool IsIo(Exception e)
        { return e is IOException || e is UnauthorizedAccessException || e is System.Security.SecurityException; }
        private static string Pack(string s)
        { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? "")); }
        private static string Num(IFormattable n) { return n == null ? "" : n.ToString(null, F); }
        private static string Encode(WatchSegment s)
        {
            return String.Join("\t", new[]
            {
                "1", s.Key, Pack(s.App), Pack(s.Name), s.StartUtc.Ticks.ToString(F), s.EndUtc.Ticks.ToString(F),
                ((int)s.Memory).ToString(F), s.Logical.ToString(F), s.Duration.ToString("R", F), s.Covered.ToString("R", F), Num(s.CpuSeconds),
                Num(s.Peak), Num(s.After), Pack(s.AfterText), s.Samples.ToString(F), s.MemorySamples.ToString(F), Num(s.NearEnd), Num(s.Baseline),
                s.Restarts.ToString(F), s.Gaps.ToString(F), s.Unseen.ToString(F)
            });
        }
        private static long? NLong(string s) { return s.Length == 0 ? (long?)null : Int64.Parse(s, F); }
        private static string Unpack(string s, int size)
        {
            string result = Encoding.UTF8.GetString(Convert.FromBase64String(s));
            if (result.Length > size || result.Any(Char.IsControl)) throw new FormatException();
            return result;
        }
        private static WatchSegment Decode(string text)
        {
            string[] s = text.Split('\t');
            if (s.Length != 21 || s[0] != "1" || s[1].Length != 44) return null;
            try
            {
                var m = new WatchSegment
                {
                    Key = s[1], App = Unpack(s[2], 260), Name = Unpack(s[3], 36),
                    StartUtc = new DateTime(Int64.Parse(s[4], F), DateTimeKind.Utc), EndUtc = new DateTime(Int64.Parse(s[5], F), DateTimeKind.Utc),
                    Memory = (WatchMemoryMetric)Int32.Parse(s[6], F), Logical = Int32.Parse(s[7], F), Duration = Double.Parse(s[8], F),
                    Covered = Double.Parse(s[9], F), CpuSeconds = s[10].Length == 0 ? (double?)null : Double.Parse(s[10], F),
                    Peak = NLong(s[11]), After = NLong(s[12]), AfterText = Unpack(s[13], 160), Samples = Int32.Parse(s[14], F),
                    MemorySamples = Int32.Parse(s[15], F), NearEnd = NLong(s[16]), Baseline = NLong(s[17]),
                    Restarts = Int32.Parse(s[18], F), Gaps = Int32.Parse(s[19], F), Unseen = Int32.Parse(s[20], F)
                };
                return (m.Memory == WatchMemoryMetric.Resident || m.Memory == WatchMemoryMetric.Commit) &&
                    m.EndUtc > m.StartUtc && m.Logical > 0 && m.Logical <= 8192 && m.Duration > 0 && m.Duration <= 1000 &&
                    m.Covered >= 0 && m.Covered <= m.Duration + .1 &&
                    (!m.CpuSeconds.HasValue || (m.CpuSeconds.Value >= 0 && m.CpuSeconds.Value <= m.Duration * m.Logical + .1)) &&
                    m.Samples >= 0 && m.MemorySamples >= 0 && m.Restarts >= 0 && m.Gaps >= 0 && m.Unseen >= 0 &&
                    (!m.Peak.HasValue || m.Peak >= 0) && (!m.After.HasValue || m.After >= 0) ? m : null;
            }
            catch (FormatException) { return null; }
            catch (OverflowException) { return null; }
            catch (ArgumentOutOfRangeException) { return null; }
        }
    }
}
