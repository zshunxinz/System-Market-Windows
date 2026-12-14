using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace SystemMarket
{
    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Contains("--load-test")) { LocalLoadTest.Run(); return 0; }
            if (args.Contains("--version")) { AttachAndPrintVersion(); return 0; }
            bool fresh;
            // Keep the same mutex across releases; two versions must not compete for the wallpaper.
            using (var singleton = new Mutex(false, @"Local\SystemMarket.PoC.v01", out fresh))
            {
                if (!fresh)
                {
                    MessageBox.Show("System Market 已在运行，请从 Windows 托盘打开。", "System Market");
                    return 0;
                }
                Native.SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MarketApp(args.Contains("--wallpaper"), args.Contains("--tray")));
                return 0;
            }
        }

        [DllImport("kernel32.dll")] private static extern bool AttachConsole(uint pid);
        private static void AttachAndPrintVersion()
        {
            AttachConsole(0xffffffff);
            Console.WriteLine("System Market Windows PoC 0.10.0");
        }
    }

    // 多尺寸 ICO 同时嵌入 EXE。外部可编辑 ICO 缺失时，仍可从 EXE 取得原有图标。
    internal static class MarketIcon
    {
        public static readonly System.Drawing.Icon Shared = Load(System.Windows.Forms.SystemInformation.IconSize);
        public static readonly System.Drawing.Icon Tray = Load(System.Windows.Forms.SystemInformation.SmallIconSize);
        private static System.Drawing.Icon Load(System.Drawing.Size size)
        {
            string exe = Application.ExecutablePath;
            string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(exe), "SystemMarket.ico");
            try { if (System.IO.File.Exists(path)) return new System.Drawing.Icon(path, size); }
            catch (Exception e) { if (!(e is System.IO.IOException || e is ArgumentException || e is UnauthorizedAccessException)) throw; }
            try { return System.Drawing.Icon.ExtractAssociatedIcon(exe) ?? System.Drawing.SystemIcons.Application; }
            catch (ArgumentException) { return System.Drawing.SystemIcons.Application; }
        }
    }

    internal sealed class MarketApp : ApplicationContext
    {
        private readonly MarketHistory history = new MarketHistory();
        private readonly IncidentBook incidents;
        private readonly StableCpuRank stableRank = new StableCpuRank();
        private readonly WatchBook watches = new WatchBook();
        private QuickWatchForm quick;
        private TemperatureForm temperature;
        private GraphicsResourcesForm graphics;
        private bool foregroundFullscreen;
        private readonly TemperatureFeed thermals = new TemperatureFeed();
        private readonly WindowsThermalProbe windowsThermals = new WindowsThermalProbe();
        private bool csvThermalMode, windowsThermalPaused;
        private long nextNativeTemperature;
        private readonly WindowsSampler sampler;
        private readonly WallpaperHost wallpaper;
        private readonly System.Windows.Forms.Timer tick;
        private readonly NotifyIcon tray;
        private readonly TerminalForm window;
        private Process loadTest;
        private int testPid;
        private TestIdentity test;
        private bool completed;
        private string testLabel = "";
        private volatile bool locked;
        private bool closing;
        private Snapshot[] current = new Snapshot[0];
        private long lastSnapshotAt;
        private int completedTicks;
        private bool pauseWallpaper;
        private bool showCapture;
        private bool displayOff, manualQuiet, saver;
        private StableRankFrame renderedRank;
        private long nextThemeCheck, nextDesktopWatch, lastTrayClick;
        private int renderedWatchId;
        private AppSample renderedWatchPoint;

        public MarketApp(bool attachWallpaper, bool trayOnly)
        {
            DiagnosticsLog.Write("app", "started " + Environment.OSVersion.Version);
            Appearance.Load();
            csvThermalMode = Appearance.TemperatureFolder.Length != 0;
            thermals.Configure(csvThermalMode && Appearance.TemperatureEnabled, Appearance.TemperatureFolder);
            var series = new MarketSeries(System.IO.Path.Combine(DiagnosticsLog.Folder, "market-bars-v04.tsv"),
                TimeZoneInfo.Local, DateTime.UtcNow);
            MarketPaint.WallSeries = series;
            incidents = new IncidentBook(System.IO.Path.Combine(DiagnosticsLog.Folder, "last-incident-v05.bin"), Appearance.KeepIncident);
            using (var process = Process.GetCurrentProcess())
                watches.LoadPreferences(System.IO.Path.Combine(DiagnosticsLog.Folder, "watches-v1.tsv"), process.SessionId);
            sampler = new WindowsSampler(history, series, incidents, stableRank, watches);
            wallpaper = new WallpaperHost();
            window = new TerminalForm(series, ToggleWallpaper, RunLoadTest, ExportCsv, ExitThread, OnAppearanceChanged);
            window.SetIncidentActions(MarkIncident, OpenLastIncident, ChangeSavePreference);
            window.SetWatchAction(delegate { OpenWatch(true); });
            window.SetTemperatureAction(OpenTemperature);
            window.DisplayOffChanged += delegate(bool off) { displayOff = off; if (tick != null) TickNow(); };
            window.EnsurePowerListener();
            window.FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (!closing && e.CloseReason == CloseReason.UserClosing && tray != null && tray.Visible)
                { e.Cancel = true; window.Hide(); }
                else if (!closing) ExitThread();
            };
            var menu = new ContextMenuStrip { Renderer = new PaletteMenuRenderer() };
            menu.Items.Add("速览", null, delegate { Post(delegate { OpenWatch(false); }); });
            menu.Items.Add("关注应用", null, delegate { Post(delegate { OpenWatch(true); }); });
            menu.Items.Add("硬件温度…", null, delegate { Post(OpenTemperature); });
            menu.Items.Add("GPU 与显存…", null, delegate { Post(OpenGraphics); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("刚刚卡了", null, delegate { Post(MarkIncident); });
            menu.Items.Add("查看上一次", null, delegate { Post(OpenLastIncident); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("打开行情终端", null, delegate { Post(OpenLive); });
            var trayPause = new ToolStripMenuItem("暂停壁纸绘制");
            trayPause.Click += delegate { pauseWallpaper = !pauseWallpaper; trayPause.Checked = pauseWallpaper; };
            menu.Items.Add(trayPause);
            var quietToggle = new ToolStripMenuItem("手动省电（约 3 秒采样）");
            quietToggle.Click += delegate { manualQuiet = !manualQuiet; quietToggle.Checked = manualQuiet; };
            menu.Items.Add(quietToggle);
            var hideNames = new ToolStripMenuItem("桌面隐藏进程名") { Checked = Appearance.HideProcessNames };
            hideNames.Click += delegate { Appearance.ToggleRankNames(); hideNames.Checked = Appearance.HideProcessNames; wallpaper.Redraw(); };
            menu.Items.Add(hideNames);
            var stopWatchWall = new ToolStripMenuItem("移除桌面关注卡");
            stopWatchWall.Click += delegate { Post(delegate
            {
                watches.SetDesktop(0);
                DesktopWatchChanged(false);
                if (quick != null) quick.UpdatePinState();
            }); };
            menu.Items.Add(stopWatchWall);
            menu.Opening += delegate { stopWatchWall.Enabled = watches.DesktopId != 0; };
            var plots = new ToolStripMenuItem("桌面主图");
            foreach (WallPlot option in new[] { WallPlot.CpuK, WallPlot.MemoryK, WallPlot.MemoryTrend })
            {
                WallPlot chosen = option;
                var item = new ToolStripMenuItem(option == WallPlot.CpuK ? "CPU K线" : option == WallPlot.MemoryK ? "内存 K线" : "内存趋势");
                item.Tag = option;
                item.Click += delegate { Appearance.SetPlot(chosen); wallpaper.Redraw(); };
                plots.DropDownItems.Add(item);
            }
            plots.DropDownOpening += delegate
            {
                foreach (ToolStripMenuItem i in plots.DropDownItems) i.Checked = (WallPlot)i.Tag == Appearance.Plot;
            };
            menu.Items.Add(plots);
            menu.Items.Add("启用 / 关闭桌面壁纸", null, delegate { Post(ToggleWallpaper); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出 System Market", null, delegate
            {
                // Let the tray menu complete its click and hide dispatch before disposing it.
                Post(ExitThread);
            });
            tray = new NotifyIcon
            { Icon = MarketIcon.Tray, Text = "System Market · 资源速览", ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                long at = Stopwatch.GetTimestamp();
                if (at - lastTrayClick < Stopwatch.Frequency / 4) return;
                lastTrayClick = at;
                if (quick != null && quick.Visible) quick.Hide(); else OpenWatch(false);
            };
            SystemEvents.SessionSwitch += SessionChanged;
            SystemEvents.PowerModeChanged += PowerChanged;
            tick = new System.Windows.Forms.Timer { Interval = 400 };
            tick.Tick += delegate { TickNow(); };
            tick.Start();
            if (attachWallpaper || Appearance.DesktopWallpaperRequested) wallpaper.SetRequested(true);
            if (trayOnly) TickNow(); else OpenWindow();
        }

        private void SessionChanged(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock || e.Reason == SessionSwitchReason.ConsoleDisconnect) locked = true;
            if (e.Reason == SessionSwitchReason.SessionUnlock || e.Reason == SessionSwitchReason.ConsoleConnect) locked = false;
        }
        private void PowerChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume || e.Mode == PowerModes.Suspend)
            {
                sampler.MarkDiscontinuity();
                thermals.MarkDiscontinuity(DateTime.UtcNow);
                windowsThermals.Reset(e.Mode == PowerModes.Suspend, true);
            }
        }
        private void TickNow()
        {
            if (closing) return;
            long now = Stopwatch.GetTimestamp();
            if (now >= nextThemeCheck)
            {
                nextThemeCheck = now + Stopwatch.Frequency * 2;
                if (Appearance.Mode == ThemeMode.System && Appearance.Refresh()) OnAppearanceChanged();
                Native.SystemPower power;
                if (Native.GetSystemPowerStatus(out power)) saver = power.Saver == 1;
                foregroundFullscreen = wallpaper.FullscreenPaused ||
                    (Appearance.TemperatureContinuous && wallpaper.IsPrimaryCovered());
            }
            bool quickVisible = quick != null && quick.Visible;
            bool thermalVisible = temperature != null && temperature.Visible;
            bool asleep = locked || displayOff;
            sampler.SetSuspended(asleep);
            bool wallActive = wallpaper.Requested && wallpaper.IsAttached && !pauseWallpaper && !wallpaper.FullscreenPaused;
            bool consume = !asleep && (wallActive || window.Visible || quickVisible);
            if (consume && (lastSnapshotAt == 0 || now - lastSnapshotAt >= Stopwatch.Frequency * 7 / 10))
            { current = history.Copy(); lastSnapshotAt = now; }
            bool quiet = asleep || saver || manualQuiet || (!wallActive && !window.Visible && !quickVisible);
            sampler.SetQuiet(quiet);
            bool wallThermal = Appearance.TemperatureOnDesktop && wallpaper.Requested && wallpaper.IsAttached && !pauseWallpaper;
            bool pauseThermal = asleep || saver || manualQuiet || wallpaper.FullscreenPaused || foregroundFullscreen;
            if (windowsThermalPaused != pauseThermal)
            {
                windowsThermalPaused = pauseThermal;
                windowsThermals.Reset(pauseThermal, true);
                nextNativeTemperature = 0;
            }

            DateTime currentUtc = DateTime.UtcNow;
            ThermalFrame thermal;
            Func<ThermalFrame[]> observed;
            if (csvThermalMode)
            {
                thermals.Poll(now, currentUtc, pauseThermal || (!Appearance.TemperatureContinuous && !thermalVisible && !wallThermal),
                    quiet || (!thermalVisible && !quickVisible && !window.Visible));
                thermal = thermals.Latest(currentUtc); observed = thermals.History;
            }
            else
            {
                // 只有新开关能授权后台轮询。旧版“开窗自动刷新”不会被迁移成后台许可。
                bool foreground = thermalVisible && Form.ActiveForm == temperature;
                var previousTemperature = windowsThermals.Latest(currentUtc);
                int cadence = ThermalCadence.IntervalSeconds(Appearance.TemperatureContinuous, foreground,
                    Appearance.NativeTemperatureLive, pauseThermal, previousTemperature.Status == ThermalStatus.NoSensors);
                if (cadence > 0 && now >= nextNativeTemperature && windowsThermals.Request(now, true))
                    nextNativeTemperature = now + Stopwatch.Frequency * cadence;
                thermal = windowsThermals.Latest(currentUtc); observed = windowsThermals.History;
            }
            var published = wallThermal && thermal.Status == ThermalStatus.Ready ? thermal : null;
            if (!Object.ReferenceEquals(MarketPaint.DesktopTemperature, published))
            {
                MarketPaint.DesktopTemperature = published;
                MarketPaint.DesktopTemperatureHistory = published == null ? new ThermalFrame[0] : observed();
                wallpaper.Redraw();
            }
            if (thermalVisible && !asleep) temperature.Present(thermal, observed);
            int uiInterval = asleep ? 1600 : quiet && !window.Visible && !quickVisible ? 850 : 400;
            if (tick.Interval != uiInterval) tick.Interval = uiInterval;
            var rank = stableRank.Current;
            if (!Object.ReferenceEquals(renderedRank, rank))
            { renderedRank = rank; MarketPaint.DesktopRank = rank; wallpaper.Redraw(); }
            if (!asleep && wallActive && now >= nextDesktopWatch)
            {
                nextDesktopWatch = now + Stopwatch.Frequency * 3;
                PublishDesktopWatch();
            }
            if (quickVisible && !asleep) quick.RefreshPeek(rank, current, quiet);
            var incident = showCapture ? incidents.Read(now) : null;
            if (showCapture && incident != null && !asleep)
            {
                window.UpdateIncident(incident);
                if (!incident.Active) showCapture = false;
            }
            if (asleep || pauseWallpaper) wallpaper.PausePaint();
            wallpaper.Tick(asleep || pauseWallpaper, current);
            if (loadTest != null && (++completedTicks % 2 == 0) && loadTest.HasExited)
            {
                loadTest.Dispose(); loadTest = null; completed = true;
                if (test != null) { test = test.Complete(now); sampler.WatchTest(test); }
                testLabel = test == null ? "测试结束：未能确认进程身份" : "测试结束 · PID " + testPid;
            }
            if (window.Visible && !asleep) window.RefreshMarket(current, pauseWallpaper && wallpaper.Requested ? "已暂停" : wallpaper.Status, wallpaper.Requested, testLabel, test, completed);
        }
        private void OpenGraphics()
        {
            if (graphics == null)
                graphics = new GraphicsResourcesForm(delegate { return locked || displayOff || saver || manualQuiet || wallpaper.FullscreenPaused; });
            graphics.Open();
            TickNow();
        }

        private void OpenTemperature()
        {
            if (temperature == null) temperature = new TemperatureForm(TemperatureChanged, ReadWindowsTemperature);
            temperature.Open();
            TickNow();
        }

        private void TemperatureChanged(bool attach)
        {
            bool csv = Appearance.TemperatureFolder.Length != 0;
            if (csv != csvThermalMode) windowsThermals.Reset(windowsThermalPaused);
            csvThermalMode = csv; nextNativeTemperature = 0;
            thermals.Configure(csvThermalMode && Appearance.TemperatureEnabled, Appearance.TemperatureFolder);
            if (attach && !wallpaper.Requested) { Appearance.SetWallpaperRequested(true); wallpaper.SetRequested(true); }
            TickNow();
        }

        private void ReadWindowsTemperature()
        {
            if (temperature == null || csvThermalMode) return;
            if (locked || displayOff || saver || manualQuiet || wallpaper.FullscreenPaused || foregroundFullscreen)
            { temperature.Blocked(); return; }
            long now = Stopwatch.GetTimestamp();
            if (windowsThermals.Request(now, true)) nextNativeTemperature = now + Stopwatch.Frequency * 15;
            TickNow();
        }

        private void OpenWatch(bool tracked)
        {
            if (quick == null)
                quick = new QuickWatchForm(watches, delegate { quick.Hide(); OpenLive(); }, DesktopWatchChanged);
            quick.Open(tracked);
            TickNow();
        }

        private void PublishDesktopWatch()
        {
            int id = watches.DesktopId;
            var point = id == 0 ? null : watches.Latest(id);
            if (id == renderedWatchId && Object.ReferenceEquals(renderedWatchPoint, point)) return;
            renderedWatchId = id; renderedWatchPoint = point;
            MarketPaint.DesktopWatch = id == 0 ? null : watches.View(id);
            wallpaper.Redraw();
        }

        private string DesktopWatchChanged(bool attach)
        {
            PublishDesktopWatch();
            if (attach && !wallpaper.Requested) { Appearance.SetWallpaperRequested(true); wallpaper.SetRequested(true); }
            TickNow();
            if (!attach) return null;
            if (pauseWallpaper || wallpaper.FullscreenPaused) return "桌面卡已选定；壁纸暂停中，恢复后显示。";
            return wallpaper.IsAttached ? null : "桌面卡已选定，壁纸未挂载；可在终端查看状态。";
        }

        private void OpenLive()
        { window.ShowLive(); OpenWindow(); }

        private void OpenWindow()
        {
            if (!window.Visible) window.Show();
            if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
            window.Activate();
            TickNow();
        }
        private void Post(Action action)
        { if (window.IsHandleCreated && !window.IsDisposed) window.BeginInvoke(action); }

        private void MarkIncident()
        {
            long now = Stopwatch.GetTimestamp();
            incidents.Mark(now, DateTime.UtcNow);
            showCapture = true;
            OpenWindow();
            window.ShowIncident(incidents.Read(now));
        }

        private void OpenLastIncident()
        {
            long now = Stopwatch.GetTimestamp();
            var record = incidents.Read(now, true);
            // The newest completed record is preferred; during the first capture you can still inspect the live draft.
            if (record == null) record = incidents.Read(now);
            showCapture = record != null && record.Active;
            OpenWindow();
            window.ShowIncident(record);
        }

        private void ChangeSavePreference()
        {
            bool keep = !Appearance.KeepIncident;
            if (!keep && MessageBox.Show(window, "关闭后会删除本机已保存的上一次记录；本次会话仍可回放。是否继续？",
                "本机留存", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Appearance.SetKeepIncident(keep);
            bool cleared = incidents.SetKeep(keep);
            window.UpdateIncidentTheme();
            if (!cleared) MessageBox.Show(window, "已关闭留存，但旧文件未能删除。请退出程序后检查本机记录文件。", "本机留存");
        }

        private void OnAppearanceChanged()
        {
            window.ApplyAppearance();
            if (quick != null) quick.ApplyAppearance();
            if (temperature != null) temperature.ApplyAppearance();
            if (graphics != null) graphics.ApplyAppearance();
            wallpaper.Redraw();
        }

        private void ToggleWallpaper()
        {
            bool requested = !wallpaper.Requested; Appearance.SetWallpaperRequested(requested);
            wallpaper.SetRequested(requested); TickNow();
        }

        private void RunLoadTest()
        {
            if (loadTest != null && !loadTest.HasExited) return;
            if (loadTest != null) { loadTest.Dispose(); loadTest = null; }
            sampler.WatchTest(null); test = null; completed = false;
            long began = Stopwatch.GetTimestamp();
            try
            {
                // A bounded, user-invoked local fixture. Never launches shells or user-supplied commands.
                loadTest = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--load-test")
                { UseShellExecute = false, CreateNoWindow = true });
                if (loadTest != null)
                {
                    testPid = loadTest.Id;
                    long start, unusedExit, unusedKernel, unusedUser;
                    if (Native.GetProcessTimes(loadTest.Handle, out start, out unusedExit, out unusedKernel, out unusedUser) && start > 0)
                    {
                        test = new TestIdentity(testPid, start, began);
                        sampler.WatchTest(test);
                    }
                    testLabel = test != null ? "测试 PID " + testPid + " · 约 10 秒，可在结束后回看" : "测试已启动，但无法确认进程身份";
                }
                else testLabel = "测试进程无法启动";
            }
            catch (System.ComponentModel.Win32Exception)
            { testLabel = loadTest == null ? "测试进程无法启动" : "测试已启动，但无法确认进程身份"; }
            catch (InvalidOperationException) { testLabel = "测试进程已结束或无法读取"; }
            TickNow();
        }

        private void ExportCsv()
        {
            var captured = history.Copy();
            if (captured.Length == 0) { MessageBox.Show(window, "还没有采样可导出。", "导出 CSV"); return; }
            using (var picker = new SaveFileDialog
            {
                Title = "导出本次会话的资源快照",
                Filter = "CSV (*.csv)|*.csv", DefaultExt = "csv", AddExtension = true, OverwritePrompt = true,
                FileName = "SystemMarket-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".csv"
            })
            {
                if (picker.ShowDialog(window) != DialogResult.OK) return;
                try
                {
                    System.IO.File.WriteAllText(picker.FileName, HistoryExport.Csv(captured), new System.Text.UTF8Encoding(true));
                    MessageBox.Show(window, "已导出 " + captured.Length + " 条快照，只包含时间、CPU、内存、磁盘和网卡聚合。", "导出 CSV");
                }
                catch (System.IO.IOException) { MessageBox.Show(window, "写入失败。关闭正在打开此文件的应用，或另选保存位置。", "导出 CSV"); }
                catch (UnauthorizedAccessException) { MessageBox.Show(window, "没有该位置的写入权限，请另选位置。", "导出 CSV"); }
            }
        }

        protected override void ExitThreadCore()
        {
            if (closing) return;
            closing = true;
            tick.Stop(); tick.Dispose();
            SystemEvents.SessionSwitch -= SessionChanged;
            SystemEvents.PowerModeChanged -= PowerChanged;
            wallpaper.Dispose();
            sampler.Dispose();
            thermals.Stop();
            windowsThermals.Stop();
            if (temperature != null) temperature.Exit();
            if (graphics != null) graphics.Exit();
            if (loadTest != null) loadTest.Dispose(); // The fixture independently expires; no force-kill.
            tray.Visible = false; tray.ContextMenuStrip.Dispose(); tray.Dispose();
            if (quick != null) quick.Exit();
            window.Dispose();
            DiagnosticsLog.Write("app", "exited");
            base.ExitThreadCore();
        }
    }

    internal static class LocalLoadTest
    {
        private static long sink;
        public static void Run()
        {
            int cores = Math.Max(1, (int)Native.GetActiveProcessorCount(0xffff));
            int count = Math.Max(1, Math.Min(2, cores / 4));
            using (Process p = Process.GetCurrentProcess())
            {
                try { p.PriorityClass = ProcessPriorityClass.BelowNormal; }
                catch (System.ComponentModel.Win32Exception) { }
            }
            long end = Stopwatch.GetTimestamp() + 10 * Stopwatch.Frequency;
            var threads = new Thread[count];
            for (int i = 0; i < threads.Length; i++)
            {
                threads[i] = new Thread(delegate()
                {
                    long x = 17;
                    while (Stopwatch.GetTimestamp() < end)
                    { for (int j = 0; j < 20000; j++) x = unchecked(x * 1664525 + 1013904223); }
                    Interlocked.Exchange(ref sink, x);
                });
                threads[i].IsBackground = true;
                threads[i].Start();
            }
            foreach (var t in threads) t.Join();
        }
    }
}
