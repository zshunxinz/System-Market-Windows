using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace SystemMarket
{
    internal sealed class TemperatureChart : Control
    {
        private ThermalFrame[] samples = new ThermalFrame[0];
        private DateTime last = DateTime.UtcNow;
        public int Window = 5;
        public TemperatureChart()
        {
            DoubleBuffered = true; ResizeRedraw = true;
            AccessibleName = "真实温度曲线，单位摄氏度；暂停和缺测保留断点";
        }

        public void Adopt(ThermalFrame[] values, DateTime end)
        { samples = values; last = end; Invalidate(); }

        internal static Color ColorOf(ThermalReading sensor, int index)
        {
            if (sensor.IsCpu) return MarketPaint.Focus;
            if (sensor.Kind == ThermalKind.SystemZone) return Appearance.Colors.IsDark ? Color.FromArgb(170, 187, 218) : Color.FromArgb(75, 91, 130);
            return index % 2 == 0 ? MarketPaint.Accent :
                Appearance.Colors.IsDark ? Color.FromArgb(128, 213, 176) : Color.FromArgb(20, 120, 93);
        }

        internal static void Trace(Graphics g, Rectangle bounds, ThermalTrend view, ThermalTrack track, Color color, float stroke)
        {
            using (var pen = new Pen(color, stroke))
            using (var dot = new SolidBrush(color))
            {
                PointF before = PointF.Empty;
                for (int i = 0; i < view.Times.Length; i++)
                {
                    double? sample = track.Values[i];
                    if (!sample.HasValue) continue;
                    float x = bounds.Left + (float)((view.Times[i] - view.Start).TotalSeconds /
                        Math.Max(1, (view.End - view.Start).TotalSeconds) * bounds.Width);
                    float y = bounds.Bottom - (float)((sample.Value - view.Low) / Math.Max(1, view.High - view.Low) * bounds.Height);
                    var p = new PointF(x, y);
                    if (view.Join(track, i - 1, i)) g.DrawLine(pen, before, p);
                    else g.FillEllipse(dot, x - 2f, y - 2f, 4, 4);
                    before = p;
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            var state = g.Save();
            try
            {
                float factor = g.DpiX / 96f;
                g.PageUnit = GraphicsUnit.Pixel; g.ScaleTransform(factor, factor);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var model = new ThermalTrend(samples, last, Window);
                int w = (int)(Width / factor), h = (int)(Height / factor);
                if (w < 258 || h < 101) return;
                int columns = Math.Min(4, Math.Max(1, model.Tracks.Length));
                using (var title = new Font("Microsoft YaHei UI", 13, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var small = new Font("Microsoft YaHei UI", 11, FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    MarketPaint.Draw(g, "温度走势", title, MarketPaint.Bright, 13, 9);
                    MarketPaint.Draw(g, "°C", small, MarketPaint.Muted, w - 28, 11);
                    int legendWidth = (w - 28) / columns;
                    for (int i = 0; i < model.Tracks.Length; i++)
                    {
                        var track = model.Tracks[i];
                        int x = 13 + i * legendWidth;
                        var legend = track.Sensor.Display(track.Sensor.Kind == ThermalKind.SystemZone);
                        if (legend.Length > 17) legend = legend.Substring(0, 16) + "…";
                        MarketPaint.Draw(g, "●  " + legend, small, ColorOf(track.Sensor, i), x, 31);
                    }
                    var plot = new Rectangle(42, 58, w - 58, h - 84);
                    using (var grid = new Pen(MarketPaint.Line))
                        for (int i = 0; i <= 4; i++)
                        {
                            int x = plot.X + i * plot.Width / 4, y = plot.Y + i * plot.Height / 4;
                            g.DrawLine(grid, plot.X, y, plot.Right, y);
                            g.DrawLine(grid, x, plot.Y, x, plot.Bottom);
                            double n = model.High - (model.High - model.Low) * i / 4;
                            MarketPaint.Draw(g, n.ToString("0.#", CultureInfo.InvariantCulture), small, MarketPaint.Muted, 10, y - 7);
                        }
                    if (model.Tracks.Length == 0)
                        MarketPaint.Draw(g, "等待有效样本；不展示设备未报告的温度。", small, MarketPaint.Muted, plot.Left + 14, plot.Top + 12);
                    for (int i = 0; i < model.Tracks.Length; i++)
                        Trace(g, plot, model, model.Tracks[i], ColorOf(model.Tracks[i].Sensor, i), 1.55f);
                    MarketPaint.Draw(g, MarketPaint.Time(model.Start), small, MarketPaint.Muted, plot.X, h - 19);
                    MarketPaint.Draw(g, MarketPaint.Time(model.End), small, MarketPaint.Muted, plot.Right - 49, h - 19);
                }
            }
            finally { g.Restore(state); }
        }
    }
}
