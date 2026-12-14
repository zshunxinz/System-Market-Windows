using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace SystemMarket
{
    internal static class PersistWatchTests
    {
        private static void Assert(bool yes, string name)
        { if (!yes) throw new InvalidOperationException(name); }

        public static int Main()
        {
            Run();
            Console.WriteLine("PASS watch-preferences persistence, privacy, corruption, and session rebinding");
            return 0;
        }

        internal static void Run()
        {
            string dir = Path.Combine(Path.GetTempPath(), "sm-watch-fixture-" + Guid.NewGuid().ToString("N"));
            string file = Path.Combine(dir, "watches");
            try
            {
                var book = new WatchBook();
                book.LoadPreferences(file, 2);
                var packaged = new ProcIdentity(7, 100, "某应用", 2, "Vendor.Package_pub!App", @"C:\App\same.exe");
                var exact = new ProcIdentity(8, 101, "same.exe", 2, "", @"D:\Other\same.exe");
                var ephemeral = new ProcIdentity(9, 102, "one.exe", 2, "", @"C:\App\one.exe");
                int whole = book.Add(packaged, true);
                book.Add(exact, true); book.Add(ephemeral, false);
                book.SetDesktop(whole);
                long tick = Stopwatch.Frequency * 100;
                book.Observe(tick, DateTime.UtcNow, new[] { packaged }, new Dictionary<int, int>(), new ProcessPoint[0],
                    p => new ProcMemory(100L, 200L));
                var restore = new WatchBook();
                restore.LoadPreferences(file, 12);
                var all = restore.Targets();
                Assert(all.Length == 2 && all.All(w => w.Pid == 0 && w.Start == 0 && w.Session == 12), "No persisted PID/creation/session");
                Assert(all[0].Name == "某应用" && restore.DesktopId == all[0].Id, "Unicode and pin restore");
                Assert(restore.View(restore.DesktopId).History.Length == 0, "No prior samples");
                var reinstalled = new ProcIdentity(3, 9, "different.exe", 12, packaged.AppId.ToUpperInvariant(), @"G:\NewDir\update.exe");
                var copy = new ProcIdentity(18, 111, "same.exe", 12, "", @"D:\Unrelated\same.exe");
                var exactRestart = new ProcIdentity(88, 600, exact.Name, 12, "", @"d:/other/same.exe");
                // Runtime likewise keeps exact canonical path text; slashes are accepted but not conflated on restore.
                Assert(all[0].MatchesRoot(reinstalled) && !all[0].MatchesRoot(packaged) && !all[0].MatchesRoot(copy), "AUMID, session, not basename/path fallback");
                Assert(!all[1].MatchesRoot(copy) && !all[1].MatchesRoot(exactRestart), "Exact identity does not fuzzy match");
                Assert(all[1].MatchesRoot(new ProcIdentity(88, 600, exact.Name, 12, "", @"d:\other\same.exe")), "Case insensitive full path");
                restore.Observe(tick, DateTime.UtcNow, new[] { copy }, new Dictionary<int, int>(), new ProcessPoint[0],
                    p => throwUnexpected(p));
                Assert(restore.Latest(restore.DesktopId).Members == 0 && restore.Targets().Length == 2, "When stopped, remain remembered and waiting");
                restore.Observe(tick + Stopwatch.Frequency, DateTime.UtcNow, new[] { reinstalled }, new Dictionary<int, int>(),
                    new[] { new ProcessPoint(reinstalled.Pid, reinstalled.Start, reinstalled.Name, 9.0) }, p => new ProcMemory(5L, 20L));
                Assert(restore.Latest(restore.DesktopId).Cpu == 9.0, "New Windows session binds fresh process");
                restore.Remove(restore.DesktopId);
                var again = new WatchBook(); again.LoadPreferences(file, 20);
                Assert(again.Targets().Length == 1 && again.DesktopId == 0, "Removing durable target clears pin");
                var corrupt = File.ReadAllText(file);
                File.WriteAllText(file, corrupt + "A\t1\t|bad|\t|bad|\n");
                Assert(WatchPersistence.Load(file).Length == 1, "Malformed record is safely ignored");
                File.WriteAllBytes(file, new byte[WatchPersistence.MaximumBytes + 1]);
                Assert(WatchPersistence.Load(file).Length == 0, "Size bound");
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }

        private static ProcMemory throwUnexpected(ProcIdentity p)
        { throw new InvalidOperationException("Unexpected memory request: " + p.Pid.ToString()); }
    }
}
