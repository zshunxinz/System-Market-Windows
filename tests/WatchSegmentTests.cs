using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace SystemMarket
{
    internal static class WatchSegmentTests
    {
        private static readonly long F = Stopwatch.Frequency;
        private static readonly DateTime Start = new DateTime(2025, 1, 4, 0, 0, 0, DateTimeKind.Utc);
        private static readonly ProcIdentity P = new ProcIdentity(123, 44, "测试应用", 1, "test-app-id", @"C:\must-not-save\app.exe");
        private static readonly WatchTarget Target = new WatchTarget(1, P, true);
        private const long M = 1048576L;

        public static void Run(Action<string, Action> test)
        {
            test("Task CPU is integrated from right-aligned samples without inventing coverage", Integrate);
            test("Missing app data, suspension and restarts do not bridge CPU or recovery", Gaps);
            test("Task has separate resident and commit peaks, compares matched coverage only", Comparable);
            test("Task store is manual, bounded and never writes application identity or sample history", Store);
        }

        private static void Check(bool pass)
        { if (!pass) throw new InvalidOperationException("Watch segment test assertion failed."); }

        private static AppSample Point(int seconds, double? cpu, long? memory, int run = 1, bool missing = false, bool gap = false)
        {
            var list = missing ? new ProcIdentity[0] : new[] { P };
            var cpus = new Dictionary<ProcKey, ProcessPoint>();
            if (cpu.HasValue) cpus.Add(P.Key, new ProcessPoint(P.Pid, P.Start, P.Name, cpu.Value));
            var mem = new Dictionary<ProcKey, ProcMemory>();
            if (memory.HasValue) mem.Add(P.Key, new ProcMemory(memory, memory * 2));
            return new AppSample(F * seconds, Start.AddSeconds(seconds), list, cpus, mem, run, gap);
        }
        private static WatchSegment Sample(params AppSample[] points)
        { return WatchSegmentBuilder.Build(new WatchDetail(Target, points), 100 * F, 102 * F, null, 4); }

        private static void Integrate()
        {
            var segment = Sample(Point(100, 10, 200*M), Point(101, 25, 220*M), Point(102, 50, 205*M), Point(103, 0, 201*M));
            Check(segment.Duration == 2 && segment.CpuSeconds == 3 && segment.Coverage == 1);
            Check(segment.Baseline == 200*M && segment.Peak == 220*M && segment.NearEnd == 205*M && segment.After == 201*M);
            Check(segment.AfterText.Contains("已接近"));
            var half = WatchSegmentBuilder.Build(new WatchDetail(Target, new[] { Point(101, null, 210*M), Point(102, 50, 230*M) }),
                101 * F + F / 2, 102*F, null, 4);
            Check(Math.Abs(half.CpuSeconds.Value - 1) < .001);
        }

        private static void Gaps()
        {
            var s = Sample(Point(100, 20, 200*M), Point(101, null, null, 1, true), Point(102, 40, 400*M, 2),
                Point(104, 10, 280*M, 3));
            Check(!s.CpuSeconds.HasValue && s.Unseen == 1 && s.Restarts == 1 && !s.After.HasValue && s.AfterText.Contains("新运行段"));
            var paused = Sample(Point(100, 0, 200*M), Point(101, 30, 210*M, 1, false, true), Point(102, 0, 210*M));
            Check(paused.Gaps == 1 && paused.CpuSeconds == 0 && Math.Abs(paused.Coverage - .5) < .001);
            Check(paused.AfterText.Contains("暂无"));
        }

        private static void Comparable()
        {
            var x = Sample(Point(100, 10, 180*M), Point(101, 20, 220*M), Point(102, 10, 230*M));
            var y = Sample(Point(100, 10, 220*M), Point(101, 20, 210*M), Point(102, 10, 200*M));
            Check(WatchSegment.ComparableCpu(x, y) && WatchSegment.ComparableMemory(x, y) && x.Peak > y.Peak);
            var z = WatchSegmentBuilder.Build(new WatchDetail(Target, new[] { Point(100, 10, 100*M), Point(102, null, 200*M) }),
                100*F, 102*F, WatchMemoryMetric.Commit, 4);
            Check(!WatchSegment.ComparableMemory(x, z) && !WatchSegment.ComparableCpu(x, z));
            Check(z.Peak == 400*M && z.Memory == WatchMemoryMetric.Commit);
        }

        private static void Store()
        {
            string dir = Path.Combine(Path.GetTempPath(), "smsegment-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(dir, "summary.tsv");
            try
            {
                var store = new WatchSegmentStore(path);
                var row = Sample(Point(100, 10, 100*M), Point(101, 30, 200*M), Point(102, 4, 150*M));
                Check(!File.Exists(path) && store.Load().Length == 0);
                for (int i = 0; i < 25; i++)
                {
                    row.StartUtc = row.StartUtc.AddMinutes(1); row.EndUtc = row.EndUtc.AddMinutes(1);
                    Check(store.Save(row, "测试 " + i));
                }
                var saved = store.Load();
                Check(saved.Length == WatchSegmentStore.Limit && saved[0].Name == "测试 24" && saved[0].Peak == 200*M);
                var bytes = File.ReadAllText(path);
                Check(!bytes.Contains("test-app-id") && !bytes.Contains("must-not-save") && saved.All(r => r.StartTick == 0));
                File.AppendAllText(path, "corrupted\tentry\n");
                Check(store.Load().Length == WatchSegmentStore.Limit);
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }
    }
}
