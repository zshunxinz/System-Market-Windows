using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace SystemMarket
{
    internal sealed class WatchSegmentForm : Form
    {
        private readonly Func<WatchDetail> reload;
        private readonly WatchMemoryMetric? memory;
        private WatchDetail detail;
        private readonly WatchSegmentStore store;
        private readonly DateTimePicker begin, end;
        private readonly Label duration, cpu, ram, quality, result, saveStatus, comparison;
        private readonly TextBox name;
        private readonly ComboBox a, b;
        private readonly Button save;
        private bool changing;
        private long exactStart, exactEnd;
        private DateTime shownStart, shownEnd;
        private WatchSegment current;

        public WatchSegmentForm(WatchDetail view, Func<WatchDetail> reload, WatchMemoryMetric? memory, long from, long to)
        {
            detail = view; this.reload = reload; this.memory = memory;
            store = new WatchSegmentStore(Path.Combine(DiagnosticsLog.Folder, "chosen-task-summaries-v1.tsv"));
            Text = "System Market  /  查看这段";
            Icon = MarketIcon.Shared; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Microsoft YaHei UI", 9);
            AutoScaleDimensions = new SizeF(96f, 96f); AutoScaleMode = AutoScaleMode.Dpi;
            Size = new Size(710, 536); MinimumSize = new Size(630, 520);
            var root = Grid(1, 3); root.Padding = new Padding(16);
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54)); root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
            var title = L("查看这段  /  " + MarketPaint.WatchName(view.Target), "head");
            title.Font = new Font(Font.FontFamily, 14f, FontStyle.Bold);
            root.Controls.Add(title, 0, 0);
            var tabs = new TabControl { Dock = DockStyle.Fill };
            var summaryTab = new TabPage("区间摘要"); var compareTab = new TabPage("两次对比");
            tabs.TabPages.Add(summaryTab); tabs.TabPages.Add(compareTab); root.Controls.Add(tabs, 0, 1);
            root.Controls.Add(L("只用已有的本地采样。未选保存的摘要不会写入磁盘。", "muted"), 0, 2);

            var summary = Grid(1, 6); summary.Padding = new Padding(10);
            summary.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            summary.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            summary.RowStyles.Add(new RowStyle(SizeType.Absolute, 83));
            summary.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            summary.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            summary.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            summaryTab.Controls.Add(summary);

            var period = Flow(); period.Controls.Add(Little("时间范围"));
            period.Controls.Add(B("近 1 分钟", 95, delegate { ChooseRecent(60); }));
            period.Controls.Add(B("近 5 分钟", 95, delegate { ChooseRecent(300); }));
            period.Controls.Add(B("全部可用", 92, delegate { ChooseRecent(900); }));
            period.Controls.Add(B("更新样本", 93, Reload));
            summary.Controls.Add(period, 0, 0);
            var times = Flow();
            begin = Picker("区间开始时间"); end = Picker("区间结束时间");
            begin.ValueChanged += delegate { UpdateSummary(); }; end.ValueChanged += delegate { UpdateSummary(); };
            times.Controls.Add(Little("开始")); times.Controls.Add(begin);
            times.Controls.Add(Little("结束")); times.Controls.Add(end);
            summary.Controls.Add(times, 0, 1);
            var cards = Grid(3, 1);
            for (int i = 0; i < 3; i++) cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
            duration = AddCard(cards, 0, "区间时长"); cpu = AddCard(cards, 1, "累计 CPU（估算）"); ram = AddCard(cards, 2, "内存峰值");
            summary.Controls.Add(cards, 0, 2);
            quality = L("", "muted"); summary.Controls.Add(quality, 0, 3);
            result = L("", "normal"); result.TextAlign = ContentAlignment.TopLeft; result.Padding = new Padding(2, 6, 2, 2);
            summary.Controls.Add(result, 0, 4);
            var saving = Flow();
            name = new TextBox { MaxLength = 36, Width = 154, Margin = new Padding(4, 7, 3, 0), AccessibleName = "给这段起个名称" };
            saving.Controls.Add(Little("名称")); saving.Controls.Add(name);
            save = B("保存这段", 88, Save); saving.Controls.Add(save);
            saveStatus = L("", "muted"); saveStatus.Dock = DockStyle.None; saveStatus.Width = 230; saveStatus.Height = 29; saveStatus.Margin = new Padding(6, 3, 0, 0);
            saving.Controls.Add(saveStatus); summary.Controls.Add(saving, 0, 5);

            var compare = Grid(1, 4); compare.Padding = new Padding(12);
            compare.RowStyles.Add(new RowStyle(SizeType.Absolute, 45)); compare.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
            compare.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); compare.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            a = Select("选择记录 A"); b = Select("选择记录 B");
            a.SelectedIndexChanged += delegate { UpdateComparison(); }; b.SelectedIndexChanged += delegate { UpdateComparison(); };
            compare.Controls.Add(CompareRow("基线 A", a), 0, 0); compare.Controls.Add(CompareRow("对照 B", b), 0, 1);
            comparison = L("", "card"); comparison.Padding = new Padding(16); comparison.TextAlign = ContentAlignment.TopLeft;
            compare.Controls.Add(comparison, 0, 2);
            compare.Controls.Add(L("用同一份任务、相近机器状态做两次对比。相差不等于原因。", "muted"), 0, 3);
            compareTab.Controls.Add(compare);
            Controls.Add(root);
            Apply(root);
            SetRange(from, to);
            PopulateComparisons();
        }

        private static Label AddCard(TableLayoutPanel parent, int col, string title)
        {
            var box = Grid(1, 2); box.Margin = new Padding(0, 0, 7, 0); box.Padding = new Padding(10, 5, 4, 4); box.Tag = "card";
            box.RowStyles.Add(new RowStyle(SizeType.Absolute, 24)); box.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            box.Controls.Add(L(title, "muted"), 0, 0);
            var val = L("—", "head"); val.Font = new Font("Consolas", 17, FontStyle.Bold);
            box.Controls.Add(val, 0, 1); parent.Controls.Add(box, col, 0);
            return val;
        }
        private static DateTimePicker Picker(string label)
        { return new DateTimePicker { Width = 153, Format = DateTimePickerFormat.Custom, CustomFormat = "MM-dd HH:mm:ss", ShowUpDown = true, Margin = new Padding(4, 6, 7, 0), AccessibleName = label }; }
        private static ComboBox Select(string label)
        { return new ComboBox { Width = 414, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(4, 6, 0, 0), AccessibleName = label }; }
        private static FlowLayoutPanel CompareRow(string label, ComboBox select)
        {
            var row = Flow(); row.Controls.Add(Little(label)); row.Controls.Add(select); return row;
        }
        private void ChooseRecent(int seconds)
        {
            if (detail.Last == null) return;
            long e = detail.Last.Tick; SetRange(e - Stopwatch.Frequency * seconds, e);
        }
        private void Reload()
        {
            var update = reload();
            if (update == null || update.History.Length < 2)
            { saveStatus.Text = "暂无新样本。"; return; }
            detail = update;
            SetRange(current != null ? current.StartTick : exactStart, current != null ? current.EndTick : exactEnd);
            saveStatus.Text = "已提取最新可用样本。";
        }
        private static DateTime ClipDate(DateTime d)
        { return d < DateTimePicker.MinimumDateTime ? DateTimePicker.MinimumDateTime : d > DateTimePicker.MaximumDateTime ? DateTimePicker.MaximumDateTime : d; }
        private static DateTime WholeSecond(DateTime value) { return new DateTime(value.Ticks - value.Ticks % TimeSpan.TicksPerSecond, value.Kind); }
        private void SetRange(long from, long to)
        {
            var last = detail.Last;
            if (last == null || detail.History.Length < 1) { UpdateSummary(); return; }
            from = Math.Max(detail.History[0].Tick, Math.Min(last.Tick, from));
            to = Math.Max(from, Math.Min(last.Tick, to));
            var anchor = last.Utc;
            changing = true;
            try
            {
                shownStart = WholeSecond(ClipDate(anchor.AddSeconds((from - last.Tick) / (double)Stopwatch.Frequency).ToLocalTime()));
                shownEnd = WholeSecond(ClipDate(anchor.AddSeconds((to - last.Tick) / (double)Stopwatch.Frequency).ToLocalTime()));
                exactStart = from; exactEnd = to;
                begin.Value = shownStart; end.Value = shownEnd;
            }
            finally { changing = false; }
            UpdateSummary();
        }

        private long PickTick(DateTime userTime, DateTime shown, long tick)
        { return WholeSecond(userTime) == shown ? tick : tick + (long)((WholeSecond(userTime) - shown).TotalSeconds * Stopwatch.Frequency); }
        private static int Logical()
        {
            try { return Math.Max(1, (int)Native.GetActiveProcessorCount(0xffff)); }
            catch (EntryPointNotFoundException) { return Math.Max(1, Environment.ProcessorCount); }
        }
        private static string Seconds(double? n)
        { return n.HasValue ? n.Value.ToString("0.0", CultureInfo.InvariantCulture) + " s" : "—"; }
        private void UpdateSummary()
        {
            if (changing || save == null) return;
            current = WatchSegmentBuilder.Build(detail, PickTick(begin.Value, shownStart, exactStart), PickTick(end.Value, shownEnd, exactEnd), memory, Logical());
            save.Enabled = current != null && (current.CpuSeconds.HasValue || current.Peak.HasValue);
            saveStatus.Text = "";
            if (current == null)
            {
                duration.Text = cpu.Text = ram.Text = "—";
                quality.Text = "请选择有样本的区间，结束需晚于开始。";
                result.Text = "应用未运行时不将空白算作负载为零。";
                return;
            }
            duration.Text = Seconds(current.Duration); cpu.Text = Seconds(current.CpuSeconds);
            ram.Text = WatchChart.Bytes(current.Peak);
            quality.Text = "CPU 覆盖 " + current.Coverage.ToString("0%") + "   ·   " + current.MemoryText + "样本 " +
                current.MemorySamples + "/" + current.Samples;
            result.Text = "起点 " + WatchChart.Bytes(current.Baseline) + "   ·   段末 " + WatchChart.Bytes(current.NearEnd) +
                "   ·   段后 " + WatchChart.Bytes(current.After) + "\r\n" + current.AfterText +
                "\r\n新运行段 " + current.Restarts + "   ·   时间缺口 " + current.Gaps + "   ·   未观测到成员 " + current.Unseen + " 次。";
            if (String.IsNullOrWhiteSpace(name.Text)) name.Text = "片段 " + MarketPaint.Time(current.EndUtc);
        }

        private void Save()
        {
            if (current == null || !save.Enabled) return;
            if (!store.Save(current, name.Text)) { saveStatus.Text = "未保存，请填写短名称并检查存储。"; return; }
            saveStatus.Text = "已保存到本机对比列表。";
            PopulateComparisons();
        }
        private sealed class Row
        {
            public readonly WatchSegment Value;
            public Row(WatchSegment row) { Value = row; }
            public override string ToString() { return Value.Name + "  ·  " + Value.StartUtc.ToLocalTime().ToString("MM-dd HH:mm") + "  ·  " + Value.MemoryText; }
        }
        private void PopulateComparisons()
        {
            var rows = store.Load().Where(x => x.Key == WatchSegmentBuilder.Identity(detail.Target)).Select(x => new Row(x)).ToArray();
            a.Items.Clear(); b.Items.Clear();
            foreach (var row in rows) { a.Items.Add(row); b.Items.Add(row); }
            if (rows.Length > 0) a.SelectedIndex = Math.Min(1, rows.Length - 1);
            if (rows.Length > 1) b.SelectedIndex = 0;
            UpdateComparison();
        }
        private void UpdateComparison()
        {
            if (comparison == null) return;
            var first = a.SelectedItem as Row; var second = b.SelectedItem as Row;
            if (first == null || second == null || ReferenceEquals(first, second))
            { comparison.Text = "保存两个不同区间后，在上面选 A 和 B。"; return; }
            var x = first.Value; var y = second.Value;
            string cpuDelta = WatchSegment.ComparableCpu(x, y) ? Signed((y.CpuSeconds.Value - x.CpuSeconds.Value).ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture), "s") :
                "不足以比较：口径不同或 CPU 覆盖未达 90%";
            string memDelta = WatchSegment.ComparableMemory(x, y) ? (y.Peak.Value >= x.Peak.Value ? "+" : "−") + WatchChart.Bytes(Math.Abs(y.Peak.Value - x.Peak.Value)) :
                "不足以比较：内存口径不同或没有数据";
            comparison.Text = "变化（B − A）\r\n\r\n时长        " + (y.Duration - x.Duration).ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) +
                " s\r\n累计 CPU    " + cpuDelta + "   （覆盖 " + x.Coverage.ToString("0%") + " / " + y.Coverage.ToString("0%") + "）" +
                "\r\n内存峰值    " + memDelta + "\r\n\r\nA 段后   " + WatchChart.Bytes(x.After) + " · " + x.AfterText +
                "\r\nB 段后   " + WatchChart.Bytes(y.After) + " · " + y.AfterText;
        }

        private static string Signed(string value, string unit) { return value + " " + unit; }
        private static TableLayoutPanel Grid(int cols, int rows)
        { return new TableLayoutPanel { ColumnCount = cols, RowCount = rows, Dock = DockStyle.Fill, Margin = Padding.Empty }; }
        private static FlowLayoutPanel Flow()
        { return new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false }; }
        private static Label L(string text, string tag)
        { return new Label { Text = text, Dock = DockStyle.Fill, Tag = tag, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty, UseMnemonic = false }; }
        private static Label Little(string text)
        { var l = L(text, "muted"); l.Dock = DockStyle.None; l.AutoSize = true; l.Margin = new Padding(3, 9, 2, 0); return l; }
        private static Button B(string text, int width, Action action)
        {
            var button = new Button { Text = text, Width = width, Height = 29, Margin = new Padding(3, 4, 2, 0),
                FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false };
            button.Click += delegate { action(); }; return button;
        }
        private static void Apply(Control c)
        {
            c.BackColor = Equals(c.Tag, "card") || c.Parent != null && Equals(c.Parent.Tag, "card") ||
                c is Button || c is TextBox || c is ComboBox ? MarketPaint.Panel : MarketPaint.Background;
            c.ForeColor = Equals(c.Tag, "head") ? MarketPaint.Accent : Equals(c.Tag, "muted") ? MarketPaint.Muted : MarketPaint.Bright;
            var b = c as Button;
            if (b != null) { b.FlatAppearance.BorderColor = MarketPaint.Line; b.FlatAppearance.MouseOverBackColor = Appearance.Colors.Hover; }
            foreach (Control child in c.Controls) Apply(child);
        }
    }
}
