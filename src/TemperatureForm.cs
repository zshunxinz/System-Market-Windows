using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace SystemMarket
{
    internal sealed class TemperatureForm : Form
    {
        private readonly Action<bool> apply;
        private readonly Action request;
        private readonly CheckBox enable, desktop;
        private readonly TemperatureChart chart;
        private readonly ComboBox horizon;
        private readonly Button readOnce, csv, clear, choose;
        private readonly Label sub, live, hint;
        private readonly DarkList list;
        private ThermalFrame painted;
        private bool syncing, closing;
        internal bool WindowsSource { get { return Appearance.TemperatureFolder.Length == 0; } }

        public TemperatureForm(Action<bool> apply, Action request)
        {
            this.apply = apply; this.request = request;
            Text = "System Market  /  硬件温度";
            Icon = MarketIcon.Shared;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 9);
            MinimumSize = new Size(616, 493);
            ClientSize = new Size(763, 641);
            var root = new TableLayoutPanel { ColumnCount = 1, RowCount = 8, Dock = DockStyle.Fill, Padding = new Padding(16) };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 94));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 55));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            var title = LabelOf("THERMAL  /  硬件温度", "accent");
            title.Font = new Font(Font.FontFamily, 13, FontStyle.Bold);
            sub = LabelOf("", "muted");
            var actions = Row();
            readOnce = MakeButton("读取 Windows 温度", delegate { this.request(); }, 147);
            choose = MakeButton("选择日志目录", SelectFolder, 113);
            actions.Controls.Add(readOnce); actions.Controls.Add(choose);
            enable = new CheckBox { AutoSize = true, Margin = new Padding(8, 8, 8, 0) };
            desktop = new CheckBox { AutoSize = true, Margin = new Padding(3, 8, 0, 0) };
            enable.CheckedChanged += delegate
            {
                if (syncing) return;
                Appearance.SetTemperatureContinuous(enable.Checked);
                apply(false); SyncSettings();
            };
            desktop.CheckedChanged += delegate
            { if (!syncing) { Appearance.SetTemperatureDesktop(desktop.Checked); apply(desktop.Checked); } };
            actions.Controls.Add(enable); actions.Controls.Add(desktop);
            horizon = new ComboBox { Width = 99, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(9, 5, 0, 0), AccessibleName = "温度图时间范围" };
            horizon.Items.AddRange(new object[] { "近 5 分钟", "近 15 分钟" }); horizon.SelectedIndex = 0;
            horizon.SelectedIndexChanged += delegate { if (chart != null) { chart.Window = horizon.SelectedIndex == 0 ? 5 : 15; chart.Invalidate(); } };
            actions.Controls.Add(horizon);
            live = LabelOf("", "accent");
            chart = new TemperatureChart { Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 7) };
            list = new DarkList { Dock = DockStyle.Fill, View = View.Details, HeaderStyle = ColumnHeaderStyle.Nonclickable,
                BorderStyle = BorderStyle.None, MultiSelect = false, FullRowSelect = true, AccessibleName = "硬件温度及近五分钟观测高低" };
            list.Columns.Add("传感器", 260); list.Columns.Add("最近值", 90, HorizontalAlignment.Right);
            list.Columns.Add("近 5 分钟最低", 135, HorizontalAlignment.Right); list.Columns.Add("近 5 分钟最高", 135, HorizontalAlignment.Right);
            hint = LabelOf("", "muted");
            hint.AutoEllipsis = false;
            var advanced = Row();
            csv = MakeButton("改用已有 CSV 来源…", SelectFolder, 156);
            csv.FlatAppearance.BorderSize = 0;
            clear = MakeButton("切回 Windows 读取", ForgetFolder, 156);
            clear.FlatAppearance.BorderSize = 0;
            advanced.Controls.Add(csv); advanced.Controls.Add(clear);
            root.Controls.Add(title, 0, 0); root.Controls.Add(sub, 0, 1); root.Controls.Add(actions, 0, 2);
            root.Controls.Add(live, 0, 3); root.Controls.Add(chart, 0, 4); root.Controls.Add(list, 0, 5);
            root.Controls.Add(hint, 0, 6); root.Controls.Add(advanced, 0, 7);
            Controls.Add(root);
            KeyPreview = true;
            KeyDown += delegate(object o, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) { Hide(); e.Handled = true; } };
            FormClosing += delegate(object o, FormClosingEventArgs e)
            { if (!closing && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
            ApplyAppearance(); SyncSettings();
        }

        private void SelectFolder()
        {
            using (var picker = new FolderBrowserDialog
            {
                Description = "如果已经在使用 LibreHardwareMonitor，请选择其温度 CSV 所在的本地目录。",
                ShowNewFolderButton = false, SelectedPath = Directory.Exists(Appearance.TemperatureFolder) ? Appearance.TemperatureFolder : ""
            })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                string path = ThermalCsv.LocalFolder(picker.SelectedPath);
                if (path.Length == 0) { hint.Text = "请选择本机磁盘中的目录，不支持网络路径。"; return; }
                Appearance.SetTemperatureFolder(path);
                SyncSettings(); apply(false);
            }
        }

        private void ForgetFolder()
        {
            if (WindowsSource) return;
            Appearance.SetTemperatureFolder("");
            SyncSettings(); apply(false);
        }

        private void SyncSettings()
        {
            syncing = true;
            try
            {
                bool native = WindowsSource;
                readOnce.Visible = csv.Visible = native;
                choose.Visible = clear.Visible = !native;
                readOnce.BackColor = MarketPaint.ActivePanel;
                enable.Text = "持续监测";
                enable.Checked = Appearance.TemperatureContinuous;
                desktop.Text = "桌面显示走势";
                desktop.Checked = Appearance.TemperatureOnDesktop;
                desktop.Enabled = native || Appearance.TemperatureEnabled;
                sub.Text = native ? "Windows 原生接口  ·  无需其他应用  ·  " +
                    (enable.Checked ? "持续监测已启用" : Appearance.NativeTemperatureLive ? "仅前台刷新" : "按需读取") :
                    "来源  LibreHardwareMonitor  /  " + new DirectoryInfo(Appearance.TemperatureFolder).Name;
            }
            finally { syncing = false; }
        }

        public void Open()
        {
            SyncSettings(); painted = null;
            if (!Visible)
            {
                Show();
                var area = Screen.FromControl(this).WorkingArea;
                if (Width > area.Width || Height > area.Height)
                {
                    Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
                    Location = new Point(Math.Max(area.Left, Math.Min(Left, area.Right - Width)),
                        Math.Max(area.Top, Math.Min(Top, area.Bottom - Height)));
                }
            }
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }
        public void Exit() { closing = true; Close(); Dispose(); }
        public void Blocked() { live.Text = "当前无法读取；请解锁、退出省电或回到桌面再试。"; }

        private string StatusText(ThermalFrame frame)
        {
            switch (frame.Status)
            {
                case ThermalStatus.Off: return WindowsSource ? "尚未读取" : "未启用日志读取";
                case ThermalStatus.NoFolder: return "请选定有效的日志目录";
                case ThermalStatus.Waiting: return WindowsSource ? "点击「读取 Windows 温度」检测本机。" : "等待新日志 · 请确认已开启 Log Sensors";
                case ThermalStatus.Reading: return "正在读取 Windows 温度…";
                case ThermalStatus.Stale: return WindowsSource ? "读数已过期，再点一次刷新。" : "日志读数已过期 · 不展示旧温度";
                case ThermalStatus.NoSensors: return WindowsSource ? "本机未报告可用的 GPU / 系统温区温度。" : "本次日志没有可用的 CPU / GPU 温度";
                case ThermalStatus.Unavailable: return WindowsSource ? "Windows 温度接口当前不可用。" : "目录无法读取，或 CSV 格式不受支持";
                case ThermalStatus.Paused: return "当前已暂停读取";
                default: return "最近读取  " + MarketPaint.Time(frame.Utc);
            }
        }

        public void Present(ThermalFrame frame, Func<ThermalFrame[]> history)
        {
            if (!Visible || Object.ReferenceEquals(frame, painted)) return;
            painted = frame; live.Text = StatusText(frame);
            readOnce.Enabled = frame.Status != ThermalStatus.Reading;
            hint.Text = WindowsSource ?
                "系统温区不等于 CPU 封装。持续监测前台约 10 秒、后台约 30 秒一次；低功耗时暂停，常驻读取可能影响休眠独显。" :
                "读取现有本地温度日志。CPU 封装、核心与热点保留源标签；采样或读取缺失处断开曲线。";
            var samples = history();
            chart.Adopt(samples, DateTime.UtcNow);
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                if (frame.Status != ThermalStatus.Ready) return;
                foreach (var v in frame.Readings)
                {
                    var prior = samples.Where(x => x.Utc >= frame.Utc.AddMinutes(-5)).SelectMany(x => x.Readings)
                        .Where(x => x.Id == v.Id && x.Kind == v.Kind && x.Celsius.HasValue).Select(x => x.Celsius.Value).ToArray();
                    var row = new ListViewItem(v.Display(false)) { ForeColor = MarketPaint.Bright };
                    row.SubItems.Add(ThermalReading.Number(v.Celsius));
                    row.SubItems.Add(ThermalReading.Number(prior.Length == 0 ? (double?)null : prior.Min()));
                    row.SubItems.Add(ThermalReading.Number(prior.Length == 0 ? (double?)null : prior.Max()));
                    list.Items.Add(row);
                }
            }
            finally { list.EndUpdate(); }
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SetCaption(); }
        private void SetCaption()
        {
            if (!IsHandleCreated || SystemInformation.HighContrast) return;
            int dark = Appearance.Colors.IsDark ? 1 : 0;
            try { Native.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); }
            catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
        }
        public void ApplyAppearance() { Style(this); SyncSettings(); SetCaption(); painted = null; Invalidate(true); }
        private static void Style(Control c)
        {
            c.BackColor = c is DarkList || c is Button || c is ComboBox || c is TemperatureChart ? MarketPaint.Panel : MarketPaint.Background;
            c.ForeColor = Equals(c.Tag, "accent") ? MarketPaint.Accent : Equals(c.Tag, "muted") ? MarketPaint.Muted : MarketPaint.Bright;
            var b = c as Button;
            if (b != null)
            { b.FlatAppearance.BorderColor = MarketPaint.Line; b.FlatAppearance.MouseOverBackColor = Appearance.Colors.Hover; }
            foreach (Control child in c.Controls) Style(child);
        }
        private static Label LabelOf(string text, string tag)
        { return new Label { Tag = tag, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Text = text, AutoEllipsis = true, UseMnemonic = false }; }
        private static FlowLayoutPanel Row()
        { return new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty }; }
        private static Button MakeButton(string text, Action cb, int width)
        {
            var b = new Button { Text = text, Width = width, Height = 30, Margin = new Padding(0, 3, 6, 0),
                FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false };
            b.Click += delegate { cb(); }; return b;
        }
    }
}
