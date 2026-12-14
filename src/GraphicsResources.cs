using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace SystemMarket
{
    internal sealed class GraphicsReading
    {
        public string Adapter, Engine;
        public double? Busy, Dedicated;
    }

    internal sealed class GraphicsCounterRow
    {
        public string Instance;
        public double Number;
        public GraphicsCounterRow(string instance, double number) { Instance = instance; Number = number; }
    }

    internal static class GraphicsCounters
    {
        private const uint MoreData = 0x800007D2, DoubleNoCap = 0x8200;
        private static readonly Regex Device = new Regex(@"^(?:pid_[0-9]+_)?luid_0x([0-9a-f]{1,8})_0x([0-9a-f]{1,8})_phys_([0-9]+)(.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Engine = new Regex(@"^_eng_([0-9]+)_engtype_([a-z0-9 _]+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        [StructLayout(LayoutKind.Sequential)]
        private struct PdhItem { public IntPtr Name; public Native.PdhValue Value; }
        [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW", ExactSpelling = true)]
        private static extern uint CounterArray(IntPtr counter, uint format, ref uint size, out uint entries, IntPtr buffer);
        [DllImport("pdh.dll", EntryPoint = "PdhGetCounterInfoW", ExactSpelling = true)]
        private static extern uint CounterInfo(IntPtr counter, int explain, ref uint size, IntPtr result);
        [DllImport("pdh.dll", EntryPoint = "PdhAddCounterW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint AddLocalized(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll", ExactSpelling = true)]
        private static extern uint PdhRemoveCounter(IntPtr counter);

        // 先求同一适配器物理节点的每个引擎的跨进程总占用，再挑最忙引擎，而非叠加不同引擎。
        internal static GraphicsReading[] Aggregate(IEnumerable<GraphicsCounterRow> engineRows, IEnumerable<GraphicsCounterRow> memoryRows)
        {
            var busy = new Dictionary<string, Dictionary<string, Tuple<double, string>>>();
            var result = new Dictionary<string, GraphicsReading>();
            foreach (var row in memoryRows)
            {
                Match m;
                string key = Key(row, out m);
                if (key == null || m.Groups[4].Length != 0 || !ValidValue(row.Number) || row.Number > 1099511627776d) continue;
                GraphicsReading value;
                if (!result.TryGetValue(key, out value)) result[key] = value = new GraphicsReading { Adapter = key };
                // 若实例重名，绝不相加。冲突则放弃该适配器的内存读数。
                if (!value.Dedicated.HasValue && value.Engine == null) { value.Dedicated = row.Number; value.Engine = ""; }
                else if (value.Dedicated != row.Number) value.Dedicated = null;
            }
            foreach (var row in engineRows)
            {
                Match m;
                string key = Key(row, out m);
                if (key == null || !ValidValue(row.Number) || row.Number > 104) continue;
                Match eng = Engine.Match(m.Groups[4].Value);
                if (!eng.Success) continue;
                Dictionary<string, Tuple<double, string>> byEngine;
                if (!busy.TryGetValue(key, out byEngine)) busy[key] = byEngine = new Dictionary<string, Tuple<double, string>>();
                string id = eng.Groups[1].Value;
                Tuple<double, string> prior;
                byEngine.TryGetValue(id, out prior);
                byEngine[id] = Tuple.Create((prior == null ? 0 : prior.Item1) + row.Number, eng.Groups[2].Value);
            }
            foreach (var pair in busy)
            {
                GraphicsReading v;
                if (!result.TryGetValue(pair.Key, out v)) result[pair.Key] = v = new GraphicsReading { Adapter = pair.Key };
                var engine = pair.Value.OrderByDescending(x => x.Value.Item1).ThenBy(x => x.Key, StringComparer.Ordinal).First().Value;
                v.Busy = Math.Min(100, engine.Item1); v.Engine = engine.Item2;
            }
            return result.Values.OrderBy(x => x.Adapter, StringComparer.Ordinal).ToArray();
        }

        private static bool ValidValue(double x) { return x >= 0 && !Double.IsNaN(x) && !Double.IsInfinity(x); }
        private static string Key(GraphicsCounterRow row, out Match match)
        {
            match = Device.Match(row.Instance ?? "");
            if (!match.Success) return null;
            return match.Groups[1].Value.PadLeft(8, '0').ToUpperInvariant() + ":" +
                match.Groups[2].Value.PadLeft(8, '0').ToUpperInvariant() + " / " + match.Groups[3].Value;
        }

        private static IntPtr Add(IntPtr query, string english)
        {
            IntPtr temp;
            if (Native.PdhAddEnglishCounter(query, english, IntPtr.Zero, out temp) != 0) return IntPtr.Zero;
            uint size = 0;
            if (CounterInfo(temp, 0, ref size, IntPtr.Zero) != MoreData || size == 0 || size > 65536) return temp;
            int allocation = (int)size;
            IntPtr memory = Marshal.AllocHGlobal(allocation);
            try
            {
                int fullpath = 24 + 2 * IntPtr.Size;
                if (CounterInfo(temp, 0, ref size, memory) != 0 || size > allocation || size < fullpath + IntPtr.Size) return temp;
                IntPtr ptr = Marshal.ReadIntPtr(memory, fullpath);
                long offset = ptr.ToInt64() - memory.ToInt64();
                if (offset < 0 || offset >= size || (offset & 1) != 0) return temp;
                string localized = Marshal.PtrToStringUni(ptr, (int)((size - offset) / 2)).Split('\0')[0];
                IntPtr counter;
                if (String.IsNullOrEmpty(localized) || AddLocalized(query, localized, IntPtr.Zero, out counter) != 0) return temp;
                PdhRemoveCounter(temp);
                return counter;
            }
            finally { Marshal.FreeHGlobal(memory); }
        }

        private static GraphicsCounterRow[] ReadArray(IntPtr counter)
        {
            if (counter == IntPtr.Zero) return new GraphicsCounterRow[0];
            uint bytes = 0, count;
            if (CounterArray(counter, DoubleNoCap, ref bytes, out count, IntPtr.Zero) != MoreData || bytes == 0 || bytes > 4194304)
                return new GraphicsCounterRow[0];
            int capacity = (int)bytes, stride = Marshal.SizeOf(typeof(PdhItem));
            IntPtr buffer = Marshal.AllocHGlobal(capacity);
            try
            {
                if (CounterArray(counter, DoubleNoCap, ref bytes, out count, buffer) != 0 || count > capacity / stride || bytes > capacity)
                    return new GraphicsCounterRow[0];
                var list = new List<GraphicsCounterRow>();
                for (int i = 0; i < count; i++)
                {
                    var item = (PdhItem)Marshal.PtrToStructure(IntPtr.Add(buffer, i * stride), typeof(PdhItem));
                    long offset = item.Name.ToInt64() - buffer.ToInt64();
                    if (item.Value.Status > 1 || offset < count * stride || offset >= bytes || (offset & 1) != 0) continue;
                    string name = Marshal.PtrToStringUni(item.Name, Math.Min(256, (int)((bytes - offset) / 2))).Split('\0')[0];
                    list.Add(new GraphicsCounterRow(name, item.Value.Number));
                }
                return list.ToArray();
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        // 请求才创建 PDH 查询；第二次采样建立速率差分，失焦/关闭后在等待期内即可取消。
        internal static GraphicsReading[] Read(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            IntPtr query;
            if (Native.PdhOpenQuery(null, IntPtr.Zero, out query) != 0 || query == IntPtr.Zero) return new GraphicsReading[0];
            try
            {
                IntPtr engines = Add(query, @"\GPU Engine(*)\Utilization Percentage");
                IntPtr memory = Add(query, @"\GPU Adapter Memory(*)\Dedicated Usage");
                if (engines == IntPtr.Zero && memory == IntPtr.Zero) return new GraphicsReading[0];
                if (Native.PdhCollectQueryData(query) != 0) return new GraphicsReading[0];
                if (token.WaitHandle.WaitOne(550)) token.ThrowIfCancellationRequested();
                if (Native.PdhCollectQueryData(query) != 0) return new GraphicsReading[0];
                token.ThrowIfCancellationRequested();
                return Aggregate(ReadArray(engines), ReadArray(memory));
            }
            finally { Native.PdhCloseQuery(query); }
        }

        internal static string Bytes(double? amount)
        {
            if (!amount.HasValue) return "未读到";
            double n = amount.Value;
            if (n < 1048576) return (n / 1024d).ToString("0.0", CultureInfo.InvariantCulture) + " KiB";
            if (n < 1073741824) return (n / 1048576d).ToString("0.0", CultureInfo.InvariantCulture) + " MiB";
            return (n / 1073741824d).ToString("0.00", CultureInfo.InvariantCulture) + " GiB";
        }
    }
}
