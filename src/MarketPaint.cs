using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;

namespace SystemMarket
{
    // Shared palette. Keep wallpaper passive and use the same renderer data as the terminal.
    internal static class MarketPaint
    {
        public static MarketSeries WallSeries { get; set; }
        public static StableRankFrame DesktopRank { get; set; }
        public static WatchDetail DesktopWatch { get; set; }
        public static ThermalFrame DesktopTemperature { get; set; }
        public static ThermalFrame[] DesktopTemperatureHistory { get; set; }
        public static Color Background { get { return Appearance.Colors.Background; } }
        public static Color Panel { get { return Appearance.Colors.Panel; } }
        public static Color Line { get { return Appearance.Colors.Stroke; } }
        public static Color Bright { get { return Appearance.Colors.Text; } }
        public static Color Muted { get { return Appearance.Colors.Muted; } }
        public static Color Accent { get { return Appearance.Colors.Accent; } }
        public static Color Focus { get { return Appearance.Colors.Focus; } }
        public static Color ActivePanel { get { return Appearance.Colors.Active; } }

        public static string Pct(double? x)
        { return x.HasValue ? x.Value.ToString("0.#", CultureInfo.InvariantCulture) + "%" : "—"; }

        public static string MemoryAmounts(MemoryPoint m)
        {
            const double GiB = 1073741824.0;
            return m == null ? "—" : (m.UsedBytes / GiB).ToString("0.0", CultureInfo.InvariantCulture) +
                " / " + (m.TotalBytes / GiB).ToString("0.0", CultureInfo.InvariantCulture) + " GiB";
        }

        public static string Rate(double? value, bool axis = false)
        {
            if (!value.HasValue) return "—";
            double n = value.Value;
            string[] units = { "B", "KiB", "MiB", "GiB", "TiB" };
            int u = 0;
            while (n >= 1024 && u < units.Length - 1) { n /= 1024; u++; }
            return n.ToString(n > 0 && n < 10 ? "0.##" : "0.#", CultureInfo.InvariantCulture) + (axis ? "" : " ") + units[u] + (axis ? "" : "/s");
        }

        public static string MetricTitle(ChartMetric metric)
        {
            switch (metric)
            {
                case ChartMetric.Disk: return "磁盘吞吐";
                case ChartMetric.Network: return "网络吞吐";
                case ChartMetric.Memory: return "物理内存";
                default: return "CPU";
            }
        }

        public static string Value(ChartMetric metric, double? number)
        { return IoMath.IsRate(metric) ? Rate(number) : Pct(number); }

        public static string Directional(IoPoint io, bool network)
        {
            return (network ? "收 " : "读 ") + Rate(io == null ? null : io.First) +
                (network ? "  ·  发 " : "  ·  写 ") + Rate(io == null ? null : io.Second);
        }

        public static string Time(DateTime x) { return x.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture); }

        // Scaling by available physical space keeps alignment on small screens and HiDPI wallpapers.
        public static void Wallpaper(Graphics g, Size size, Snapshot[] data)
        {
            var bounds = new Rectangle(0, 0, size.Width, size.Height);
            using (var background = new LinearGradientBrush(bounds, Background, Appearance.Colors.CanvasEnd, 31f))
                g.FillRectangle(background, bounds);
            if (size.Width < 440 || size.Height < 300) return;
            var state = g.Save();
            try
            {
                float scale = Math.Min(1.8f, Math.Max(.57f, Math.Min(size.Width / 1580f, size.Height / 870f)));
                g.ScaleTransform(scale, scale);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int w = (int)(size.Width / scale), h = (int)(size.Height / scale);
                // The left rail is kept clear for desktop icons, regardless of theme.
                int margin = Math.Max(22, w / 35), width = Math.Min(1300, (int)(w * .76));
                int left = w - width - margin, top = Math.Max(22, h / 10);
                var latest = data.Length == 0 ? null : data[data.Length - 1];
                using (var title = new Font("Segoe UI", 20, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var subtitle = new Font("Microsoft YaHei UI", 13f, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var mono = new Font("Consolas", 29, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var small = new Font("Microsoft YaHei UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    Draw(g, "SYSTEM MARKET", title, Bright, left, top);
                    Draw(g, "本机资源行情  /  " + (Appearance.Compact ? "专注模式" : "桌面看板"), small, Muted, left, top + 29);
                    string sample = latest == null ? "等待采样" : "实时采样  " + Time(latest.Utc);
                    var status = new Rectangle(left + width - 151, top + 3, 151, 28);
                    PanelBox(g, status, ActivePanel);
                    using (var dot = new SolidBrush(latest == null ? Muted : Appearance.Colors.Up))
                        g.FillEllipse(dot, status.Left + 10, status.Top + 10, 6, 6);
                    Fit(g, sample, small, Accent, new Rectangle(status.Left + 24, status.Top + 4, status.Width - 28, status.Height - 8));

                    ChartMetric[] order = { ChartMetric.Cpu, ChartMetric.Memory, ChartMetric.Disk, ChartMetric.Network };
                    string[] shortLabels = { "CPU · 整机", "RAM · 物理内存", "DISK · 磁盘", "NET · 网络" };
                    // 连续三帧都不可读才缩掉可选磁盘卡，避免启停瞬间重排；有效零与单向读数仍显示。
                    bool diskInView = data.Skip(Math.Max(0, data.Length - 3)).Any(x => x.Disk != null);
                    int[] slots = diskInView ? new[] { 0, 1, 2, 3 } : new[] { 0, 1, 3 };
                    int cols = width < 650 ? 2 : slots.Length;
                    int gap = 12, cardW = (width - (cols - 1) * gap) / cols, cardH = Appearance.Compact ? 83 : 111;
                    int rowTop = top + 54;
                    for (int i = 0; i < slots.Length; i++)
                    {
                        var rect = new Rectangle(left + i % cols * (cardW + gap), rowTop + i / cols * (cardH + gap), cardW, cardH);
                        MetricCard(g, rect, shortLabels[slots[i]], order[slots[i]], latest, data, small, mono, !Appearance.Compact);
                    }

                    int lower = rowTop + ((slots.Length + cols - 1) / cols) * (cardH + gap) + 5;
                    var pinned = DesktopWatch;
                    var temperatures = DesktopTemperature;
                    var highlights = temperatures == null || width < 565 || h - lower < 245
                        ? new ThermalReading[0] : temperatures.Highlights();
                    int lowerH = Math.Min(pinned != null ? 344 : Appearance.Compact ? 223 : 298,
                        h - lower - 39 - (highlights.Length > 0 ? 67 : 0));
                    if (lowerH < 110) return;
                    var lowerLayout = WallWatchLayout.Place(new Rectangle(left, lower, width, lowerH),
                        !Appearance.Compact && width >= 840, pinned != null);
                    var chartArea = lowerLayout.Main;
                    if (chartArea.IsEmpty) return;
                    int leftW = chartArea.Width;
                    lowerH = chartArea.Height;
                    PanelBox(g, chartArea, Panel);
                    var period = Appearance.Period;
                    var plot = Appearance.Plot;
                    var metric = plot == WallPlot.CpuK ? ChartMetric.Cpu : ChartMetric.Memory;
                    bool trend = plot == WallPlot.MemoryTrend;
                    var wallBars = WallSeries == null ? new Candle[0] : WallSeries.View(data, metric, period, DateTime.UtcNow);
                    var last = wallBars.LastOrDefault(bar => bar.High.HasValue);
                    Draw(g, (metric == ChartMetric.Cpu ? "CPU" : trend ? "内存趋势" : "内存") + "   /   " + KClock.Label(period), subtitle, Bright, left + 14, lower + 12);
                    if (leftW >= 420 && last != null)
                        Fit(g, trend ? "末值 " + Pct(last.Close) : Tape(last, metric), small, Muted,
                            new Rectangle(left + 144, lower + 12, leftW - 155, 20));
                    Chart(g, new Rectangle(left + 12, lower + 39, leftW - 24, lowerH - 47),
                        wallBars, null, small, null, metric, period, null, trend);
                    if (!lowerLayout.Rank.IsEmpty) RankCard(g, lowerLayout.Rank, subtitle, small);
                    if (!lowerLayout.Watch.IsEmpty) WatchCard(g, lowerLayout.Watch, pinned, null, Appearance.HideProcessNames, true);
                    if (highlights.Length > 0)
                    {
                        int bottom = Math.Max(chartArea.Bottom, Math.Max(lowerLayout.Rank.Bottom, lowerLayout.Watch.Bottom));
                        ThermalRibbon(g, new Rectangle(left, bottom + 11, width, 56), highlights, temperatures.Utc, small);
                    }
                }
            }
            finally { g.Restore(state); }
        }

        // Quiet readout: no motivational text, no placeholder cards for unreported hardware.
        private static void ThermalRibbon(Graphics g, Rectangle box, ThermalReading[] values, DateTime sampleUtc, Font label)
        {
            int total = Math.Min(box.Width, values.Length * 226 + 92);
            var pane = new Rectangle(box.X, box.Y, total, box.Height);
            PanelBox(g, pane, Panel);
            int width = (total - 92) / values.Length;
            var timeline = new ThermalTrend(DesktopTemperatureHistory ?? new ThermalFrame[0], sampleUtc, 5, values);
            using (var mono = new Font("Consolas", 16, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var border = new Pen(Line))
            {
                for (int i = 0; i < values.Length; i++)
                {
                    var v = values[i];
                    int x = pane.Left + 8 + i * width;
                    if (i > 0) g.DrawLine(border, x, box.Y + 8, x, box.Bottom - 8);
                    Fit(g, v.Display(true), label, Focus,
                        new Rectangle(x + 7, box.Y + 10, width - 87, 19));
                    Right(g, ThermalReading.Number(v.Celsius), mono, Bright, new Rectangle(x + width - 83, box.Y + 9, 77, 21));
                    var smallPlot = new Rectangle(x + 8, box.Y + 34, Math.Max(8, width - 15), 15);
                    if (i < timeline.Tracks.Length) TemperatureChart.Trace(g, smallPlot, timeline, timeline.Tracks[i], TemperatureChart.ColorOf(v, i), 1.1f);
                }
                g.DrawLine(border, pane.Right - 80, box.Y + 8, pane.Right - 80, box.Bottom - 8);
                Right(g, Time(sampleUtc), label, Muted, new Rectangle(pane.Right - 74, box.Y + 10, 63, 19));
                Right(g, "近 5 分钟", label, Muted, new Rectangle(pane.Right - 74, box.Y + 30, 63, 19));
            }
        }

        private static void MetricCard(Graphics g, Rectangle box, string title, ChartMetric metric, Snapshot row, Snapshot[] data,
            Font small, Font valueFont, bool spark)
        {
            PanelBox(g, box, Panel);
            int left = box.Left + 12, top = box.Top + 7;
            Draw(g, title, small, Accent, left, top);
            string value = Value(metric, row == null ? null : row.Value(metric));
            Fit(g, value, valueFont, Bright, new Rectangle(left, top + 19, box.Width - 24, 33));
            string label = metric == ChartMetric.Cpu ? "整机忙碌时间" : metric == ChartMetric.Memory
                ? "已用 " + MemoryAmounts(row == null ? null : row.Memory)
                : Directional(row == null ? null : metric == ChartMetric.Disk ? row.Disk : row.Network, metric == ChartMetric.Network);
            Fit(g, label, small, Muted, new Rectangle(left, top + 54, box.Width - 23, 17));
            if (spark) Spark(g, new Rectangle(left + 2, box.Bottom - 27, box.Width - 28, 17), metric, data);
        }

        private static void Spark(Graphics g, Rectangle box, ChartMetric metric, Snapshot[] data)
        {
            int start = Math.Max(0, data.Length - 51);
            if (box.Width < 15 || data.Length - start < 2) return;
            long end = data[data.Length - 1].Tick, first = end - Stopwatch.Frequency * 50;
            double max = 0;
            for (int i = start; i < data.Length; i++) max = Math.Max(max, data[i].Value(metric) ?? 0);
            double scale = IoMath.Scale(metric, max);
            PointF? previous = null;
            long prior = 0;
            using (var pen = new Pen(Accent, 1.35f))
            {
                for (int i = start; i < data.Length; i++)
                {
                    var s = data[i];
                    double? sample = s.Value(metric);
                    if (!sample.HasValue || s.Tick < first) { previous = null; continue; }
                    float x = box.Left + (float)((double)(s.Tick - first) / (end - first)) * box.Width;
                    var p = new PointF(x, box.Bottom - (float)(sample.Value / scale) * box.Height);
                    if (previous.HasValue && CpuMath.ValidInterval((double)(s.Tick - prior) / Stopwatch.Frequency))
                        g.DrawLine(pen, previous.Value, p);
                    previous = p; prior = s.Tick;
                }
            }
        }

        private static void RankCard(Graphics g, Rectangle box, Font title, Font small)
        {
            PanelBox(g, box, Panel);
            int left = box.Left + 15, top = box.Top + 13;
            Draw(g, "CPU 排行", title, Bright, left, top);
            Fit(g, "近 5 秒", small, Muted, new Rectangle(box.Right - 72, top, 59, 20));
            var rank = DesktopRank;
            var rows = rank == null || Stopwatch.GetTimestamp() - rank.Tick > 9 * Stopwatch.Frequency
                ? new ProcessPoint[0] : rank.Rows;
            if (rows.Length == 0) Fit(g, "暂无有效排名", small, Muted, new Rectangle(left, top + 34, box.Width - 30, 19));
            int start = top + 26;
            int stride = Math.Min(41, Math.Max(12, (box.Bottom - start - 4) / 5));
            int rowHeight = Math.Min(19, stride);
            using (var tiny = stride < 17 ? new Font("Microsoft YaHei UI", 9.7f, FontStyle.Regular, GraphicsUnit.Pixel) : null)
            {
                Font rankFont = tiny ?? small;
                for (int i = 0; i < rows.Length && i < 5; i++)
                {
                    int y = start + stride * i;
                    if (y + rowHeight > box.Bottom - 3) break;
                    if (i > 0) using (var pen = new Pen(Line)) g.DrawLine(pen, left, y - 2, box.Right - 14, y - 2);
                    Draw(g, (i + 1).ToString("00", CultureInfo.InvariantCulture), rankFont, Accent, left, y);
                    string label = Appearance.HideProcessNames ? "进程 " + (i + 1) : rows[i].Name;
                    Fit(g, label, rankFont, Bright, new Rectangle(left + 26, y, Math.Max(1, box.Width - 116), rowHeight));
                    Right(g, Pct(rows[i].Percent), rankFont, Bright, new Rectangle(box.Right - 70, y, 55, rowHeight));
                }
            }
        }

        public static string WatchName(WatchTarget target)
        {
            return target.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? target.Name.Substring(0, target.Name.Length - 4) : target.Name;
        }

        public static string WatchState(AppSample latest)
        {
            if (latest == null) return "等待采样";
            if (latest.Members == 0) return "未检测到运行实例";
            if (!latest.Cpu.HasValue || (!latest.PrivateResident.HasValue && !latest.PrivateCommit.HasValue)) return "部分数据缺失";
            return latest.Members + " 个进程";
        }

        // 两条曲线共用真实时间轴，各自有单位和纵轴，避免让相对波动看起来像绝对负载。
        public static void WatchCard(Graphics g, Rectangle box, WatchDetail view, WatchMemoryMetric? forceMetric, bool hideName, bool desk, double? cursor = null)
        {
            if (box.Width < 214 || box.Height < 129) return;
            PanelBox(g, box, Panel);
            using (var name = new Font("Microsoft YaHei UI", desk ? 15 : 18, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var label = new Font("Microsoft YaHei UI", 11, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var value = new Font("Consolas", desk ? 18 : 24, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                int x = box.X + 13, y = box.Y + 10, w = box.Width - 26;
                string tag = desk ? "关注 · 近 5 分钟" : "应用趋势 · 近 5 分钟";
                Fit(g, tag, label, Accent, new Rectangle(x, y, w, 16));
                string title = view == null ? "尚未关注" : hideName ? "关注应用" : WatchName(view.Target);
                Fit(g, title, name, Bright, new Rectangle(x, y + 17, w, 24));
                var recent = view == null ? new AppSample[0] : WatchTrend.Recent(view.History);
                var last = recent.LastOrDefault();
                long end = last == null ? 0 : last.Tick;
                long start = end - WatchTrend.Seconds * Stopwatch.Frequency;
                var displayed = cursor.HasValue ? WatchTrend.At(recent, cursor.Value) : last;
                int col = (w - 12) / 2, top = y + 43, bottom = box.Bottom - 23;
                var mem = forceMetric ?? WatchTrend.ChooseMemory(recent);
                var memColor = Appearance.Colors.IsDark ? Color.FromArgb(165, 193, 248) : Color.FromArgb(55, 89, 153);
                using (var line = new Pen(Line)) g.DrawLine(line, x + col + 6, top, x + col + 6, bottom);
                Signal(g, new Rectangle(x, top, col, bottom - top), "CPU", label, value, Accent, recent, start, end, a => a.Cpu,
                    n => Pct(n), 5d, 5d, displayed, cursor);
                Signal(g, new Rectangle(x + col + 12, top, w - col - 12, bottom - top), WatchTrend.Caption(mem), label, value, memColor, recent, start, end,
                    a => WatchTrend.Memory(a, mem), n => WatchChart.Bytes(n.HasValue ? (long?)n.Value : null), 256 * 1048576d, 256 * 1048576d, displayed, cursor);
                string foot = cursor.HasValue && displayed == null ? "该时段没有样本" :
                    (cursor.HasValue ? "回看 · " : "") +
                    (displayed != null && displayed.Members > 0 && view != null && view.Target.Kind == WatchKind.Process ? "仅此进程" : WatchState(displayed));
                Fit(g, foot, label, Muted, new Rectangle(x, box.Bottom - 18, w - 61, 16));
                if (displayed != null) Right(g, Time(displayed.Utc), label, Muted, new Rectangle(box.Right - 73, box.Bottom - 18, 61, 16));
            }
        }

        private static void Signal(Graphics g, Rectangle area, string title, Font label, Font val, Color color, AppSample[] samples,
            long start, long end, Func<AppSample, double?> select, Func<double?, string> format, double step, double initial,
            AppSample displayed, double? cursor)
        {
            Fit(g, title, label, color, new Rectangle(area.X, area.Y, area.Width, 16));
            var last = displayed == null ? (double?)null : select(displayed);
            int valH = (int)val.Size + 7;
            Fit(g, format(last), val, Bright, new Rectangle(area.X - 1, area.Y + 12, area.Width + 2, valH));
            var rect = new Rectangle(area.X + 2, area.Y + 14 + valH, area.Width - 4, area.Height - 14 - valH);
            if (rect.Height < 10) return;
            double peak = samples.Select(s => select(s) ?? 0).DefaultIfEmpty().Max();
            double scale = Math.Max(initial, Math.Ceiling(peak / step) * step);
            using (var grid = new Pen(Line))
            {
                g.DrawLine(grid, rect.Left, rect.Top + 1, rect.Right, rect.Top + 1);
                g.DrawLine(grid, rect.Left, rect.Bottom, rect.Right, rect.Bottom);
                g.DrawLine(grid, rect.Left + rect.Width / 2, rect.Top, rect.Left + rect.Width / 2, rect.Bottom);
            }
            if (rect.Height > 35) Right(g, format(scale), label, Muted, new Rectangle(rect.X, rect.Top + 2, rect.Width - 2, 16));
            AppSample prior = null;
            PointF before = PointF.Empty;
            using (var pen = new Pen(color, 1.4f))
            using (var dot = new SolidBrush(color))
            {
                foreach (var sample in samples)
                {
                    double? valAt = select(sample);
                    if (!valAt.HasValue) { prior = null; continue; }
                    float x = rect.Left + (float)((sample.Tick - start) / (double)Math.Max(1L, end - start)) * rect.Width;
                    var point = new PointF(x, Y(rect, valAt.Value, scale));
                    if (WatchTrend.Join(prior, sample)) g.DrawLine(pen, before, point);
                    else g.FillEllipse(dot, x - 1.5f, point.Y - 1.5f, 3, 3);
                    before = point; prior = sample;
                }
            }
            if (cursor.HasValue)
            {
                double fraction = displayed != null ? (displayed.Tick - start) / (double)Math.Max(1L, end - start) : cursor.Value;
                float x = rect.Left + (float)fraction * rect.Width;
                using (var mark = new Pen(Focus) { DashStyle = DashStyle.Dot })
                    g.DrawLine(mark, x, rect.Top, x, rect.Bottom);
            }
        }

        private static void Right(Graphics g, string s, Font f, Color color, Rectangle box)
        {
            using (var b = new SolidBrush(color))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Far, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(s, f, b, box, fmt);
        }

        private static void PanelBox(Graphics g, Rectangle r, Color fill)
        {
            using (var path = new GraphicsPath())
            {
                const int d = 13;
                if (r.Width < d || r.Height < d) path.AddRectangle(r);
                else
                {
                    path.AddArc(r.Left, r.Top, d, d, 180, 90); path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
                    path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90); path.CloseFigure();
                }
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                using (var pen = new Pen(Line)) g.DrawPath(pen, path);
            }
        }

        public static Rectangle Plot(Rectangle area, ChartMetric metric = ChartMetric.Cpu)
        { return new Rectangle(area.Left + 7, area.Top + 8, Math.Max(0, area.Width - (IoMath.IsRate(metric) ? 75 : 52)), Math.Max(0, area.Height - 31)); }

        public static string Tape(Candle bar, ChartMetric metric)
        {
            if (bar == null || !bar.High.HasValue) return "O —     H —     L —     C —";
            double change = bar.Close.Value - bar.Open.Value;
            string direction = change >= 0 ? "+" : "−";
            string delta = IoMath.IsRate(metric) ? Rate(Math.Abs(change)) :
                Math.Abs(change).ToString("0.##", CultureInfo.InvariantCulture) + " pp";
            return "O " + Value(metric, bar.Open) + "    H " + Value(metric, bar.High) +
                "    L " + Value(metric, bar.Low) + "    C " + Value(metric, bar.Close) + "    Δ " + direction + delta;
        }

        public static void Chart(Graphics g, Rectangle area, Candle[] bars, long? selected, Font font,
            DateTime? markedUtc = null, ChartMetric metric = ChartMetric.Cpu, KPeriod period = KPeriod.Minute, Point? hoverPoint = null, bool linePlot = false)
        {
            if (area.Width < 100 || area.Height < 54) return;
            var q = Plot(area, metric);
            double max = IoMath.Scale(metric, bars.Select(b => b.High ?? 0).DefaultIfEmpty().Max());
            var latest = bars.LastOrDefault(b => b.Close.HasValue);
            int currentY = latest == null ? -100 : (int)Y(q, latest.Close.Value, max);
            using (var grid = new Pen(Line))
            {
                foreach (int n in new[] { 4, 3, 2, 1, 0 })
                {
                    double step = max * n / 4.0;
                    float y = Y(q, step, max);
                    g.DrawLine(grid, q.Left, y, q.Right, y);
                    if (Math.Abs(y - currentY) > 12)
                        Draw(g, IoMath.IsRate(metric) ? Rate(step, true) : Pct(step), font, Muted, q.Right + 5, (int)y - 7);
                }
                for (int n = 1; n <= 5; n++)
                {
                    float x = q.Left + q.Width * n / 6f;
                    g.DrawLine(grid, x, q.Top, x, q.Bottom);
                }
            }
            if (latest == null)
            { Draw(g, "暂无数据", font, Muted, q.Left + 10, q.Top + 15); return; }
            float stride = q.Width / (float)bars.Length;
            using (var hover = new SolidBrush(Color.FromArgb(48, Accent)))
            using (var gap = new Pen(Muted))
            {
                PointF? previous = null;
                for (int i = 0; i < bars.Length; i++)
                {
                    var bar = bars[i];
                    float x = q.Left + stride * (i + 0.5f);
                    if (selected.HasValue && bar.Slot == selected.Value)
                        g.FillRectangle(hover, q.Left + stride * i, q.Top, stride, q.Height);
                    if (!bar.Open.HasValue)
                    { previous = null; if (i > 0 && bars[i - 1].Open.HasValue) g.DrawLine(gap, x - 2, q.Bottom - 3, x + 2, q.Bottom - 3); continue; }
                    if (linePlot)
                    {
                        var point = new PointF(x, Y(q, bar.Close.Value, max));
                        using (var pen = new Pen(Accent, 1.6f))
                        using (var dot = new SolidBrush(Accent))
                        { if (previous.HasValue) g.DrawLine(pen, previous.Value, point); else g.FillEllipse(dot, x - 2, point.Y - 2, 4, 4); }
                        previous = point;
                        continue;
                    }
                    Color color = bar.Close.Value >= bar.Open.Value ? Appearance.Colors.Up : Appearance.Colors.Down;
                    using (var pen = new Pen(color, 1.25f))
                    using (var body = new SolidBrush(color))
                    {
                        float y1 = Y(q, bar.Open.Value, max), y2 = Y(q, bar.Close.Value, max);
                        g.DrawLine(pen, x, Y(q, bar.High.Value, max), x, Y(q, bar.Low.Value, max));
                        float half = Math.Max(1, Math.Min(12, stride * 0.27f));
                        g.FillRectangle(body, x - half, Math.Min(y1, y2), 2 * half, Math.Max(2, Math.Abs(y2 - y1)));
                    }
                }
            }
            using (var price = new Pen(Color.FromArgb(125, Accent), 1f))
            {
                price.DashStyle = DashStyle.Dot;
                g.DrawLine(price, q.Left, currentY, q.Right, currentY);
            }
            string priceLabel = IoMath.IsRate(metric) ? Rate(latest.Close, true) : Pct(latest.Close);
            Tag(g, priceLabel, font, new Rectangle(q.Right + 3, Math.Max(q.Top - 4, Math.Min(q.Bottom - 16, currentY - 8)), area.Right - q.Right - 5, 18));

            if (markedUtc.HasValue)
            {
                int i = Array.FindIndex(bars, bar => markedUtc.Value >= bar.StartUtc && markedUtc.Value < bar.EndUtc);
                if (i >= 0)
                {
                    var mark = bars[i];
                    double fraction = (markedUtc.Value - mark.StartUtc).Ticks / (double)Math.Max(1, (mark.EndUtc - mark.StartUtc).Ticks);
                    float x = q.Left + (i + .10f + .8f * (float)fraction) * stride;
                    using (var marker = new Pen(Focus, 1.6f))
                    { marker.DashStyle = DashStyle.Dash; g.DrawLine(marker, x, q.Top + 3, x, q.Bottom - 1); }
                    using (var fill = new SolidBrush(Focus)) g.FillEllipse(fill, x - 3, q.Top + 1, 6, 6);
                }
            }
            Draw(g, KClock.Axis(bars[0].StartUtc, period), font, Muted, q.Left, q.Bottom + 4);
            if (q.Width > 150)
            {
                string last = KClock.Axis(bars[bars.Length - 1].StartUtc, period);
                Draw(g, last, font, Muted, q.Right - (int)g.MeasureString(last, font).Width, q.Bottom + 4);
            }
            if (hoverPoint.HasValue && q.Contains(hoverPoint.Value))
            {
                var cursor = hoverPoint.Value;
                int i = Math.Min(bars.Length - 1, (cursor.X - q.Left) * bars.Length / Math.Max(q.Width, 1));
                float x = q.Left + (i + .5f) * stride;
                using (var dash = new Pen(Muted, .9f))
                {
                    dash.DashStyle = DashStyle.Dash;
                    g.DrawLine(dash, x, q.Top, x, q.Bottom);
                    g.DrawLine(dash, q.Left, cursor.Y, q.Right, cursor.Y);
                }
                Tag(g, KClock.Axis(bars[i].StartUtc, period), font, new Rectangle(
                    Math.Max(q.Left, Math.Min(q.Right - 91, (int)x - 43)), q.Bottom + 2, 91, 19));
            }
        }

        private static void Tag(Graphics g, string label, Font font, Rectangle box)
        {
            using (var fill = new SolidBrush(ActivePanel)) g.FillRectangle(fill, box);
            Fit(g, label, font, Accent, new Rectangle(box.X + 3, box.Y + 1, box.Width - 4, box.Height - 2));
        }

        private static float Y(Rectangle q, double value, double scale)
        { return q.Bottom - (float)(Math.Max(0, Math.Min(scale, value)) * q.Height / scale); }

        public static void Draw(Graphics g, string s, Font f, Color color, int x, int y)
        { using (var b = new SolidBrush(color)) g.DrawString(s, f, b, x, y); }

        private static void Fit(Graphics g, string s, Font f, Color color, Rectangle box)
        {
            if (box.Width <= 0 || box.Height <= 0) return;
            using (var b = new SolidBrush(color))
            using (var fmat = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(s, f, b, box, fmat);
        }
    }

    internal sealed class TerminalChart : System.Windows.Forms.Control
    {
        public Candle[] Bars = new Candle[0];
        public long? Selected;
        public DateTime? MarkedUtc;
        public KPeriod Period;
        private Point? cursor;
        public ChartMetric Metric;
        public event Action<long> Chosen;
        public TerminalChart()
        {
            DoubleBuffered = true; ResizeRedraw = true; BackColor = MarketPaint.Panel;
            AccessibleName = "CPU、内存、磁盘或网络 K 线，可用下方按钮查看相邻峰值";
        }
        protected override void OnPaint(System.Windows.Forms.PaintEventArgs e)
        {
            base.OnPaint(e);
            MarketPaint.Chart(e.Graphics, new Rectangle(8, 3, ClientSize.Width - 16, ClientSize.Height - 6),
                Bars, Selected, Font, MarkedUtc, Metric, Period, cursor);
        }
        public event Action<long?> ChartPointerChanged;
        protected override void OnMouseMove(System.Windows.Forms.MouseEventArgs e)
        {
            base.OnMouseMove(e);
            cursor = e.Location; Invalidate();
            var plot = MarketPaint.Plot(new Rectangle(8, 3, ClientSize.Width - 16, ClientSize.Height - 6), Metric);
            if (ChartPointerChanged == null) return;
            if (Bars.Length == 0 || !plot.Contains(e.Location)) { ChartPointerChanged(null); return; }
            int i = Math.Min(Bars.Length - 1, (e.X - plot.Left) * Bars.Length / Math.Max(1, plot.Width));
            ChartPointerChanged(Bars[i].Slot);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            cursor = null; Invalidate();
            if (ChartPointerChanged != null) ChartPointerChanged(null);
        }

        protected override void OnMouseClick(System.Windows.Forms.MouseEventArgs e)
        {
            base.OnMouseClick(e);
            var plot = MarketPaint.Plot(new Rectangle(8, 3, ClientSize.Width - 16, ClientSize.Height - 6), Metric);
            if (Bars.Length == 0 || !plot.Contains(e.Location) || Chosen == null) return;
            int i = (e.X - plot.Left) * Bars.Length / Math.Max(1, plot.Width);
            if (i >= 0 && i < Bars.Length) Chosen(Bars[i].Slot);
        }
    }
}
