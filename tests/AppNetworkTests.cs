using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SystemMarket
{
    internal static class AppNetworkTests
    {
        public static void Run()
        {
            var f = Stopwatch.Frequency;
            var total = new AppTcpTotals();
            var none = new AppTcpSnapshot();
            total.Add(none, 10 * f);
            Assert(!total.SendRate.HasValue && !total.TotalReceive.HasValue, "missing remains missing");
            var first = Sample("a", 7, 880, 400);
            total.Add(first, 11 * f);
            Assert(!total.SendRate.HasValue && !total.TotalReceive.HasValue, "first sample never imports cumulative bytes");
            total.Add(Sample("a", 7, 880, 400), 12 * f);
            Assert(total.Pairs == 1 && total.SendRate == 0 && total.ReceiveRate == 0, "a real zero is measurable");
            total.Add(Sample("a", 7, 900, 470), 13 * f);
            Assert(total.SendRate == 20 && total.ReceiveRate == 70 && total.TotalReceive == 70, "directional delta");
            total.Add(Sample("a", 7, 925, 500), 17 * f);
            Assert(total.Pairs == 0 && total.TotalSend == 20, "missing intervals do not bridge or erase previous interval");
            total.Add(Sample("a", 7, 4, 8), 18 * f);
            Assert(total.Pairs == 0 && !total.ReceiveRate.HasValue, "reset delta rejected");
            total.Add(Sample("same tuple, new socket creation", 7, 934, 512), 19 * f);
            Assert(total.Pairs == 0, "reopened tuple never inherits old counters");
            total.Add(Sample("same tuple, new socket creation", 8, 949, 530), 20 * f);
            Assert(total.Pairs == 0, "changed process owner rejected");
            TestRow();
            Console.WriteLine("PASS NETWORK: missing vs zero, deltas, resets, time/identity gaps, WDK row wire layouts");
        }

        private static AppTcpSnapshot Sample(string key, int pid, ulong send, ulong receive)
        {
            var result = new AppTcpSnapshot();
            result.Counters[key] = new AppTcpCounter(pid, send, receive);
            return result;
        }

        private static void Assert(bool b, string message)
        { if (!b) throw new InvalidOperationException("App network: " + message); }

        private static void TestRow()
        {
            Assert(AppTcpSource.RowSize(false, false) == 24 && AppTcpSource.RowSize(false, true) == 160,
                "IPv4 owner PID/module sizes");
            Assert(AppTcpSource.RowSize(true, false) == 56 && AppTcpSource.RowSize(true, true) == 192,
                "IPv6 owner PID/module sizes");
            Assert(AppTcpSource.TableHead(false) == 4 && AppTcpSource.TableHead(true) == 8 && AppTcpSource.DataSize == 96, "WDK alignment");
            IntPtr row = Marshal.AllocHGlobal(192);
            try
            {
                Marshal.Copy(new byte[192], 0, row, 192);
                Marshal.WriteInt32(row, 20, unchecked((int)0xCDEF4601));
                Marshal.WriteInt32(row, 44, unchecked((int)0xFEDC0207));
                Marshal.WriteInt32(row, 24, 0x11111111);
                var simple = AppTcpSource.MakeSimpleRow(true, row, 5);
                Assert(simple.Length == 52 && BitConverter.ToInt32(simple, 0) == 5, "IPv6 EStats input begins with state");
                Assert(BitConverter.ToInt32(simple, 24) == 0x4601 && BitConverter.ToInt32(simple, 48) == 0x0207 &&
                    BitConverter.ToInt32(simple, 28) == 0x11111111, "IPv6 addresses and low ports preserved");
                Marshal.WriteInt32(row, 8, unchecked((int)0xFEFE6902));
                Marshal.WriteInt32(row, 16, unchecked((int)0xABCD3334));
                simple = AppTcpSource.MakeSimpleRow(false, row, 8);
                Assert(simple.Length == 20 && BitConverter.ToInt32(simple, 0) == 8 &&
                    BitConverter.ToInt32(simple, 8) == 0x6902 && BitConverter.ToInt32(simple, 16) == 0x3334, "IPv4 normalized EStats row");
            }
            finally { Marshal.FreeHGlobal(row); }
        }
    }
}
