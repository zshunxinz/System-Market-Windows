using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace SystemMarket
{
    internal sealed class IncidentBadge
    {
        public readonly DateTime MarkUtc;
        public readonly bool Active;
        public readonly double? PeakCpu;
        public readonly DateTime? PeakUtc;
        public IncidentBadge(DateTime time, bool active, IncidentPoint peak)
        { MarkUtc = time; Active = active; PeakCpu = peak == null ? null : peak.Cpu; PeakUtc = peak == null ? (DateTime?)null : peak.Utc; }
        public static IncidentBadge From(IncidentRecord record)
        { return record == null ? null : new IncidentBadge(record.MarkUtc, record.Active, record.Active ? null : record.Peak()); }
    }

    // One dedicated human-readable replay mode. It cannot accidentally mix with live process rows.
    internal sealed class IncidentPanel : UserControl
    {
        private readonly Label title, time, readings, tableDescription;
        private readonly IncidentChart graph;
        private readonly DarkList table;
        private readonly Button keep, increase, usage;
        private IncidentRecord record;
        private int? cursor;
        private bool rankIncrease = true;

        public IncidentPanel(Action live, Action mark, Action retention)
        {
            Font = new Font("Microsoft YaHei UI", 9.5f);
            Dock = DockStyle.Fill;
            var layout = new TableLayoutPanel { ColumnCount = 1, RowCount = 8, Dock = DockStyle.Fill,
                Padding = new Padding(17, 12, 17, 13), Margin = Padding.Empty };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 180));

            title = LabelOf("现场回放");
            title.Font = new Font(Font.FontFamily, 19, FontStyle.Bold);
            time = LabelOf("");
            readings = LabelOf("");
            readings.Font = new Font(Font, FontStyle.Bold);
            tableDescription = LabelOf("");
            var nav = Row();
            nav.Controls.Add(Btn("回到实时", live, 91));
            nav.Controls.Add(Btn("刚刚卡了", mark, 92));
            nav.Controls.Add(Btn("定位标记", delegate { SelectOffset(0); }, 90));
            nav.Controls.Add(Btn("跳到 CPU 高点", JumpToPeak, 122));
            keep = Btn("本机留存：关", retention, 130);
            nav.Controls.Add(keep);
            var ranks = Row();
            increase = Btn("按增幅", delegate { rankIncrease = true; UpdateFields(); }, 83);
            usage = Btn("按占用", delegate { rankIncrease = false; UpdateFields(); }, 83);
            ranks.Controls.Add(increase); ranks.Controls.Add(usage);
            table = new DarkList { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, View = View.Details,
                HeaderStyle = ColumnHeaderStyle.Nonclickable, FullRowSelect = true, MultiSelect = false };
            table.Columns.Add("进程", 250); table.Columns.Add("PID", 90);
            table.Columns.Add("现场占用", 155); table.Columns.Add("基线 / 增幅", 173);
            graph = new IncidentChart { Dock = DockStyle.Fill, Margin = Padding.Empty };
            graph.Picked += SelectOffset;
            layout.Controls.Add(title, 0, 0); layout.Controls.Add(time, 0, 1);
            layout.Controls.Add(nav, 0, 2); layout.Controls.Add(readings, 0, 3);
            layout.Controls.Add(graph, 0, 4); layout.Controls.Add(ranks, 0, 5);
            layout.Controls.Add(tableDescription, 0, 6); layout.Controls.Add(table, 0, 7);
            Controls.Add(layout);
            ApplyAppearance();
        }

        public void ShowRecord(IncidentRecord next, bool resetCursor)
        {
            if (!resetCursor && record != null && next != null && record.Revision == next.Revision && record.MarkUtc == next.MarkUtc) return;
            if (resetCursor || record == null || next == null || record.MarkUtc != next.MarkUtc) cursor = null;
            bool completedNow = record != null && record.Active && next != null && !next.Active;
            record = next;
            if (!cursor.HasValue && completedNow) JumpToPeak();
            else UpdateFields();
        }

        private void JumpToPeak()
        {
            cursor = record == null || record.Peak() == null ? (int?)0 : record.Peak().OffsetMs;
            UpdateFields();
        }
        private void SelectOffset(int ms) { cursor = ms; UpdateFields(); }

        private IncidentPoint FindSample(int target)
        {
            if (record == null || record.Points.Length == 0) return null;
            var near = record.Points.OrderBy(p => Math.Abs(p.OffsetMs - target)).First();
            return Math.Abs(near.OffsetMs - target) <= 1400 ? near : null;
        }

        private void UpdateFields()
        {
            title.Text = record == null ? "现场回放" : "回放  ·  " + record.MarkUtc.ToLocalTime().ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            time.Text = record == null ? "尚无记录。需要时点「刚刚卡了」。" :
                (record.Active ? "标记已记下 · 补录中" : record.Partial ? "已结束 · 补录不完整" : "记录完成") +
                "     前段 " + record.Points.Count(x => x.OffsetMs < 0) + " 个样本  /  后段 " + record.Points.Count(x => x.OffsetMs >= 0) + " 个样本";
            var peak = record == null ? null : record.Peak();
            int pos = cursor ?? (peak == null ? 0 : peak.OffsetMs);
            var point = FindSample(pos);
            graph.Set(record, pos, point);
            readings.Text = point == null ? "所选时点没有采样" :
                MarketPaint.Time(point.Utc) + "    CPU " + MarketPaint.Pct(point.Cpu) + "     内存 " + MarketPaint.Pct(point.Ram) +
                "     磁盘 " + (point.Disk.HasValue ? MarketPaint.Rate(point.Disk) : "无读数") +
                "     网络 " + (point.Network.HasValue ? MarketPaint.Rate(point.Network) : "无读数");
            tableDescription.Text = point == null ? "无进程明细" : "同一时点 · CPU 进程变化   |   基线取事件早段有效样本；涨幅不是致因结论";
            increase.BackColor = rankIncrease ? MarketPaint.ActivePanel : MarketPaint.Panel;
            usage.BackColor = !rankIncrease ? MarketPaint.ActivePanel : MarketPaint.Panel;
            keep.Text = Appearance.KeepIncident ? "本机留存：开" : "本机留存：关";
            var changes = IncidentAnalysis.Compare(record, point, rankIncrease);
            table.BeginUpdate();
            try
            {
                table.Items.Clear();
                foreach (var row in changes)
                {
                    var p = row.AtPoint;
                    var item = new ListViewItem(p.Name) { ForeColor = row.Increase.HasValue && row.Increase.Value > .01 ? MarketPaint.Focus : MarketPaint.Bright };
                    item.SubItems.Add(p.Pid.ToString(CultureInfo.InvariantCulture));
                    item.SubItems.Add(MarketPaint.Pct(p.Percent));
                    item.SubItems.Add(row.Baseline.HasValue ? MarketPaint.Pct(row.Baseline) + "  /  " +
                        row.Increase.Value.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture) + " pp" : "基线不足");
                    table.Items.Add(item);
                }
            }
            finally { table.EndUpdate(); }
        }

        public void ApplyAppearance()
        {
            Theme(this);
            title.ForeColor = MarketPaint.Focus;
            time.ForeColor = tableDescription.ForeColor = MarketPaint.Muted;
            readings.ForeColor = MarketPaint.Accent;
            UpdateFields();
            Invalidate(true);
        }

        private static void Theme(Control c)
        {
            c.BackColor = c is Button || c is IncidentChart || c is ListView ? MarketPaint.Panel : MarketPaint.Background;
            c.ForeColor = MarketPaint.Bright;
            var b = c as Button;
            if (b != null)
            { b.FlatAppearance.BorderColor = MarketPaint.Line; b.FlatAppearance.MouseOverBackColor = Appearance.Colors.Hover; }
            foreach (Control child in c.Controls) Theme(child);
        }
        private static FlowLayoutPanel Row()
        { return new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty }; }
        private static Label LabelOf(string text)
        { return new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Text = text, AutoEllipsis = true, Margin = Padding.Empty }; }
        private static Button Btn(string text, Action a, int width)
        {
            var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, Width = width, Height = 29,
                Margin = new Padding(0, 4, 6, 2), UseVisualStyleBackColor = false };
            b.Click += delegate { a(); };
            return b;
        }
    }

    internal sealed class IncidentChart : Control
    {
        private static readonly ChartMetric[] Lanes = { ChartMetric.Cpu, ChartMetric.Memory, ChartMetric.Disk, ChartMetric.Network };
        private IncidentRecord record;
        private int offset;
        private IncidentPoint picked;
        public event Action<int> Picked;
        public IncidentChart()
        {
            DoubleBuffered = true; ResizeRedraw = true; AccessibleName = "同一时间轴的 CPU、内存、磁盘、网络；方向键移动，Home 定位标记";
            SetStyle(ControlStyles.Selectable, true); TabStop = true;
        }
        public void Set(IncidentRecord data, int ms, IncidentPoint point)
        { record = data; offset = ms; picked = point; Invalidate(); }
        protected override bool IsInputKey(Keys keyData)
        { return keyData == Keys.Left || keyData == Keys.Right || keyData == Keys.Home || base.IsInputKey(keyData); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Picked == null) return;
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right || e.KeyCode == Keys.Home)
            {
                Picked(e.KeyCode == Keys.Home ? 0 : Math.Min(30000, Math.Max(-60000, offset + (e.KeyCode == Keys.Left ? -1000 : 1000))));
                e.Handled = true;
            }
        }
        private Rectangle Plot { get { return new Rectangle(112, 12, Math.Max(1, ClientSize.Width - 158), Math.Max(1, ClientSize.Height - 38)); } }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e); Focus();
            var p = Plot;
            if (p.Contains(e.Location) && Picked != null)
                Picked((int)Math.Round((e.X - p.Left) * 90000d / p.Width) - 60000);
        }
        private static float X(Rectangle p, int ms) { return p.Left + (ms + 60000) * p.Width / 90000f; }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            var p = Plot;
            if (p.Width < 60 || p.Height < 45) return;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int laneH = p.Height / 4;
            var data = record == null ? new IncidentPoint[0] : record.Points;
            for (int lane = 0; lane < Lanes.Length; lane++)
            {
                var metric = Lanes[lane];
                int y = p.Top + laneH * lane;
                string unit = MarketPaint.MetricTitle(metric);
                double max = IoMath.Scale(metric, data.Select(d => d.Value(metric) ?? 0).DefaultIfEmpty().Max());
                MarketPaint.Draw(g, unit, Font, MarketPaint.Bright, 14, y + 3);
                MarketPaint.Draw(g, IoMath.IsRate(metric) ? MarketPaint.Rate(max, true) : MarketPaint.Pct(max), Font, MarketPaint.Muted, p.Right + 5, y + 3);
                using (var grid = new Pen(MarketPaint.Line))
                {
                    g.DrawLine(grid, p.Left, y, p.Right, y);
                    g.DrawLine(grid, p.Left, y + laneH, p.Right, y + laneH);
                    g.DrawLine(grid, X(p, -30000), y, X(p, -30000), y + laneH);
                }
                PointF? prior = null;
                int priorMs = 0;
                using (var line = new Pen(lane == 0 ? MarketPaint.Accent : Color.FromArgb(182, MarketPaint.Accent), 1.5f))
                {
                    foreach (var point in data)
                    {
                        double? value = point.Value(metric);
                        if (!value.HasValue) { prior = null; continue; }
                        var current = new PointF(X(p, point.OffsetMs), y + laneH - 2 - (float)(value.Value / max) * (laneH - 4));
                        if (prior.HasValue && point.OffsetMs - priorMs <= 3500) g.DrawLine(line, prior.Value, current);
                        else using (var dot = new SolidBrush(line.Color)) g.FillEllipse(dot, current.X - 1.5f, current.Y - 1.5f, 3, 3);
                        prior = current; priorMs = point.OffsetMs;
                    }
                }
                double? focus = picked == null ? null : picked.Value(metric);
                if (focus.HasValue)
                {
                    using (var dot = new SolidBrush(MarketPaint.Focus))
                        g.FillEllipse(dot, X(p, picked.OffsetMs) - 3, y + laneH - 5 - (float)(focus.Value / max) * (laneH - 4), 6, 6);
                }
            }
            using (var mark = new Pen(MarketPaint.Focus, 1.5f))
            {
                mark.DashStyle = System.Drawing.Drawing2D.DashStyle.Dash;
                g.DrawLine(mark, X(p, 0), p.Top, X(p, 0), p.Top + 4 * laneH);
            }
            using (var cross = new Pen(Color.FromArgb(170, MarketPaint.Muted), 1))
                g.DrawLine(cross, X(p, offset), p.Top, X(p, offset), p.Top + 4 * laneH);
            int at = p.Top + 4 * laneH + 5;
            MarketPaint.Draw(g, "−60s", Font, MarketPaint.Muted, p.Left, at);
            MarketPaint.Draw(g, "−30s", Font, MarketPaint.Muted, (int)X(p, -30000) - 16, at);
            MarketPaint.Draw(g, "标记", Font, MarketPaint.Focus, (int)X(p, 0) - 13, at);
            MarketPaint.Draw(g, "+30s", Font, MarketPaint.Muted, p.Right - 26, at);
        }
    }
}
