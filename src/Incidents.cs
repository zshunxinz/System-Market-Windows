using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace SystemMarket
{
    internal struct ProcKey : IEquatable<ProcKey>
    {
        private readonly int pid;
        private readonly long started;
        public ProcKey(ProcessPoint p) { pid = p.Pid; started = p.StartFileTime; }
        public bool Equals(ProcKey other) { return pid == other.pid && started == other.started; }
        public override bool Equals(object other) { return other is ProcKey && Equals((ProcKey)other); }
        public override int GetHashCode() { return unchecked(pid * 397 ^ started.GetHashCode()); }
    }

    internal sealed class IncidentPoint
    {
        public readonly int OffsetMs;
        public readonly DateTime Utc;
        public readonly double? Cpu, Ram, Disk, Network;
        public readonly ProcessPoint[] Observed;
        public IncidentPoint(int offsetMs, DateTime utc, double? cpu, double? ram, double? disk, double? network, ProcessPoint[] observed)
        {
            OffsetMs = offsetMs; Utc = utc; Cpu = cpu; Ram = ram; Disk = disk; Network = network;
            Observed = observed ?? new ProcessPoint[0];
        }
        public double? Value(ChartMetric kind)
        {
            switch (kind)
            {
                case ChartMetric.Memory: return Ram;
                case ChartMetric.Disk: return Disk;
                case ChartMetric.Network: return Network;
                default: return Cpu;
            }
        }
    }

    internal sealed class IncidentRecord
    {
        public readonly DateTime MarkUtc;
        public readonly bool Active, Partial;
        public readonly IncidentPoint[] Points;
        public readonly long Revision;
        public IncidentRecord(DateTime markUtc, bool active, bool partial, IncidentPoint[] points, long revision)
        { MarkUtc = markUtc; Active = active; Partial = partial; Points = points; Revision = revision; }
        public IncidentPoint Peak()
        {
            return Points.Where(p => p.Cpu.HasValue).OrderByDescending(p => p.Cpu.Value)
                .ThenBy(p => Math.Abs(p.OffsetMs)).FirstOrDefault();
        }
    }

    internal sealed class ComparedProcess
    {
        public readonly ProcessPoint AtPoint;
        public readonly double? Baseline;
        public ComparedProcess(ProcessPoint point, double? baseline) { AtPoint = point; Baseline = baseline; }
        public double? Increase { get { return Baseline.HasValue ? AtPoint.Percent - Baseline : null; } }
    }

    internal static class IncidentAnalysis
    {
        // Compare only process identities actually seen at the chosen time and at enough earlier samples.
        // An absent process isn't automatically zero; a top process can be busy and unchanged.
        public static ComparedProcess[] Compare(IncidentRecord record, IncidentPoint point, bool rankIncrease)
        {
            if (record == null || point == null) return new ComparedProcess[0];
            int end = Math.Min(-35000, point.OffsetMs - 5000);
            var before = record.Points.Where(x => x.OffsetMs <= end)
                .SelectMany(x => x.Observed).GroupBy(p => new ProcKey(p)).ToDictionary(g => g.Key, g => g.ToArray());
            var rows = new List<ComparedProcess>();
            foreach (var selected in point.Observed)
            {
                if (selected.Percent <= 0) continue;
                ProcessPoint[] observations;
                double? baseline = before.TryGetValue(new ProcKey(selected), out observations) && observations.Length >= 3
                    ? (double?)observations.Average(x => x.Percent) : null;
                rows.Add(new ComparedProcess(selected, baseline));
            }
            return (rankIncrease ? rows.OrderByDescending(r => r.Increase.HasValue).ThenByDescending(r => r.Increase)
                             .ThenByDescending(r => r.AtPoint.Percent)
                : rows.OrderByDescending(r => r.AtPoint.Percent)).ThenBy(r => r.AtPoint.Pid).Take(12).ToArray();
        }
    }

    internal sealed class IncidentBook
    {
        public const int BeforeMs = 60000, AfterMs = 30000, MaxProcessPerFrame = 96, MaxPoints = 125;
        private sealed class Frame
        {
            public readonly Snapshot Snapshot;
            public readonly ProcessPoint[] Measured;
            public Frame(Snapshot snapshot, ProcessPoint[] measured) { Snapshot = snapshot; Measured = measured; }
            public IncidentPoint ToPoint(long mark)
            {
                return new IncidentPoint(Ms(Snapshot.Tick - mark), Snapshot.Utc, Snapshot.Cpu,
                    Snapshot.Value(ChartMetric.Memory), Snapshot.Value(ChartMetric.Disk),
                    Snapshot.Value(ChartMetric.Network), Measured);
            }
        }
        private readonly Queue<Frame> ring = new Queue<Frame>();
        private readonly object gate = new object(), fileGate = new object();
        private readonly string path;
        private List<IncidentPoint> capturing;
        private DateTime markUtc;
        private long marker, revision;
        private IncidentRecord last;
        private bool keep;
        private bool dirty;
        private long retryAt;
        public IncidentBook(string path, bool keep)
        {
            this.path = path; this.keep = keep;
            if (keep && path != null) { last = IncidentFile.Load(path); if (last != null) revision = last.Revision; }
        }

        private static int Ms(long ticks) { return (int)(ticks * 1000.0 / Stopwatch.Frequency); }

        public void Publish(Snapshot snapshot, ProcessPoint[] rankedMeasured)
        {
            var frame = new Frame(snapshot, rankedMeasured.Take(MaxProcessPerFrame).ToArray());
            lock (gate)
            {
                ring.Enqueue(frame);
                while (ring.Count > MaxPoints || (ring.Count != 0 && snapshot.Tick - ring.Peek().Snapshot.Tick > 65 * Stopwatch.Frequency))
                    ring.Dequeue();
                if (capturing == null) return;
                long delta = snapshot.Tick - marker;
                // Capture() timestamps the start of an interval; a pre-mark reading
                // may finish publishing just after the user pressed the marker.
                if (delta >= -60 * Stopwatch.Frequency && delta <= 30 * Stopwatch.Frequency &&
                    capturing.Count < MaxPoints)
                {
                    capturing.Add(frame.ToPoint(marker)); revision++;
                }
                Advance(snapshot.Tick, false);
            }
        }

        public bool Mark(long now, DateTime utc)
        {
            lock (gate)
            {
                Advance(now, false);
                if (capturing != null) return false; // Rapid repeats do not move the original marker.
                marker = now; markUtc = utc;
                capturing = ring.Where(x => x.Snapshot.Tick <= now && now - x.Snapshot.Tick <= 60 * Stopwatch.Frequency)
                    .Select(x => x.ToPoint(now)).ToList();
                revision++;
                return true;
            }
        }

        public IncidentRecord Read(long now, bool finalizedOnly = false)
        {
            lock (gate)
            {
                Advance(now, false);
                return !finalizedOnly && capturing != null
                    ? new IncidentRecord(markUtc, true, true, capturing.ToArray(), revision)
                    : last;
            }
        }

        public void Complete(long now)
        { lock (gate) Advance(now, true); }

        private void Advance(long now, bool stop)
        {
            if (capturing == null) return;
            if (!stop && now - marker < 30 * Stopwatch.Frequency) return;
            bool endedEarly = now - marker < 30 * Stopwatch.Frequency;
            bool missingTail = !capturing.Any(p => p.OffsetMs >= AfterMs - 3500);
            last = new IncidentRecord(markUtc, false, endedEarly || missingTail, capturing.ToArray(), ++revision);
            capturing = null;
            dirty = keep;
        }

        public bool SetKeep(bool value)
        {
            // Serialize writes with the delete triggered by the explicit opt-out action.
            lock (fileGate)
            {
                lock (gate) { keep = value; dirty = value && last != null; }
                if (!keep && path != null)
                {
                    try { if (File.Exists(path)) File.Delete(path); }
                    catch (IOException) { return false; }
                    catch (UnauthorizedAccessException) { return false; }
                }
                return true;
            }
        }

        public void Flush()
        {
            if (path == null) return;
            lock (fileGate)
            {
                IncidentRecord record;
                lock (gate)
                {
                    if (!keep || !dirty || last == null || Stopwatch.GetTimestamp() < retryAt) return;
                    record = last;
                    dirty = false;
                }
                if (!IncidentFile.Save(path, record))
                { lock (gate) { dirty = keep; retryAt = Stopwatch.GetTimestamp() + 20 * Stopwatch.Frequency; } }
                else { lock (gate) retryAt = 0; }
            }
        }
    }

    // Optional local file, overwrites only the last record. No paths, arguments,
    // network addresses, titles or other process details are recorded.
    internal static class IncidentFile
    {
        private const int Magic = 0x35494D53;
        private const int PersistedMaxProcesses = 24;
        private const int MaxBytes = 640 * 1024;

        internal static bool Save(string path, IncidentRecord record)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string temp = path + ".tmp";
                var keys = new HashSet<ProcKey>(record.Points.SelectMany(x => x.Observed)
                    .Where(p => p.Percent > 0).GroupBy(p => new ProcKey(p))
                    .OrderByDescending(g => g.Max(p => p.Percent)).ThenBy(g => g.First().Pid)
                    .Take(PersistedMaxProcesses).Select(g => g.Key));
                using (var file = new BinaryWriter(File.Open(temp, FileMode.Create, FileAccess.Write, FileShare.None)))
                {
                    file.Write(Magic);
                    file.Write(record.MarkUtc.Ticks); file.Write(record.Partial);
                    var points = record.Points.Take(IncidentBook.MaxPoints).ToArray();
                    file.Write(points.Length);
                    foreach (var point in points)
                    {
                        file.Write(point.OffsetMs); file.Write(point.Utc.Ticks);
                        WriteValue(file, point.Cpu); WriteValue(file, point.Ram);
                        WriteValue(file, point.Disk); WriteValue(file, point.Network);
                        var observed = point.Observed.Where(p => keys.Contains(new ProcKey(p))).Take(PersistedMaxProcesses).ToArray();
                        file.Write(observed.Length);
                        foreach (var p in observed)
                        {
                            file.Write(p.Pid); file.Write(p.StartFileTime); file.Write(p.Percent);
                            string name = (p.Name ?? "").Replace('\\', '/').Split('/').Last();
                            var safe = new String(name.Where(c => !Char.IsControl(c)).Take(52).ToArray());
                            byte[] utf = Encoding.UTF8.GetBytes(safe);
                            file.Write((byte)utf.Length); file.Write(utf);
                        }
                    }
                }
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal static IncidentRecord Load(string path)
        {
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length > MaxBytes) return null;
                using (var file = new BinaryReader(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read)))
                {
                    if (file.ReadInt32() != Magic) return null;
                    var utc = ReadTime(file);
                    bool partial = file.ReadBoolean();
                    int count = file.ReadInt32();
                    if (count < 0 || count > IncidentBook.MaxPoints) return null;
                    var points = new List<IncidentPoint>(count);
                    int lastOffset = -IncidentBook.BeforeMs - 1;
                    for (int i = 0; i < count; i++)
                    {
                        int offset = file.ReadInt32();
                        if (offset < -IncidentBook.BeforeMs || offset > IncidentBook.AfterMs || offset < lastOffset) return null;
                        lastOffset = offset;
                        var when = ReadTime(file);
                        var cpu = ReadValue(file, 100); var ram = ReadValue(file, 100);
                        var disk = ReadValue(file, 1e15); var net = ReadValue(file, 1e15);
                        int n = file.ReadInt32();
                        if (n < 0 || n > PersistedMaxProcesses) return null;
                        var observed = new ProcessPoint[n];
                        for (int j = 0; j < n; j++)
                        {
                            int pid = file.ReadInt32(); long started = file.ReadInt64(); double percent = file.ReadDouble();
                            int len = file.ReadByte();
                            if (pid <= 0 || started <= 0 || started > 2650467743999999999L || !Valid(percent, 100) || len > 208) return null;
                            byte[] b = file.ReadBytes(len);
                            if (b.Length != len) return null;
                            var name = Encoding.UTF8.GetString(b);
                            if (name.Contains("/") || name.Contains("\\") || name.Any(Char.IsControl)) return null;
                            observed[j] = new ProcessPoint(pid, started, name, percent);
                        }
                        points.Add(new IncidentPoint(offset, when, cpu, ram, disk, net, observed));
                    }
                    if (file.BaseStream.Position != file.BaseStream.Length) return null;
                    return new IncidentRecord(utc, false, partial, points.ToArray(), 1);
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
        }

        private static DateTime ReadTime(BinaryReader input)
        {
            long ticks = input.ReadInt64();
            if (ticks < new DateTime(2000, 1, 1).Ticks || ticks > new DateTime(2200, 1, 1).Ticks)
                throw new ArgumentOutOfRangeException("ticks");
            return new DateTime(ticks, DateTimeKind.Utc);
        }
        private static bool Valid(double val, double max)
        { return !Double.IsNaN(val) && !Double.IsInfinity(val) && val >= 0 && val <= max; }
        private static void WriteValue(BinaryWriter f, double? d)
        { f.Write(d.HasValue); if (d.HasValue) f.Write(d.Value); }
        private static double? ReadValue(BinaryReader f, double max)
        {
            if (!f.ReadBoolean()) return null;
            var x = f.ReadDouble();
            if (!Valid(x, max)) throw new ArgumentOutOfRangeException("value");
            return x;
        }
    }
}
