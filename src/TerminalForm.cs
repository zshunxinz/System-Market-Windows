using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace SystemMarket
{
    internal sealed class TerminalForm : Form
    {
        private readonly TerminalChart chart;
        private readonly Label cpu, memory, disk, network, source, memorySource, diskSource, networkSource, shell, testInfo, detail, foot;
        private readonly TableLayoutPanel layout;
        private readonly Button themeDark, themeLight, themeSystem, layoutMode;
        private Action markIncident, lastIncident, openWatch, openTemperature;
        private IntPtr screenSubscription;
        private static readonly Guid DisplayPower = new Guid("6fe69556-704a-47a0-8f24-c28d936fda47");
        public event Action<bool> DisplayOffChanged;
        private IncidentPanel incidentPanel;
        private readonly Dictionary<KPeriod, Button> timeframe = new Dictionary<KPeriod, Button>();
        private readonly MarketSeries series;
        private readonly Label chartTape, chartName;
        private long? pointerSlot;
        private readonly ListView top;
        private readonly Button wallpaper, replay, cpuMode, memoryMode, diskMode, netMode;
        private Candle[] bars = new Candle[0];
        private Snapshot[] records = new Snapshot[0];
        private Candle picked;
        private Snapshot testPicked, replayCandidate, last;
        private ChartMetric metric;
        private long renderedSequence = -1, candidateSequence = -1;
        private TestIdentity candidateIdentity;
        private bool candidateCompleted;

        public TerminalForm(MarketSeries series, Action toggleWallpaper, Action runTest, Action exportCsv, Action closeApp, Action appearanceChanged)
        {
            this.series = series;
            Text = "System Market  /  资源行情终端";
            Icon = MarketIcon.Shared;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(795, 685);
            ClientSize = new Size(1050, 778);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 9);
            BackColor = MarketPaint.Background;
            ForeColor = MarketPaint.Bright;

            layout = new TableLayoutPanel
            { ColumnCount = 1, RowCount = 9, Dock = DockStyle.Fill, Padding = new Padding(16), Margin = Padding.Empty };
            // Fixed bands with explicit inner row heights keep labels above the next toolbar at 100%/125% DPI.
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 115));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 168));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            var header = new TableLayoutPanel { ColumnCount = 4, RowCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty };
            for (int i = 0; i < 4; i++) header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            cpu = LargeValue(); memory = LargeValue(); disk = LargeValue(); network = LargeValue();
            source = TextLabel("等待真实采样…", MarketPaint.Muted);
            memorySource = TextLabel("已用 / 总量", MarketPaint.Muted);
            diskSource = TextLabel("等待磁盘采样", MarketPaint.Muted);
            networkSource = TextLabel("接收 / 发送", MarketPaint.Muted);
            shell = TextLabel("壁纸：未挂载", MarketPaint.Muted);
            testInfo = TextLabel("可以发起一次测试负载。", MarketPaint.Muted);
            header.Controls.Add(Card("01  /  CPU", cpu, source), 0, 0);
            header.Controls.Add(Card("02  /  物理内存", memory, memorySource), 1, 0);
            header.Controls.Add(Card("03  /  磁盘吞吐", disk, diskSource), 2, 0);
            header.Controls.Add(Card("04  /  网络吞吐", network, networkSource), 3, 0);

            var settings = ControlsRow();
            // Inline choices avoid re-entrant ToolStrip close/dispose during the theme change.
            themeDark = MakeButton("黑夜", delegate { Appearance.SetMode(ThemeMode.Dark); appearanceChanged(); }, 58);
            themeLight = MakeButton("白天", delegate { Appearance.SetMode(ThemeMode.Light); appearanceChanged(); }, 58);
            themeSystem = MakeButton("跟随系统", delegate { Appearance.SetMode(ThemeMode.System); appearanceChanged(); }, 91);
            settings.Controls.Add(themeDark); settings.Controls.Add(themeLight); settings.Controls.Add(themeSystem);
            layoutMode = MakeButton("壁纸：看板", delegate { Appearance.ToggleCompact(); appearanceChanged(); }, 115);
            settings.Controls.Add(layoutMode);
            settings.Controls.Add(MakeButton("刚刚卡了", delegate { if (markIncident != null) markIncident(); }, 92));
            settings.Controls.Add(MakeButton("查看上一次", delegate { if (lastIncident != null) lastIncident(); }, 106));
            settings.Controls.Add(MakeButton("关注应用", delegate { if (openWatch != null) openWatch(); }, 88));

            var modes = ControlsRow();
            cpuMode = MakeButton("CPU", delegate { SetMetric(ChartMetric.Cpu); }, 54);
            memoryMode = MakeButton("内存", delegate { SetMetric(ChartMetric.Memory); }, 57);
            diskMode = MakeButton("磁盘", delegate { SetMetric(ChartMetric.Disk); }, 57);
            netMode = MakeButton("网络", delegate { SetMetric(ChartMetric.Network); }, 57);
            modes.Controls.Add(cpuMode); modes.Controls.Add(memoryMode); modes.Controls.Add(diskMode); modes.Controls.Add(netMode);
            foreach (var period in new[] { KPeriod.Second, KPeriod.FiveSeconds, KPeriod.Minute, KPeriod.Hour, KPeriod.Day })
            {
                KPeriod chosen = period;
                var b = MakeButton(KClock.Label(period), delegate
                {
                    if (Appearance.Period == chosen) return;
                    Appearance.SetPeriod(chosen); picked = null; pointerSlot = null;
                    RefreshBars(); appearanceChanged();
                }, 49);
                b.AccessibleName = KClock.Label(period) + " K线";
                timeframe.Add(period, b); modes.Controls.Add(b);
            }
            modes.Controls.Add(MakeButton("导出 CSV", exportCsv, 91));
            modes.Controls.Add(MakeButton("硬件温度", delegate { if (openTemperature != null) openTemperature(); }, 91));

            chart = new TerminalChart { Dock = DockStyle.Fill, Margin = Padding.Empty };
            chart.Chosen += Choose;
            chart.ChartPointerChanged += delegate(long? slot)
            { if (pointerSlot != slot) { pointerSlot = slot; ShowTape(); } };
            chartName = TextLabel("CPU", MarketPaint.Accent);
            chartName.Font = new Font(Font, FontStyle.Bold);
            chartTape = TextLabel(MarketPaint.Tape(null, ChartMetric.Cpu), MarketPaint.Muted);
            chartTape.Font = new Font("Consolas", 9.6f);
            var finance = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, Dock = DockStyle.Fill, Margin = Padding.Empty, Tag = "panel",
                BackColor = MarketPaint.Panel, Padding = new Padding(8, 0, 8, 0) };
            finance.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            finance.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var tape = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty };
            tape.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126));
            tape.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tape.Controls.Add(chartName, 0, 0); tape.Controls.Add(chartTape, 1, 0);
            finance.Controls.Add(tape, 0, 0); finance.Controls.Add(chart, 0, 1);
            var controls = ControlsRow();
            controls.Controls.Add(MakeButton("实时", delegate { Choose(null); }, 55));
            controls.Controls.Add(MakeButton("上一个峰值", delegate { Step(-1); }, 95));
            controls.Controls.Add(MakeButton("下一个峰值", delegate { Step(1); }, 95));
            wallpaper = MakeButton("启用桌面壁纸", toggleWallpaper, 109);
            controls.Controls.Add(wallpaper);
            controls.Controls.Add(MakeButton("测试负载（10 秒）", runTest, 131));
            replay = MakeButton("回看本次测试", SelectTest, 113);
            replay.Enabled = false;
            replay.ForeColor = MarketPaint.Focus;
            controls.Controls.Add(replay);
            controls.Controls.Add(MakeButton("退出", closeApp, 53));

            detail = TextLabel("实时进程 · 等待采样", MarketPaint.Accent);
            detail.Font = new Font(Font, FontStyle.Bold);
            top = new DarkList
            {
                View = View.Details, BorderStyle = BorderStyle.None, HeaderStyle = ColumnHeaderStyle.Nonclickable,
                BackColor = MarketPaint.Panel, ForeColor = MarketPaint.Bright, FullRowSelect = true,
                Dock = DockStyle.Fill, MultiSelect = false, AccessibleName = "对应采样时点的 CPU 进程排名和测试进程"
            };
            top.Columns.Add("进程", 270);
            top.Columns.Add("PID", 92);
            top.Columns.Add("CPU 忙碌时间占比", 160);
            top.Columns.Add("该进程启动时间", 146);
            foot = TextLabel("最多 15 分钟 · 30 秒 K 线 · 鼠标点选或用峰值按钮回看", MarketPaint.Muted);
            layout.Controls.Add(header, 0, 0);
            layout.Controls.Add(settings, 0, 1);
            layout.Controls.Add(modes, 0, 2);
            layout.Controls.Add(finance, 0, 3);
            layout.Controls.Add(controls, 0, 4);
            layout.Controls.Add(detail, 0, 5);
            layout.Controls.Add(top, 0, 6);
            layout.Controls.Add(testInfo, 0, 7);
            var end = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty };
            end.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
            end.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
            end.Controls.Add(foot, 0, 0);
            end.Controls.Add(shell, 1, 0);
            layout.Controls.Add(end, 0, 8);
            Controls.Add(layout);
            ApplyAppearance();
        }

        public void SetWatchAction(Action action) { openWatch = action; }
        public void SetTemperatureAction(Action action) { openTemperature = action; }
        // Register even with a hidden main window (Start-Tray.cmd).
        public void EnsurePowerListener() { var ignored = Handle; }

        public void SetIncidentActions(Action mark, Action last, Action retention)
        {
            markIncident = mark; lastIncident = last;
            incidentPanel = new IncidentPanel(ShowLive, mark, retention) { Visible = false };
            Controls.Add(incidentPanel);
        }

        public void ShowIncident(IncidentRecord record)
        {
            if (incidentPanel == null) return;
            incidentPanel.ShowRecord(record, true);
            layout.Hide();
            incidentPanel.Show();
            incidentPanel.BringToFront();
        }

        public void UpdateIncident(IncidentRecord record)
        {
            if (incidentPanel != null && incidentPanel.Visible) incidentPanel.ShowRecord(record, false);
        }

        public void UpdateIncidentTheme()
        { if (incidentPanel != null) incidentPanel.ApplyAppearance(); }

        public void ShowLive()
        { if (incidentPanel != null) incidentPanel.Hide(); layout.Show(); layout.BringToFront(); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e); ApplyTitleTheme();
            Guid setting = DisplayPower;
            screenSubscription = Native.RegisterPowerSettingNotification(Handle, ref setting, 0);
        }
        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (screenSubscription != IntPtr.Zero)
            { Native.UnregisterPowerSettingNotification(screenSubscription); screenSubscription = IntPtr.Zero; }
            base.OnHandleDestroyed(e);
        }
        protected override void WndProc(ref Message m)
        {
            // WM_POWERBROADCAST / PBT_POWERSETTINGCHANGE; payload is GUID (16), byte count (4), DWORD.
            if (m.Msg == 0x0218 && m.WParam.ToInt32() == 0x8013 && m.LParam != IntPtr.Zero)
            {
                var guid = (Guid)System.Runtime.InteropServices.Marshal.PtrToStructure(m.LParam, typeof(Guid));
                int size = System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 16);
                if (guid == DisplayPower && size >= 4 && DisplayOffChanged != null)
                    DisplayOffChanged(System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 20) == 0);
            }
            base.WndProc(ref m);
        }

        private void ApplyTitleTheme()
        {
            // The app content is themed regardless of whether Windows supports this caption hint.
            if (!IsHandleCreated || SystemInformation.HighContrast) return;
            int mode = Appearance.Colors.IsDark ? 1 : 0;
            try { Native.DwmSetWindowAttribute(Handle, 20, ref mode, sizeof(int)); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        public void ApplyAppearance()
        {
            ApplyTitleTheme();
            ApplyColors(this);

            layoutMode.Text = "壁纸：" + (Appearance.Compact ? "专注" : "看板");
            ApplySelectedButtons();
            RenderSelected();
            UpdateIncidentTheme();
            Invalidate(true);
        }

        private static void ApplyColors(Control control)
        {
            var label = control as Label;
            var button = control as Button;
            if (control is Form) { control.BackColor = MarketPaint.Background; control.ForeColor = MarketPaint.Bright; }
            if (label != null)
                label.ForeColor = Equals(label.Tag, "accent") ? MarketPaint.Accent : Equals(label.Tag, "muted") ? MarketPaint.Muted : MarketPaint.Bright;
            if (Equals(control.Tag, "panel") || control is TerminalChart || control is ListView)
                control.BackColor = MarketPaint.Panel;
            if (button != null)
            {
                button.BackColor = MarketPaint.Panel; button.ForeColor = MarketPaint.Bright;
                button.FlatAppearance.BorderColor = MarketPaint.Line; button.FlatAppearance.MouseOverBackColor = Appearance.Colors.Hover;
            }
            foreach (Control child in control.Controls) ApplyColors(child);
        }

        private void ApplySelectedButtons()
        {
            cpuMode.BackColor = metric == ChartMetric.Cpu ? MarketPaint.ActivePanel : MarketPaint.Panel;
            memoryMode.BackColor = metric == ChartMetric.Memory ? MarketPaint.ActivePanel : MarketPaint.Panel;
            diskMode.BackColor = metric == ChartMetric.Disk ? MarketPaint.ActivePanel : MarketPaint.Panel;
            netMode.BackColor = metric == ChartMetric.Network ? MarketPaint.ActivePanel : MarketPaint.Panel;
            themeDark.BackColor = Appearance.Mode == ThemeMode.Dark ? MarketPaint.ActivePanel : MarketPaint.Panel;
            themeLight.BackColor = Appearance.Mode == ThemeMode.Light ? MarketPaint.ActivePanel : MarketPaint.Panel;
            themeSystem.BackColor = Appearance.Mode == ThemeMode.System ? MarketPaint.ActivePanel : MarketPaint.Panel;
            foreach (var pair in timeframe)
                pair.Value.BackColor = pair.Key == Appearance.Period ? MarketPaint.ActivePanel : MarketPaint.Panel;
            replay.ForeColor = MarketPaint.Focus;
            replay.BackColor = replay.Enabled ? MarketPaint.ActivePanel : MarketPaint.Panel;
        }

        public void RefreshMarket(Snapshot[] snapshots, string status, bool wallpaperRequested, string testLabel,
            TestIdentity test, bool completed)
        {
            if (incidentPanel != null && incidentPanel.Visible) return;
            Assign(shell, "壁纸：" + status);
            shell.AccessibleDescription = status;
            wallpaper.Text = wallpaperRequested ? "关闭桌面壁纸" : "启用桌面壁纸";
            records = snapshots;
            long seq = snapshots.Length == 0 ? -1 : snapshots[snapshots.Length - 1].Sequence;
            if (candidateSequence != seq || candidateIdentity != test || candidateCompleted != completed)
            {
                candidateIdentity = test; candidateSequence = seq; candidateCompleted = completed;
                replayCandidate = completed ? TestReplay.Peak(snapshots, test) : null;
            }
            if (TestReplay.Expired(test, Stopwatch.GetTimestamp())) replayCandidate = null;
            replay.Enabled = replayCandidate != null;
            replay.BackColor = replay.Enabled ? MarketPaint.ActivePanel : MarketPaint.Panel;
            string testStatus = testLabel;
            if (completed && test != null)
            {
                testStatus += replayCandidate != null ? " · 可一键回看"
                    : TestReplay.Expired(test, Stopwatch.GetTimestamp()) ? " · 记录已过期" : " · 暂无有效采样";
            }
            Assign(testInfo, testStatus);
            if (snapshots.Length == 0) return;
            last = snapshots[snapshots.Length - 1];
            bool stale = (Stopwatch.GetTimestamp() - last.Tick) / (double)Stopwatch.Frequency > 3.5;
            Assign(cpu, MarketPaint.Pct(last.Cpu) + (stale ? "  已停更" : ""));
            Assign(source, last.Metric + "  ·  " + MarketPaint.Time(last.Utc));
            Assign(memory, MarketPaint.Pct(last.Memory == null ? (double?)null : last.Memory.Percent) + (stale ? "  已停更" : ""));
            Assign(memorySource, last.Memory == null ? "物理内存暂无有效采样" : "已用 " + MarketPaint.MemoryAmounts(last.Memory));
            Assign(disk, MarketPaint.Rate(last.Disk == null ? null : last.Disk.Total) + (stale ? "  停更" : ""));
            Assign(network, MarketPaint.Rate(last.Network == null ? null : last.Network.Total) + (stale ? "  停更" : ""));
            Assign(diskSource, last.DiskState == DiskReadState.Waiting ? "等待磁盘采样" :
                last.DiskState == DiskReadState.Unavailable ? "系统未提供磁盘计数器" :
                last.DiskState == DiskReadState.Failed ? "磁盘读数暂不可用" : MarketPaint.Directional(last.Disk, false) +
                (last.DiskState == DiskReadState.Partial ? " · 部分可读" : ""));
            Assign(networkSource, last.Network == null ? "活跃网卡暂无读数" : MarketPaint.Directional(last.Network, true));
            if (renderedSequence == last.Sequence) return;
            renderedSequence = last.Sequence;
            RefreshBars();
        }

        private void RefreshBars()
        {
            bars = series.View(records, metric, Appearance.Period, DateTime.UtcNow);
            if (picked != null)
            {
                var nowVisible = bars.FirstOrDefault(x => x.Slot == picked.Slot);
                if (nowVisible == null) picked = null;
                else if (picked.PeakSample != null && (records.Length == 0 || picked.PeakSample.Sequence < records[0].Sequence))
                    picked = nowVisible; // Historical OHLC survives even after nearby process rows age out.
            }
            if (testPicked != null && (records.Length == 0 || testPicked.Sequence < records[0].Sequence)) testPicked = null;
            RenderSelected();
        }

        private void SetMetric(ChartMetric next)
        {
            if (metric != next) { metric = next; picked = null; testPicked = null; }
            ApplySelectedButtons();
            RefreshBars();
        }

        private void SelectTest()
        {
            if (replayCandidate == null) return;
            if (metric != ChartMetric.Cpu) SetMetric(ChartMetric.Cpu);
            picked = null; testPicked = replayCandidate;
            if (!bars.Any(b => testPicked.Utc >= b.StartUtc && testPicked.Utc < b.EndUtc))
            {
                Appearance.SetPeriod(KPeriod.Minute);
                ApplySelectedButtons();
                RefreshBars();
            }
            RenderSelected();
        }

        private void Step(int direction)
        {
            if (bars.Length == 0) return;
            var testBar = testPicked == null ? null : bars.FirstOrDefault(b => testPicked.Utc >= b.StartUtc && testPicked.Utc < b.EndUtc);
            long baseSlot = testBar != null ? testBar.Slot : picked != null ? picked.Slot : bars[bars.Length - 1].Slot + 1;
            var valid = bars.Where(x => x.High.HasValue);
            if (direction < 0)
            {
                var prior = valid.LastOrDefault(x => x.Slot < baseSlot);
                if (prior != null) Choose(prior.Slot);
            }
            else if (picked != null || testPicked != null)
            {
                var next = valid.FirstOrDefault(x => x.Slot > baseSlot);
                if (next != null) Choose(next.Slot); else Choose(null);
            }
        }

        private void Choose(long slot) { Choose((long?)slot); }
        private void Choose(long? slot)
        {
            testPicked = null;
            picked = slot.HasValue ? bars.FirstOrDefault(x => x.Slot == slot.Value) : null;
            RenderSelected();
        }

        private void RenderSelected()
        {
            chart.Bars = bars;
            chart.Metric = metric;
            chart.Period = Appearance.Period;
            var testBar = testPicked == null ? null : bars.FirstOrDefault(b => testPicked.Utc >= b.StartUtc && testPicked.Utc < b.EndUtc);
            chart.Selected = testBar != null ? (long?)testBar.Slot : picked == null ? (long?)null : picked.Slot;
            chart.MarkedUtc = testPicked == null ? (DateTime?)null : testPicked.Utc;
            chart.Invalidate();
            ShowTape();
            var selected = testPicked ?? (picked == null ? last : picked.PeakSample);
            ProcessPoint tested = testPicked == null ? null : testPicked.WatchedTest;
            detail.ForeColor = tested == null ? MarketPaint.Accent : MarketPaint.Focus;
            if (tested != null)
                detail.Text = "测试进程峰值 " + MarketPaint.Time(selected.Utc) + "  ·  PID " + tested.Pid + "  ·  本进程 CPU " +
                    PrecisePercent(tested.Percent) + "  ·  同秒整机 " + MarketPaint.Pct(selected.Cpu);
            else if (picked == null)
                detail.Text = "实时 CPU 进程榜" + (last == null ? "" : "  ·  " + MarketPaint.Time(last.Utc));
            else if (selected == null)
                detail.Text = picked.PeakUtc.HasValue ?
                    picked.PeakUtc.Value.ToLocalTime().ToString("MM-dd HH:mm:ss") + "  ·  " + MarketPaint.MetricTitle(metric) +
                        "峰值 " + MarketPaint.Value(metric, picked.High) + "  ·  有效样本 " + picked.ValidSamples
                    : KClock.Axis(picked.StartUtc, Appearance.Period) + "  ·  此段无有效样本";
            else
                detail.Text = MarketPaint.MetricTitle(metric) + "峰值 " + MarketPaint.Time(selected.Utc) +
                    "   " + MarketPaint.Value(metric, selected.Value(metric)) + "  ·  有效样本 " + picked.ValidSamples +
                    "  ·  下表为同秒的 CPU 进程榜";

            top.BeginUpdate();
            try
            {
                top.Items.Clear();
                if (selected != null)
                {
                    if (picked != null && IoMath.IsRate(metric))
                        foot.Text = MarketPaint.Directional(metric == ChartMetric.Disk ? selected.Disk : selected.Network, metric == ChartMetric.Network);
                    bool inTop = false;
                    foreach (var p in selected.Top)
                    {
                        bool isTest = tested != null && tested.Pid == p.Pid && tested.StartFileTime == p.StartFileTime;
                        if (isTest) inTop = true;
                        AddRow(p, isTest ? "  [测试]" : "", isTest);
                    }
                    if (tested != null && !inTop) AddRow(tested, "  [测试 · 榜外]", true);
                    if (picked == null || !IoMath.IsRate(metric))
                        foot.Text = "可比较 " + selected.MeasuredProcessCount + " 个进程  ·  1 秒采样  ·  " + KClock.Label(Appearance.Period) + "周期";
                    if (tested != null && !inTop) foot.Text += "  ·  榜外读数不计入 Top 5";
                }
                else foot.Text = picked != null && picked.High.HasValue ? "历史聚合 K 线保留；该时点的进程明细不在当前会话缓存内。"
                    : "无有效样本  ·  断采留空，不按 0 计算";
            }
            finally { top.EndUpdate(); }
        }

        private void ShowTape()
        {
            var bar = pointerSlot.HasValue ? bars.FirstOrDefault(b => b.Slot == pointerSlot.Value) : null;
            if (bar == null && testPicked != null) bar = bars.FirstOrDefault(b => testPicked.Utc >= b.StartUtc && testPicked.Utc < b.EndUtc);
            if (bar == null) bar = picked ?? bars.LastOrDefault(b => b.High.HasValue);
            Assign(chartName, MarketPaint.MetricTitle(metric) + " / " + KClock.Label(Appearance.Period));
            Assign(chartTape, MarketPaint.Tape(bar, metric));
        }

        private void AddRow(ProcessPoint p, string suffix, bool highlighted)
        {
            var item = new ListViewItem(p.Name + suffix) { ForeColor = highlighted ? MarketPaint.Focus : MarketPaint.Bright };
            item.SubItems.Add(p.Pid.ToString());
            item.SubItems.Add(highlighted ? PrecisePercent(p.Percent) : MarketPaint.Pct(p.Percent));
            item.SubItems.Add(p.StartFileTime > 0 ? MarketPaint.Time(DateTime.FromFileTimeUtc(p.StartFileTime)) : "—");
            top.Items.Add(item);
        }

        private static string PrecisePercent(double v)
        { return v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "%"; }

        private static void Assign(Label label, string text) { if (label.Text != text) label.Text = text; }

        private TableLayoutPanel Card(string label, Label main, Label hint)
        {
            var card = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, Dock = DockStyle.Fill, Padding = new Padding(10, 4, 8, 4),
                Margin = new Padding(0, 0, 8, 5), BackColor = MarketPaint.Panel, Tag = "panel" };
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
            var title = TextLabel(label, MarketPaint.Accent);
            title.Font = new Font(Font, FontStyle.Bold);
            card.Controls.Add(title, 0, 0); card.Controls.Add(main, 0, 1); card.Controls.Add(hint, 0, 2);
            return card;
        }

        private static FlowLayoutPanel ControlsRow()
        { return new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty }; }

        private Label LargeValue()
        {
            var label = TextLabel("—", MarketPaint.Bright);
            label.Font = new Font("Segoe UI", 21, FontStyle.Bold);
            return label;
        }

        private static Label TextLabel(string value, Color color)
        {
            return new Label { Dock = DockStyle.Fill, Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true, ForeColor = color, Text = value,
                Tag = color == MarketPaint.Accent ? "accent" : color == MarketPaint.Muted ? "muted" : "text" };
        }

        private static Button MakeButton(string label, Action action, int width)
        {
            var b = new Button
            { Text = label, Width = width, Height = 30, FlatStyle = FlatStyle.Flat, BackColor = MarketPaint.Panel,
              ForeColor = MarketPaint.Bright, Margin = new Padding(0, 4, 5, 2), UseVisualStyleBackColor = false };
            b.FlatAppearance.BorderColor = MarketPaint.Line;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(35, 54, 73);
            b.Click += delegate { action(); };
            return b;
        }
    }

    internal sealed class PaletteMenuRenderer : ToolStripProfessionalRenderer
    {
        public PaletteMenuRenderer() : base(new ThemeTable()) { }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        { e.TextColor = MarketPaint.Bright; base.OnRenderItemText(e); }

        private sealed class ThemeTable : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return MarketPaint.Panel; } }
            public override Color ImageMarginGradientBegin { get { return MarketPaint.Panel; } }
            public override Color ImageMarginGradientMiddle { get { return MarketPaint.Panel; } }
            public override Color ImageMarginGradientEnd { get { return MarketPaint.Panel; } }
            public override Color MenuItemSelected { get { return MarketPaint.ActivePanel; } }
            public override Color MenuItemBorder { get { return MarketPaint.Line; } }
            public override Color MenuBorder { get { return MarketPaint.Line; } }
            public override Color SeparatorDark { get { return MarketPaint.Line; } }
            public override Color SeparatorLight { get { return MarketPaint.Panel; } }
        }
    }

    // Own the header and row rendering; a native bright header used to break the dark UI.
    internal sealed class DarkList : ListView
    {
        private readonly Font headerFont;
        private bool sizing;
        public DarkList()
        {
            DoubleBuffered = true;
            OwnerDraw = !SystemInformation.HighContrast;
            headerFont = new Font("Microsoft YaHei UI", 9, FontStyle.Bold);
        }
        protected override void OnHandleCreated(EventArgs e)
        { base.OnHandleCreated(e); FillHeader(); }

        protected override void OnResize(EventArgs e)
        { base.OnResize(e); FillHeader(); }

        protected override void OnColumnWidthChanging(ColumnWidthChangingEventArgs e)
        {
            base.OnColumnWidthChanging(e);
            if (!sizing && OwnerDraw && e.ColumnIndex >= 0 && e.ColumnIndex < Columns.Count)
            { e.Cancel = true; e.NewWidth = Columns[e.ColumnIndex].Width; }
        }

        private void FillHeader()
        {
            // Fill the full header width so the native white tail is not exposed on wide windows.
            if (!IsHandleCreated || (Columns.Count != 4 && Columns.Count != 2) || ClientSize.Width < 175 || sizing) return;
            sizing = true;
            try
            {
                int width = ClientSize.Width;
                if (Columns.Count == 2)
                {
                    int value = Math.Max(62, width * 25 / 100);
                    Columns[0].Width = width - value;
                    Columns[1].Width = value;
                }
                else
                {
                    int name = width * 39 / 100, pid = width * 12 / 100, cpu = width * 23 / 100;
                    Columns[0].Width = name; Columns[1].Width = pid; Columns[2].Width = cpu;
                    Columns[3].Width = width - name - pid - cpu;
                }
            }
            finally { sizing = false; }
        }
        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            using (var fill = new SolidBrush(MarketPaint.ActivePanel)) e.Graphics.FillRectangle(fill, e.Bounds);
            Cell(e.Graphics, e.Header.Text, headerFont, e.Bounds, MarketPaint.Accent, e.Header.TextAlign == HorizontalAlignment.Right);
        }
        protected override void OnDrawItem(DrawListViewItemEventArgs e)
        { if (View != View.Details) e.DrawDefault = true; }
        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            Color tint = e.Item.Selected ? MarketPaint.ActivePanel :
                (e.ItemIndex % 2 == 0 ? MarketPaint.Panel : Appearance.Colors.PanelAlt);
            using (var fill = new SolidBrush(tint)) e.Graphics.FillRectangle(fill, e.Bounds);
            Cell(e.Graphics, e.SubItem.Text, Font, e.Bounds, e.Item.ForeColor, Columns[e.ColumnIndex].TextAlign == HorizontalAlignment.Right);
        }
        private static void Cell(Graphics g, string text, Font font, Rectangle bounds, Color color, bool right)
        {
            bounds.Inflate(-9, 0);
            if (bounds.Width > 0) TextRenderer.DrawText(g, text, font, bounds, color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                (right ? TextFormatFlags.Right : TextFormatFlags.Left));
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) headerFont.Dispose();
            base.Dispose(disposing);
        }
    }
}
