using System;
using System.Collections.Generic;
using System.Linq;

namespace SystemMarket
{
    // 线程同步由调用者提供。本缓存仅驻留内存；每个失败/暂停段显式记录一个空样本。
    internal sealed class ThermalHistory
    {
        public const int Minutes = 15;
        private readonly Queue<ThermalFrame> rows = new Queue<ThermalFrame>();
        private ThermalFrame last;
        public void Clear() { rows.Clear(); last = null; }
        public ThermalFrame[] Copy() { return rows.ToArray(); }

        public void Observe(ThermalFrame frame, DateTime now)
        {
            if (frame == null || frame.Status == ThermalStatus.Reading) return;
            bool reading = frame.Status == ThermalStatus.Ready;
            if (last != null)
            {
                if (reading && last.Status == ThermalStatus.Ready && last.Utc == frame.Utc) return;
                if (!reading && last.Status != ThermalStatus.Ready) return;
            }
            var row = reading ? frame : new ThermalFrame(frame.Status, now, new ThermalReading[0]);
            if (last != null && row.Utc < last.Utc)
            {
                // 一个外部 CSV 还没有产出更新行时不倒退；真正的系统回拨清空旧时间线。
                if (last.Utc <= now && last.Utc - row.Utc < TimeSpan.FromMinutes(1)) return;
                Clear();
            }
            if (last == null || row.Utc > last.Utc) { rows.Enqueue(row); last = row; }
            while (rows.Count > 185 || (rows.Count > 0 && rows.Peek().Utc < now.AddMinutes(-Minutes))) rows.Dequeue();
        }

        public void Gap(DateTime now) { Observe(ThermalFrame.Empty(ThermalStatus.Paused), now); }
    }

    internal static class ThermalCadence
    {
        public static int IntervalSeconds(bool continuous, bool foreground, bool legacyForeground, bool powerPaused, bool noSensors)
        {
            if (powerPaused || !(continuous || (foreground && legacyForeground))) return 0;
            if (noSensors && !foreground) return 60;
            if (!foreground) return 30;
            return continuous ? 10 : 15;
        }
    }

    internal sealed class ThermalTrack
    {
        public readonly ThermalReading Sensor;
        public readonly double?[] Values;
        public ThermalTrack(ThermalReading sensor, double?[] values) { Sensor = sensor; Values = values; }
        public double? Low { get { return Values.Where(x => x.HasValue).DefaultIfEmpty().Min(); } }
        public double? High { get { return Values.Where(x => x.HasValue).DefaultIfEmpty().Max(); } }
    }

    internal sealed class ThermalTrend
    {
        public readonly DateTime Start, End;
        public readonly DateTime[] Times;
        public readonly ThermalTrack[] Tracks;
        public readonly double Low, High;
        public ThermalTrend(ThermalFrame[] history, DateTime now, int minutes, ThermalReading[] fixedSensors = null)
        {
            End = now; Start = now.AddMinutes(-Math.Max(1, Math.Min(15, minutes)));
            var window = history.Where(x => x != null && x.Utc >= Start && x.Utc <= End).OrderBy(x => x.Utc).ToArray();
            Times = window.Select(x => x.Utc).ToArray();
            var available = window.Reverse().SelectMany(x => x.Readings).Where(x => x.Celsius.HasValue)
                .GroupBy(x => x.Id, StringComparer.Ordinal).Select(g => g.First()).ToArray();
            var selected = fixedSensors ?? available.Where(x => x.IsCpu).Take(1)
                .Concat(available.Where(x => x.Kind != ThermalKind.SystemZone && !x.IsCpu)
                    .GroupBy(x => x.Device, StringComparer.Ordinal).Select(g => g.OrderBy(a => a.Kind).First())
                    .OrderBy(x => x.Device, StringComparer.Ordinal).Take(2))
                .Concat(available.Where(x => x.Kind == ThermalKind.SystemZone).Take(1)).ToArray();
            Tracks = selected.Select(s => new ThermalTrack(s, window.Select(x =>
            {
                if (x.Status != ThermalStatus.Ready) return (double?)null;
                var measured = x.Readings.FirstOrDefault(p => String.Equals(p.Id, s.Id, StringComparison.Ordinal) && p.Kind == s.Kind);
                return measured == null ? (double?)null : measured.Celsius;
            }).ToArray())).ToArray();
            var values = Tracks.SelectMany(x => x.Values).Where(x => x.HasValue).Select(x => x.Value).ToArray();
            Low = values.Length == 0 ? 20 : Math.Floor((values.Min() - 4) / 10) * 10;
            High = values.Length == 0 ? 80 : Math.Max(Low + 20, Math.Ceiling((values.Max() + 4) / 10) * 10);
        }

        // 虽然相同日期时间轴共用摄氏度，绝不跨采样缺口/省电段连接。
        public bool Join(ThermalTrack track, int a, int b)
        {
            if (a < 0 || b != a + 1 || b >= Times.Length || !track.Values[a].HasValue || !track.Values[b].HasValue) return false;
            double seconds = (Times[b] - Times[a]).TotalSeconds;
            return seconds > 0 && seconds <= 48;
        }
    }
}
