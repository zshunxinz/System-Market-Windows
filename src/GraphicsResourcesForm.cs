using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SystemMarket
{
    internal sealed class GraphicsResourcesForm : Form
    {
        private readonly Func<bool> paused;
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 3000 };
        private readonly Label title, status, guide;
        private readonly DarkList list;
        private readonly Plot chart;
        private CancellationTokenSource pending;
        private bool ending;
        private string choice;
        private readonly Queue<Tuple<DateTime, GraphicsReading[]>> history = new Queue<Tuple<DateTime, GraphicsReading[]>>();

        public GraphicsResourcesForm(Func<bool> paused)
        {
            this.paused = paused ?? (() => false);
            Text = "System Market  /  GPU 与显存";
            Icon = MarketIcon.Shared;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9);
            MinimumSize = new Size(620, 395);
            ClientSize = new Size(740, 465);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            var box = new TableLayoutPanel { ColumnCount = 1, RowCount = 5, Dock = DockStyle.Fill, Padding = new Padding(18) };
            box.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            box.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            box.RowStyles.Add(new RowStyle(SizeType.Absolute, 153));
            box.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            box.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            title = LabelOf("GPU  /  独立显存");
            title.Font = new Font(Font.FontFamily, 13, FontStyle.Bold);
            status = LabelOf("等待 Windows 计数器…");
            guide = LabelOf("每张卡取最忙引擎的占用率。独立显存只显示当前用量，不是共享内存或进程预算。仅窗口在前台时采集。");
            list = new DarkList { Dock = DockStyle.Fill, View = View.Details, HeaderStyle = ColumnHeaderStyle.Nonclickable,
                BorderStyle = BorderStyle.None, MultiSelect = false, FullRowSelect = true, AccessibleName = "按 Windows 适配器和物理节点显示 GPU 占用与独立显存" };
            list.Columns.Add("适配器 LUID / 节点", 250);
            list.Columns.Add("GPU", 83, HorizontalAlignment.Right);
            list.Columns.Add("最忙引擎", 105);
            list.Columns.Add("独立显存已用", 140, HorizontalAlignment.Right);
            list.SelectedIndexChanged += delegate
            {
                if (list.SelectedItems.Count > 0) choice = list.SelectedItems[0].Tag as string;
                chart.Invalidate();
            };
            chart = new Plot(this) { Dock = DockStyle.Fill, AccessibleName = "最近两分钟 GPU 占用折线（缺测留空）" };
            box.Controls.Add(title, 0, 0);
            box.Controls.Add(status, 0, 1);
            box.Controls.Add(list, 0, 2);
            box.Controls.Add(chart, 0, 3);
            box.Controls.Add(guide, 0, 4);
            Controls.Add(box);
            timer.Tick += delegate { RefreshReading(); };
            Activated += delegate { if (!ending) { timer.Start(); RefreshReading(); } };
            Deactivate += delegate { SuspendSampling(); };
            VisibleChanged += delegate { if (!Visible) SuspendSampling(); };
            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (!ending && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
            };
            KeyPreview = true;
            KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) { Hide(); e.Handled = true; } };
            ApplyAppearance();
        }

        private static Label LabelOf(string text)
        { return new Label { Dock = DockStyle.Fill, Text = text, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false }; }
        public void Open()
        {
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }
        public void ApplyAppearance()
        {
            BackColor = MarketPaint.Background;
            ForeColor = MarketPaint.Bright;
            title.ForeColor = MarketPaint.Accent;
            status.ForeColor = guide.ForeColor = MarketPaint.Muted;
            list.BackColor = chart.BackColor = MarketPaint.Panel;
            list.ForeColor = MarketPaint.Bright;
            if (IsHandleCreated && !SystemInformation.HighContrast)
            {
                int dark = Appearance.Colors.IsDark ? 1 : 0;
                try { Native.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); }
                catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
            }
            Invalidate(true);
        }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ApplyAppearance(); }

        private void SuspendSampling()
        {
            if (ending) return;
            timer.Stop();
            if (pending != null && !pending.IsCancellationRequested) pending.Cancel();
            history.Enqueue(Tuple.Create(DateTime.UtcNow, new GraphicsReading[0]));
            while (history.Count > 45) history.Dequeue();
            list.Items.Clear();
            chart.Invalidate();
            status.Text = "已暂停，回到窗口后恢复。";
        }
        public void Exit()
        {
            if (ending) return;
            SuspendSampling();
            ending = true;
            timer.Dispose(); Close(); Dispose();
        }
        private async void RefreshReading()
        {
            if (ending || !Visible || WindowState == FormWindowState.Minimized || ActiveForm != this || pending != null) return;
            if (paused())
            {
                if (history.Count == 0 || history.Last().Item2.Length > 0)
                    history.Enqueue(Tuple.Create(DateTime.UtcNow, new GraphicsReading[0]));
                list.Items.Clear(); chart.Invalidate();
                status.Text = "节电或系统暂停；不查询显卡。";
                return;
            }
            var work = new CancellationTokenSource();
            pending = work;
            try
            {
                var readings = await Task.Run(() => GraphicsCounters.Read(work.Token));
                if (work.IsCancellationRequested || ending || !Visible || ActiveForm != this || paused()) return;
                Present(readings);
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                if (!ending && !work.IsCancellationRequested && Visible && ActiveForm == this) Present(new GraphicsReading[0]);
            }
            finally { if (pending == work) pending = null; work.Dispose(); }
        }

        private void Present(GraphicsReading[] rows)
        {
            DateTime now = DateTime.UtcNow;
            status.Text = rows.Length == 0 ? "Windows 未返回可用读数；驱动可能不提供这些计数器。" :
                "最近采样  " + MarketPaint.Time(now) + "    约每 3 秒更新";
            if (history.Count > 0 && history.Last().Item1 > now) history.Clear();
            history.Enqueue(Tuple.Create(now, rows));
            while (history.Count > 45 || history.Peek().Item1 < now.AddMinutes(-2)) history.Dequeue();
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var entry in rows)
                {
                    var item = new ListViewItem(entry.Adapter) { Tag = entry.Adapter, ForeColor = MarketPaint.Bright };
                    item.SubItems.Add(entry.Busy.HasValue ? entry.Busy.Value.ToString("0.0", CultureInfo.InvariantCulture) + "%" : "未读到");
                    item.SubItems.Add(String.IsNullOrEmpty(entry.Engine) ? "—" : entry.Engine);
                    item.SubItems.Add(GraphicsCounters.Bytes(entry.Dedicated));
                    list.Items.Add(item);
                    if (choice == entry.Adapter) item.Selected = true;
                }
                if (rows.Length > 0 && list.SelectedItems.Count == 0) list.Items[0].Selected = true;
            }
            finally { list.EndUpdate(); }
            chart.Invalidate();
        }

        private sealed class Plot : Control
        {
            private readonly GraphicsResourcesForm owner;
            public Plot(GraphicsResourcesForm owner) { this.owner = owner; DoubleBuffered = true; ResizeRedraw = true; }
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                using (var pen = new Pen(MarketPaint.Line))
                using (var trace = new Pen(MarketPaint.Accent, 1.5f))
                using (var faint = new SolidBrush(MarketPaint.Muted))
                using (var dot = new SolidBrush(MarketPaint.Accent))
                {
                    var area = Rectangle.Inflate(ClientRectangle, -14, -17);
                    if (area.Width < 30 || area.Height < 20) return;
                    g.DrawString("GPU · 近 2 分钟", Font, faint, 13, 3);
                    for (int i = 0; i <= 2; i++)
                        g.DrawLine(pen, area.Left, area.Top + i * area.Height / 2, area.Right, area.Top + i * area.Height / 2);
                    var now = DateTime.UtcNow;
                    PointF? prior = null;
                    DateTime last = DateTime.MinValue;
                    foreach (var entry in owner.history)
                    {
                        double age = (now - entry.Item1).TotalSeconds;
                        var value = entry.Item2.FirstOrDefault(x => x.Adapter == owner.choice);
                        if (age < 0 || age > 120 || value == null || !value.Busy.HasValue) { prior = null; continue; }
                        var pt = new PointF(area.Right - (float)(age / 120 * area.Width),
                            area.Bottom - (float)(value.Busy.Value / 100 * area.Height));
                        if (prior.HasValue && (entry.Item1 - last).TotalSeconds <= 9) g.DrawLine(trace, prior.Value, pt);
                        else g.FillEllipse(dot, pt.X - 1.5f, pt.Y - 1.5f, 3, 3);
                        prior = pt; last = entry.Item1;
                    }
                }
            }
        }
    }
}
