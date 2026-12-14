using System;
using System.Diagnostics;
using System.Linq;

namespace SystemMarket
{
    // No fixtures pretending to be live. These samples exist only in the test runner.
    internal static class CoreTests
    {
        private static long F = Stopwatch.Frequency;
        private static readonly DateTime Anchor = new DateTime(2026, 12, 14, 8, 0, 0, DateTimeKind.Utc);
        private static int passed;

        public static int Main()
        {
            try
            {
                Test("CPU delta, PID reuse, and discontinuities", DeltaAndIdentity);
                Test("System busy time excludes idle exactly once", BusyTime);
                Test("Ranking is stable and limited to five readable active entries", Rank);
                Test("OHLC uses real samples and points to the peak snapshot", Ohlc);
                Test("No fake zero, no fabricated continuity across gaps", Gaps);
                Test("Historical process remains after that process exits", Historical);
                Test("Retention is bounded by elapsed time", Retention);
                Test("Clock changes cannot move a sample to another slot", ClockChange);
                Test("A watched process that ranks sixth is still captured", WatchedOutOfRank);
                Test("Replay chooses the test maximum, not the system candle maximum", TestPeakIsSeparate);
                Test("Replay rejects recycled PID, out-of-run samples and expired run", ReplayIdentity);
                Test("RAM uses total minus available, including missing vs genuine zero", MemoryTrace);
                Test("Startup chart narrows the view without compressing gaps", AdaptiveHistory);
                Test("CSV is aggregate-only, invariant and leaves gaps empty", CsvExport);
                Test("Interop structs use the expected Windows byte layout", InteropLayout);
                Test("Network deltas are per adapter and gaps across adapter membership are not spikes", NetworkDelta);
                Test("Counter reset invalidates only its direction; genuinely idle is zero", NetworkReset);
                Test("Disk and network bars do not borrow a partial directional sample", IoCharts);
                Test("Dynamic chart axes preserve peaks with metric-appropriate minimums", ChartScale);
                Test("Theme policy honors forced mode or learns the system mode", ThemeResolution);
                Test("Seconds, minutes, hours and days use real, correctly bounded candles", CandleFrames);
                Test("Long buckets survive restart with the correct high time and without process data", PersistedFrames);
                Test("Time-of-day gaps remain missing and the second tape cannot be rebuilt after exit", GappedFrames);
                Test("Daily grouping follows local midnight and respects daylight-saving length", DailyCalendar);
                Test("Persisted history trims by policy and skips malformed rows", RetentionAndMalformed);
                Test("Manual mark preserves true pre/post samples and rapid repeats do not move it", IncidentBracket);
                Test("Newest completed record remains available during a new capture", IncidentPrevious);
                Test("Stopped and gapped capture is explicitly partial", IncidentPartial);
                Test("Process increase ranks separately from absolute load and rejects PID reuse", IncidentIncrease);
                Test("Incident is session-only by default; opt-in file reopens with no paths", IncidentPrivacy);
                Test("Corrupt or truncated incident archive is ignored", IncidentCorrupt);
                Test("An in-flight pre-mark sample is retained and stale gaps never wrap", IncidentInFlight);
                Test("Rank freezes between three-second publishes and ties keep previous order", StableRankTiming);
                Test("Rank reorders under sustained load and removes a stopped process", StableRankMoves);
                Test("Packaged or exact-path targets exclude different apps, sessions, recycled parents", WatchGrouping);
                Test("Application restart creates a new segment; single PID never follows a reused PID", WatchRestart);
                Test("Unknown or partial application samples never become totals; commit stays separate", WatchCoverage);
                Test("Watch history is bounded; duplicate watches are idempotent and cap at three", WatchBounds);
                Test("Process EX/EX2 and power interop match Windows field sizes", WatchInterop);
                Test("Desktop watch choice replaces the pin, rejects unknown ids and clears with unwatch", DesktopPin);
                Test("Watch plots keep missing observations and power or process restart discontinuities", WatchPlotGaps);
                Test("Desktop memory chooses one honest data definition for the full window", WatchPlotMemory);
                Test("Quick replay points to the original peak and exact process snapshot", QuickReplay);
                Test("Desktop layout preserves distinct and in-bounds chart and rank on wide screens", DesktopLayout);
                Test("Application hover lookup never copies values into a long gap", WatchHover);
                Test("Temperature uses package and independently labels GPU core and hotspot", ThermalNames);
                Test("AMD Tdie and Tctl/Tdie are distinct and prefer die when given", ThermalAmd);
                Test("No temperature zero, foreign types, partial tail or made-up fallback", ThermalMissing);
                Test("Temperature expiration, future and session boundaries are strict", ThermalExpiry);
                Test("Temperature reader follows midnight rotation and reads only approved file types", ThermalRotation);
                Test("Large append-only temperature logs read the last complete row", ThermalTail);
                Test("Temperature pauses and source changes invalidate outstanding reads", ThermalPause);
                Test("Native WDDM and Windows PDH temperature units differ", NativeTemperatureUnits);
                Test("Windows firmware zones are separate from CPU package and GPU main sensors", NativeTemperatureNames);
                Test("Interop sizes match the Windows SDK for adapter and PDH structures", NativeTemperatureInterop);
                Test("Native temperature reads are opt-in, paced and cancelled on source or state switch", NativeTemperatureOptIn);
                Test("Desktop and tray rank contains five measured entries, never six", StableRankFive);
                Test("Continuous thermal cadence is opt-in and stops under power pause", ContinuousThermalCadence);
                Test("Thermal timeline keeps separate sensors and disconnects missing and paused samples", ThermalWatchLine);
                Test("Thermal history ignores repeated source rows and is bounded", ThermalHistoryBounds);
                Test("Disk diagnostic distinguishes valid zero, unavailable, partial and failure", OptionalDiskState);
                Test("Persistent app watch restoration and corruption guard", PersistWatchTests.Run);
                Test("GPU per-adapter busiest-engine and dedicated memory cases", GraphicsCountersTests.Main);
                WatchSegmentTests.Run(Test);
                Test("Short TCP observation verifies local identity, byte-counter coverage and reset", AppNetworkTests.Run);
                Console.WriteLine("PASS: " + passed + " tests");
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }

        private static void Test(string name, Action a)
        { a(); passed++; Console.WriteLine("PASS " + name); }
        private static void Check(bool ok, string name)
        { if (!ok) throw new InvalidOperationException(name); }

        private static Snapshot Sample(long seq, long second, double? cpu, params ProcessPoint[] top)
        { return new Snapshot(seq, Anchor.AddSeconds(second), F * second, cpu, "test", top, top.Length); }

        private static void DeltaAndIdentity()
        {
            var previous = new ProcessCounter(42, 1000, 300, "test.exe");
            var current = new ProcessCounter(42, 1000, 10000300, "test.exe");
            Check(CpuMath.ProcessShare(previous, current, 1, 4) == 25, "One busy core on 4 is 25%");
            Check(CpuMath.ProcessShare(previous, current, 2, 4) == 12.5, "Actual interval is used");
            Check(CpuMath.ProcessShare(null, current, 1, 4) == null, "No baseline is not zero");
            Check(CpuMath.ProcessShare(previous, new ProcessCounter(42, 2000, 1000, "other.exe"), 1, 4) == null, "PID reuse");
            Check(CpuMath.ProcessShare(current, previous, 1, 4) == null, "Counter reset");
            Check(CpuMath.ProcessShare(previous, current, 50, 4) == null, "No cross-sleep averaging");
            Check(CpuMath.ProcessShare(previous, current, .05, 4) == null, "Reject too short interval");
        }

        private static void BusyTime()
        {
            Check(CpuMath.BusyTime(10, 20, 10, 20, 45, 35) == 80, "10 idle out of 50");
            Check(CpuMath.BusyTime(10, 20, 10, 20, 30, 10) == 0, "Genuine 0% is allowed");
            Check(CpuMath.BusyTime(10, 20, 10, 10, 20, 10) == null, "No progress");
            Check(CpuMath.BusyTime(10, 20, 10, 30, 21, 13) == null, "Invalid counters");
        }

        private static void Rank()
        {
            var input = Enumerable.Range(1, 9).Select(i => new ProcessPoint(i, 1, "test", i == 1 ? 0 : i % 4));
            var rows = CpuMath.Rank(input);
            Check(rows.Length == 5 && rows[0].Pid == 3 && rows[1].Pid == 7 && rows.All(x => x.Percent > 0), "Stable Top 5");
        }

        private static void Ohlc()
        {
            var bars = MarketHistory.BuildCandles(new[] { Sample(1, 1802, 12), Sample(2, 1803, 81), Sample(3, 1804, 3), Sample(4, 1805, 81), Sample(5, 1806, 27) });
            var bar = bars.Last();
            Check(bar.Open == 12 && bar.High == 81 && bar.Low == 3 && bar.Close == 27, "O/H/L/C");
            Check(bar.PeakSample.Sequence == 2 && bar.ValidSamples == 5, "Equal peak uses first true sample");
        }

        private static void Gaps()
        {
            var bars = MarketHistory.BuildCandles(new[] { Sample(1, 1830, 54), Sample(2, 1831, null), Sample(3, 1890, null), Sample(4, 1891, 8) });
            Check(bars.Length == 30 && bars[bars.Length - 2].Open == null && bars[bars.Length - 2].PeakSample == null, "Entire missing slot");
            Check(bars.Last().Low == 8 && bars.Last().ValidSamples == 1, "Missing sample cannot become low = 0");
            Check(bars[bars.Length - 3].High == 54, "Previous data preserved");
            Check(MarketHistory.BuildCandles(new Snapshot[0]).Length == 0, "Empty startup");
        }

        private static void Historical()
        {
            var early = new ProcessPoint(88, 111, "burst.exe", 32);
            var reused = new ProcessPoint(88, 222, "new.exe", 2);
            var book = new MarketHistory();
            var peak = Sample(1, 1802, 78, early);
            book.Add(peak);
            book.Add(Sample(2, 1804, 55, reused));
            book.Add(Sample(3, 1834, 17, reused));
            var selected = MarketHistory.BuildCandles(book.Copy()).First(x => x.Slot == MarketHistory.SlotFor(peak.Tick));
            Check(selected.PeakSample.Utc == peak.Utc && selected.PeakSample.Top[0].Name == "burst.exe" &&
                  selected.PeakSample.Top[0].StartFileTime != reused.StartFileTime, "Historical process and sample stayed associated");
        }

        private static void Retention()
        {
            var book = new MarketHistory();
            for (int i = 1; i <= 1900; i++) book.Add(Sample(i, i, 10));
            var records = book.Copy();
            Check(records.Length == 900 && records.First().Sequence == 1001 && records.Last().Sequence == 1900, "Wall clock is not used for eviction");
        }

        private static void ClockChange()
        {
            var first = Sample(1, 1801, 33);
            var shifted = new Snapshot(2, first.Utc.AddDays(-1), first.Tick + 2 * F, 44, "test", new ProcessPoint[0], 0);
            var bar = MarketHistory.BuildCandles(new[] { first, shifted }).Last();
            Check(bar.ValidSamples == 2 && bar.PeakSample.Utc == shifted.Utc && bar.Slot == MarketHistory.SlotFor(first.Tick), "Monotonic slot, actual UTC anchor retained");
        }

        private static Snapshot Full(long seq, long second, double? cpu, MemoryPoint memory, ProcessPoint test, params ProcessPoint[] top)
        {
            return new Snapshot(seq, Anchor.AddSeconds(second), F * second, cpu, "test", top, top.Length, memory, test);
        }

        private static void WatchedOutOfRank()
        {
            var test = new TestIdentity(900, 702, 1800 * F, 1811 * F);
            var weak = new ProcessPoint(900, 702, "ours.exe", .02);
            var points = Enumerable.Range(1, 8).Select(i => new ProcessPoint(i, 300, "ordinary", i)).Concat(new[] { weak }).ToArray();
            var ranked = CpuMath.Rank(points);
            Check(ranked.Length == 5 && !ranked.Any(test.Matches), "Test should not reach the public Top 5");
            var capture = TestReplay.FindWatchedPoint(points, test, 1809 * F);
            Check(capture == weak, "Our process retained outside Top 5");
            var shot = Full(1, 1809, 55, null, capture, ranked);
            Check(TestReplay.Peak(new[] { shot }, test) == shot, "One click returns that historical sample");
        }

        private static void TestPeakIsSeparate()
        {
            var target = new TestIdentity(22, 17, 1800 * F, 1810 * F);
            var systemHigh = Full(5, 1803, 88, null, new ProcessPoint(22, 17, "test", 1));
            var testHigh = Full(6, 1807, 38, null, new ProcessPoint(22, 17, "test", 5));
            var tied = Full(7, 1808, 31, null, new ProcessPoint(22, 17, "test", 5));
            var latest = Full(8, 1812, 4, null, null);
            var data = new[] { systemHigh, testHigh, tied, latest };
            Check(MarketHistory.BuildCandles(data).Last().PeakSample == systemHigh, "System chart should retain chart peak");
            Check(TestReplay.Peak(data, target) == testHigh, "Test peak is the first tied sample in the test run, even after exit");
        }

        private static void ReplayIdentity()
        {
            var t = new TestIdentity(90, 222, 1801 * F, 1811 * F);
            var other = new ProcessPoint(90, 333, "recycled.exe", 90);
            var same = new ProcessPoint(90, 222, "test.exe", .01);
            var zero = new ProcessPoint(90, 222, "test.exe", 0);
            Check(TestReplay.FindWatchedPoint(new[] { other }, t, 1802 * F) == null, "Ignore same numeric PID");
            Check(TestReplay.FindWatchedPoint(new[] { same }, t, 1800 * F) == null, "Ignore pre-launch capture");
            Check(TestReplay.Peak(new[] { Full(1, 1812, 55, null, same) }, t) == null, "Ignore capture after test");
            var measuredZero = Full(2, 1809, null, null, zero);
            Check(TestReplay.Peak(new[] { measuredZero }, t) == measuredZero, "Genuine zero is measured, and process-only measurement does not require an available whole-system counter");
            Check(!TestReplay.Expired(t, (1811 + 899) * F) && TestReplay.Expired(t, (1811 + 900) * F), "Clock uses monotonic test exit");
        }

        private static void MemoryTrace()
        {
            Check(MemoryPoint.FromAvailable(0, 0) == null && MemoryPoint.FromAvailable(10, 15) == null, "Invalid memory counters");
            var zero = MemoryPoint.FromAvailable(1000, 1000);
            Check(zero.UsedBytes == 0 && zero.Percent == 0, "Valid RAM reading of zero");
            var active = MemoryPoint.FromAvailable(16000, 4000);
            Check(active.UsedBytes == 12000 && active.Percent == 75, "RAM used = total minus available");
            var readings = new[] { Full(1, 1800, 40, zero, null), Full(2, 1801, 20, null, null), Full(3, 1802, null, active, null) };
            var cpu = MarketHistory.BuildCandles(readings).Last();
            var ram = MarketHistory.BuildCandles(readings, ChartMetric.Memory).Last();
            Check(cpu.High == 40 && ram.Open == 0 && ram.High == 75 && ram.Close == 75 && ram.ValidSamples == 2, "Shared history, independent metric peaks and gaps");
        }

        private static void AdaptiveHistory()
        {
            var records = new[] { Sample(1, 1800, 10), Sample(2, 1860, 20) };
            var bars = MarketHistory.BuildCandles(records, ChartMetric.Cpu, true);
            Check(bars.Length == 10 && !bars[8].Open.HasValue && bars[7].Open == 10 && bars[9].Open == 20, "Cold start has five minutes but internal gap stays in place");
            Check(MarketHistory.BuildCandles(new[] { Sample(1, 1000, 10), Sample(2, 2500, 20) }, ChartMetric.Cpu, true).Length == 30,
                "Startup fitting never expands the 15-minute viewport");
        }

        private static void CsvExport()
        {
            var row = new Snapshot(1, Anchor.AddSeconds(1808), 1808 * F, 12.125, "test",
                new[] { new ProcessPoint(99, 32, "=secret()", 3) }, 1, MemoryPoint.FromAvailable(8000, 3000), null,
                new IoPoint(512.5, 16), new IoPoint(0, null));
            var gap = Full(2, 1810, null, null, null);
            var old = System.Threading.Thread.CurrentThread.CurrentCulture;
            try
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
                string s = HistoryExport.Csv(new[] { row, gap });
                var lines = s.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                Check(s.Contains(",12.125,5000,8000,62.5,512.5,16,0,") && lines.Length == 3 && lines[2].EndsWith(",,,,,,,,"), "Stable decimal and missing fields");
                Check(!s.Contains("secret") && !s.Contains("pid") && lines.All(x => x.Split(',').Length == 9), "CSV has aggregate columns only");
            }
            finally { System.Threading.Thread.CurrentThread.CurrentCulture = old; }
        }

        private static void InteropLayout()
        {
            var marshalSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.MemoryStatus));
            var offset = System.Runtime.InteropServices.Marshal.OffsetOf(typeof(Native.MemoryStatus), "AvailablePhysical");
            Check(marshalSize == 64 && offset.ToInt32() == 16, "MEMORYSTATUSEX native size and field offset");
        }

        private static System.Collections.Generic.Dictionary<string, AdapterTotals> Net(params object[] values)
        {
            var result = new System.Collections.Generic.Dictionary<string, AdapterTotals>();
            for (int i = 0; i < values.Length; i += 3)
                result.Add((string)values[i], new AdapterTotals(Convert.ToInt64(values[i + 1]), Convert.ToInt64(values[i + 2])));
            return result;
        }

        private static void NetworkDelta()
        {
            var baseline = Net("A", 100, 400, "B", 500, 300);
            var later = Net("A", 900, 600, "B", 900, 500);
            var io = IoMath.NetworkRate(baseline, later, 2);
            Check(io.First == 600 && io.Second == 200 && io.Total == 800, "Use pairwise difference and measured duration");
            Check(IoMath.NetworkRate(baseline, Net("C", 8000000, 9000000, "B", 900, 500), 1) == null, "Same count, new interface");
            Check(IoMath.NetworkRate(baseline, Net("B", 900, 500), 1) == null, "Removed interface");
            Check(IoMath.NetworkRate(null, later, 1) == null && IoMath.NetworkRate(baseline, later, 45) == null, "First point and sleep gap absent");
        }

        private static void NetworkReset()
        {
            var baseline = Net("A", 800, 500);
            var reset = IoMath.NetworkRate(baseline, Net("A", 20, 550), 1);
            Check(reset.First == null && reset.Second == 50 && reset.Total == null, "Only invalid direction is missing");
            var idle = IoMath.NetworkRate(baseline, baseline, 1);
            Check(idle.First == 0 && idle.Second == 0 && idle.Total == 0, "True zero is retained");
        }

        private static void IoCharts()
        {
            var empty = new ProcessPoint[0];
            var a = new Snapshot(1, Anchor, 1800 * F, 2, "test", empty, 0, null, null, new IoPoint(300, 120), new IoPoint(42, null));
            var b = new Snapshot(2, Anchor, 1802 * F, 9, "test", empty, 0, null, null, new IoPoint(2048, 1000), new IoPoint(0, 0));
            var disk = MarketHistory.BuildCandles(new[] { a, b }, ChartMetric.Disk).Last();
            var net = MarketHistory.BuildCandles(new[] { a, b }, ChartMetric.Network).Last();
            Check(disk.Open == 420 && disk.High == 3048 && disk.PeakSample == b, "IO rate based on read plus write");
            Check(net.Open == 0 && net.High == 0 && net.ValidSamples == 1, "Unavailable sent bytes are not substituted with zero");
        }

        private static void ChartScale()
        {
            Check(IoMath.Scale(ChartMetric.Cpu, 3.2) == 10 && IoMath.Scale(ChartMetric.Cpu, 31) == 50, "Low CPU is readable");
            Check(IoMath.Scale(ChartMetric.Memory, 45) == 100, "Physical memory scale stays stable");
            Check(IoMath.Scale(ChartMetric.Disk, 2049) == 4096 && IoMath.Scale(ChartMetric.Network, 0) == 1024,
                "Rate axis has a sensible minimum and never clips high samples");
        }

        private static void ThemeResolution()
        {
            Check(Appearance.Resolve(ThemeMode.Dark, true).IsDark, "Forced dark ignores light system");
            Check(!Appearance.Resolve(ThemeMode.Light, false).IsDark, "Forced light ignores dark system");
            Check(Appearance.Resolve(ThemeMode.System, false).IsDark && !Appearance.Resolve(ThemeMode.System, true).IsDark, "Follow system");
            Check(Palette.Dark.Text.ToArgb() != Palette.Light.Text.ToArgb() &&
                Palette.Dark.Panel.ToArgb() != Palette.Light.Panel.ToArgb(), "Themes are visually distinct");
        }

        private static Snapshot At(long seq, DateTime u, double? v, params ProcessPoint[] rows)
        { return new Snapshot(seq, u, 2000 * F + seq * F, v, "test", rows, rows.Length); }

        private static void CandleFrames()
        {
            var now = new DateTime(2026, 12, 14, 10, 8, 0, DateTimeKind.Utc);
            var raw = new[] { At(1, now.AddSeconds(1), 10), At(2, now.AddSeconds(2), 31), At(3, now.AddSeconds(3), 3),
                At(4, now.AddSeconds(4), 22), At(5, now.AddSeconds(6), 16), At(6, now.AddSeconds(7), null) };
            var book = new MarketSeries(null, TimeZoneInfo.Utc, now);
            foreach (var p in raw) book.Add(p);
            var one = book.View(raw, ChartMetric.Cpu, KPeriod.Second, now.AddSeconds(8));
            var s2 = one.Single(b => b.StartUtc == now.AddSeconds(2));
            Check(s2.Open == 31 && s2.High == 31 && s2.Low == 31 && s2.Close == 31 && s2.ValidSamples == 1, "One second, one real sample");
            var five = book.View(raw, ChartMetric.Cpu, KPeriod.FiveSeconds, now.AddSeconds(8));
            var group = five.Single(b => b.StartUtc == now);
            Check(group.Open == 10 && group.High == 31 && group.Low == 3 && group.Close == 22 && group.PeakSample == raw[1], "Five-second real OHLC");
            foreach (KPeriod period in new[] { KPeriod.Minute, KPeriod.Hour, KPeriod.Day })
            {
                var bar = book.View(raw, ChartMetric.Cpu, period, now.AddSeconds(8)).Last();
                Check(bar.Open == 10 && bar.High == 31 && bar.Low == 3 && bar.Close == 16 && bar.ValidSamples == 5 &&
                    bar.StartUtc == KClock.Start(now, period, TimeZoneInfo.Utc) &&
                    bar.EndUtc == KClock.Next(bar.StartUtc, period, TimeZoneInfo.Utc), "Multi-period aggregation and alignment " + period);
            }
        }

        private static void PersistedFrames()
        {
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sm-test-" + Guid.NewGuid().ToString("N"));
            string file = System.IO.Path.Combine(dir, "bars.tsv");
            try
            {
                var now = new DateTime(2026, 12, 14, 2, 55, 0, DateTimeKind.Utc);
                var store = new MarketSeries(file, TimeZoneInfo.Utc, now);
                var proc = new ProcessPoint(22976, 5, "must-not-be-written.exe", 10);
                var one = At(4, now.AddSeconds(1), 40, proc);
                var two = At(5, now.AddSeconds(3), 50, proc);
                var newest = At(6, now.AddSeconds(8), 20, proc);
                // Input arrives out-of-order after a clock change: then choose O/C by actual UTC.
                store.Add(newest); store.Add(one); store.Add(two); store.Flush();
                var text = System.IO.File.ReadAllText(file);
                Check(!text.Contains("must-not-be-written") && !text.Contains("22976"), "No process names or IDs");
                var reopen = new MarketSeries(file, TimeZoneInfo.Utc, now.AddSeconds(15));
                foreach (KPeriod p in new[] { KPeriod.Minute, KPeriod.Hour, KPeriod.Day })
                {
                    var loaded = reopen.View(new Snapshot[0], ChartMetric.Cpu, p, now.AddSeconds(15)).Last();
                    Check(loaded.Open == 40 && loaded.High == 50 && loaded.Close == 20 && loaded.PeakUtc == two.Utc &&
                        loaded.PeakSample == null, "Preserve true values without phantom process rows " + p);
                }
                Check(reopen.View(new Snapshot[0], ChartMetric.Cpu, KPeriod.Second, now.AddSeconds(15)).Length == 0, "No raw second reconstruction");
                reopen.Add(At(8, now.AddSeconds(17), 65)); reopen.Flush();
                var overwritten = new MarketSeries(file, TimeZoneInfo.Utc, now.AddSeconds(20)).View(new Snapshot[0], ChartMetric.Cpu, KPeriod.Minute, now.AddSeconds(20)).Last();
                Check(overwritten.High == 65 && overwritten.ValidSamples == 4, "Atomic replacement actually updates the stored bars");
            }
            finally { if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true); }
        }

        private static void GappedFrames()
        {
            var t = new DateTime(2026, 12, 14, 16, 11, 0, DateTimeKind.Utc);
            var one = At(1, t, 20); var two = At(2, t.AddMinutes(3), 6);
            var book = new MarketSeries(null, TimeZoneInfo.Utc, t);
            book.Add(one); book.Add(two);
            var bars = book.View(new[] { one, two }, ChartMetric.Cpu, KPeriod.Minute, two.Utc);
            Check(bars.Length >= 14 && bars.Last().Open == 6, "Current bucket displayed");
            Check(bars.Single(x => x.StartUtc == t.AddMinutes(1)).High == null &&
                  bars.Single(x => x.StartUtc == t.AddMinutes(2)).Open == null, "Gaps are real gaps, not zeros");
        }

        private static void DailyCalendar()
        {
            var china = TimeZoneInfo.CreateCustomTimeZone("Test-08", TimeSpan.FromHours(8), "Test", "Test");
            var a = new DateTime(2026, 12, 14, 15, 59, 59, DateTimeKind.Utc);
            var b = a.AddSeconds(1);
            Check(KClock.Start(a, KPeriod.Day, china) == new DateTime(2026, 12, 13, 16, 0, 0, DateTimeKind.Utc) &&
                KClock.Start(b, KPeriod.Day, china) == b, "Beijing local midnight");
            var ap = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 2, DayOfWeek.Sunday);
            var fall = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 11, 1, DayOfWeek.Sunday);
            var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2020, 1, 1),
                new DateTime(2030, 12, 31), TimeSpan.FromHours(1), ap, fall);
            var east = TimeZoneInfo.CreateCustomTimeZone("Test-E", TimeSpan.FromHours(-5), "Test-E", "EST", "EDT", new[] { rule });
            var spring = KClock.Start(new DateTime(2026, 3, 8, 16, 0, 0, DateTimeKind.Utc), KPeriod.Day, east);
            var autumn = KClock.Start(new DateTime(2026, 11, 1, 16, 0, 0, DateTimeKind.Utc), KPeriod.Day, east);
            Check((KClock.Next(spring, KPeriod.Day, east) - spring).TotalHours == 23 &&
                (KClock.Next(autumn, KPeriod.Day, east) - autumn).TotalHours == 25, "Days follow local calendar, not fixed 24h");
        }

        private static void RetentionAndMalformed()
        {
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sm-corrupt-" + Guid.NewGuid().ToString("N"));
            string file = System.IO.Path.Combine(dir, "bars.tsv");
            try
            {
                var t = new DateTime(2026, 12, 14, 3, 10, 0, DateTimeKind.Utc);
                var store = new MarketSeries(file, TimeZoneInfo.Utc, t);
                store.Add(At(1, t.AddDays(-120), 55));
                store.Add(At(2, t, 33));
                store.Flush();
                System.IO.File.AppendAllText(file, "broken\n86400\t1\t0\t50\t1\t1\t1\t12\tNaN\t1\t5\n");
                var again = new MarketSeries(file, TimeZoneInfo.Utc, t);
                Check(again.View(new Snapshot[0], ChartMetric.Cpu, KPeriod.Day, t).Last().Close == 33, "Malformed trailing rows do not poison valid history");
                again.Add(At(1, t.AddMinutes(5), 14)); again.Flush();
                Check(!System.IO.File.ReadAllText(file).Contains(t.AddDays(-120).Date.Ticks.ToString()), "Old data pruned");
            }
            finally { if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true); }
        }

        private static Snapshot Frame(long second, double? cpu)
        { return new Snapshot(second, Anchor.AddSeconds(second), F * second, cpu, "test", new ProcessPoint[0], 0); }

        private static void IncidentBracket()
        {
            var book = new IncidentBook(null, false);
            for (int i = 100; i <= 162; i++) book.Publish(Frame(i, i == 160 ? 90 : 10), new ProcessPoint[0]);
            Check(book.Mark(F * 162 + F / 2, Anchor.AddSeconds(162.5)), "Record created");
            Check(!book.Mark(F * 163, Anchor.AddSeconds(163)), "No duplicate during capture");
            var draft = book.Read(F * 164);
            Check(draft.Active && draft.MarkUtc == Anchor.AddSeconds(162.5) && draft.Points[0].OffsetMs == -59500 &&
                draft.Points.Last().OffsetMs == -500 && draft.Peak().Utc == Anchor.AddSeconds(160), "Exact pre-window and actual peak");
            for (int i = 163; i <= 194; i++) book.Publish(Frame(i, 2), new ProcessPoint[0]);
            var final = book.Read(F * 194);
            Check(!final.Active && !final.Partial && final.Points.Last().OffsetMs == 29500 &&
                final.Points.All(p => p.OffsetMs <= 30000) && final.Peak().Cpu == 90, "Window closes without extraneous samples");
        }

        private static void IncidentPrevious()
        {
            var book = new IncidentBook(null, false);
            book.Publish(Frame(70, 99), new ProcessPoint[0]);
            book.Mark(F * 71, Anchor.AddSeconds(71));
            book.Publish(Frame(100, 4), new ProcessPoint[0]);
            var earlier = book.Read(F * 103, true);
            book.Mark(F * 111, Anchor.AddSeconds(111));
            Check(book.Read(F * 112, true) == earlier, "Cannot hide previous completed incident with new draft");
            Check(book.Read(F * 112).Active, "New capture visible independently");
        }

        private static void IncidentPartial()
        {
            var book = new IncidentBook(null, false);
            book.Publish(Frame(65, null), new ProcessPoint[0]);
            book.Mark(F * 66, Anchor.AddSeconds(66));
            book.Complete(F * 71);
            Check(book.Read(F * 80).Partial && book.Read(F * 80).Peak() == null &&
                book.Read(F * 80).Points.Length == 1, "Gap isn't synthetic zero");
            var later = new IncidentBook(null, false);
            later.Mark(F * 100, Anchor.AddSeconds(100));
            later.Publish(Frame(101, 50), new ProcessPoint[0]);
            Check(later.Read(F * 131).Partial, "Elapsed window without its final samples is still partial");
        }

        private static void IncidentIncrease()
        {
            var stable = new ProcessPoint(10, 9, "stable.exe", 35);
            var low = new ProcessPoint(11, 9, "burst.exe", 2);
            var high = new ProcessPoint(11, 9, "burst.exe", 24);
            var recycled = new ProcessPoint(10, 89, "different.exe", 55);
            var book = new IncidentBook(null, false);
            for (int i = 43; i <= 65; i++) book.Publish(Frame(i, 40), new[] { stable, low });
            book.Mark(F * 100, Anchor.AddSeconds(100));
            var peak = Frame(101, 80);
            book.Publish(peak, new[] { stable, high, recycled });
            book.Publish(Frame(129, 3), new ProcessPoint[0]); // Spike process has exited.
            var record = book.Read(F * 135);
            var during = record.Peak();
            var ranked = IncidentAnalysis.Compare(record, during, true);
            Check(ranked[0].AtPoint.Name == "burst.exe" && ranked[0].Increase == 22, "Rank actual changes above already-busy and unknown");
            Check(ranked.Last().AtPoint.Name == "different.exe" && ranked.Last().Baseline == null, "PID reuse has no historical baseline");
            Check(IncidentAnalysis.Compare(record, during, false)[0].AtPoint.Name == "different.exe", "Absolute order is explicit and separate");
        }

        private static void IncidentPrivacy()
        {
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sm-incident-" + Guid.NewGuid().ToString("N"));
            string path = System.IO.Path.Combine(dir, "incident.bin");
            try
            {
                var book = new IncidentBook(path, false);
                long birth = Anchor.AddYears(-1).ToFileTimeUtc();
                book.Publish(Frame(98, 50), new[] { new ProcessPoint(32, birth, @"C:\Users\PrivateUser\app.exe", 21) });
                book.Mark(F * 100, Anchor.AddSeconds(100));
                book.Publish(Frame(125, 0), new ProcessPoint[0]);
                var captured = book.Read(F * 131);
                book.Flush();
                Check(!System.IO.File.Exists(path) && captured.Peak().Cpu == 50, "Default is RAM only");
                Check(book.SetKeep(true), "Opt in");
                book.Flush();
                var reload = new IncidentBook(path, true).Read(F * 200, true);
                Check(reload != null && (reload.MarkUtc - Anchor).TotalSeconds == 100 &&
                    reload.Peak().Observed.Single().Name == "app.exe" && reload.Peak().OffsetMs == -2000, "Archive reopens with exact offsets and basename only");
                Check(!System.Text.Encoding.UTF8.GetString(System.IO.File.ReadAllBytes(path)).Contains("PrivateUser"), "Private path absent");
                book.SetKeep(false);
                Check(!System.IO.File.Exists(path) && book.Read(F * 200, true) != null, "Opt-out removes disk record without deleting current RAM view");
            }
            finally { if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true); }
        }

        private static void IncidentCorrupt()
        {
            string p = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sm-trunc-" + Guid.NewGuid().ToString("N"));
            try
            {
                System.IO.File.WriteAllBytes(p, new byte[] { 0x53, 0x4d, 0x49, 0x35, 0x08 });
                Check(IncidentFile.Load(p) == null, "Bad or truncated file cannot poison global startup");
            }
            finally { System.IO.File.Delete(p); }
        }

        private static void IncidentInFlight()
        {
            var book = new IncidentBook(null, false);
            book.Publish(Frame(98, 10), new ProcessPoint[0]);
            book.Mark(100 * F, Anchor.AddSeconds(100));
            book.Publish(Frame(99, 83), new ProcessPoint[0]);
            var draft = book.Read(102 * F);
            Check(draft.Points.Length == 2 && draft.Peak().OffsetMs == -1000, "Keep late publication of the already-measured pre-marker sample");
            book.Publish(Frame(3000000, 45), new ProcessPoint[0]);
            var done = book.Read(3000000 * F);
            Check(done.Partial && done.Points.Length == 2, "Very long suspend cannot overflow into the captured window");
        }

        private static ProcessPoint P(ProcIdentity p, double cpu)
        { return new ProcessPoint(p.Pid, p.Start, p.Name, cpu); }

        private static ProcIdentity Person(int pid, long start, string name, int session, string id, string path)
        { return new ProcIdentity(pid, start, name, session, id, path); }

        private static void StableRankTiming()
        {
            var rank = new StableCpuRank();
            var one = Person(1, 1, "one", 1, "", "");
            var two = Person(2, 2, "two", 1, "", "");
            rank.Publish(100 * F, Anchor, new[] { P(one, .2), P(two, .7) }, false);
            rank.Publish(101 * F, Anchor, new[] { P(one, .3), P(two, .7) }, true);
            Check(rank.Current.Rows.Length == 0, "Do not publish early or extrapolate");
            rank.Publish(102 * F, Anchor, new[] { P(one, .3), P(two, .7) }, true);
            rank.Publish(103 * F, Anchor, new[] { P(one, .3), P(two, .7) }, true);
            var first = rank.Current;
            Check(first.Rows[0].Pid == 2, "Order actual weighted CPU");
            rank.Publish(104 * F, Anchor, new[] { P(one, .6), P(two, .333) }, true);
            rank.Publish(105 * F, Anchor, new[] { P(one, .6), P(two, .333) }, true);
            Check(Object.ReferenceEquals(rank.Current, first), "No visually moving rows between releases");
            rank.Publish(106 * F, Anchor, new[] { P(one, .6), P(two, .333) }, true);
            var tied = rank.Current.Rows;
            Check(tied[0].Percent == tied[1].Percent && tied[0].Pid == 2, "Identical displayed values keep last rank");
        }

        private static void StableRankMoves()
        {
            var rank = new StableCpuRank();
            var a = Person(1, 1, "a", 1, "", ""); var b = Person(2, 2, "b", 1, "", "");
            for (int i = 0; i <= 9; i++)
                rank.Publish((100 + i) * F, Anchor, i < 7 ? new[] { P(a, 15), P(b, 2) } : new[] { P(a, 10), P(b, 63) }, i != 0);
            Check(rank.Current.Rows[0].Pid == 2, "Sustained change moves the task to rank #1");
            for (int i = 10; i <= 12; i++) rank.Publish((100 + i) * F, Anchor, new[] { P(a, 8) }, true);
            Check(rank.Current.Rows.Length == 1 && rank.Current.Rows[0].Pid == 1, "No ghost stopped process");
            rank.Publish(171 * F, Anchor, new ProcessPoint[0], false);
            Check(rank.Current.Rows.Length == 0, "Gap never extrapolates the prior ranking");
        }

        private static void WatchGrouping()
        {
            var dir = "C:/Apps/Chat";
            var root = Person(20, 20, "Chat.exe", 1, "Example.Chat!App", dir + "/Chat.exe");
            var good = Person(21, 21, "Helper.exe", 1, "", dir + "/internal/Helper.exe");
            var badOuter = Person(22, 24, "Browser.exe", 1, "", "C:/Apps/Browser/Browser.exe");
            var badName = Person(23, 25, "Chat.exe", 1, "", "C:/Else/Chat.exe");
            var badSession = Person(24, 25, "Chat.exe", 2, root.AppId, root.Path);
            var beforeParent = Person(26, 18, "Helper.exe", 1, "", dir + "/Helper.exe");
            var differentIdentity = Person(27, 22, "Helper.exe", 1, "Unrelated!App", dir + "/internal/Helper.exe");
            var parents = new System.Collections.Generic.Dictionary<int,int>
                { {21,20},{22,20},{26,20},{27,20} };
            var target = new WatchTarget(1, root, true);
            var found = WatchIdentity.Members(target, new[] { root, good, badOuter, badName, badSession, beforeParent, differentIdentity }, parents, null);
            Check(found.Select(p => p.Pid).SequenceEqual(new[] { 20, 21 }), "Conservative grouping, no borrowed browser");
            var nonPackage = Person(31, 40, "Other.exe", 1, "", dir + "/Other.exe");
            var samePath = Person(32, 42, "Other.exe", 1, "", dir + "/Other.exe");
            var wrongPath = Person(33, 44, "Other.exe", 1, "", "C:/Different/Other.exe");
            Check(WatchIdentity.Members(new WatchTarget(2, nonPackage, true), new[] { nonPackage, samePath, wrongPath }, null, null).Length == 2,
                "Exact executable grouping never guesses by basename");
        }

        private static void WatchRestart()
        {
            var book = new WatchBook();
            var one = Person(11, 10, "app", 1, "", "C:/App/app.exe");
            var next = Person(11, 50, "app", 1, "", one.Path);
            int group = book.Add(one, true); int single = book.Add(one, false);
            book.Observe(100 * F, Anchor, new[] { one }, null, new[] { P(one, 25) }, p => new ProcMemory(100, 140));
            book.Observe(101 * F, Anchor.AddSeconds(1), new ProcIdentity[0], null, new ProcessPoint[0], p => new ProcMemory());
            book.Observe(102 * F, Anchor.AddSeconds(2), new[] { next }, null, new[] { P(next, 30) }, p => new ProcMemory(200, 260));
            var history = book.View(group).History;
            Check(history.Length == 3 && history[0].Run == 1 && history[1].Cpu == null && history[2].Run == 2, "Preserve exit/relaunch boundary");
            Check(book.Latest(single).Members == 0 && !book.Latest(single).Cpu.HasValue, "Single PID doesn't follow recycled id");
        }

        private static void WatchCoverage()
        {
            var root = Person(10, 10, "app", 1, "", "C:/App/app.exe");
            var other = Person(11, 11, "app", 1, "", root.Path);
            var book = new WatchBook(); int id = book.Add(root, true);
            book.Observe(101 * F, Anchor, new[] { root, other }, null, new[] { P(root, 11) },
                p => p.Pid == root.Pid ? new ProcMemory(100, 180) : new ProcMemory(null, 99));
            var sample = book.Latest(id);
            Check(sample.Members == 2 && sample.CpuMeasured == 1 && sample.ResidentMeasured == 1 &&
                sample.Cpu == null && sample.PrivateResident == null && sample.PrivateCommit == 279, "No partial total or commit substitution");
            book.Observe(102 * F, Anchor, new[] { root, other }, null, new[] { P(root, 10), P(other, 0) }, p => new ProcMemory(150, 200));
            sample = book.Latest(id);
            Check(sample.Cpu == 10 && sample.PrivateResident == 300 && sample.PrivateCommit == 400, "Genuine idle and complete totals");
        }

        private static void WatchBounds()
        {
            var book = new WatchBook();
            var a = Person(1, 1, "a", 1, "", "a"); var b = Person(2, 2, "b", 1, "", "b");
            var c = Person(3, 3, "c", 1, "", "c"); var d = Person(4, 4, "d", 1, "", "d");
            int id = book.Add(a, true);
            Check(book.Add(a, true) == id && book.Add(b, true) > 0 && book.Add(c, true) > 0 && book.Add(d, true) == 0, "Duplicates and max watch slots");
            for (int i = 1; i <= 999; i++)
                book.Observe(i * F, Anchor, new[] { a }, null, new[] { P(a, 5) }, p => new ProcMemory(8, 9));
            var h = book.View(id).History;
            Check(h.Length <= 901 && h[0].Tick >= 99 * F, "Fifteen-minute bound independent of wall-clock changes");
        }

        private static void DesktopPin()
        {
            var book = new WatchBook();
            var a = Person(1, 10, "ChatGPT", 1, "chat!app", "C:/App/ChatGPT.exe");
            var b = Person(2, 30, "Code", 1, "", "C:/Code/Code.exe");
            int ia = book.Add(a, true), ib = book.Add(b, true);
            Check(book.DesktopId == 0 && book.View(ia).History.Length == 0, "No default pin or fake samples");
            Check(book.Find(a, true) == ia && book.Find(a, false) == 0, "Find reuses unambiguous scoped target");
            Check(book.SetDesktop(ia) && book.DesktopId == ia && book.SetDesktop(ib) && book.DesktopId == ib, "Exactly one pin");
            Check(!book.SetDesktop(999) && book.DesktopId == ib, "Unknown never replaces pin");
            book.Remove(ia);
            Check(book.DesktopId == ib && book.SetDesktop(0) && book.Targets().Length == 1, "Unpin leaves watch");
            book.SetDesktop(ib); book.Remove(ib);
            Check(book.DesktopId == 0 && book.View(ib) == null, "Removing pinned watch clears desktop selection");
        }

        private static void WatchPlotGaps()
        {
            var book = new WatchBook();
            var a = Person(1, 10, "ChatGPT", 1, "chat!app", "C:/App/ChatGPT.exe");
            var b = Person(1, 20, "ChatGPT", 1, "chat!app", "C:/App/ChatGPT.exe");
            int id = book.Add(a, true);
            book.Observe(100 * F, Anchor, new[] { a }, null, new[] { P(a, 0) }, p => new ProcMemory(100, 200));
            book.Observe(101 * F, Anchor, new[] { a }, null, new[] { P(a, 4) }, p => new ProcMemory(130, 200));
            book.Observe(102 * F, Anchor, new[] { a }, null, new ProcessPoint[0], p => new ProcMemory(132, 210), true, true);
            book.Observe(104 * F, Anchor, new[] { b }, null, new[] { P(b, 2) }, p => new ProcMemory(80, 190));
            book.Observe(110 * F, Anchor, new[] { b }, null, new[] { P(b, 1) }, p => new ProcMemory(75, 190));
            var h = book.View(id).History;
            Check(h[0].Cpu == 0 && h[2].Cpu == null && h[2].Discontinuity, "Valid zero and distinct missing with power discontinuity");
            Check(WatchTrend.Join(h[0], h[1]) && !WatchTrend.Join(h[1], h[2]) && !WatchTrend.Join(h[2], h[3]) &&
                !WatchTrend.Join(h[3], h[4]), "Discontinuity, new run, and timing gap stay disconnected");
        }

        private static void WatchPlotMemory()
        {
            var book = new WatchBook();
            var a = Person(1, 10, "chat", 1, "", "C:/App/chat.exe");
            int id = book.Add(a, true);
            book.Observe(100 * F, Anchor, new[] { a }, null, new[] { P(a, 0) }, p => new ProcMemory(100, 170));
            book.Observe(101 * F, Anchor, new[] { a }, null, new[] { P(a, 0) }, p => new ProcMemory(null, 185));
            var h = book.View(id).History;
            Check(WatchTrend.ChooseMemory(h) == WatchMemoryMetric.Resident &&
                !WatchTrend.Memory(h[1], WatchMemoryMetric.Resident).HasValue, "An intermittent failure is not filled with commit bytes");
            book.Observe(400 * F, Anchor, new[] { a }, null, new[] { P(a, 0) }, p => new ProcMemory(null, 190));
            book.Observe(402 * F, Anchor, new[] { a }, null, new[] { P(a, 0) }, p => new ProcMemory(null, 195));
            var recent = WatchTrend.Recent(book.View(id).History);
            Check(recent.Length == 2 && WatchTrend.ChooseMemory(recent) == WatchMemoryMetric.Commit &&
                WatchTrend.Memory(recent[1], WatchMemoryMetric.Commit) == 195, "Entire window has only separately labeled commit");
        }

        private static void QuickReplay()
        {
            var old = Sample(1, 99, 50);
            var low = Sample(2, 397, 7, new ProcessPoint(8, 7, "current", 2));
            var max = Sample(3, 398, 31, new ProcessPoint(3, 4, "compiler", 25));
            var gap = Sample(4, 400, null);
            var view = new RecentCpuTimeline(new[] { old, low, max, gap });
            Check(view.Start == 100 * F && view.End == 400 * F && view.Peaks.Count(p => p != null) == 1, "Fixed 5-minute horizon");
            Check(Object.ReferenceEquals(view.At(298d / 300), max) && view.At(298d / 300).Top[0].Name == "compiler",
                "Original sampled CPU peak and original owner share");
            Check(view.At(.5) == null && RecentCpuTimeline.Slot(1) == RecentCpuTimeline.Slots - 1, "No invented value in a missing slot");
        }

        private static void DesktopLayout()
        {
            foreach (var bounds in new[] { new System.Drawing.Rectangle(200, 100, 1100, 344), new System.Drawing.Rectangle(0, 0, 1240, 210),
                new System.Drawing.Rectangle(100, 30, 900, 286), new System.Drawing.Rectangle(100, 30, 620, 177) })
            {
                bool side = bounds.Width >= 840;
                var p = WallWatchLayout.Place(bounds, side, true);
                Check(!p.Main.IsEmpty && !p.Watch.IsEmpty && bounds.Contains(p.Main) && bounds.Contains(p.Watch), "Required cards remain inside desktop bounds");
                Check(!p.Main.IntersectsWith(p.Watch) && !p.Main.IntersectsWith(p.Rank) && !p.Rank.IntersectsWith(p.Watch), "No overlap");
                if (side) Check(!p.Rank.IsEmpty && bounds.Contains(p.Rank), "Desktop top rank preserved where space allows");
            }
            var small = WallWatchLayout.Place(new System.Drawing.Rectangle(0, 0, 510, 123), false, true);
            Check(!small.Main.IsEmpty && small.Watch.IsEmpty, "Tiny layouts preserve the default main chart");
        }

        private static void WatchHover()
        {
            var book = new WatchBook();
            var a = Person(1, 10, "chat", 1, "", "C:/App/chat.exe");
            int id = book.Add(a, true);
            book.Observe(100 * F, Anchor, new[] { a }, null, new[] { P(a, 0) }, p => new ProcMemory(100, 170));
            book.Observe(117 * F, Anchor, new[] { a }, null, new[] { P(a, 1) }, p => new ProcMemory(101, 172));
            var recent = WatchTrend.Recent(book.View(id).History);
            Check(WatchTrend.At(recent, 1) == recent[1] && WatchTrend.At(recent, 1 - 17d / 300) == recent[0], "Real timestamp and real values at either end");
            Check(WatchTrend.At(recent, 1 - 8d / 300) == null, "No synthetic hover value across gap");
        }

        private static ThermalFrame ParseTemp(string header, string body, DateTime now, DateTime? after = null)
        { return ThermalCsv.Parse(header, header + body, true, now, after ?? DateTime.MinValue, now, TimeZoneInfo.Utc); }

        private static string LocalCsvTime(DateTime utc)
        { return utc.ToString("G", System.Globalization.CultureInfo.InvariantCulture); }

        private static void ThermalNames()
        {
            string h = ",/intelcpu/0/temperature/8,/lpc/temp/temperature/0,/intelcpu/0/load/0,/gpu-nvidia/0/temperature/0,/gpu-nvidia/0/temperature/2,/gpu-nvidia/1/temperature/0\n" +
                "Time,\"CPU Package\",\"CPU Package\",\"CPU Package\",\"GPU Core\",\"GPU Hot Spot\",\"GPU Hot Spot\"\n";
            var frame = ParseTemp(h, LocalCsvTime(Anchor) + ",47.5,98,101,42,64,55\n", Anchor.AddSeconds(6));
            Check(frame.Status == ThermalStatus.Ready && frame.Readings.Length == 4, "Only properly typed and scoped supported sensors");
            Check(frame.Readings.Single(x => x.Kind == ThermalKind.CpuPackage).Celsius == 47.5, "Package source, not motherboard or CPU load");
            Check(frame.Readings.Count(x => x.Kind == ThermalKind.GpuHotspot) == 2, "Keep separate hotspot values, with adapter");
            Check(frame.Highlights().Select(x => x.Celsius.Value).SequenceEqual(new[] { 47.5, 42, 55 }), "Pick core for that adapter and accurately name hotspot-only adapter");
            Check(ThermalCsv.DeviceName("/gpu-nvidia/1") == "NVIDIA #2", "Independent adapter naming");
            Check(ThermalCsv.Split("A,\"name, with \"\"quotes\"\"\",5")[1] == "name, with \"quotes\"", "CSV quoting");
        }

        private static void ThermalAmd()
        {
            const string h = ",/amdcpu/0/temperature/0,/amdcpu/0/temperature/3,/amdcpu/1/temperature/1,/amdcpu/2/temperature/1\nTime,Core (Tctl),Core (Tdie),Core (Tctl/Tdie),Core (Tctl)\n";
            var frame = ParseTemp(h, LocalCsvTime(Anchor) + ",66,53,47.5,61\n", Anchor.AddSeconds(1));
            Check(frame.Readings.Length == 3 && frame.Readings[0].Kind == ThermalKind.CpuDie && frame.Readings[0].Celsius == 53, "Tdie preferred and not relabeled package");
            Check(frame.Readings[1].Label == "Tctl/Tdie" && frame.Readings[2].Label == "Tctl", "Keep source semantics");
        }

        private static void ThermalMissing()
        {
            const string h = ",/intelcpu/0/temperature/0,/gpu-amd/0/temperature/0,/gpu-amd/0/temperature/1,/gpu-amd/0/temperature/2,/gpu-amd/0/temperature/3\n" +
                "Time,CPU Package,GPU Core,GPU Hot Spot,GPU Memory Junction,GPU Board\n";
            var frame = ParseTemp(h, LocalCsvTime(Anchor) + ",0,NaN,160,75,62\n" + LocalCsvTime(Anchor.AddSeconds(2)) + ",46,49,52,76,63", Anchor.AddSeconds(3));
            Check(frame.Status == ThermalStatus.NoSensors && frame.Readings.Length == 3 && frame.Readings.All(x => !x.Celsius.HasValue), "Missing, sentinel, invalid, in-progress and unrelated reads not substituted");
            Check(frame.Highlights().Length == 0 && frame.Utc == Anchor, "Last complete record is used even when missing, no older temperatures filled in");
            Check(ParseTemp("x,y\nTime,CPU Package\n", "", Anchor).Status == ThermalStatus.Unavailable, "Reject arbitrary CSV");
        }

        private static void ThermalExpiry()
        {
            const string h = ",/intelcpu/0/temperature/0\nTime,CPU Package\n";
            string row = LocalCsvTime(Anchor) + ",48.0\n";
            Check(ParseTemp(h, row, Anchor.AddSeconds(45)).Status == ThermalStatus.Ready, "One incoming sample at boundary");
            Check(ParseTemp(h, row, Anchor.AddSeconds(46)).Status == ThermalStatus.Stale, "Do not expose stale sample as real time");
            Check(ParseTemp(h, row, Anchor.AddSeconds(-6)).Status == ThermalStatus.Stale, "Unreasonable future samples rejected");
            Check(ParseTemp(h, row, Anchor.AddSeconds(1), Anchor).Status == ThermalStatus.Stale, "Pre-resume sample rejected");
        }

        private static void ThermalRotation()
        {
            var p = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "system-market-thermal-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(p);
            try
            {
                var now = new DateTime(2026, 12, 15, 0, 0, 4, DateTimeKind.Utc);
                string h = ",/intelcpu/0/temperature/0\nTime,CPU Package\n";
                var old = System.IO.Path.Combine(p, "LibreHardwareMonitorLog-2026-12-14-3.csv");
                var current = System.IO.Path.Combine(p, "LibreHardwareMonitorLog-2026-12-15-1.csv");
                var notLogger = System.IO.Path.Combine(p, "LibreHardwareMonitorLog-2026-12-15-imported.csv");
                foreach (string name in new[] { old, current, notLogger })
                {
                    var utc = name == old ? now.AddSeconds(-6) : now.AddSeconds(-1);
                    System.IO.File.WriteAllText(name, h + LocalCsvTime(utc) + (name == old ? ",55" : name == current ? ",58" : ",96") + "\n");
                    System.IO.File.SetLastWriteTimeUtc(name, utc);
                }
                var latest = ThermalCsv.ReadFolder(p, now, DateTime.MinValue, TimeZoneInfo.Utc);
                Check(latest.Status == ThermalStatus.Ready && latest.Readings[0].Celsius == 58, "Per-session suffix and narrow filename allow list");
                System.IO.File.Delete(current);
                latest = ThermalCsv.ReadFolder(p, now, DateTime.MinValue, TimeZoneInfo.Utc);
                Check(latest.Status == ThermalStatus.Ready && latest.Readings[0].Celsius == 55, "Yesterday works around local midnight");
                Check(ThermalCsv.ReadFolder(p, now.AddMinutes(2), DateTime.MinValue, TimeZoneInfo.Utc).Status == ThermalStatus.Stale, "Expired log is never published");
            }
            finally { System.IO.Directory.Delete(p, true); }
        }

        private static void ThermalTail()
        {
            var p = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "system-market-long-" + Guid.NewGuid().ToString("N") + ".csv");
            try
            {
                string h = ",/intelcpu/0/temperature/0\nTime,CPU Package\n";
                string old = LocalCsvTime(Anchor.AddMinutes(-3)) + ",65.444\n";
                string fresh = LocalCsvTime(Anchor) + ",38.25\n";
                System.IO.File.WriteAllText(p, h + String.Concat(Enumerable.Repeat(old, 5200)) + fresh + LocalCsvTime(Anchor.AddSeconds(1)) + ",79");
                var frame = ThermalCsv.ReadFile(p, Anchor.AddSeconds(3), DateTime.MinValue, Anchor.AddSeconds(2), TimeZoneInfo.Utc);
                Check(frame.Status == ThermalStatus.Ready && frame.Readings[0].Celsius == 38.25, "Tail seek ignores unfinished concurrent append without full file read");
            }
            finally { System.IO.File.Delete(p); }
        }

        private static void ThermalPause()
        {
            using (var began = new System.Threading.ManualResetEvent(false))
            using (var release = new System.Threading.ManualResetEvent(false))
            using (var finished = new System.Threading.ManualResetEvent(false))
            {
                int reads = 0; var now = DateTime.UtcNow;
                var feed = new TemperatureFeed((source, clock, gate, zone) =>
                {
                    System.Threading.Interlocked.Increment(ref reads);
                    began.Set();
                    release.WaitOne(2000);
                    finished.Set();
                    return new ThermalFrame(ThermalStatus.Ready, now, new[] { new ThermalReading("i", "/intelcpu/0", "CPU Package", ThermalKind.CpuPackage, 42) });
                });
                try
                {
                    feed.Poll(0, now, false, false);
                    Check(!began.WaitOne(30), "Off never schedules a read");
                    feed.Configure(true, "log");
                    feed.Poll(F, now, true, false);
                    Check(!began.WaitOne(30) && feed.Latest(now).Status == ThermalStatus.Paused, "Pause never schedules");
                    feed.Poll(2 * F, now, false, false);
                    Check(began.WaitOne(1500), "Start asynchronous read on resume");
                    feed.Poll(3 * F, now, true, false);
                    feed.Configure(false, "log");
                    release.Set(); Check(finished.WaitOne(1500), "Worker released");
                    Check(feed.Latest(now).Status == ThermalStatus.Off && reads == 1 && feed.History().Length == 0, "Invalidate in-flight data on pause/disable");
                }
                finally { feed.Stop(); release.Set(); }
            }
        }

        private static void NativeTemperatureUnits()
        {
            Check(WindowsTemperature.GpuDegrees(497) == 49.7 && WindowsTemperature.GpuDegrees(0) == null &&
                WindowsTemperature.GpuDegrees(UInt32.MaxValue) == null, "GPU driver uses tenths of Celsius, no invalid sentinels");
            Check(Math.Abs(WindowsTemperature.ZoneDegrees(300).Value - 26.85) <= .051 &&
                !WindowsTemperature.ZoneDegrees(0).HasValue && !WindowsTemperature.ZoneDegrees(Double.NaN).HasValue,
                "Performance counter is whole Kelvin, not the WMI tenth-Kelvin convention");
            string[] example = WindowsTemperature.ReadMultiString("not-a-path\0\\Thermal Zone Information(TZ01)\\Temperature\0\0\\ignored\0");
            Check(example.Length == 1 && example[0].Contains("TZ01"), "MULTI_SZ stops at double null");
        }

        private static void NativeTemperatureNames()
        {
            var zone = new ThermalReading("z", "zone", "TZ", ThermalKind.SystemZone, 34.8, "系统温区 TZ");
            var gpu = new ThermalReading("g", "luid1", "WDDM", ThermalKind.GpuMain, 48.5, "NVIDIA #1");
            Check(!zone.IsCpu && zone.Display(true) == "系统温区" && zone.Display(false) == "系统温区 TZ", "No CPU naming");
            Check(gpu.Display(false) == "NVIDIA #1 主温度" && gpu.Kind != ThermalKind.GpuHotspot, "No unsupported hotspot or core claim");
            var frame = new ThermalFrame(ThermalStatus.Ready, Anchor, new[] { zone, gpu });
            Check(frame.Highlights().SequenceEqual(new[] { gpu, zone }), "One GPU plus an honestly labeled optional zone");
        }

        private static void NativeTemperatureInterop()
        {
            int n = IntPtr.Size;
            Check(System.Runtime.InteropServices.Marshal.SizeOf(typeof(WindowsTemperature.AdapterPerf)) == 64 &&
                System.Runtime.InteropServices.Marshal.OffsetOf(typeof(WindowsTemperature.AdapterPerf), "Temperature").ToInt32() == 56, "WDK temperature layout");
            Check(System.Runtime.InteropServices.Marshal.SizeOf(typeof(WindowsTemperature.Adapter)) == 20 &&
                System.Runtime.InteropServices.Marshal.SizeOf(typeof(WindowsTemperature.EnumAdapters)) == (n == 8 ? 16 : 8) &&
                System.Runtime.InteropServices.Marshal.SizeOf(typeof(WindowsTemperature.AdapterQuery)) == (n == 8 ? 24 : 16), "WDDM structures match native alignments");
            Check(System.Runtime.InteropServices.Marshal.OffsetOf(typeof(WindowsTemperature.PdhInfoPrefix), "FullPath").ToInt32() == 24 + 2 * n,
                "Localized full path offset");
        }

        private static void NativeTemperatureOptIn()
        {
            using (var started = new System.Threading.ManualResetEvent(false))
            using (var done = new System.Threading.ManualResetEvent(false))
            {
                var now = DateTime.UtcNow;
                var probe = new WindowsThermalProbe(delegate
                {
                    started.Set(); done.WaitOne(1800);
                    return new ThermalFrame(ThermalStatus.Ready, now,
                        new[] { new ThermalReading("g", "g", "WDDM", ThermalKind.GpuMain, 52) });
                });
                try
                {
                    Check(!probe.Request(F, false) && !started.WaitOne(25), "Nothing scheduled without active permission");
                    Check(probe.Request(2 * F, true) && started.WaitOne(2000), "User request queues exactly one read");
                    Check(!probe.Request(3 * F, true) && probe.Latest(now).Status == ThermalStatus.Reading, "No overlapping polling");
                    probe.Reset(true);
                    done.Set();
                    Check(probe.Latest(now).Status == ThermalStatus.Paused && probe.History().Length == 0, "Drop prior read after reset");
                    probe.Reset(false);
                    Check(System.Threading.SpinWait.SpinUntil(() => probe.Request(6 * F, true), 2000), "New explicit read after resume");
                    Check(System.Threading.SpinWait.SpinUntil(() => probe.Latest(now).Status == ThermalStatus.Ready, 2000), "Ready results only after new read");
                    Check(probe.History().Length == 1 && probe.Latest(now.AddSeconds(46)).Status == ThermalStatus.Stale,
                        "Genuine cache and expiration");
                }
                finally { done.Set(); probe.Stop(); }
            }
        }

        private static void StableRankFive()
        {
            var rank = new StableCpuRank();
            var all = Enumerable.Range(1, 6).Select(i => new ProcessPoint(i, i, "app" + i, 7 - i)).ToArray();
            for (int i = 0; i < 5; i++) rank.Publish((410 + i) * F, Anchor, all, i > 0);
            Check(rank.Current.Rows.Select(x => x.Pid).SequenceEqual(new[] { 1, 2, 3, 4, 5 }), "Stable sorted five entries");
            var fewer = all.Take(3).ToArray();
            for (int i = 5; i < 10; i++) rank.Publish((410 + i) * F, Anchor, fewer, true);
            Check(rank.Current.Rows.Length == 3, "Do not add invented filler rows");
        }

        private static void ContinuousThermalCadence()
        {
            Check(ThermalCadence.IntervalSeconds(false, false, true, false, false) == 0, "Migrated foreground preference must not enable background");
            Check(ThermalCadence.IntervalSeconds(true, true, false, false, false) == 10 &&
                ThermalCadence.IntervalSeconds(true, false, false, false, false) == 30, "Foreground and background paced");
            Check(ThermalCadence.IntervalSeconds(true, false, false, false, true) == 60, "Back off if hardware never reports a value");
            Check(ThermalCadence.IntervalSeconds(true, true, true, true, false) == 0, "System power/visibility pause takes priority");
        }

        private static void ThermalWatchLine()
        {
            var h = new ThermalHistory();
            var cpu = new ThermalReading("a", "cpu", "Package", ThermalKind.CpuPackage, 51);
            var zone = new ThermalReading("sys", "zone", "Zone", ThermalKind.SystemZone, 42, "系统温区 TZ");
            var gpu = new ThermalReading("b", "gpu", "WDDM", ThermalKind.GpuMain, 52, "GPU #1");
            h.Observe(new ThermalFrame(ThermalStatus.Ready, Anchor, new[] { cpu, zone, gpu }), Anchor);
            h.Observe(new ThermalFrame(ThermalStatus.Ready, Anchor.AddSeconds(10), new[] { gpu, cpu }), Anchor.AddSeconds(10));
            h.Gap(Anchor.AddSeconds(15));
            h.Observe(new ThermalFrame(ThermalStatus.Ready, Anchor.AddSeconds(25), new[] { zone, gpu }), Anchor.AddSeconds(25));
            var timeline = new ThermalTrend(h.Copy(), Anchor.AddSeconds(25), 5);
            var line = timeline.Tracks.Single(x => x.Sensor.Kind == ThermalKind.GpuMain);
            var actualCpu = timeline.Tracks.Single(x => x.Sensor.Kind == ThermalKind.CpuPackage);
            Check(timeline.Tracks.Count(x => x.Sensor.Kind == ThermalKind.SystemZone) == 1 && !actualCpu.Values[3].HasValue, "No ACPI stand-in for CPU");
            Check(timeline.Join(line, 0, 1) && !timeline.Join(line, 1, 2) && !timeline.Join(line, 2, 3), "Pause may be short but not bridged");
        }

        private static void ThermalHistoryBounds()
        {
            var h = new ThermalHistory();
            var s = new ThermalReading("b", "gpu", "WDDM", ThermalKind.GpuMain, 52, "GPU #1");
            for (int i = 0; i < 900; i++)
            {
                var utc = Anchor.AddSeconds(i * 10);
                var frame = new ThermalFrame(ThermalStatus.Ready, utc, new[] { s });
                h.Observe(frame, utc); h.Observe(frame, utc.AddSeconds(1));
            }
            var history = h.Copy();
            Check(history.Length <= 91 && history.Length > 2 &&
                history.Select(x => x.Utc).Distinct().Count() == history.Length, "15-minute bounded chronological history with repeat de-duplication");
        }

        private static void OptionalDiskState()
        {
            const uint unavailable = 0xC0000BB8;
            Check(PdhMeter.Classify(0, 0, 0, 0, false) == DiskReadState.Ready, "Measured 0 is ready");
            Check(PdhMeter.Classify(0, null, 0, unavailable, false) == DiskReadState.Partial, "Do not fabricate the missing direction");
            Check(PdhMeter.Classify(null, null, unavailable, unavailable, false) == DiskReadState.Unavailable, "Both providers unavailable");
            Check(PdhMeter.Classify(null, null, 8, 8, true) == DiskReadState.Waiting &&
                PdhMeter.Classify(null, null, 8, 8, false) == DiskReadState.Failed, "Warmup distinguished from read failure");
        }

        private static void WatchInterop()
        {
            int n = IntPtr.Size;
            int baseMemory = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.ProcessMemEx));
            int fullMemory = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.ProcessMemEx2));
            var privateSet = System.Runtime.InteropServices.Marshal.OffsetOf(typeof(Native.ProcessMemEx2), "PrivateWorkingSet");
            int power = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.SystemPower));
            int entry = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.ProcessEntry));
            Check(baseMemory == (n == 8 ? 80 : 44) && fullMemory == (n == 8 ? 96 : 56) && privateSet.ToInt32() == baseMemory,
                "EX2 contains the old struct and SIZE_T fields at native offsets");
            Check(power == 12 && entry == (n == 8 ? 568 : 556), "Power and Toolhelp ABI layout");
        }
    }
}
