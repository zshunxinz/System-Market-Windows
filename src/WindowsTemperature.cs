using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace SystemMarket
{
    // 只读已安装的 Windows 显卡驱动和 ACPI 系统计数器。不加载第三方 DLL，不访问 MSR 或显卡私有接口。
    internal static class WindowsTemperature
    {
        private const uint AdapterType = 15, PhysicalCount = 30, PhysicalIds = 31, PerfData = 62;
        private const uint MoreData = 0x800007D2, PdhDoubleNoCap = 0x00008200;
        internal const uint AdapterExcluded = 0x4 | 0x40 | 0x80; // 软件 / 间接显示 / 虚拟 GPU

        [StructLayout(LayoutKind.Sequential)]
        internal struct EnumAdapters { public uint Count; public IntPtr Items; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct Adapter
        { public uint Handle, LuidLow; public int LuidHigh; public uint SourceCount, PreciseRegions; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct AdapterQuery
        { public uint Handle, Type; public IntPtr Buffer; public uint Size; }
        // WDK D3DKMT_ALIGN64：最后一个字节之后的填充也在 ABI 范围内。
        [StructLayout(LayoutKind.Explicit, Size = 64)]
        internal struct AdapterPerf
        {
            [FieldOffset(0)] public uint Index;
            [FieldOffset(8)] public ulong FirstAlignedField;
            [FieldOffset(56)] public uint Temperature;
            [FieldOffset(60)] public byte PowerStateOverride;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct PdhInfoPrefix
        {
            public uint Size, Type, Version, Status;
            public int Scale, DefaultScale;
            public IntPtr User, QueryUser, FullPath;
        }

        [DllImport("gdi32.dll", ExactSpelling = true)]
        private static extern int D3DKMTEnumAdapters2(ref EnumAdapters adapters);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        private static extern int D3DKMTQueryAdapterInfo(ref AdapterQuery query);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        private static extern int D3DKMTCloseAdapter(ref uint adapter);
        [DllImport("pdh.dll", EntryPoint = "PdhGetCounterInfoW", ExactSpelling = true)]
        private static extern uint CounterInfo(IntPtr counter, int explain, ref uint size, IntPtr info);
        [DllImport("pdh.dll", EntryPoint = "PdhExpandWildCardPathW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint ExpandPath(string dataSource, string path, IntPtr list, ref uint length, uint flags);
        [DllImport("pdh.dll", EntryPoint = "PdhAddCounterW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint AddCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll", ExactSpelling = true)]
        private static extern uint PdhRemoveCounter(IntPtr counter);

        internal static double? GpuDegrees(uint tenths)
        { return tenths > 0 && tenths <= 1500 ? (double?)tenths / 10.0 : null; }

        internal static double? ZoneDegrees(double kelvin)
        {
            // 该性能计数器是整机 ACPI 温区，单位为 K；不是 MSAcpi WMI 的十分之一 K。
            double c = kelvin - 273.15;
            return !Double.IsNaN(c) && c >= -40 && c <= 150 ? (double?)Math.Round(c, 1) : null;
        }

        internal static string[] ReadMultiString(string text)
        {
            if (text == null) return new string[0];
            var paths = new List<string>();
            foreach (var path in text.Split('\0'))
            {
                if (path.Length == 0) break;
                if (path.Length <= 2048 && path.Length > 2 && path[0] == '\\') paths.Add(path);
                if (paths.Count == 24) break;
            }
            return paths.ToArray();
        }

        private static bool Query(uint handle, uint kind, IntPtr buffer, int size)
        {
            var q = new AdapterQuery { Handle = handle, Type = kind, Buffer = buffer, Size = (uint)size };
            return D3DKMTQueryAdapterInfo(ref q) == 0;
        }

        internal static ThermalReading[] ReadGraphics()
        {
            var list = new List<ThermalReading>();
            var request = new EnumAdapters();
            D3DKMTEnumAdapters2(ref request); // size discovery; output count is the ABI contract
            if (request.Count == 0 || request.Count > 64) return list.ToArray();
            int capacity = (int)request.Count, stride = Marshal.SizeOf(typeof(Adapter));
            var returned = new List<Adapter>();
            IntPtr array = Marshal.AllocHGlobal(capacity * stride);
            IntPtr field = IntPtr.Zero;
            try
            {
                Marshal.Copy(new byte[capacity * stride], 0, array, capacity * stride);
                request.Items = array;
                if (D3DKMTEnumAdapters2(ref request) != 0) return list.ToArray();
                for (int i = 0; i < Math.Min(capacity, (int)request.Count); i++)
                {
                    var actual = (Adapter)Marshal.PtrToStructure(IntPtr.Add(array, i * stride), typeof(Adapter));
                    if (actual.Handle != 0) returned.Add(actual);
                }
                field = Marshal.AllocHGlobal(64);
                int number = 0;
                foreach (var device in returned.OrderBy(x => x.LuidHigh).ThenBy(x => x.LuidLow).Take(16))
                {
                    Marshal.WriteInt32(field, 0);
                    if (!Query(device.Handle, AdapterType, field, 4)) continue;
                    uint type = unchecked((uint)Marshal.ReadInt32(field));
                    if ((type & AdapterExcluded) != 0 || (type & 1) == 0) continue;
                    Marshal.WriteInt32(field, 0);
                    int physical = Query(device.Handle, PhysicalCount, field, 4) ? Marshal.ReadInt32(field) : 1;
                    if (physical < 1 || physical > 16) continue;
                    for (int p = 0; p < physical && list.Count < 16; p++)
                    {
                        int slot = ++number;
                        Marshal.Copy(new byte[64], 0, field, 64);
                        Marshal.WriteInt32(field, p);
                        if (!Query(device.Handle, PerfData, field, 64)) continue;
                        double? read = GpuDegrees(unchecked((uint)Marshal.ReadInt32(field, 56)));
                        if (!read.HasValue) continue;
                        Marshal.Copy(new byte[28], 0, field, 28);
                        Marshal.WriteInt32(field, p);
                        uint vendor = Query(device.Handle, PhysicalIds, field, 28) ? unchecked((uint)Marshal.ReadInt32(field, 4)) : 0;
                        string make = vendor == 0x10DE ? "NVIDIA" : vendor == 0x1002 ? "AMD" : vendor == 0x8086 ? "Intel" : "GPU";
                        string key = "wddm:" + device.LuidHigh.ToString("X8", CultureInfo.InvariantCulture) +
                            device.LuidLow.ToString("X8", CultureInfo.InvariantCulture) + ":" + p.ToString(CultureInfo.InvariantCulture);
                        string label = make + " #" + slot.ToString(CultureInfo.InvariantCulture);
                        list.Add(new ThermalReading(key, key, "WDDM", ThermalKind.GpuMain, read, label));
                    }
                }
            }
            finally
            {
                foreach (var a in returned) { uint handle = a.Handle; D3DKMTCloseAdapter(ref handle); }
                if (field != IntPtr.Zero) Marshal.FreeHGlobal(field);
                Marshal.FreeHGlobal(array);
            }
            return list.ToArray();
        }

        private static string LocalizedPattern(IntPtr wildcard)
        {
            uint size = 0;
            if (CounterInfo(wildcard, 0, ref size, IntPtr.Zero) != MoreData || size == 0 || size > 65536) return null;
            IntPtr info = Marshal.AllocHGlobal((int)size);
            try
            {
                if (CounterInfo(wildcard, 0, ref size, info) != 0 || size < Marshal.SizeOf(typeof(PdhInfoPrefix))) return null;
                var prefix = (PdhInfoPrefix)Marshal.PtrToStructure(info, typeof(PdhInfoPrefix));
                long offset = prefix.FullPath.ToInt64() - info.ToInt64();
                if (offset < 0 || offset >= size || (offset & 1) != 0) return null;
                return Marshal.PtrToStringUni(prefix.FullPath, (int)((size - offset) / 2)).Split('\0')[0];
            }
            finally { Marshal.FreeHGlobal(info); }
        }

        internal static ThermalReading[] ReadZones()
        {
            var values = new List<ThermalReading>();
            IntPtr query;
            if (Native.PdhOpenQuery(null, IntPtr.Zero, out query) != 0 || query == IntPtr.Zero) return values.ToArray();
            try
            {
                IntPtr wildcard;
                // 先本地化对象/计数器，再按 Windows 文档展开实例，适用于中英文等系统。
                if (Native.PdhAddEnglishCounter(query, @"\Thermal Zone Information(*)\Temperature", IntPtr.Zero, out wildcard) != 0) return values.ToArray();
                string pattern = LocalizedPattern(wildcard);
                PdhRemoveCounter(wildcard);
                if (String.IsNullOrEmpty(pattern)) return values.ToArray();
                uint chars = 0;
                if (ExpandPath(null, pattern, IntPtr.Zero, ref chars, 0) != MoreData || chars == 0 || chars > 32768) return values.ToArray();
                IntPtr expanded = Marshal.AllocHGlobal((int)chars * 2);
                string[] paths;
                try
                {
                    if (ExpandPath(null, pattern, expanded, ref chars, 0) != 0) return values.ToArray();
                    paths = ReadMultiString(Marshal.PtrToStringUni(expanded, (int)chars));
                }
                finally { Marshal.FreeHGlobal(expanded); }

                var counters = new List<Tuple<IntPtr, string>>();
                foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    IntPtr c;
                    int begin = path.IndexOf('('), end = path.LastIndexOf(@")\", StringComparison.Ordinal);
                    if (begin < 0 || end <= begin + 1) continue;
                    string name = path.Substring(begin + 1, end - begin - 1);
                    if (name.Equals("_Total", StringComparison.OrdinalIgnoreCase)) continue;
                    if (AddCounter(query, path, IntPtr.Zero, out c) == 0) counters.Add(Tuple.Create(c, name));
                }
                if (counters.Count == 0 || Native.PdhCollectQueryData(query) != 0) return values.ToArray();
                foreach (var c in counters)
                {
                    uint type; Native.PdhValue row;
                    if (Native.PdhGetFormattedCounterValue(c.Item1, PdhDoubleNoCap, out type, out row) != 0 || row.Status > 1) continue;
                    double? degrees = ZoneDegrees(row.Number);
                    if (!degrees.HasValue) continue;
                    string key = "pdh:" + c.Item2;
                    values.Add(new ThermalReading(key, key, c.Item2, ThermalKind.SystemZone, degrees,
                        "系统温区 " + c.Item2));
                }
            }
            finally { Native.PdhCloseQuery(query); }
            return values.ToArray();
        }

        internal static ThermalFrame Read()
        {
            var rows = new List<ThermalReading>();
            try { rows.AddRange(ReadGraphics()); }
            catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
            try { rows.AddRange(ReadZones()); }
            catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
            return new ThermalFrame(rows.Count == 0 ? ThermalStatus.NoSensors : ThermalStatus.Ready, DateTime.UtcNow, rows.ToArray());
        }
    }

    // 窗口主动请求才触发采样；切来源和电源状态会废除未完成的读取。
    internal sealed class WindowsThermalProbe
    {
        private readonly object gate = new object();
        private readonly Func<ThermalFrame> read;
        private readonly ThermalHistory history = new ThermalHistory();
        private ThermalFrame latest = ThermalFrame.Empty(ThermalStatus.Waiting);
        private bool inflight, stopped;
        private long next;
        private int epoch;
        public WindowsThermalProbe(Func<ThermalFrame> provider = null) { read = provider ?? WindowsTemperature.Read; }

        public bool Request(long tick, bool allowed)
        {
            int run;
            lock (gate)
            {
                if (!allowed || stopped || inflight || tick < next) return false;
                inflight = true; next = tick + Stopwatch.Frequency * 3; run = epoch;
                if (latest.Status != ThermalStatus.Ready || !ThermalFrame.Fresh(latest.Utc, DateTime.UtcNow, DateTime.MinValue))
                    latest = ThermalFrame.Empty(ThermalStatus.Reading);
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                ThermalFrame result;
                try { result = read(); }
                catch (Exception ex)
                {
                    DiagnosticsLog.Write("windows-temperature", ex.GetType().Name);
                    result = ThermalFrame.Empty(ThermalStatus.Unavailable);
                }
                lock (gate)
                {
                    inflight = false;
                    if (run != epoch || stopped) return;
                    latest = result;
                    history.Observe(result, DateTime.UtcNow);
                }
            });
            return true;
        }

        public ThermalFrame Latest(DateTime now)
        {
            lock (gate)
            {
                if (latest.Status == ThermalStatus.Ready && !ThermalFrame.Fresh(latest.Utc, now, DateTime.MinValue))
                    latest = ThermalFrame.Empty(ThermalStatus.Stale);
                return latest;
            }
        }

        public ThermalFrame[] History() { lock (gate) return history.Copy(); }
        public void Reset(bool pause, bool preserve = false)
        {
            lock (gate)
            {
                epoch++; next = 0;
                if (preserve) history.Gap(DateTime.UtcNow); else history.Clear();
                latest = ThermalFrame.Empty(pause ? ThermalStatus.Paused : ThermalStatus.Waiting);
            }
        }
        public void Stop() { lock (gate) { stopped = true; epoch++; history.Clear(); } }
    }
}
