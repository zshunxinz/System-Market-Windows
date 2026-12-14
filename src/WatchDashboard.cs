using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;

namespace SystemMarket
{
    // 看板与测试共用同一口径；没有数据的桶不会用相邻值填充。
    internal sealed class RecentCpuTimeline
    {
        public const int Seconds = 300;
        public const int Slots = 100;
        public readonly Snapshot[] Peaks = new Snapshot[Slots];
        public readonly long Start, End;
        public RecentCpuTimeline(Snapshot[] samples)
        {
            End = samples.Length == 0 ? 0 : samples[samples.Length - 1].Tick;
            Start = End - Seconds * Stopwatch.Frequency;
            foreach (var sample in samples)
            {
                if (!sample.Cpu.HasValue || sample.Tick < Start || sample.Tick > End) continue;
                int slot = Slot((sample.Tick - Start) / (double)(End - Start));
                if (Peaks[slot] == null || sample.Cpu.Value > Peaks[slot].Cpu.Value) Peaks[slot] = sample;
            }
        }
        public static int Slot(double position)
        { return Math.Max(0, Math.Min(Slots - 1, (int)Math.Floor(position * Slots))); }
        public Snapshot At(double position) { return Peaks[Slot(position)]; }
    }

    internal enum WatchMemoryMetric { Resident, Commit }

    internal static class WatchTrend
    {
        public const int Seconds = 300;
        public static AppSample[] Recent(AppSample[] data)
        {
            if (data.Length == 0) return data;
            long min = data[data.Length - 1].Tick - Seconds * Stopwatch.Frequency;
            return data.Where(x => x.Tick >= min).ToArray();
        }
        public static AppSample At(AppSample[] recent, double fraction)
        {
            if (recent.Length == 0 || fraction < 0 || fraction > 1) return null;
            long seek = recent[recent.Length - 1].Tick - (long)((1 - fraction) * Seconds * Stopwatch.Frequency);
            AppSample best = null;
            long distance = (long)(Stopwatch.Frequency * 1.7);
            foreach (var p in recent)
            {
                long away = Math.Abs(p.Tick - seek);
                if (away <= distance && (best == null || away < distance)) { best = p; distance = away; }
            }
            return best;
        }
        // 优先驻留。偶尔读失败时保留驻留图的缺口，不拿另一种口径补线。
        public static WatchMemoryMetric ChooseMemory(AppSample[] recent)
        {
            return !recent.Any(s => s.PrivateResident.HasValue) && recent.Any(s => s.PrivateCommit.HasValue)
                ? WatchMemoryMetric.Commit : WatchMemoryMetric.Resident;
        }
        public static double? Memory(AppSample p, WatchMemoryMetric metric)
        { return metric == WatchMemoryMetric.Commit ? p.PrivateCommit : p.PrivateResident; }
        public static bool Join(AppSample a, AppSample b)
        {
            return a != null && b != null && !b.Discontinuity && a.Run == b.Run &&
                b.Tick > a.Tick && b.Tick - a.Tick <= Stopwatch.Frequency * 7 / 2;
        }
        public static string Caption(WatchMemoryMetric metric) { return metric == WatchMemoryMetric.Commit ? "私有提交" : "私有驻留"; }
    }

    // 紧凑屏幕先保住主图；钉住应用时用独立的窄列/下方，不覆盖图表或图标。
    internal sealed class WallWatchLayout
    {
        public readonly Rectangle Main, Rank, Watch;
        private WallWatchLayout(Rectangle main, Rectangle rank, Rectangle watch) { Main = main; Rank = rank; Watch = watch; }
        public static WallWatchLayout Place(Rectangle area, bool allowRank, bool pinned)
        {
            const int gap = 12;
            if (area.Height < 110 || area.Width < 320) return new WallWatchLayout(Rectangle.Empty, Rectangle.Empty, Rectangle.Empty);
            if (!pinned)
            {
                int w = allowRank ? (int)(area.Width * .64) : area.Width;
                return new WallWatchLayout(new Rectangle(area.X, area.Y, w, area.Height),
                    allowRank ? new Rectangle(area.X + w + gap, area.Y, area.Width - w - gap, area.Height) : Rectangle.Empty, Rectangle.Empty);
            }
            if (allowRank && area.Height >= 318)
            {
                int w = (int)(area.Width * .64), side = area.Width - w - gap, x = area.X + w + gap;
                return new WallWatchLayout(new Rectangle(area.X, area.Y, w, area.Height),
                    new Rectangle(x, area.Y, side, 168), new Rectangle(x, area.Y + 168 + gap, side, area.Height - 168 - gap));
            }
            if (allowRank && area.Width >= 1110 && area.Height >= 146)
            {
                int side = (area.Width - gap * 2) / 4, w = area.Width - side * 2 - gap * 2;
                return new WallWatchLayout(new Rectangle(area.X, area.Y, w, area.Height),
                    new Rectangle(area.X + w + gap, area.Y, side, area.Height),
                    new Rectangle(area.Right - side, area.Y, side, area.Height));
            }
            if (area.Height >= 280)
            {
                int h = area.Height - 144 - gap;
                var top = Place(new Rectangle(area.X, area.Y, area.Width, h), allowRank, false);
                return new WallWatchLayout(top.Main, top.Rank, new Rectangle(area.X, area.Y + h + gap, area.Width, 144));
            }
            if (area.Width >= 550 && area.Height >= 132)
            {
                int w = area.Width - 228 - gap;
                return new WallWatchLayout(new Rectangle(area.X, area.Y, w, area.Height), Rectangle.Empty,
                    new Rectangle(area.Right - 228, area.Y, 228, area.Height));
            }
            return Place(area, allowRank, false);
        }
    }
}
