using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace SystemMarket
{
    internal enum ThermalKind { CpuPackage, CpuDie, CpuCombined, CpuControl, GpuCore, GpuHotspot, GpuMain, SystemZone }
    internal enum ThermalStatus { Off, NoFolder, Waiting, Ready, NoSensors, Stale, Unavailable, Paused, Reading }

    internal sealed class ThermalReading
    {
        public readonly string Id, Device, Sensor, DeviceTitle;
        public readonly double? Celsius;
        public readonly ThermalKind Kind;
        public ThermalReading(string id, string device, string sensor, ThermalKind kind, double? value, string title = null)
        { Id = id; Device = device; Sensor = sensor; Kind = kind; Celsius = value; DeviceTitle = title; }
        public string Display(bool compact)
        {
            if (Kind == ThermalKind.SystemZone) return compact ? "系统温区" : DeviceTitle;
            return (DeviceTitle ?? ThermalCsv.DeviceName(Device)) + " " + Label;
        }
        public bool IsCpu { get { return Kind <= ThermalKind.CpuControl; } }
        public string Label
        {
            get
            {
                switch (Kind)
                {
                    case ThermalKind.CpuPackage: return "封装";
                    case ThermalKind.CpuDie: return "Tdie";
                    case ThermalKind.CpuCombined: return "Tctl/Tdie";
                    case ThermalKind.CpuControl: return "Tctl";
                    case ThermalKind.GpuCore: return "核心";
                    case ThermalKind.GpuMain: return "主温度";
                    case ThermalKind.SystemZone: return "系统温区";
                    default: return "热点";
                }
            }
        }
        public static string Number(double? n)
        { return n.HasValue ? n.Value.ToString("0.#", CultureInfo.InvariantCulture) + " °C" : "—"; }
    }

    internal sealed class ThermalFrame
    {
        public readonly ThermalStatus Status;
        public readonly DateTime Utc;
        public readonly ThermalReading[] Readings;
        public ThermalFrame(ThermalStatus status, DateTime utc, ThermalReading[] readings)
        { Status = status; Utc = utc; Readings = readings; }
        public static ThermalFrame Empty(ThermalStatus kind) { return new ThermalFrame(kind, DateTime.MinValue, new ThermalReading[0]); }
        public const int FreshSeconds = 45;
        public static bool Fresh(DateTime sample, DateTime now, DateTime after)
        { return sample > after && sample <= now.AddSeconds(5) && sample >= now.AddSeconds(-FreshSeconds); }

        // 桌面最多三项，优先 CPU，再按稳定设备身份列出显卡。热点不冒充核心。
        public ThermalReading[] Highlights()
        {
            if (Status != ThermalStatus.Ready) return new ThermalReading[0];
            var valid = Readings.Where(x => x.Celsius.HasValue).ToArray();
            return valid.Where(x => x.IsCpu).Take(1).Concat(valid.Where(x => !x.IsCpu && x.Kind != ThermalKind.SystemZone)
                .GroupBy(x => x.Device).Select(g => g.OrderBy(x => x.Kind).First()).Take(2))
                .Concat(valid.Where(x => x.Kind == ThermalKind.SystemZone).Take(1)).Take(3).ToArray();
        }
    }

    // 读取 LibreHardwareMonitor 已生成的本地 CSV。不会启动源程序、碰显卡驱动、打开端口或改写文件。
    internal static class ThermalCsv
    {
        private const string Prefix = "LibreHardwareMonitorLog-";
        private const int HeaderLimit = 65536, TailLimit = 32768;
        private static readonly CultureInfo Format = CultureInfo.InvariantCulture;

        public static string LocalFolder(string folder)
        {
            if (String.IsNullOrWhiteSpace(folder) || folder.Length > 500) return "";
            try
            {
                string full = Path.GetFullPath(folder);
                if (full.StartsWith(@"\\", StringComparison.Ordinal)) return "";
                string root = Path.GetPathRoot(full);
                if (root == null || root.Length != 3 || root[1] != ':') return "";
                var type = new DriveInfo(root).DriveType;
                if (type != DriveType.Fixed && type != DriveType.Removable) return "";
                return full;
            }
            catch (Exception e)
            { if (e is ArgumentException || e is IOException || e is UnauthorizedAccessException || e is System.Security.SecurityException || e is NotSupportedException) return ""; throw; }
        }

        private sealed class Column
        {
            public int Index;
            public string Id, Device, Sensor;
            public ThermalKind Kind;
        }

        // 记录是原工具的 2 行表头与 UTC 可还原的本地时间。只解析白名单温度列。
        private static Column[] Schema(string idRow, string titleRow)
        {
            var ids = Split(idRow); var titles = Split(titleRow);
            if (ids == null || titles == null || ids.Length != titles.Length || ids.Length < 2 ||
                ids[0].TrimStart('\uFEFF').Length != 0 || !String.Equals(titles[0], "Time", StringComparison.OrdinalIgnoreCase)) return null;
            var found = new List<Column>();
            for (int i = 1; i < ids.Length; i++)
            {
                string id = ids[i].Trim().ToLowerInvariant();
                var parts = id.Split('/');
                if (parts.Length != 5 || parts[0].Length != 0 || parts[3] != "temperature" ||
                    parts[2].Length == 0 || parts[2].Length > 240 || parts[4].Length == 0 ||
                    parts[4].Length > 5 || !parts[4].All(c => c >= '0' && c <= '9')) continue;
                string raw = titles[i].Trim();
                string key = raw.ToLowerInvariant(); ThermalKind kind;
                bool cpu = parts[1] == "intelcpu" || parts[1] == "amdcpu";
                if (cpu)
                {
                    if (key == "cpu package") kind = ThermalKind.CpuPackage;
                    else if (key == "core (tdie)" || key == "cpu (tdie)") kind = ThermalKind.CpuDie;
                    else if (key == "core (tctl/tdie)" || key == "cpu (tctl/tdie)") kind = ThermalKind.CpuCombined;
                    else if (key == "core (tctl)" || key == "cpu (tctl)") kind = ThermalKind.CpuControl;
                    else continue;
                }
                else
                {
                    if (!GpuType(parts[1])) continue;
                    if (key == "gpu core") kind = ThermalKind.GpuCore;
                    else if (key == "gpu hot spot" || key == "gpu hotspot" || key == "gpu junction") kind = ThermalKind.GpuHotspot;
                    else continue; // GPU 显存、整板、单点、主板探头和单核不冒充目标传感器。
                }
                string device = "/" + parts[1] + "/" + parts[2];
                found.Add(new Column { Index = i, Id = id, Device = device, Sensor = raw, Kind = kind });
            }
            return found.GroupBy(x => x.Device).OrderBy(g => g.Key, StringComparer.Ordinal).SelectMany(g =>
                g.First().Kind <= ThermalKind.CpuControl ? g.OrderBy(x => x.Kind).ThenBy(x => x.Id, StringComparer.Ordinal).Take(1) :
                g.GroupBy(x => x.Kind).OrderBy(k => k.Key).Select(k => k.OrderBy(x => x.Id, StringComparer.Ordinal).First()))
                .Take(24).ToArray();
        }

        private static bool GpuType(string s)
        { return s == "gpu-nvidia" || s == "gpu-amd" || s == "gpu-intel" || s == "gpu-intel-integrated" || s == "gpu-intel-discrete"; }

        public static string DeviceName(string id)
        {
            string[] p = id.Split('/');
            if (p.Length != 3) return "设备";
            bool cpu = p[1] == "intelcpu" || p[1] == "amdcpu";
            string vendor = p[1] == "gpu-nvidia" ? "NVIDIA" : p[1] == "gpu-amd" ? "AMD" :
                p[1] == "gpu-intel-integrated" ? "Intel 核显" : p[1] == "gpu-intel-discrete" ? "Intel 独显" : "Intel GPU";
            int index;
            string number = Int32.TryParse(p[2], NumberStyles.None, Format, out index) && index >= 0 && index < 100 ? " #" + (index + 1) : "";
            return cpu ? "CPU" + (number == " #1" ? "" : number) : vendor + number;
        }

        // 普通 CSV 双引号/逗号；单行数值只认源使用的不依赖地区格式。超界和零哨兵留空。
        internal static string[] Split(string row)
        {
            if (row == null || row.Length > HeaderLimit) return null;
            var cells = new List<string>(); var current = new StringBuilder();
            bool quoted = false, closed = false;
            for (int i = 0; i < row.Length; i++)
            {
                char c = row[i];
                if (quoted && c == '"' && i + 1 < row.Length && row[i + 1] == '"') { current.Append('"'); i++; }
                else if (quoted && c == '"') { quoted = false; closed = true; }
                else if (quoted) current.Append(c);
                else if (c == ',') { cells.Add(current.ToString()); current.Clear(); closed = false; }
                else if (c == '"' && current.Length == 0 && !closed) quoted = true;
                else if (closed || c == '"') return null;
                else current.Append(c);
                if (cells.Count > 4096) return null;
            }
            if (quoted) return null;
            cells.Add(current.ToString());
            return cells.ToArray();
        }
        private static double? Degrees(string s)
        {
            double x;
            return Double.TryParse(s, NumberStyles.Float, Format, out x) && !Double.IsNaN(x) && !Double.IsInfinity(x) &&
                x >= -40 && x <= 150 && x != 0 ? (double?)x : null;
        }
        private static DateTime? AsUtc(string s, TimeZoneInfo zone, DateTime lastWrite)
        {
            DateTime t;
            if (!DateTime.TryParseExact(s, new[] { "G", "M/d/yyyy H:mm:ss", "yyyy-MM-dd HH:mm:ss" }, Format, DateTimeStyles.AllowWhiteSpaces, out t))
                return null;
            t = DateTime.SpecifyKind(t, DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(t)) return null;
            if (zone.IsAmbiguousTime(t))
                return zone.GetAmbiguousTimeOffsets(t).Select(offset => new DateTimeOffset(t, offset).UtcDateTime)
                    .OrderBy(guess => (guess - lastWrite).Duration()).First();
            return TimeZoneInfo.ConvertTimeToUtc(t, zone);
        }

        internal static ThermalFrame Parse(string head, string tail, bool headAndTailOverlap, DateTime now, DateTime after,
            DateTime modifiedUtc, TimeZoneInfo zone)
        {
            string[] header = head.Split('\n');
            if (header.Length < 3) return ThermalFrame.Empty(ThermalStatus.Waiting);
            var ids = Split(header[0].TrimEnd('\r'));
            var columns = Schema(header[0].TrimEnd('\r'), header[1].TrimEnd('\r'));
            if (ids == null || columns == null) return ThermalFrame.Empty(ThermalStatus.Unavailable);
            // 文件可能仍在追加：最后一个没有换行的片段不属于已完成的数据行。
            string[] rows = tail.Split('\n');
            int first = headAndTailOverlap ? 2 : 1;
            for (int i = rows.Length - 2; i >= first && i >= rows.Length - 14; i--)
            {
                var cells = Split(rows[i].TrimEnd('\r'));
                if (cells == null || cells.Length != ids.Length) continue;
                var utc = AsUtc(cells[0], zone, modifiedUtc);
                if (!utc.HasValue) continue;
                if (!ThermalFrame.Fresh(utc.Value, now, after)) return ThermalFrame.Empty(ThermalStatus.Stale);
                var values = columns.Select(col => new ThermalReading(col.Id, col.Device, col.Sensor, col.Kind, Degrees(cells[col.Index]))).ToArray();
                return new ThermalFrame(values.Any(x => x.Celsius.HasValue) ? ThermalStatus.Ready : ThermalStatus.NoSensors, utc.Value, values);
            }
            return ThermalFrame.Empty(ThermalStatus.Waiting);
        }

        private static string Part(FileStream stream, long offset, int requested)
        {
            stream.Seek(offset, SeekOrigin.Begin);
            var buf = new byte[requested];
            int bytes = 0, block;
            while (bytes < buf.Length && (block = stream.Read(buf, bytes, buf.Length - bytes)) > 0) bytes += block;
            return Encoding.UTF8.GetString(buf, 0, bytes);
        }

        internal static ThermalFrame ReadFile(string name, DateTime now, DateTime after, DateTime modifiedUtc, TimeZoneInfo zone)
        {
            using (var file = new FileStream(name, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long size = file.Length;
                string head = Part(file, 0, (int)Math.Min(size, HeaderLimit));
                long offset = Math.Max(0, size - TailLimit);
                string tail = offset == 0 ? head : Part(file, offset, (int)(size - offset));
                return Parse(head, tail, offset == 0, now, after, modifiedUtc, zone);
            }
        }

        private static bool FileMatches(string name, string day)
        {
            string prefix = Prefix + day, leaf = Path.GetFileNameWithoutExtension(name);
            if (leaf == prefix) return true;
            if (!leaf.StartsWith(prefix + "-", StringComparison.Ordinal)) return false;
            string serial = leaf.Substring(prefix.Length + 1);
            return serial.Length >= 1 && serial.Length <= 8 && serial.All(c => c >= '0' && c <= '9');
        }

        // 仅选择的目录、当天及前日、有限数量和有限字节。支持 Daily/Per Session 两种轮转。
        internal static ThermalFrame ReadFolder(string folder, DateTime now, DateTime after, TimeZoneInfo zone)
        {
            try
            {
                if (!Directory.Exists(folder)) return ThermalFrame.Empty(ThermalStatus.NoFolder);
                DateTime local = TimeZoneInfo.ConvertTimeFromUtc(now, zone);
                // Daily is the normal path: open a known filename directly, not enumerate a busy folder.
                for (int day = 0; day < 2; day++)
                {
                    var direct = new FileInfo(Path.Combine(folder, Prefix + local.AddDays(-day).ToString("yyyy-MM-dd", Format) + ".csv"));
                    if (!direct.Exists || (direct.Attributes & FileAttributes.ReparsePoint) != 0 ||
                        direct.LastWriteTimeUtc < now.AddSeconds(-ThermalFrame.FreshSeconds)) continue;
                    var confirmed = ReadFile(direct.FullName, now, after, direct.LastWriteTimeUtc, zone);
                    if (confirmed.Status == ThermalStatus.Ready && confirmed.Utc >= now.AddSeconds(-16)) return confirmed;
                }
                var names = new List<Tuple<string, DateTime>>();
                for (int day = 0; day < 2; day++)
                {
                    string date = local.AddDays(-day).ToString("yyyy-MM-dd", Format);
                    foreach (string path in Directory.EnumerateFiles(folder, Prefix + date + "*.csv", SearchOption.TopDirectoryOnly).Take(8192))
                    {
                        if (!FileMatches(path, date)) continue;
                        var info = new FileInfo(path);
                        if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        names.Add(Tuple.Create(path, info.LastWriteTimeUtc));
                    }
                }
                var latest = names.OrderByDescending(x => x.Item2).ThenByDescending(x => x.Item1.Length).Take(3).ToArray();
                if (latest.Length == 0) return ThermalFrame.Empty(ThermalStatus.Waiting);
                ThermalFrame result = ThermalFrame.Empty(ThermalStatus.Waiting);
                foreach (var item in latest)
                {
                    if (item.Item2 < now.AddSeconds(-ThermalFrame.FreshSeconds)) return result.Utc > DateTime.MinValue ? result : ThermalFrame.Empty(ThermalStatus.Stale);
                    var frame = ReadFile(item.Item1, now, after, item.Item2, zone);
                    if (frame.Utc > result.Utc) result = frame;
                    else if (result.Utc == DateTime.MinValue && frame.Status != ThermalStatus.Waiting) result = frame;
                }
                return result;
            }
            catch (Exception e)
            {
                if (e is IOException || e is UnauthorizedAccessException || e is System.Security.SecurityException || e is ArgumentException || e is NotSupportedException)
                    return ThermalFrame.Empty(ThermalStatus.Unavailable);
                throw;
            }
        }
    }

    internal sealed class TemperatureFeed
    {
        private readonly object gate = new object();
        private readonly Func<string, DateTime, DateTime, TimeZoneInfo, ThermalFrame> read;
        private readonly ThermalHistory history = new ThermalHistory();
        private ThermalFrame latest = ThermalFrame.Empty(ThermalStatus.Off);
        private bool inflight, enabled, paused, disposed;
        private int generation;
        private string folder = "";
        private long next;
        private DateTime nextAfter = DateTime.MinValue;
        public TemperatureFeed(Func<string, DateTime, DateTime, TimeZoneInfo, ThermalFrame> reader = null)
        { read = reader ?? ThermalCsv.ReadFolder; }

        public void Configure(bool on, string path)
        {
            lock (gate)
            {
                if (enabled == on && String.Equals(folder, path, StringComparison.OrdinalIgnoreCase)) return;
                enabled = on; folder = path ?? ""; generation++; next = 0; history.Clear(); nextAfter = DateTime.MinValue;
                latest = ThermalFrame.Empty(!enabled ? ThermalStatus.Off : folder.Length == 0 ? ThermalStatus.NoFolder :
                    paused ? ThermalStatus.Paused : ThermalStatus.Waiting);
            }
        }

        public void Poll(long tick, DateTime now, bool pause, bool quiet)
        {
            int capture; string source; DateTime after;
            lock (gate)
            {
                if (disposed || !enabled || folder.Length == 0) return;
                if (pause != paused)
                {
                    paused = pause; generation++; next = 0; nextAfter = now;
                    history.Gap(now);
                    latest = ThermalFrame.Empty(paused ? ThermalStatus.Paused : ThermalStatus.Waiting);
                }
                if (paused || inflight || tick < next) return;
                inflight = true; capture = generation; source = folder; after = nextAfter;
                next = tick + (quiet ? 30 : 10) * Stopwatch.Frequency;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                ThermalFrame value = null;
                try { value = read(source, DateTime.UtcNow, after, TimeZoneInfo.Local); }
                catch (Exception e)
                {
                    DiagnosticsLog.Write("temperature", e.GetType().Name);
                    value = ThermalFrame.Empty(ThermalStatus.Unavailable);
                }
                finally
                {
                    lock (gate)
                    {
                        inflight = false;
                        if (!disposed && capture == generation && value != null)
                        {
                            if (latest.Status != value.Status || value.Utc != latest.Utc)
                            {
                                latest = value;
                                history.Observe(value, DateTime.UtcNow);
                            }
                        }
                    }
                }
            });
        }

        public ThermalFrame Latest(DateTime now)
        {
            lock (gate)
            {
                if (latest.Utc != DateTime.MinValue && !ThermalFrame.Fresh(latest.Utc, now, nextAfter))
                { latest = ThermalFrame.Empty(ThermalStatus.Stale); }
                return latest;
            }
        }
        public ThermalFrame[] History() { lock (gate) return history.Copy(); }
        public void MarkDiscontinuity(DateTime now)
        {
            lock (gate)
            {
                if (!enabled || disposed || folder.Length == 0) return;
                generation++; nextAfter = now; next = 0;
                history.Gap(now);
                latest = ThermalFrame.Empty(paused ? ThermalStatus.Paused : ThermalStatus.Waiting);
            }
        }
        public void Stop() { lock (gate) { disposed = true; generation++; history.Clear(); } }
    }
}
