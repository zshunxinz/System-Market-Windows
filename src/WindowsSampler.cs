using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SystemMarket
{
    // 每秒采集入口：不使用 WMI、不要求管理员权限。受保护的进程可能读不到。
    internal sealed class WindowsSampler : IDisposable
    {
        private sealed class TimedCounter
        {
            public readonly ProcessCounter Counter;
            public readonly long Tick;
            public readonly ProcIdentity Identity;
            public TimedCounter(ProcessCounter counter, long tick, ProcIdentity identity)
            { Counter = counter; Tick = tick; Identity = identity; }
        }

        private readonly MarketHistory history;
        private readonly MarketSeries series;
        private readonly IncidentBook incidents;
        private readonly StableCpuRank stableRank;
        private readonly WatchBook watches;
        private readonly int ownSession;
        private int quiet, suspended;
        private readonly AutoResetEvent modeChanged = new AutoResetEvent(false);
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private readonly Thread worker;
        private readonly int logical;
        private Dictionary<int, TimedCounter> previous = new Dictionary<int, TimedCounter>();
        private long seq, lastTick, oldIdle, oldKernel, oldUser;
        private bool haveSystemBaseline;
        private volatile int resetRequested;
        private int disposed;
        private TestIdentity trackedTest;
        private Dictionary<string, AdapterTotals> previousAdapters;
        private long adapterTick;
        public WindowsSampler(MarketHistory history, MarketSeries series, IncidentBook incidents, StableCpuRank stableRank, WatchBook watches)
        {
            this.history = history; this.series = series; this.incidents = incidents;
            this.stableRank = stableRank; this.watches = watches;
            using (var own = Process.GetCurrentProcess()) ownSession = own.SessionId;
            logical = Math.Max(1, (int)Native.GetActiveProcessorCount(0xffff));
            worker = new Thread(Run) { IsBackground = true, Name = "SystemMarket sampler" };
            worker.Start();
        }

        // Suspend/resume notification is allowed to arrive on a different thread.
        public void MarkDiscontinuity() { Interlocked.Exchange(ref resetRequested, 1); }
        public void WatchTest(TestIdentity test) { Interlocked.Exchange(ref trackedTest, test); }

        public void SetQuiet(bool value)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            int n = value ? 1 : 0;
            if (Interlocked.Exchange(ref quiet, n) != n) modeChanged.Set();
        }

        // 锁屏或熄屏时阻塞等待状态变化，不继续枚举进程。恢复后的第一帧重建差分基线。
        public void SetSuspended(bool value)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            int next = value ? 1 : 0;
            if (Volatile.Read(ref suspended) == next) return;
            MarkDiscontinuity();
            Interlocked.Exchange(ref suspended, next);
            modeChanged.Set();
        }

        private void Run()
        {
            using (var meter = new PdhMeter())
            {
                try
                {
                    var signals = new WaitHandle[] { stop, modeChanged };
                    while (!stop.WaitOne(0))
                    {
                        if (Volatile.Read(ref suspended) != 0)
                        {
                            if (WaitHandle.WaitAny(signals) == 0) break;
                            continue;
                        }
                        long start = Stopwatch.GetTimestamp();
                        try { Capture(meter, start); }
                        catch (Exception ex)
                        {
                            DiagnosticsLog.Write("sampler", ex.GetType().Name);
                            var gap = new Snapshot(++seq, DateTime.UtcNow, start, null, "暂不可用", new ProcessPoint[0], 0, diskState: DiskReadState.Failed);
                            history.Add(gap); incidents.Publish(gap, new ProcessPoint[0]);
                            stableRank.Publish(start, gap.Utc, new ProcessPoint[0], false);
                            watches.Observe(start, gap.Utc, new ProcIdentity[0], null, new ProcessPoint[0], ReadMemory, false);
                            MarkDiscontinuity();
                        }
                        series.MaybeFlush(start); incidents.Flush();
                        int spent = (int)((Stopwatch.GetTimestamp() - start) * 1000 / Stopwatch.Frequency);
                        int target = Volatile.Read(ref quiet) == 0 ? 1000 : 3000;
                        if (WaitHandle.WaitAny(signals, Math.Max(80, target - spent)) == 0) break;
                    }
                }
                finally { series.Flush(); incidents.Complete(Stopwatch.GetTimestamp()); incidents.Flush(); }
            }
        }

        private void Capture(PdhMeter meter, long tick)
        {
            DateTime utc = DateTime.UtcNow;
            TestIdentity test = Volatile.Read(ref trackedTest);
            var memoryStatus = new Native.MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(Native.MemoryStatus)) };
            MemoryPoint memory = Native.GlobalMemoryStatusEx(ref memoryStatus)
                ? MemoryPoint.FromAvailable(memoryStatus.TotalPhysical, memoryStatus.AvailablePhysical) : null;
            bool reset = Interlocked.Exchange(ref resetRequested, 0) != 0;
            bool contiguous = !reset && lastTick != 0 && CpuMath.ValidInterval((double)(tick - lastTick) / Stopwatch.Frequency);
            lastTick = tick;
            // Preserve cached identities for running processes across a time gap; CPU deltas still require contiguous samples.

            // 主口径是 CPU 忙碌时间，不是按频率调整的 Processor Utility。
            IoPoint disk;
            DiskReadState diskState;
            double? primary = meter.Collect(out disk, out diskState);
            if (!contiguous)
            {
                disk = null;
                if (diskState == DiskReadState.Ready || diskState == DiskReadState.Partial || diskState == DiskReadState.Waiting)
                    diskState = DiskReadState.Waiting;
            }
            var adapters = ReadActiveAdapters();
            long nextAdapterTick = Stopwatch.GetTimestamp();
            IoPoint network = contiguous ? IoMath.NetworkRate(previousAdapters, adapters,
                (double)(nextAdapterTick - adapterTick) / Stopwatch.Frequency) : null;
            previousAdapters = adapters; adapterTick = nextAdapterTick;
            double? fallback = null;
            long idle, kernel, user;
            // On >64 logical processors GetSystemTimes may only cover the caller's group.
            if (logical <= 64 && Native.GetSystemTimes(out idle, out kernel, out user))
            {
                if (contiguous && haveSystemBaseline) fallback = CpuMath.BusyTime(oldIdle, oldKernel, oldUser, idle, kernel, user);
                oldIdle = idle; oldKernel = kernel; oldUser = user; haveSystemBaseline = true;
            }
            else haveSystemBaseline = false;
            double? cpu = contiguous ? (primary ?? fallback) : null;
            string metric = primary.HasValue ? "PDH · CPU 忙碌时间" : fallback.HasValue ? "Win32 · CPU 忙碌时间" : "等待有效采样";

            var current = new Dictionary<int, TimedCounter>();
            var points = new List<ProcessPoint>();
            foreach (Process process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        int pid = process.Id;
                        if (pid == 0) continue; // Idle is not a consumer of CPU.
                        TimedCounter before;
                        previous.TryGetValue(pid, out before);
                        var measurement = ReadProcess(pid, before);
                        if (measurement == null) continue;
                        current[pid] = measurement;
                        if (contiguous && before != null)
                        {
                            double elapsed = (double)(measurement.Tick - before.Tick) / Stopwatch.Frequency;
                            double? share = CpuMath.ProcessShare(before.Counter, measurement.Counter, elapsed, logical);
                            if (share.HasValue)
                                points.Add(new ProcessPoint(pid, measurement.Counter.StartFileTime, measurement.Counter.Name, share.Value));
                        }
                    }
                    catch (Win32Exception) { }
                    catch (InvalidOperationException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            previous = current;
            // Reuse the sorted ranking for live Top 5 and the bounded incident ring.
            var measured = points.OrderByDescending(p => p.Percent).ThenBy(p => p.Pid).Take(IncidentBook.MaxProcessPerFrame).ToArray();
            var ranked = measured.Where(p => p.Percent > 0).Take(5).ToArray();
            var watched = TestReplay.FindWatchedPoint(points, test, tick);
            var snapshot = new Snapshot(++seq, utc, tick, cpu, metric, ranked, points.Count, memory, watched, disk, network, diskState);
            series.Add(snapshot);
            history.Add(snapshot);
            incidents.Publish(snapshot, measured);
            var full = points.ToArray();
            stableRank.Publish(tick, utc, full, contiguous);
            var catalogue = current.Values.Select(x => x.Identity).Where(x => x.Session == ownSession).ToArray();
            watches.Observe(tick, utc, catalogue, watches.HasGroupedTargets ? ReadParentMap() : null, full, ReadMemory, true, !contiguous);
        }

        private static Dictionary<int, int> ReadParentMap()
        {
            IntPtr handle = Native.CreateToolhelp32Snapshot(2, 0);
            if (handle == new IntPtr(-1) || handle == IntPtr.Zero) return null;
            try
            {
                var map = new Dictionary<int, int>();
                var row = new Native.ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(Native.ProcessEntry)) };
                if (!Native.Process32First(handle, ref row)) return null;
                do { map[(int)row.Pid] = (int)row.ParentPid; } while (Native.Process32Next(handle, ref row));
                return map;
            }
            finally { Native.CloseHandle(handle); }
        }

        private static ProcMemory ReadMemory(ProcIdentity identity)
        {
            IntPtr handle = Native.OpenProcess(0x1000, false, identity.Pid);
            if (handle == IntPtr.Zero) return new ProcMemory();
            try
            {
                long created, unused, kernel, user;
                if (!Native.GetProcessTimes(handle, out created, out unused, out kernel, out user) || created != identity.Start)
                    return new ProcMemory();
                uint wide = (uint)Marshal.SizeOf(typeof(Native.ProcessMemEx2));
                var ex2 = new Native.ProcessMemEx2
                {
                    Base = new Native.ProcessMemEx { Length = wide },
                    PrivateWorkingSet = UIntPtr.Size == 8 ? new UIntPtr(UInt64.MaxValue) : new UIntPtr(UInt32.MaxValue)
                };
                if (Native.GetPrivateMemory2(handle, ref ex2, wide))
                {
                    ulong resident = ex2.PrivateWorkingSet.ToUInt64();
                    return new ProcMemory(resident != (UIntPtr.Size == 8 ? UInt64.MaxValue : UInt32.MaxValue) && resident <= (ulong)Int64.MaxValue && resident <= ex2.Base.WorkingSet.ToUInt64() ? (long?)resident : null,
                        (long)ex2.Base.PrivateCommit.ToUInt64());
                }
                uint size = (uint)Marshal.SizeOf(typeof(Native.ProcessMemEx));
                var ex = new Native.ProcessMemEx { Length = size };
                return Native.GetPrivateMemory(handle, ref ex, size)
                    ? new ProcMemory(null, (long)ex.PrivateCommit.ToUInt64()) : new ProcMemory();
            }
            finally { Native.CloseHandle(handle); }
        }

        private static Dictionary<string, AdapterTotals> ReadActiveAdapters()
        {
            // 本机计数器：不请求网络地址、不做探测，也不把接入/断开后的累计计数当流量。
            // 按活跃的以太网/Wi-Fi 接口汇总；部分虚拟以太网也可能被系统归为该类型。
            var totals = new Dictionary<string, AdapterTotals>(StringComparer.Ordinal);
            try
            {
                foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
                {
                    var type = adapter.NetworkInterfaceType;
                    if (adapter.OperationalStatus != OperationalStatus.Up ||
                        (type != NetworkInterfaceType.Ethernet && type != NetworkInterfaceType.Ethernet3Megabit &&
                         type != NetworkInterfaceType.FastEthernetFx && type != NetworkInterfaceType.FastEthernetT &&
                         type != NetworkInterfaceType.GigabitEthernet && type != NetworkInterfaceType.Wireless80211)) continue;
                    var stats = adapter.GetIPStatistics();
                    totals[adapter.Id] = new AdapterTotals(stats.BytesReceived, stats.BytesSent);
                }
            }
            catch (NetworkInformationException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (NotImplementedException) { return null; }
            catch (InvalidOperationException) { return null; }
            return totals.Count > 0 ? totals : null;
        }

        private TimedCounter ReadProcess(int pid, TimedCounter before)
        {
            IntPtr handle = Native.OpenProcess(0x1000, false, pid); // QUERY_LIMITED; never elevate the dashboard.
            if (handle == IntPtr.Zero) return null;
            try
            {
                long creation, exit, kernel, user;
                if (!Native.GetProcessTimes(handle, out creation, out exit, out kernel, out user) || creation <= 0) return null;
                long tick = Stopwatch.GetTimestamp();
                ProcIdentity identity = before != null && before.Identity.Start == creation ? before.Identity : null;
                if (identity == null)
                {
                    string name = "PID " + pid, executable = "", appId = "";
                    var path = new StringBuilder(512);
                    int size = path.Capacity;
                    if (Native.QueryFullProcessImageName(handle, 0, path, ref size))
                    { executable = path.ToString(); name = Path.GetFileName(executable) ?? name; }
                    uint session;
                    int s = Native.ProcessIdToSessionId((uint)pid, out session) ? (int)session : -1;
                    if (s == ownSession)
                    {
                        uint length = 512;
                        try
                        {
                            var value = new StringBuilder((int)length);
                            if (Native.GetApplicationUserModelId(handle, ref length, value) == 0) appId = value.ToString();
                        }
                        catch (EntryPointNotFoundException) { }
                    }
                    identity = new ProcIdentity(pid, creation, name, s, appId, executable);
                }
                return new TimedCounter(new ProcessCounter(pid, creation, kernel + user, identity.Name), tick, identity);
            }
            finally { Native.CloseHandle(handle); }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            stop.Set();
            if (worker.Join(2500)) { modeChanged.Dispose(); stop.Dispose(); }
        }
    }

    internal sealed class PdhMeter : IDisposable
    {
        private IntPtr query, counter, diskRead, diskWrite;
        private uint readStatus, writeStatus;
        private bool sampled;
        public PdhMeter()
        {
            if (Native.PdhOpenQuery(null, IntPtr.Zero, out query) != 0) { query = IntPtr.Zero; return; }
            counter = Add(@"\Processor Information(_Total)\% Processor Time");
            readStatus = Native.PdhAddEnglishCounter(query, @"\PhysicalDisk(_Total)\Disk Read Bytes/sec", IntPtr.Zero, out diskRead);
            if (readStatus != 0) diskRead = IntPtr.Zero;
            writeStatus = Native.PdhAddEnglishCounter(query, @"\PhysicalDisk(_Total)\Disk Write Bytes/sec", IntPtr.Zero, out diskWrite);
            if (writeStatus != 0) diskWrite = IntPtr.Zero;
        }
        private IntPtr Add(string counterPath)
        {
            IntPtr value;
            return Native.PdhAddEnglishCounter(query, counterPath, IntPtr.Zero, out value) == 0 ? value : IntPtr.Zero;
        }

        private static bool Missing(uint status)
        { return status == 0xC0000BB8u || status == 0xC0000BB9u || status == 0x800007D1u; }

        internal static DiskReadState Classify(double? rd, double? wr, uint r, uint w, bool warmup)
        {
            if (rd.HasValue && wr.HasValue) return DiskReadState.Ready;
            if (rd.HasValue || wr.HasValue) return DiskReadState.Partial;
            if (Missing(r) && Missing(w)) return DiskReadState.Unavailable;
            return warmup ? DiskReadState.Waiting : DiskReadState.Failed;
        }

        public double? Collect(out IoPoint disk, out DiskReadState state)
        {
            disk = null;
            state = Classify(null, null, readStatus, writeStatus, false);
            if (query == IntPtr.Zero) return null;
            uint collected = Native.PdhCollectQueryData(query);
            if (collected != 0)
            {
                if (diskRead != IntPtr.Zero || diskWrite != IntPtr.Zero)
                    state = Classify(null, null, diskRead == IntPtr.Zero ? readStatus : collected,
                        diskWrite == IntPtr.Zero ? writeStatus : collected, !sampled && collected == 0x800007D5u);
                return null;
            }
            uint read = readStatus, write = writeStatus, ignored = 0;
            double? rd = Value(diskRead, 0x8200, ref read), wr = Value(diskWrite, 0x8200, ref write);
            state = Classify(rd, wr, read, write, !sampled);
            sampled = true;
            if (rd.HasValue || wr.HasValue) disk = new IoPoint(rd, wr);
            double? cpu = Value(counter, 0x200, ref ignored);
            return !cpu.HasValue || cpu.Value > 100.01 ? (double?)null : Math.Min(100, cpu.Value);
        }

        private static double? Value(IntPtr handle, uint format, ref uint status)
        {
            if (handle == IntPtr.Zero) return null;
            uint valueType;
            Native.PdhValue value;
            status = Native.PdhGetFormattedCounterValue(handle, format, out valueType, out value);
            if (status == 0) status = value.Status;
            return status > 1 || Double.IsNaN(value.Number) || Double.IsInfinity(value.Number) || value.Number < 0
                ? (double?)null : value.Number;
        }
        public void Dispose()
        {
            if (query != IntPtr.Zero) { Native.PdhCloseQuery(query); query = IntPtr.Zero; }
        }
    }

    internal static class DiagnosticsLog
    {
        private static readonly object Sync = new object();
        public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemMarketPoC");
        public static void Write(string area, string state)
        {
            // Only our own statuses. Never record process names, full paths, or resource samples.
            try
            {
                lock (Sync)
                {
                    Directory.CreateDirectory(Folder);
                    string path = Path.Combine(Folder, "diagnostics.log");
                    if (File.Exists(path) && new FileInfo(path).Length > 192 * 1024)
                    {
                        string previous = path + ".old";
                        File.Copy(path, previous, true);
                        File.WriteAllText(path, "");
                    }
                    File.AppendAllText(path, DateTime.UtcNow.ToString("o") + " [" + area + "] " + state + Environment.NewLine);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
