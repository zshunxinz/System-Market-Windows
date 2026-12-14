using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace SystemMarket
{
    internal sealed class AppNetworkForm : Form
    {
        internal static void Show(IWin32Window owner, WatchBook book, int targetId)
        {
            WatchTarget target = book.Targets().FirstOrDefault(x => x.Id == targetId);
            if (target == null) return;
            using (var form = new AppNetworkForm(book, target)) form.ShowDialog(owner);
        }

        private sealed class View
        {
            public int Connections, Pairs, Available, Verified, Targets, Tables, Disabled, MissingIdentity, UdpTables, UdpEndpoints;
            public bool Limited, Permission;
            public double? SendRate, ReceiveRate, SumSend, SumReceive;
        }

        private sealed class Observation
        {
            private readonly object gate = new object();
            private readonly Func<ProcIdentity[]> members;
            private View last;
            private readonly Stopwatch clock = Stopwatch.StartNew();
            public volatile bool Canceled, Finished;

            public Observation(Func<ProcIdentity[]> members)
            {
                this.members = members;
                ThreadPool.QueueUserWorkItem(delegate { Run(); });
            }

            public int Seconds { get { return Math.Min(60, (int)clock.Elapsed.TotalSeconds); } }
            private bool StopRequested() { return Canceled || clock.Elapsed.TotalSeconds >= 60; }
            public View Latest { get { lock (gate) return last; } }

            private void Run()
            {
                var total = new AppTcpTotals();
                try
                {
                    while (!StopRequested())
                    {
                        long began = Stopwatch.GetTimestamp();
                        var data = AppTcpSource.Capture(members(), StopRequested);
                        if (StopRequested()) break;
                        total.Add(data, Stopwatch.GetTimestamp());
                        // UI never receives any address, port, packet or connection key.
                        var view = new View { Connections = data.Connections, Pairs = total.Pairs, Available = data.Counters.Count,
                            Verified = data.Verified, Targets = data.MemberTargets, Tables = data.Tables, Disabled = data.NotEnabled,
                            MissingIdentity = data.NoConnectionIdentity, Limited = data.TableLimited, Permission = data.PermissionLimited,
                            UdpTables = data.UdpTables, UdpEndpoints = data.UdpEndpoints,
                            SendRate = total.SendRate, ReceiveRate = total.ReceiveRate, SumSend = total.TotalSend, SumReceive = total.TotalReceive };
                        lock (gate) last = view;
                        int wait = (int)Math.Max(35, 1000 - 1000d * (Stopwatch.GetTimestamp() - began) / Stopwatch.Frequency);
                        Thread.Sleep(wait);
                    }
                }
                catch
                {
                    // 单次诊断失败不影响行情终端，也不写入可能泄漏私密信息的错误细节。
                    lock (gate) last = new View { Limited = true };
                }
                finally { total.ClearKeys(); Finished = true; }
            }
        }

        private readonly WatchBook book;
        private readonly WatchTarget target;
        private readonly Label description, status, coverage, send, receive, subtotal, clock;
        private readonly Button start, stop;
        private readonly System.Windows.Forms.Timer timer;
        private Observation observation;

        private AppNetworkForm(WatchBook book, WatchTarget target)
        {
            this.book = book; this.target = target;
            Text = "System Market  /  单应用网络观察";
            Icon = MarketIcon.Shared;
            BackColor = MarketPaint.Background; ForeColor = MarketPaint.Bright;
            Font = new Font("Microsoft YaHei UI", 9);
            AutoScaleMode = AutoScaleMode.Dpi; AutoScaleDimensions = new SizeF(96, 96);
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
            MinimizeBox = false; MaximizeBox = false;
            MinimumSize = new Size(550, 420); ClientSize = new Size(650, 388);

            var root = new TableLayoutPanel { ColumnCount = 1, RowCount = 8, Dock = DockStyle.Fill, Padding = new Padding(17), BackColor = MarketPaint.Background };
            foreach (int height in new[] { 39, 30, 76, 33, 33, 36, 53, 42 })
                root.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            var title = LabelOf("NETWORK  /  单应用 60 秒观察", true);
            title.Font = new Font(Font.FontFamily, 13, FontStyle.Bold);
            description = LabelOf("对象：" + target.Name + "  ·  不录制数据包、不保存结果", false);

            var tiles = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 4) };
            tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            send = Metric(tiles, "TCP 发送速率", 0);
            receive = Metric(tiles, "TCP 接收速率", 1);
            subtotal = LabelOf("可测累计：发送 —    接收 —", false);
            coverage = LabelOf("已确认 TCP 连接 —    ·    可连续计数 —", false);
            status = LabelOf("点「开始观察」才读取本机网络计数。", true);
            var notes = LabelOf("计数只覆盖已启用计数的 TCP，含重传。UDP 仅统计端点，不计字节。代理/共享进程与采样间消失的连接不归入。无读数不等于没流量。", false);
            notes.ForeColor = MarketPaint.Muted;
            notes.AutoEllipsis = false;
            var controls = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            start = MakeButton("开始观察（60 秒）", 155, StartObservation);
            stop = MakeButton("停止", 74, StopObservation);
            stop.Enabled = false;
            clock = LabelOf("00 / 60 秒", false); clock.Width = 105; clock.Height = 31; clock.Dock = DockStyle.None;
            controls.Controls.Add(start); controls.Controls.Add(stop); controls.Controls.Add(clock);

            root.Controls.Add(title, 0, 0); root.Controls.Add(description, 0, 1); root.Controls.Add(tiles, 0, 2);
            root.Controls.Add(subtotal, 0, 3); root.Controls.Add(coverage, 0, 4); root.Controls.Add(status, 0, 5);
            root.Controls.Add(notes, 0, 6); root.Controls.Add(controls, 0, 7); Controls.Add(root);
            KeyPreview = true; KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); };
            timer = new System.Windows.Forms.Timer { Interval = 250 };
            timer.Tick += delegate { RefreshReadout(); };
            FormClosed += delegate { if (observation != null) observation.Canceled = true; timer.Dispose(); };
        }

        private void StartObservation()
        {
            if (observation != null && !observation.Finished) return;
            observation = new Observation(delegate { return book.ObservedMembers(target.Id); });
            start.Enabled = false; stop.Enabled = true;
            RefreshReadout(); timer.Start();
        }

        private void StopObservation()
        {
            if (observation == null) return;
            observation.Canceled = true; stop.Enabled = false; RefreshReadout();
        }

        private void RefreshReadout()
        {
            if (observation == null) return;
            bool active = !observation.Canceled && !observation.Finished && observation.Seconds < 60;
            var data = observation.Latest;
            clock.Text = observation.Seconds.ToString("00") + " / 60 秒";
            send.Text = MarketPaint.Rate(active && data != null ? data.SendRate : null);
            receive.Text = MarketPaint.Rate(active && data != null ? data.ReceiveRate : null);
            subtotal.Text = "可测累计：发送 " + Bytes(data == null ? null : data.SumSend) + "    接收 " + Bytes(data == null ? null : data.SumReceive);
            coverage.Text = data == null ? "检查当前应用和连接…" :
                "已确认 TCP 连接 " + (data.Tables > 0 ? data.Connections.ToString() : "—") +
                "  ·  可连续计数 " + data.Pairs + "  ·  UDP 端点 " + (data.UdpTables > 0 ? data.UdpEndpoints.ToString() : "—") +
                "  ·  已核对进程 " + data.Verified + "/" + data.Targets;
            string reason = Explain(data);
            status.Text = active ? reason : (observation.Canceled ? "已停止  ·  " : "观察结束  ·  ") + reason;
            if (observation.Finished)
            {
                timer.Stop(); start.Enabled = true; stop.Enabled = false;
            }
        }

        private static string Explain(View data)
        {
            if (data == null) return "正在建立初始读数。";
            if (data.Targets == 0 && !data.Limited) return "未找到此关注对象的当前进程。";
            if (data.Verified == 0 && !data.Limited) return "无法核对进程身份；未归入任何字节。";
            if (data.Tables == 0) return data.Permission ? "系统拒绝读取计数；没有可用字节。" : "TCP 连接表暂不可读；没有可用字节。";
            if (data.Pairs > 0) return data.Limited || data.Permission || data.Pairs < data.Connections
                ? "目前仅有部分 TCP 连接可测。" : "当前为已核对 TCP 连接的样本，不代表全部网络。";
            if (data.Connections == 0) return data.Limited ? "未得到完整的 TCP 连接数据。" : "本次未看到已确认的 TCP 连接。";
            if (data.Available > 0) return "等待第二次有效读数；不会把历史累计当作本次流量。";
            if (data.Disabled > 0) return "连接存在，但相应 TCP 字节计数未启用。";
            if (data.Permission) return "连接存在，但系统未允许读取相应计数。";
            if (data.MissingIdentity > 0) return "连接存在，但无法确认连接实例；不计算字节。";
            return "连接存在，暂未读到有效字节计数。";
        }

        private static string Bytes(double? value)
        {
            if (!value.HasValue) return "—";
            if (value.Value >= 1073741824d) return (value.Value / 1073741824d).ToString("0.##") + " GiB";
            if (value.Value >= 1048576d) return (value.Value / 1048576d).ToString("0.##") + " MiB";
            if (value.Value >= 1024d) return (value.Value / 1024d).ToString("0.##") + " KiB";
            return value.Value.ToString("0") + " B";
        }

        private Label Metric(TableLayoutPanel parent, string heading, int index)
        {
            var tile = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, Dock = DockStyle.Fill, BackColor = MarketPaint.Panel,
                Margin = new Padding(index == 0 ? 0 : 5, 0, index == 0 ? 5 : 0, 0), Padding = new Padding(10, 4, 10, 4) };
            tile.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
            tile.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            tile.Controls.Add(LabelOf(heading, true), 0, 0);
            var value = LabelOf("—", false);
            value.Font = new Font(Font.FontFamily, 15, FontStyle.Bold);
            tile.Controls.Add(value, 0, 1);
            parent.Controls.Add(tile, index, 0); return value;
        }

        private static Label LabelOf(string text, bool accent)
        {
            return new Label { Text = text, UseMnemonic = false, AutoEllipsis = true, Dock = DockStyle.Fill,
                ForeColor = accent ? MarketPaint.Accent : MarketPaint.Bright, TextAlign = ContentAlignment.MiddleLeft,
                Margin = Padding.Empty };
        }

        private static Button MakeButton(string text, int width, Action cb)
        {
            var b = new Button { Text = text, Width = width, Height = 30, Margin = new Padding(0, 3, 6, 0),
                FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false, BackColor = MarketPaint.Panel, ForeColor = MarketPaint.Bright };
            b.FlatAppearance.BorderColor = MarketPaint.Line;
            b.Click += delegate { cb(); }; return b;
        }
    }
}
