using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace SystemMarket
{
    internal sealed class StableRankFrame
    {
        public readonly long Tick;
        public readonly DateTime Utc;
        public readonly ProcessPoint[] Rows;
        public StableRankFrame(long tick, DateTime utc, ProcessPoint[] rows)
        { Tick = tick; Utc = utc; Rows = rows; }
    }

    internal sealed class StableCpuRank
    {
        private sealed class Interval
        {
            public long First, Last;
            public ProcessPoint[] Rows;
        }
        private sealed class Weighted
        {
            public double Sum, Duration;
        }
        private readonly Queue<Interval> intervals = new Queue<Interval>();
        private StableRankFrame current;
        private long last, published;
        public StableRankFrame Current { get { return System.Threading.Volatile.Read(ref current); } }

        // Called by the single sample worker. The UI receives a frozen snapshot every three seconds.
        public void Publish(long tick, DateTime utc, ProcessPoint[] measured, bool contiguous)
        {
            long second = Stopwatch.Frequency;
            if (contiguous && last > 0 && tick > last)
                intervals.Enqueue(new Interval { First = last, Last = tick, Rows = measured });
            else
                intervals.Clear();
            last = tick;
            long cutoff = tick - 5 * second;
            while (intervals.Count > 0 && intervals.Peek().Last <= cutoff) intervals.Dequeue();
            if (published > 0 && tick - published < 3 * second && contiguous) return;
            var weighted = new Dictionary<ProcKey, Weighted>();
            foreach (var f in intervals)
            {
                double seconds = (double)(f.Last - Math.Max(f.First, cutoff)) / second;
                if (seconds <= 0) continue;
                foreach (var p in f.Rows)
                {
                    var key = new ProcKey(p);
                    Weighted stat;
                    if (!weighted.TryGetValue(key, out stat)) weighted[key] = stat = new Weighted();
                    stat.Sum += p.Percent * seconds;
                    stat.Duration += seconds;
                }
            }
            var prior = Current;
            var order = prior == null ? new Dictionary<ProcKey, int>() :
                prior.Rows.Select((p, i) => new { Key = new ProcKey(p), Index = i }).ToDictionary(x => x.Key, x => x.Index);
            var found = new List<ProcessPoint>();
            foreach (var p in measured)
            {
                Weighted value;
                if (!weighted.TryGetValue(new ProcKey(p), out value) || value.Duration < 1.5) continue;
                // The same 0.1% precision is used for ranking and rendering.
                double roll = Math.Round(value.Sum / value.Duration, 1, MidpointRounding.AwayFromZero);
                if (roll > 0) found.Add(new ProcessPoint(p.Pid, p.StartFileTime, p.Name, roll));
            }
            var rows = found.OrderByDescending(p => p.Percent).ThenBy(p =>
            {
                int place; return order.TryGetValue(new ProcKey(p), out place) ? place : Int32.MaxValue;
            }).ThenBy(p => p.Pid).Take(5).ToArray();
            published = tick;
            System.Threading.Volatile.Write(ref current, new StableRankFrame(tick, utc, rows));
        }
    }

    internal sealed class ProcIdentity
    {
        public readonly ProcessPoint KeyPoint;
        public readonly string AppId, Path;
        public readonly int Session;
        public ProcIdentity(int pid, long started, string name, int session, string appId, string path)
        { KeyPoint = new ProcessPoint(pid, started, name, 0); Session = session; AppId = appId ?? ""; Path = path ?? ""; }
        public ProcKey Key { get { return new ProcKey(KeyPoint); } }
        public int Pid { get { return KeyPoint.Pid; } }
        public long Start { get { return KeyPoint.StartFileTime; } }
        public string Name { get { return KeyPoint.Name; } }
    }

    internal enum WatchKind { Process, AppIdentity, ExactExecutable }

    internal sealed class WatchTarget
    {
        public readonly int Id, Session, Pid;
        public readonly long Start;
        public readonly string Name, Root;
        public readonly WatchKind Kind;
        public WatchTarget(int id, ProcIdentity root, bool wholeApp)
        {
            Id = id; Session = root.Session; Pid = root.Pid; Start = root.Start;
            Kind = wholeApp && root.AppId.Length > 0 ? WatchKind.AppIdentity : wholeApp && root.Path.Length > 0
                ? WatchKind.ExactExecutable : WatchKind.Process;
            Root = Kind == WatchKind.AppIdentity ? root.AppId : Kind == WatchKind.ExactExecutable ? root.Path : "";
            Name = root.Name;
        }
        internal WatchTarget(int id, int session, WatchPreference pref)
        {
            Id = id; Session = session; Kind = pref.Kind; Root = pref.Root; Name = pref.Name;
            // 恢复项不携带任何上一次 Windows 会话的进程号或创建时间。
            Pid = 0; Start = 0;
        }
        public bool MatchesRoot(ProcIdentity p)
        {
            if (p.Session != Session) return false;
            if (Kind == WatchKind.Process) return p.Pid == Pid && p.Start == Start;
            return String.Equals(Root, Kind == WatchKind.AppIdentity ? p.AppId : p.Path, StringComparison.OrdinalIgnoreCase);
        }
        public bool Same(WatchTarget b)
        {
            return Kind == b.Kind && Session == b.Session && (Kind == WatchKind.Process
                ? Pid == b.Pid && Start == b.Start : String.Equals(Root, b.Root, StringComparison.OrdinalIgnoreCase));
        }
        public string Scope
        { get { return Kind == WatchKind.AppIdentity ? "应用身份＋同目录已确认子进程" : Kind == WatchKind.ExactExecutable ? "同路径＋同目录已确认子进程" : "单进程 PID " + Pid; } }
    }

    internal static class WatchIdentity
    {
        // Roots match by exact identity or executable path. Children need a current parent link,
        // a later creation time and the same Windows session. Previously proven children may outlive a root.
        public static ProcIdentity[] Members(WatchTarget target, ProcIdentity[] all, IDictionary<int, int> parents, HashSet<ProcKey> proven)
        {
            var matches = all.Where(target.MatchesRoot).ToDictionary(p => p.Pid);
            if (target.Kind == WatchKind.Process) return matches.Values.ToArray();
            if (proven != null)
                foreach (var p in all)
                    if (p.Session == target.Session && proven.Contains(p.Key) && !matches.ContainsKey(p.Pid)) matches.Add(p.Pid, p);
            if (parents != null)
            {
                bool found;
                do
                {
                    found = false;
                    foreach (var child in all)
                    {
                        int pid; ProcIdentity parent;
                        if (child.Session != target.Session || matches.ContainsKey(child.Pid) ||
                            !parents.TryGetValue(child.Pid, out pid) || !matches.TryGetValue(pid, out parent) ||
                            child.Start <= parent.Start || !RelatedChild(target, parent, child)) continue;
                        matches.Add(child.Pid, child);
                        found = true;
                    }
                } while (found);
            }
            return matches.Values.OrderBy(p => p.Pid).ToArray();
        }
        private static bool RelatedChild(WatchTarget target, ProcIdentity parent, ProcIdentity child)
        {
            if (child.AppId.Length > 0)
            {
                // An app that launches a browser or other independently identified application does not own it.
                if (target.Kind == WatchKind.AppIdentity)
                    return String.Equals(target.Root, child.AppId, StringComparison.OrdinalIgnoreCase);
                if (!String.Equals(parent.AppId, child.AppId, StringComparison.OrdinalIgnoreCase)) return false;
            }
            string path = parent.Path.Replace('\\', '/');
            int slash = path.LastIndexOf('/');
            // A generic root or system binary directory is not evidence of application membership.
            if (slash < 4) return false;
            string directory = path.Substring(0, slash + 1);
            if (directory.EndsWith("/Windows/", StringComparison.OrdinalIgnoreCase) ||
                directory.EndsWith("/Windows/System32/", StringComparison.OrdinalIgnoreCase) ||
                directory.EndsWith("/Windows/SysWOW64/", StringComparison.OrdinalIgnoreCase)) return false;
            return child.Path.Replace('\\', '/').StartsWith(directory, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal struct ProcMemory
    {
        public readonly long? PrivateResident, PrivateCommit;
        public ProcMemory(long? resident, long? commit) { PrivateResident = resident; PrivateCommit = commit; }
    }

    internal sealed class AppSample
    {
        public readonly long Tick;
        public readonly DateTime Utc;
        public readonly int Members, CpuMeasured, ResidentMeasured, CommitMeasured, Run;
        public readonly double? Cpu;
        public readonly bool Discontinuity;
        public readonly long? PrivateResident, PrivateCommit;
        public AppSample(long tick, DateTime utc, ProcIdentity[] members, IDictionary<ProcKey, ProcessPoint> cpu,
            IDictionary<ProcKey, ProcMemory> mem, int run, bool discontinuity = false)
        {
            Tick = tick; Utc = utc; Members = members.Length; Run = run; Discontinuity = discontinuity;
            double totalCpu = 0; long resident = 0, commit = 0;
            foreach (var p in members)
            {
                ProcessPoint point; ProcMemory m;
                if (cpu.TryGetValue(p.Key, out point)) { CpuMeasured++; totalCpu += point.Percent; }
                if (!mem.TryGetValue(p.Key, out m)) continue;
                if (m.PrivateResident.HasValue) { ResidentMeasured++; resident += m.PrivateResident.Value; }
                if (m.PrivateCommit.HasValue) { CommitMeasured++; commit += m.PrivateCommit.Value; }
            }
            // Partial totals are not shown as whole-app observations. Keep the coverage for troubleshooting.
            if (Members > 0 && CpuMeasured == Members) Cpu = Math.Min(100, totalCpu);
            if (Members > 0 && ResidentMeasured == Members) PrivateResident = resident;
            if (Members > 0 && CommitMeasured == Members) PrivateCommit = commit;
        }
    }

    internal sealed class WatchDetail
    {
        public readonly WatchTarget Target;
        public readonly AppSample[] History;
        public WatchDetail(WatchTarget target, AppSample[] history) { Target = target; History = history; }
        public AppSample Last { get { return History.LastOrDefault(); } }
    }

    internal sealed class WatchBook
    {
        private sealed class Entry
        {
            public WatchTarget Target;
            public Queue<AppSample> History = new Queue<AppSample>();
            public HashSet<ProcKey> Proven = new HashSet<ProcKey>();
            public int Run;
            public AppSample MostRecent;
        }
        private readonly object gate = new object();
        private readonly List<Entry> entries = new List<Entry>();
        private ProcIdentity[] catalogue = new ProcIdentity[0];
        private int nextId, desktopId;
        private readonly object preferencesGate = new object();
        private string preferencesFile;

        // 在启动采样器前调用。稳定身份重新绑定到本次 Windows 会话，没运行时照样保留。
        public void LoadPreferences(string path, int ownSession)
        {
            if (String.IsNullOrEmpty(path)) return;
            lock (preferencesGate)
            {
                if (preferencesFile != null) return;
                var saved = WatchPersistence.Load(path);
                lock (gate)
                {
                    if (entries.Count != 0) return;
                    preferencesFile = path;
                    foreach (var pref in saved)
                    {
                        var target = new WatchTarget(++nextId, ownSession, pref);
                        entries.Add(new Entry { Target = target });
                        if (pref.Pinned) desktopId = target.Id;
                    }
                }
            }
        }

        // 文件 I/O 从不持有采样锁，也不从采样线程调用。
        private void SavePreferences()
        {
            if (preferencesFile == null) return;
            WatchPreference[] snapshot;
            lock (gate)
                snapshot = entries.Where(e => e.Target.Kind != WatchKind.Process).Select(e =>
                    new WatchPreference(e.Target.Kind, e.Target.Root, e.Target.Name, desktopId == e.Target.Id)).ToArray();
            if (!WatchPersistence.Save(preferencesFile, snapshot)) DiagnosticsLog.Write("watch", "preferences-save-unavailable");
        }
        public int DesktopId { get { lock (gate) return desktopId; } }
        public bool HasGroupedTargets { get { lock (gate) return entries.Any(e => e.Target.Kind != WatchKind.Process); } }

        public ProcIdentity[] Catalogue() { lock (gate) return catalogue; }
        public WatchTarget[] Targets() { lock (gate) return entries.Select(e => e.Target).ToArray(); }
        // 网络只借用已有的身份核验，不扩大归属也不触发额外进程扫描。
        public ProcIdentity[] ObservedMembers(int id)
        {
            lock (gate)
            {
                var entry = entries.Find(e => e.Target.Id == id);
                if (entry == null) return new ProcIdentity[0];
                return catalogue.Where(p => entry.Target.MatchesRoot(p) ||
                    (entry.Target.Kind != WatchKind.Process && p.Session == entry.Target.Session && entry.Proven.Contains(p.Key))).ToArray();
            }
        }
        public WatchDetail View(int id)
        {
            lock (gate)
            {
                var item = entries.Find(e => e.Target.Id == id);
                return item == null ? null : new WatchDetail(item.Target, item.History.ToArray());
            }
        }
        public AppSample Latest(int id)
        { lock (gate) { var item = entries.Find(e => e.Target.Id == id); return item == null ? null : item.MostRecent; } }

        public int Add(ProcIdentity root, bool wholeApp)
        {
            lock (preferencesGate)
            {
                WatchTarget target;
                lock (gate)
                {
                    target = new WatchTarget(++nextId, root, wholeApp);
                    var prior = entries.Find(e => e.Target.Same(target));
                    if (prior != null) return prior.Target.Id;
                    if (entries.Count >= 3) return 0;
                    entries.Add(new Entry { Target = target });
                }
                if (target.Kind != WatchKind.Process) SavePreferences();
                return target.Id;
            }
        }
        public int Find(ProcIdentity root, bool wholeApp)
        {
            var candidate = new WatchTarget(0, root, wholeApp);
            lock (gate)
            {
                var prior = entries.Find(e => e.Target.Same(candidate));
                return prior == null ? 0 : prior.Target.Id;
            }
        }

        // 桌面只有一个选定目标。取消关注后联动清除，不能留下悬空卡片。
        public bool SetDesktop(int id)
        {
            lock (preferencesGate)
            {
                lock (gate)
                {
                    if (id != 0 && !entries.Any(e => e.Target.Id == id)) return false;
                    if (desktopId == id) return true;
                    desktopId = id;
                }
                SavePreferences();
                return true;
            }
        }

        public void Remove(int id)
        {
            lock (preferencesGate)
            {
                bool persist;
                lock (gate)
                {
                    var removed = entries.Find(e => e.Target.Id == id);
                    if (removed == null) return;
                    entries.Remove(removed);
                    if (desktopId == id) desktopId = 0;
                    persist = removed.Target.Kind != WatchKind.Process;
                }
                if (persist) SavePreferences();
            }
        }

        public void Observe(long tick, DateTime utc, ProcIdentity[] identities, IDictionary<int, int> parents,
            ProcessPoint[] measured, Func<ProcIdentity, ProcMemory> readMemory, bool catalogueValid = true, bool discontinuity = false)
        {
            Entry[] watching;
            lock (gate)
            {
                if (catalogueValid) catalogue = identities;
                watching = entries.ToArray();
            }
            if (watching.Length == 0) return;
            var cpu = measured.ToDictionary(p => new ProcKey(p));
            var mem = new Dictionary<ProcKey, ProcMemory>();
            foreach (var item in watching)
            {
                ProcIdentity[] members;
                int run;
                lock (gate)
                {
                    members = WatchIdentity.Members(item.Target, identities, parents, item.Proven);
                    if (catalogueValid)
                    {
                        if (members.Length > 0 && !members.Any(p => item.Proven.Contains(p.Key))) item.Run++;
                        item.Proven = new HashSet<ProcKey>(members.Select(p => p.Key));
                    }
                    run = item.Run;
                }
                foreach (var p in members)
                    if (!mem.ContainsKey(p.Key)) mem[p.Key] = readMemory(p); // only watched members
                var point = new AppSample(tick, utc, members, cpu, mem, run, discontinuity || !catalogueValid);
                lock (gate)
                {
                    if (!entries.Contains(item)) continue;
                    item.MostRecent = point;
                    item.History.Enqueue(point);
                    long cutoff = tick - 900 * Stopwatch.Frequency;
                    while (item.History.Count > 920 || item.History.Peek().Tick < cutoff) item.History.Dequeue();
                }
            }
        }
    }
}
