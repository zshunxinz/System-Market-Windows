using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace SystemMarket
{
    // 只读 Windows 已启用的 IPv4/IPv6 TCP EStats。不启动跟踪会话，不开启计数，不采集数据包。
    internal static class AppTcpSource
    {
        private const int Af4 = 2, Af6 = 23, OwnerPidConnections = 4, OwnerModuleConnections = 7;
        private const uint SmallBuffer = 122, AccessDenied = 5, WaitTimeout = 258;
        internal const int DataSize = 96, MaxTableBytes = 4 * 1024 * 1024;
        private const int MaxTargetRows = 256;
        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        private static extern uint GetExtendedTcpTable(IntPtr table, ref uint bytes, [MarshalAs(UnmanagedType.Bool)] bool order, int family, int tableClass, uint reserved);
        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        private static extern uint GetExtendedUdpTable(IntPtr table, ref uint bytes, [MarshalAs(UnmanagedType.Bool)] bool order, int family, int tableClass, uint reserved);
        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        private static extern uint GetPerTcpConnectionEStats(IntPtr row, int kind, IntPtr rw, uint rwVersion, uint rwSize,
            IntPtr ros, uint rosVersion, uint rosSize, IntPtr rod, uint rodVersion, uint rodSize);
        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        private static extern uint GetPerTcp6ConnectionEStats(IntPtr row, int kind, IntPtr rw, uint rwVersion, uint rwSize,
            IntPtr ros, uint rosVersion, uint rosSize, IntPtr rod, uint rodVersion, uint rodSize);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        internal static int RowSize(bool ipv6, bool stamp)
        { return ipv6 ? (stamp ? 192 : 56) : (stamp ? 160 : 24); }
        internal static int TableHead(bool stamp) { return stamp ? 8 : 4; }
        private sealed class Owner : IDisposable
        {
            public readonly ProcIdentity Identity;
            private readonly IntPtr handle;
            public Owner(ProcIdentity identity)
            { Identity = identity; handle = Native.OpenProcess(0x00101000, false, identity.Pid); }
            public bool StillSame()
            {
                if (handle == IntPtr.Zero || WaitForSingleObject(handle, 0) != WaitTimeout) return false;
                long start, exit, kernel, user;
                return Native.GetProcessTimes(handle, out start, out exit, out kernel, out user) && start == Identity.Start;
            }
            public void Dispose() { if (handle != IntPtr.Zero) Native.CloseHandle(handle); }
        }

        private static int OffsetPid(bool ipv6) { return ipv6 ? 52 : 20; }
        private static int OffsetState(bool ipv6) { return ipv6 ? 48 : 0; }

        private static void Family(bool ipv6, Dictionary<int, Owner> owners, AppTcpSnapshot target, Func<bool> canceled)
        {
            uint result = ReadFamily(ipv6, true, owners, target, canceled);
            if (result != 0 && !canceled())
            {
                if (result == AccessDenied) target.PermissionLimited = true;
                result = ReadFamily(ipv6, false, owners, target, canceled);
            }
            if (result == AccessDenied) target.PermissionLimited = true;
            if (result != 0) target.TableLimited = true;
            else target.Tables++;
        }

        private static uint ReadFamily(bool ipv6, bool stamp, Dictionary<int, Owner> owners, AppTcpSnapshot target, Func<bool> canceled)
        {
            int klass = stamp ? OwnerModuleConnections : OwnerPidConnections;
            uint bytes = 0;
            uint rc = GetExtendedTcpTable(IntPtr.Zero, ref bytes, false, ipv6 ? Af6 : Af4, klass, 0);
            if (rc != SmallBuffer) return rc;
            for (int tries = 0; tries < 3 && !canceled(); tries++)
            {
                if (bytes < 4 || bytes > MaxTableBytes) return SmallBuffer;
                uint capacity = bytes;
                IntPtr table = Marshal.AllocHGlobal((int)capacity);
                try
                {
                    rc = GetExtendedTcpTable(table, ref bytes, false, ipv6 ? Af6 : Af4, klass, 0);
                    if (rc == SmallBuffer) continue;
                    if (rc != 0) return rc;
                    int count = Marshal.ReadInt32(table), start = TableHead(stamp), stride = RowSize(ipv6, stamp);
                    if (count == 0) return 0;
                    if (count < 0 || capacity < start || count > (capacity - start) / stride) return 13;
                    Decode(ipv6, stamp, table, start, stride, count, owners, target, canceled);
                    return 0;
                }
                finally { Marshal.FreeHGlobal(table); }
            }
            return rc;
        }

        private static void Decode(bool ipv6, bool stamp, IntPtr table, int start, int stride, int count,
            Dictionary<int, Owner> owners, AppTcpSnapshot target, Func<bool> canceled)
        {
            IntPtr rowArg = IntPtr.Zero, rw = IntPtr.Zero, rod = IntPtr.Zero;
            try
            {
                if (stamp)
                {
                    rowArg = Marshal.AllocHGlobal(ipv6 ? 52 : 20);
                    rw = Marshal.AllocHGlobal(1); rod = Marshal.AllocHGlobal(DataSize);
                }
                for (int i = 0; i < count && !canceled(); i++)
                {
                    var row = IntPtr.Add(table, start + i * stride);
                    int state = Marshal.ReadInt32(row, OffsetState(ipv6));
                    // 仅统计有数据阶段的当前连接，不统计监听、握手或 Time Wait 条目。
                    if (state < 5 || state > 10) continue;
                    int pid = Marshal.ReadInt32(row, OffsetPid(ipv6));
                    Owner owner;
                    if (!owners.TryGetValue(pid, out owner)) continue;
                    if (target.Connections >= MaxTargetRows) { target.TableLimited = true; break; }
                    long created = stamp ? Marshal.ReadInt64(row, ipv6 ? 56 : 24) : 0;
                    if (created > 0 && created < owner.Identity.Start) continue;
                    if (!owner.StillSame()) { target.TableLimited = true; continue; }
                    int seen;
                    target.RowsByPid.TryGetValue(pid, out seen);
                    target.RowsByPid[pid] = seen + 1;
                    target.Connections++;
                    if (!stamp || created <= 0) { target.NoConnectionIdentity++; continue; }

                    byte[] simple = MakeSimpleRow(ipv6, row, state);
                    Marshal.Copy(simple, 0, rowArg, simple.Length);
                    Marshal.WriteByte(rw, 0);
                    // 首先读 EnableCollection，只有明确启用才读取并采用动态字节。
                    uint rc = Stats(ipv6, rowArg, rw, IntPtr.Zero, 0);
                    if (rc != 0) { if (rc == AccessDenied) target.PermissionLimited = true; else target.TableLimited = true; continue; }
                    if (Marshal.ReadByte(rw) != 1) { target.NotEnabled++; continue; }
                    Marshal.WriteByte(rw, 0);
                    rc = Stats(ipv6, rowArg, rw, rod, DataSize);
                    if (rc != 0) { if (rc == AccessDenied) target.PermissionLimited = true; else target.TableLimited = true; continue; }
                    if (Marshal.ReadByte(rw) != 1 || !owner.StillSame()) { target.TableLimited = true; continue; }
                    string key = (ipv6 ? "6:" : "4:") + owner.Identity.Start.ToString(CultureInfo.InvariantCulture) + ":" +
                        created.ToString(CultureInfo.InvariantCulture) + ":" + Convert.ToBase64String(simple, 4, simple.Length - 4);
                    target.Counters[key] = new AppTcpCounter(pid, unchecked((ulong)Marshal.ReadInt64(rod)), unchecked((ulong)Marshal.ReadInt64(rod, 16)));
                }
            }
            finally
            {
                if (rod != IntPtr.Zero) Marshal.FreeHGlobal(rod);
                if (rw != IntPtr.Zero) Marshal.FreeHGlobal(rw);
                if (rowArg != IntPtr.Zero) Marshal.FreeHGlobal(rowArg);
            }
        }

        private static uint Stats(bool ipv6, IntPtr row, IntPtr rw, IntPtr rod, uint length)
        {
            return ipv6 ? GetPerTcp6ConnectionEStats(row, 1, rw, 0, 1, IntPtr.Zero, 0, 0, rod, 0, length) :
                GetPerTcpConnectionEStats(row, 1, rw, 0, 1, IntPtr.Zero, 0, 0, rod, 0, length);
        }

        internal static byte[] MakeSimpleRow(bool ipv6, IntPtr row, int state)
        {
            var simple = new byte[ipv6 ? 52 : 20];
            if (ipv6)
            {
                // OWNER_MODULE: 地址、范围号和端口在前；MIB_TCP6ROW 的 state 在前。
                Marshal.Copy(row, simple, 4, 48);
            }
            else
            {
                Marshal.Copy(IntPtr.Add(row, 4), simple, 4, 16);
            }
            Array.Copy(BitConverter.GetBytes(state), simple, 4);
            // 高 16 位未定义，清掉后才能稳定匹配同一连接。
            foreach (int offset in ipv6 ? new[] { 24, 48 } : new[] { 8, 16 })
            { simple[offset + 2] = 0; simple[offset + 3] = 0; }
            return simple;
        }

        private static void Udp(bool ipv6, Dictionary<int, Owner> owners, AppTcpSnapshot sample, Func<bool> canceled)
        {
            // UDP 只有端点所有者信息；端点存在不能代表正在传输，更不能推算字节。
            uint bytes = 0;
            int family = ipv6 ? Af6 : Af4;
            const int ownerPid = 1;
            uint rc = GetExtendedUdpTable(IntPtr.Zero, ref bytes, false, family, ownerPid, 0);
            if (rc != SmallBuffer) { if (rc == AccessDenied) sample.PermissionLimited = true; return; }
            for (int tries = 0; tries < 3 && !canceled(); tries++)
            {
                if (bytes < 4 || bytes > MaxTableBytes) return;
                uint capacity = bytes;
                IntPtr table = Marshal.AllocHGlobal((int)capacity);
                try
                {
                    rc = GetExtendedUdpTable(table, ref bytes, false, family, ownerPid, 0);
                    if (rc == SmallBuffer) continue;
                    if (rc != 0) { if (rc == AccessDenied) sample.PermissionLimited = true; return; }
                    int stride = ipv6 ? 28 : 12, count = Marshal.ReadInt32(table);
                    if (count < 0 || count > (capacity - 4) / stride) return;
                    sample.UdpTables++;
                    for (int i = 0; i < count && !canceled(); i++)
                    {
                        int pid = Marshal.ReadInt32(table, 4 + i * stride + stride - 4);
                        Owner owner;
                        if (!owners.TryGetValue(pid, out owner)) continue;
                        int seen;
                        sample.UdpByPid.TryGetValue(pid, out seen);
                        sample.UdpByPid[pid] = seen + 1;
                        sample.UdpEndpoints++;
                    }
                    return;
                }
                finally { Marshal.FreeHGlobal(table); }
            }
        }

        public static AppTcpSnapshot Capture(ProcIdentity[] members, Func<bool> canceled)
        {
            var sample = new AppTcpSnapshot { MemberTargets = members.Length };
            var owners = new Dictionary<int, Owner>();
            try
            {
                foreach (var member in members.Take(128))
                {
                    if (canceled()) return sample;
                    if (owners.ContainsKey(member.Pid)) { sample.TableLimited = true; continue; }
                    owners.Add(member.Pid, new Owner(member));
                }
                foreach (int key in owners.Keys.ToArray())
                {
                    if (owners[key].StillSame()) continue;
                    owners[key].Dispose(); owners.Remove(key);
                }
                if (owners.Count > 0)
                {
                    Family(false, owners, sample, canceled);
                    if (!canceled()) Family(true, owners, sample, canceled);
                    if (!canceled()) Udp(false, owners, sample, canceled);
                    if (!canceled()) Udp(true, owners, sample, canceled);
                }
                foreach (var owner in owners.Values)
                {
                    int pid = owner.Identity.Pid;
                    if (owner.StillSame()) { sample.Verified++; continue; }
                    int seen;
                    if (sample.RowsByPid.TryGetValue(pid, out seen)) sample.Connections -= seen;
                    if (sample.UdpByPid.TryGetValue(pid, out seen)) sample.UdpEndpoints -= seen;
                    foreach (var key in sample.Counters.Where(c => c.Value.Pid == pid).Select(c => c.Key).ToArray())
                        sample.Counters.Remove(key);
                    sample.TableLimited = true;
                }
            }
            catch (DllNotFoundException) { sample.TableLimited = true; }
            catch (EntryPointNotFoundException) { sample.TableLimited = true; }
            finally { foreach (var handle in owners.Values) handle.Dispose(); }
            return sample;
        }
    }

    internal struct AppTcpCounter
    {
        public readonly int Pid;
        public readonly ulong Send, Receive;
        public AppTcpCounter(int pid, ulong send, ulong receive) { Pid = pid; Send = send; Receive = receive; }
    }

    internal sealed class AppTcpSnapshot
    {
        public int Connections, Tables, MemberTargets, Verified, NotEnabled, NoConnectionIdentity, UdpTables, UdpEndpoints;
        public bool TableLimited, PermissionLimited;
        // 端点签名仅短时保存在内存，供相邻两次同一连接做差；不显示或写日志。
        public readonly Dictionary<string, AppTcpCounter> Counters = new Dictionary<string, AppTcpCounter>(StringComparer.Ordinal);
        public readonly Dictionary<int, int> RowsByPid = new Dictionary<int, int>();
        public readonly Dictionary<int, int> UdpByPid = new Dictionary<int, int>();
    }

    internal sealed class AppTcpTotals
    {
        private AppTcpSnapshot previous;
        private long tick;
        public int Pairs { get; private set; }
        public double? SendRate { get; private set; }
        public double? ReceiveRate { get; private set; }
        public double? TotalSend { get; private set; }
        public double? TotalReceive { get; private set; }
        public void Add(AppTcpSnapshot now, long at)
        {
            Pairs = 0; SendRate = ReceiveRate = null;
            double dt = (at - tick) / (double)Stopwatch.Frequency;
            if (previous != null && dt > .25 && dt <= 3.5)
            {
                double send = 0, receive = 0;
                foreach (var entry in now.Counters)
                {
                    AppTcpCounter old;
                    if (!previous.Counters.TryGetValue(entry.Key, out old) || old.Pid != entry.Value.Pid ||
                        entry.Value.Send < old.Send || entry.Value.Receive < old.Receive) continue;
                    // 新连接、计数重置不作为可连续计数样本。真实的 0 增量依旧保留。
                    send += entry.Value.Send - old.Send;
                    receive += entry.Value.Receive - old.Receive;
                    Pairs++;
                }
                if (Pairs > 0)
                {
                    SendRate = send / dt; ReceiveRate = receive / dt;
                    TotalSend = (TotalSend ?? 0) + send; TotalReceive = (TotalReceive ?? 0) + receive;
                }
            }
            previous = now; tick = at;
        }
        public void ClearKeys() { previous = null; }
    }
}
