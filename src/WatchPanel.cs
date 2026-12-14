using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace SystemMarket
{
    internal sealed class QuickWatchForm : Form
    {
        private sealed class Candidate
        {
            public readonly ProcIdentity Item;
            private readonly bool detailed;
            public Candidate(ProcIdentity item, bool detailed) { Item = item; this.detailed = detailed; }
            public override string ToString() { return Item.Name + (detailed ? "  ·  PID " + Item.Pid : ""); }
        }
        private sealed class Selection
        {
            public readonly WatchTarget Target;
            public Selection(WatchTarget value) { Target = value; }
            public override string ToString()
            { return MarketPaint.WatchName(Target) + (Target.Kind == WatchKind.Process ? " · PID " + Target.Pid : ""); }
        }

        private readonly WatchBook book;
        private readonly Func<bool, string> desktopChanged;
        private readonly Panel overview, tracking;
        private readonly Label status, coverage, replayText;
        private readonly Button overviewMode, trackMode, pin, follow, remove, memoryMode, returnLive, viewSegment, networkObservation;
        private readonly FavoriteTile[] favorites = new FavoriteTile[3];
        private readonly TableLayoutPanel board, trackedTiles;
        private readonly Label cpuValue, ramValue, sampleMode;
        private int visibleFavorites = -1;
        private readonly TextBox filter;
        private readonly CheckBox detailed;
        private readonly ComboBox candidates, selections;
        private readonly DarkList list;
        private readonly WatchChart chart;
        private readonly RecentCpuChart replay;
        private StableRankFrame paintedRank, latestRank;
        private ProcIdentity[] candidatesFrom;
        private int[] installed = new int[0];
        private readonly int[] favoriteIds = new int[3];
        private bool trackingMode, closing;
        private int memoryChoice;
        private long paintedWatchTick = -1;
        private int chartId, checkedWindowWatchId;
        private long checkedWindowAt;
        private string windowState;
        private ProcIdentity preview;
        private ProcessPoint previewCpu;

        public QuickWatchForm(WatchBook book, Action openTerminal, Func<bool, string> desktopChanged)
        {
            this.book = book;
            this.desktopChanged = desktopChanged;
            Text = "System Market  /  资源速览";
            Icon = MarketIcon.Shared;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(584, 539);
            ClientSize = new Size(700, 552);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 9);

            var root = Grid(1, 3); root.Padding = new Padding(16);
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var brand = LabelOf("SYSTEM MARKET  /  资源速览", true);
            brand.Font = new Font("Microsoft YaHei UI", 13, FontStyle.Bold);
            root.Controls.Add(brand, 0, 0);
            var navbar = Row();
            overviewMode = ButtonOf("系统速览", delegate { SetMode(false); }, 92);
            trackMode = ButtonOf("关注应用", delegate { preview = null; SetMode(true); }, 96);
            navbar.Controls.Add(overviewMode); navbar.Controls.Add(trackMode);
            navbar.Controls.Add(ButtonOf("完整终端", openTerminal, 96));
            root.Controls.Add(navbar, 0, 1);
            var page = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            overview = new Panel { Dock = DockStyle.Fill };
            tracking = new Panel { Dock = DockStyle.Fill, Visible = false };

            board = Grid(1, 5);
            board.RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
            board.RowStyles.Add(new RowStyle(SizeType.Absolute, 144));
            board.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            board.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            board.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            var summary = Grid(3, 1);
            summary.Margin = new Padding(0, 2, 0, 6);
            summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37));
            summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37));
            summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26));
            cpuValue = SummaryValue("CPU   —", "整机 CPU");
            ramValue = SummaryValue("内存   —", "物理内存");
            sampleMode = LabelOf("等待采样", false);
            sampleMode.Tag = "muted";
            sampleMode.TextAlign = ContentAlignment.MiddleRight;
            summary.Controls.Add(cpuValue, 0, 0);
            summary.Controls.Add(ramValue, 1, 0);
            summary.Controls.Add(sampleMode, 2, 0);
            var tiles = Grid(2, 1); tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 57)); tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43));
            var ranked = Grid(1, 2); ranked.Margin = new Padding(0, 0, 8, 0);
            ranked.RowStyles.Add(new RowStyle(SizeType.Absolute, 25)); ranked.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            ranked.Controls.Add(LabelOf("CPU 排行 · 近 5 秒", true), 0, 0);
            list = new DarkList { Dock = DockStyle.Fill, View = View.Details, BorderStyle = BorderStyle.None,
                HeaderStyle = ColumnHeaderStyle.Nonclickable, FullRowSelect = true, MultiSelect = false, Margin = Padding.Empty,
                AccessibleName = "CPU 排行，选择行查看进程" };
            list.Columns.Add("进程", 179); list.Columns.Add("CPU", 72, HorizontalAlignment.Right);
            list.MouseUp += delegate(object o, MouseEventArgs e)
            {
                var item = list.GetItemAt(e.X, e.Y);
                if (e.Button == MouseButtons.Left && item != null) InspectRank(item.Tag as ProcessPoint);
            };
            list.KeyDown += delegate(object o, KeyEventArgs e)
            { if (e.KeyCode == Keys.Enter && list.SelectedItems.Count > 0) { InspectRank(list.SelectedItems[0].Tag as ProcessPoint); e.SuppressKeyPress = true; } };
            ranked.Controls.Add(list, 0, 1);
            tiles.Controls.Add(ranked, 0, 0);
            trackedTiles = Grid(1, 4);
            trackedTiles.Margin = new Padding(6, 0, 0, 0);
            var favoriteHead = Grid(2, 1);
            favoriteHead.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            favoriteHead.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            favoriteHead.Controls.Add(LabelOf("关注应用", true), 0, 0);
            var search = new LinkLabelWrapper("查找应用", delegate { preview = null; SetMode(true); filter.Focus(); });
            favoriteHead.Controls.Add(search, 1, 0);
            trackedTiles.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
            trackedTiles.Controls.Add(favoriteHead, 0, 0);
            for (int i = 0; i < favorites.Length; i++)
            {
                trackedTiles.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                int slot = i;
                favorites[i] = new FavoriteTile(delegate { OpenFavorite(favoriteIds[slot]); });
                trackedTiles.Controls.Add(favorites[i], 0, i + 1);
            }
            tiles.Controls.Add(trackedTiles, 1, 0);

            var replayTools = Grid(2, 1); replayTools.Margin = new Padding(0, 4, 0, 0);
            replayTools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            replayTools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            replayTools.Controls.Add(LabelOf("CPU 趋势 · 最近 5 分钟", true), 0, 0);
            var replayActions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false,
                Margin = Padding.Empty, FlowDirection = FlowDirection.RightToLeft };
            replayTools.Controls.Add(replayActions, 1, 0);
            returnLive = ButtonOf("回到实时", delegate { replay.Clear(); }, 108);
            replayActions.Controls.Add(ButtonOf("近 5 分钟最高", delegate { if (!replay.PinHighest()) replayText.Text = "还没有有效 CPU 样本。"; }, 114));
            replayActions.Controls.Add(returnLive);
            replay = new RecentCpuChart { Dock = DockStyle.Fill, Margin = Padding.Empty };
            replayText = LabelOf("CPU · 最近 5 分钟", false);
            replayText.UseMnemonic = false;
            replay.SampleSelectionChanged += ReplayChanged;
            board.Controls.Add(summary, 0, 0); board.Controls.Add(tiles, 0, 1);
            board.Controls.Add(replayTools, 0, 2); board.Controls.Add(replay, 0, 3); board.Controls.Add(replayText, 0, 4);
            overview.Controls.Add(board);

            var tracked = Grid(1, 6);
            tracked.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            tracked.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
            tracked.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            tracked.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            tracked.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            tracked.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
            var picker = Row();
            picker.Controls.Add(new Label { Text = "查找", Width = 38, Height = 30, TextAlign = ContentAlignment.MiddleLeft });
            filter = new TextBox { Width = 125, Margin = new Padding(0, 7, 6, 0), AccessibleName = "按应用名称或 PID 查找" };
            filter.TextChanged += delegate { RebuildCandidates(true); };
            filter.KeyDown += delegate(object o, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { PreviewCandidate(); e.SuppressKeyPress = true; } };
            candidates = Combo(250, "选择一个可读取应用");
            candidates.SelectionChangeCommitted += delegate { PreviewCandidate(); };
            candidates.DropDownClosed += delegate { RebuildCandidates(false); };
            detailed = new CheckBox { Text = "按进程查找", AutoSize = true, Margin = new Padding(2, 7, 0, 0) };
            detailed.CheckedChanged += delegate { RebuildCandidates(true); };
            picker.Controls.Add(filter); picker.Controls.Add(candidates); picker.Controls.Add(detailed);

            var add = Row();
            follow = ButtonOf("☆ 关注应用", delegate { AddPreview(true); }, 108);
            add.Controls.Add(ButtonOf("查看选中项", PreviewCandidate, 100)); add.Controls.Add(follow);
            var justPid = ButtonOf("仅关注 PID", delegate { AddPreview(false); }, 108);
            justPid.Visible = false;
            detailed.CheckedChanged += delegate { justPid.Visible = detailed.Checked; };
            add.Controls.Add(justPid);
            var tools = Row();
            selections = Combo(181, "已关注的应用列表");
            selections.SelectionChangeCommitted += delegate { preview = null; RefreshDetail(true); };
            tools.Controls.Add(selections);
            pin = ButtonOf("钉到桌面", TogglePin, 100); tools.Controls.Add(pin);
            memoryMode = ButtonOf("内存：自动", delegate { memoryChoice = (memoryChoice + 1) % 3; RefreshDetail(true); }, 111);
            tools.Controls.Add(memoryMode);
            remove = ButtonOf("取消关注", RemoveSelected, 92); tools.Controls.Add(remove);
            coverage = LabelOf("请选择一个应用。", false);
            chart = new WatchChart { Dock = DockStyle.Fill, Margin = Padding.Empty };
            chart.SegmentChosen += delegate(WatchDetail selected, long from, long to) { OpenSegment(selected, from, to); };
            status = LabelOf("拖选曲线查看这段，或点查看这段。", false);
            var detailsBar = Grid(2, 1);
            detailsBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            detailsBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var extras = Row(); extras.AutoSize = true; extras.Dock = DockStyle.None;
            viewSegment = ButtonOf("查看这段", delegate { OpenSegment(null, 0, 0); }, 91);
            networkObservation = ButtonOf("网络观察", delegate
            {
                int target = SelectedId;
                if (target > 0) AppNetworkForm.Show(this, book, target);
            }, 91);
            extras.Controls.Add(viewSegment); extras.Controls.Add(networkObservation);
            detailsBar.Controls.Add(extras, 0, 0); detailsBar.Controls.Add(status, 1, 0);
            tracked.RowStyles[5].Height = 42;
            tracked.Controls.Add(picker, 0, 0); tracked.Controls.Add(add, 0, 1);
            tracked.Controls.Add(tools, 0, 2); tracked.Controls.Add(coverage, 0, 3);
            tracked.Controls.Add(chart, 0, 4); tracked.Controls.Add(detailsBar, 0, 5);
            tracking.Controls.Add(tracked);
            page.Controls.Add(overview); page.Controls.Add(tracking); root.Controls.Add(page, 0, 2);
            Controls.Add(root);
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            { if (!closing && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
            KeyPreview = true;
            KeyDown += delegate(object o, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Escape || candidates.DroppedDown || selections.DroppedDown) return;
                if (!trackingMode && replay.IsPinned) replay.Clear(); else Hide();
                e.Handled = true; e.SuppressKeyPress = true;
            };
            ApplyAppearance();
            ReplayChanged();
        }

        public void Open(bool tracked)
        {
            SetMode(tracked);
            if (!Visible)
            {
                var cursor = Cursor.Position;
                Rectangle area = Screen.FromPoint(cursor).WorkingArea;
                StartPosition = FormStartPosition.Manual;
                Location = new Point(Math.Max(area.Left, Math.Min(cursor.X - Width + 30, area.Right - Width)),
                    Math.Max(area.Top, Math.Min(cursor.Y - Height - 12, area.Bottom - Height)));
                Show();
            }
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        public void UpdatePinState() { RefreshDetail(true); if (Visible && !trackingMode) RefreshFavorites(); }

        public void Exit() { closing = true; Close(); Dispose(); }

        private void SetMode(bool track)
        {
            trackingMode = track;
            overview.Visible = !track; tracking.Visible = track;
            (track ? tracking : overview).BringToFront();
            overviewMode.BackColor = track ? MarketPaint.Panel : MarketPaint.ActivePanel;
            trackMode.BackColor = track ? MarketPaint.ActivePanel : MarketPaint.Panel;
            if (track) { RebuildCandidates(true); SyncTargets(0); RefreshDetail(true); }
        }

        public void RefreshPeek(StableRankFrame rank, Snapshot[] samples, bool quiet)
        {
            if (!Visible) return;
            latestRank = rank;
            if (trackingMode)
            {
                RebuildCandidates(false); SyncTargets(0); RefreshDetail(false); return;
            }
            var now = samples.LastOrDefault();
            cpuValue.Text = "CPU   " + MarketPaint.Pct(now == null ? null : now.Cpu);
            ramValue.Text = "内存   " + MarketPaint.Pct(now == null ? null : now.Value(ChartMetric.Memory));
            sampleMode.Text = now == null ? "等待采样" : quiet ? "省电采样" : "实时采样";
            // 在可点击区域内锁住榜单，避免鼠标移向一行时被下一次排序换走。
            bool holdRank = list.ClientRectangle.Contains(list.PointToClient(Cursor.Position)) || (list.Focused && list.SelectedItems.Count > 0);
            if (paintedRank != rank && (!holdRank || paintedRank == null))
            {
                paintedRank = rank;
                list.BeginUpdate();
                try
                {
                    list.Items.Clear();
                    if (rank != null)
                        foreach (var p in rank.Rows)
                        {
                            var item = new ListViewItem(p.Name) { ForeColor = MarketPaint.Bright, Tag = p };
                            item.SubItems.Add(MarketPaint.Pct(p.Percent)); list.Items.Add(item);
                        }
                }
                finally { list.EndUpdate(); }
            }
            replay.Set(samples);
            RefreshFavorites();
        }

        private void RefreshFavorites()
        {
            var names = book.Targets();
            int used = Math.Max(1, names.Length);
            if (visibleFavorites != used)
            {
                visibleFavorites = used;
                // 已缩放的首行高度作为 DPI 基准；一个关注项时把空间还给右卡和下方曲线。
                float dpi = trackedTiles.RowStyles[0].Height / 27f;
                board.RowStyles[1].Height = Math.Max(141, 27 + 52 * used) * dpi;
                for (int i = 0; i < favorites.Length; i++) trackedTiles.RowStyles[i + 1].Height = i < used ? 100 : 0;
            }
            for (int i = 0; i < favorites.Length; i++)
            {
                var tile = favorites[i];
                tile.Visible = i < used;
                if (i >= names.Length)
                {
                    favoriteIds[i] = 0;
                    if (i == 0) tile.Set("尚未关注应用", "查找并关注一个正在运行的应用", "", false);
                    continue;
                }
                var target = names[i];
                favoriteIds[i] = target.Id;
                var sample = book.Latest(target.Id);
                bool pinned = book.DesktopId == target.Id;
                string cpu = sample != null && sample.Members > 0 ? "CPU " + MarketPaint.Pct(sample.Cpu) : MarketPaint.WatchState(sample);
                bool resident = sample != null && sample.PrivateResident.HasValue;
                string memory = sample == null || sample.Members == 0 ? "" :
                    (resident ? "驻留 " : sample.PrivateCommit.HasValue ? "提交 " : "内存 ") +
                    WatchChart.Bytes(sample.PrivateResident ?? sample.PrivateCommit);
                tile.Set(MarketPaint.WatchName(target), cpu, memory, pinned);
            }
        }

        private void OpenFavorite(int id)
        {
            preview = null; previewCpu = null;
            SetMode(true);
            SyncTargets(id); RefreshDetail(true);
            if (id == 0) filter.Focus();
        }

        private void InspectRank(ProcessPoint point)
        {
            if (point == null) return;
            var process = book.Catalogue().FirstOrDefault(p => p.Key.Equals(new ProcKey(point)));
            if (process == null)
            { replayText.Text = "该进程已退出或不在当前会话，不能新增关注。"; return; }
            Preview(process, point);
        }

        private void PreviewCandidate()
        {
            var item = candidates.SelectedItem as Candidate;
            if (item == null) { status.Text = "先选一个正在运行的应用。"; return; }
            var point = latestRank == null ? null : latestRank.Rows.FirstOrDefault(p => item.Item.Key.Equals(new ProcKey(p)));
            Preview(item.Item, point);
        }

        private void Preview(ProcIdentity process, ProcessPoint point)
        {
            int id = book.Find(process, true);
            if (id == 0) id = book.Find(process, false);
            if (id != 0) { OpenFavorite(id); return; }
            preview = process; previewCpu = point;
            SetMode(true);
            if (selections.SelectedIndex != -1) selections.SelectedIndex = -1;
            status.Text = "点 ☆ 关注后开始记录；关注前不会补历史。";
            RefreshDetail(true);
        }

        private void RebuildCandidates(bool force)
        {
            var fresh = book.Catalogue();
            if (candidates.DroppedDown) return;
            if (!force && Object.ReferenceEquals(fresh, candidatesFrom)) return;
            var old = candidates.SelectedItem as Candidate;
            string q = filter.Text.Trim();
            var ordered = fresh.Where(p => q.Length == 0 || p.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                p.Pid.ToString().IndexOf(q, StringComparison.Ordinal) >= 0)
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Pid);
            var filtered = (detailed.Checked ? (System.Collections.Generic.IEnumerable<ProcIdentity>)ordered :
                ordered.GroupBy(p => p.AppId.Length > 0 ? "a:" + p.AppId : p.Path.Length > 0 ? "f:" + p.Path : "p:" + p.Pid,
                    StringComparer.OrdinalIgnoreCase).Select(group => group.First())).Take(320).ToArray();
            bool identical = !force && candidates.Items.Count == filtered.Length && filtered.Select((p, i) =>
                ((Candidate)candidates.Items[i]).Item.Key.Equals(p.Key)).All(x => x);
            candidatesFrom = fresh;
            if (identical) return;
            candidates.BeginUpdate();
            try
            {
                candidates.Items.Clear(); int selected = -1;
                for (int i = 0; i < filtered.Length; i++)
                {
                    candidates.Items.Add(new Candidate(filtered[i], detailed.Checked));
                    if (old != null && filtered[i].Key.Equals(old.Item.Key)) selected = i;
                }
                if (filtered.Length > 0) candidates.SelectedIndex = selected < 0 ? 0 : selected;
            }
            finally { candidates.EndUpdate(); }
        }

        private void AddPreview(bool wholeApp)
        {
            var candidate = candidates.SelectedItem as Candidate;
            var picked = preview ?? (candidate == null ? null : candidate.Item);
            if (picked == null) { status.Text = "没有可关注的应用。"; return; }
            var current = book.Catalogue().FirstOrDefault(p => p.Key.Equals(picked.Key));
            if (current == null) { status.Text = "该进程已结束，请重新查找。"; return; }
            int prior = book.Find(current, wholeApp);
            int id = book.Add(current, wholeApp);
            if (id == 0) { status.Text = "已关注 3 项，先取消一项再添加。"; return; }
            preview = null; previewCpu = null;
            SyncTargets(id);
            status.Text = prior != 0 ? "已关注。" : "已关注，等待新样本。";
            RefreshDetail(true);
        }

        private void RemoveSelected()
        {
            int id = SelectedId;
            if (id == 0) return;
            bool pinned = book.DesktopId == id;
            book.Remove(id); SyncTargets(0); RefreshDetail(true);
            if (pinned) desktopChanged(false);
            status.Text = pinned ? "已取消关注并从桌面移除。" : "已取消关注。";
        }

        private void TogglePin()
        {
            int id = SelectedId;
            if (id == 0) return;
            bool turnOn = book.DesktopId != id;
            bool replace = turnOn && book.DesktopId != 0;
            if (!book.SetDesktop(turnOn ? id : 0)) return;
            string unavailable = desktopChanged(turnOn); RefreshDetail(true);
            status.Text = unavailable ?? (turnOn ? (replace ? "已替换原桌面趋势卡。" : "已钉到桌面，可在此取消。") : "已从桌面移除，仍保持关注。");
        }

        private void SyncTargets(int forceId)
        {
            var all = book.Targets();
            var ids = all.Select(t => t.Id).ToArray();
            if (forceId <= 0 && ids.SequenceEqual(installed) &&
                (all.Length == 0 || preview != null || selections.SelectedIndex >= 0 || selections.DroppedDown)) return;
            int selected = forceId > 0 ? forceId : SelectedId;
            selections.BeginUpdate();
            try
            {
                selections.Items.Clear();
                foreach (var t in all) selections.Items.Add(new Selection(t));
                int index = Array.IndexOf(ids, selected);
                if (all.Length > 0 && preview == null) selections.SelectedIndex = index < 0 ? 0 : index;
                installed = ids;
            }
            finally { selections.EndUpdate(); }
        }

        private int SelectedId
        { get { var item = selections.SelectedItem as Selection; return preview == null && item != null ? item.Target.Id : 0; } }

        private void RefreshDetail(bool force)
        {
            int id = SelectedId; var point = book.Latest(id);
            long tick = point == null ? -1 : point.Tick;
            if (!force && id == chartId && tick == paintedWatchTick) return;
            chartId = id; paintedWatchTick = tick;
            WatchDetail detail = book.View(id);
            memoryMode.Text = memoryChoice == 0 ? "内存：自动" : memoryChoice == 1 ? "内存：驻留" : "内存：提交";
            memoryMode.Enabled = pin.Enabled = remove.Enabled = detail != null;
            viewSegment.Enabled = detail != null && detail.History.Length >= 2;
            networkObservation.Enabled = detail != null;
            pin.Text = id > 0 && book.DesktopId == id ? "取消桌面展示" : "钉到桌面";
            pin.BackColor = id > 0 && book.DesktopId == id ? MarketPaint.ActivePanel : MarketPaint.Panel;
            coverage.Text = detail != null ? RuntimeHint(detail.Target, point) : preview != null ?
                preview.Name + (previewCpu == null ? "" : "  ·  近 5 秒 CPU " + MarketPaint.Pct(previewCpu.Percent)) :
                "可查找任意当前应用，不必等它进榜。";
            MemoryChoiceToChart(detail);
        }

        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute", ExactSpelling = true)]
        private static extern int GetCloaked(IntPtr hwnd, int attribute, out int value, int size);

        private string RuntimeHint(WatchTarget target, AppSample sample)
        {
            if (sample == null) return "等待首个样本  ·  " + target.Scope;
            if (sample.Members == 0)
            {
                checkedWindowWatchId = 0;
                return "未观测到可归属进程  ·  " + target.Scope;
            }
            long now = Stopwatch.GetTimestamp();
            if (checkedWindowWatchId != target.Id || now - checkedWindowAt >= Stopwatch.Frequency * 3)
            {
                checkedWindowWatchId = target.Id; checkedWindowAt = now;
                // 只在查看详情时检查根进程的可见顶层窗口。不读取标题；无窗口不能证明应用已退出。
                var ids = book.Catalogue().Where(target.MatchesRoot).GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First().Start);
                bool seen = false, minimized = false;
                if (ids.Count > 0) Native.EnumWindows(delegate(IntPtr hwnd, IntPtr ignored)
                {
                    if (!Native.IsWindowVisible(hwnd)) return true;
                    uint pid;
                    long began, ignoredExit, ignoredKernel, ignoredUser, expected;
                    if (Native.GetWindowThreadProcessId(hwnd, out pid) == 0 || !ids.TryGetValue(unchecked((int)pid), out expected)) return true;
                    IntPtr handle = Native.OpenProcess(0x1000, false, unchecked((int)pid));
                    if (handle == IntPtr.Zero) return true;
                    try
                    {
                        if (!Native.GetProcessTimes(handle, out began, out ignoredExit, out ignoredKernel, out ignoredUser) || began != expected) return true;
                    }
                    finally { Native.CloseHandle(handle); }
                    try { int hidden; if (GetCloaked(hwnd, 14, out hidden, sizeof(int)) == 0 && hidden != 0) return true; }
                    catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
                    if (Native.IsIconic(hwnd)) { minimized = true; return true; }
                    seen = true; return false;
                }, IntPtr.Zero);
                windowState = seen ? "有可见窗口" : minimized ? "窗口已最小化" : "未见可确认窗口";
            }
            return sample.Members + " 个进程  ·  " + windowState + "  ·  CPU " + sample.CpuMeasured +
                "/" + sample.Members + "  ·  驻留 " + sample.ResidentMeasured + "/" + sample.Members;
        }

        private WatchMemoryMetric? SelectedMemory
        { get { return memoryChoice == 0 ? (WatchMemoryMetric?)null : memoryChoice == 1 ? WatchMemoryMetric.Resident : WatchMemoryMetric.Commit; } }

        private void MemoryChoiceToChart(WatchDetail detail) { chart.Set(detail, SelectedMemory); }

        private void OpenSegment(WatchDetail selected, long from, long to)
        {
            var detail = selected ?? book.View(SelectedId);
            if (detail == null || detail.History.Length < 2)
            { status.Text = "样本不足，稍候再试。"; return; }
            int id = detail.Target.Id;
            if (to <= from) { to = detail.Last.Tick; from = to - 60 * System.Diagnostics.Stopwatch.Frequency; }
            using (var dialog = new WatchSegmentForm(detail, delegate { return book.View(id); }, SelectedMemory, from, to))
                dialog.ShowDialog(this);
        }

        private void ReplayChanged()
        {
            var point = replay.Current;
            returnLive.Visible = replay.IsPinned;
            if (point == null)
            {
                replayText.Text = replay.IsHovering ? "该时段没有有效 CPU 样本。" : "最近 5 分钟 · 悬停看高点，点击固定。";
                return;
            }
            string top = String.Join("  ·  ", point.Top.Take(3).Select(p => p.Name + " " + MarketPaint.Pct(p.Percent)));
            long? mem = point.Memory == null ? (long?)null : (long)(point.Memory.TotalBytes - point.Memory.UsedBytes);
            replayText.Text = (replay.IsPinned ? "回看  " : "预览  ") + MarketPaint.Time(point.Utc) +
                "  ·  CPU " + MarketPaint.Pct(point.Cpu) + "  ·  可用内存 " + WatchChart.Bytes(mem) +
                "  ·  磁盘 " + MarketPaint.Directional(point.Disk, false) + "\r\n" +
                (top.Length == 0 ? "无可归因进程" : top);
        }

        protected override void OnHandleCreated(EventArgs e)
        { base.OnHandleCreated(e); SetCaptionPalette(); }

        private void SetCaptionPalette()
        {
            if (!IsHandleCreated || SystemInformation.HighContrast) return;
            int dark = Appearance.Colors.IsDark ? 1 : 0;
            try { Native.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        public void ApplyAppearance()
        {
            Style(this); SetCaptionPalette(); SetMode(trackingMode); paintedRank = null; Invalidate(true);
        }

        private static void Style(Control c)
        {
            c.BackColor = Equals(c.Tag, "summary") || c is Button || c is ComboBox || c is TextBox || c is WatchChart || c is RecentCpuChart || c is ListView
                ? MarketPaint.Panel : MarketPaint.Background;
            c.ForeColor = Equals(c.Tag, "accent") ? MarketPaint.Accent :
                Equals(c.Tag, "muted") ? MarketPaint.Muted : MarketPaint.Bright;
            var b = c as Button;
            if (b != null)
            { b.FlatAppearance.BorderColor = MarketPaint.Line; b.FlatAppearance.MouseOverBackColor = Appearance.Colors.Hover; }
            foreach (Control child in c.Controls) Style(child);
        }
        private static TableLayoutPanel Grid(int cols, int rows)
        { return new TableLayoutPanel { ColumnCount = cols, RowCount = rows, Dock = DockStyle.Fill, Margin = Padding.Empty }; }
        private static FlowLayoutPanel Row()
        { return new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty }; }
        private static Label LabelOf(string text, bool accent)
        { return new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Text = text, UseMnemonic = false,
            AutoEllipsis = true, Tag = accent ? "accent" : "text" }; }
        private static Label SummaryValue(string text, string name)
        {
            var label = LabelOf(text, false);
            label.Tag = "summary"; label.AccessibleName = name;
            label.Font = new Font("Microsoft YaHei UI", 10, FontStyle.Bold);
            label.Padding = new Padding(10, 0, 0, 0);
            label.Margin = new Padding(0, 0, 6, 0);
            return label;
        }

        // 保留原生 Button 的焦点、辅助功能和键盘事件，自己排版两行而非把数据塞进 Text。
        private sealed class FavoriteTile : Button
        {
            private string title = "", cpu = "", memory = "";
            private bool pinned, hovered;
            public FavoriteTile(Action action)
            {
                Dock = DockStyle.Fill; Margin = new Padding(0, 0, 0, 5);
                FlatStyle = FlatStyle.Flat; UseVisualStyleBackColor = false;
                Click += delegate { action(); };
                MouseEnter += delegate { hovered = true; Invalidate(); };
                MouseLeave += delegate { hovered = false; Invalidate(); };
                GotFocus += delegate { Invalidate(); }; LostFocus += delegate { Invalidate(); };
            }
            public void Set(string name, string metric, string bytes, bool onDesktop)
            {
                if (title == name && cpu == metric && memory == bytes && pinned == onDesktop) return;
                title = name; cpu = metric; memory = bytes; pinned = onDesktop;
                AccessibleName = title + "，" + cpu + (memory.Length > 0 ? "，" + memory : "") + (pinned ? "，已钉到桌面" : "");
                Invalidate();
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                using (var fill = new SolidBrush(hovered ? Appearance.Colors.Hover : pinned ? MarketPaint.ActivePanel : MarketPaint.Panel))
                    g.FillRectangle(fill, ClientRectangle);
                if (Width < 25 || Height < 25) return;
                using (var border = new Pen(Focused ? MarketPaint.Accent : MarketPaint.Line))
                    g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
                int pad = Math.Max(8, (int)(10 * g.DpiX / 96f)), w = Width - 2 * pad;
                int line = TextRenderer.MeasureText("Ag", Font).Height, y = Math.Max(2, (Height - line * 2) / 2);
                var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
                using (var bold = new Font(Font, FontStyle.Bold))
                    TextRenderer.DrawText(g, title, bold, new Rectangle(pad, y, Math.Max(2, w - pad - pad), line), MarketPaint.Bright, flags);
                TextRenderer.DrawText(g, pinned ? "◆" : "›", Font, new Rectangle(Width - 3 * pad, y, 2 * pad, line),
                    MarketPaint.Accent, flags | TextFormatFlags.Right);
                int memWidth = memory.Length == 0 ? 0 : Math.Min(w * 3 / 5, TextRenderer.MeasureText(memory, Font).Width + 6);
                TextRenderer.DrawText(g, cpu, Font, new Rectangle(pad, y + line, Math.Max(2, w - memWidth), line), MarketPaint.Muted, flags);
                if (memWidth > 0)
                    TextRenderer.DrawText(g, memory, Font, new Rectangle(pad + w - memWidth, y + line, memWidth, line),
                        MarketPaint.Muted, flags | TextFormatFlags.Right);
            }
        }

        private static Button ButtonOf(string text, Action a, int width)
        {
            var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, Width = width, Height = 30, UseMnemonic = false,
                Margin = new Padding(0, 4, 6, 4), UseVisualStyleBackColor = false };
            b.Click += delegate { a(); };
            return b;
        }
        private sealed class LinkLabelWrapper : Button
        {
            public LinkLabelWrapper(string text, Action a)
            {
                Text = text; FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; Tag = "accent";
                Height = 25; Width = 75; Margin = Padding.Empty; TextAlign = ContentAlignment.MiddleRight;
                Click += delegate { a(); };
            }
        }
        private static ComboBox Combo(int width, string label)
        {
            var c = new ComboBox { Width = width, DropDownStyle = ComboBoxStyle.DropDownList, DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = 20, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 6, 6, 0), AccessibleName = label };
            c.DrawItem += delegate(object sender, DrawItemEventArgs e)
            {
                var color = (e.State & DrawItemState.Selected) == DrawItemState.Selected ? MarketPaint.ActivePanel : MarketPaint.Panel;
                using (var fill = new SolidBrush(color)) e.Graphics.FillRectangle(fill, e.Bounds);
                if (e.Index >= 0)
                    TextRenderer.DrawText(e.Graphics, c.Items[e.Index].ToString(), c.Font, e.Bounds,
                        MarketPaint.Bright, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            };
            return c;
        }
    }

    internal sealed class WatchChart : Control
    {
        private WatchDetail detail, frozen;
        private WatchMemoryMetric? metric;
        private double? cursor;
        private float scale = 1f;
        private bool selecting;
        private int activeSide;
        private double selectionStart, selectionPoint;
        public event Action<WatchDetail, long, long> SegmentChosen;
        public WatchChart()
        { DoubleBuffered = true; ResizeRedraw = true; AccessibleName = "关注应用的 CPU 和内存近五分钟独立曲线，拖动可查看这段"; }
        internal static string Bytes(long? n)
        {
            if (!n.HasValue) return "—";
            return n.Value >= 1073741824L ? (n.Value / 1073741824d).ToString("0.00", CultureInfo.InvariantCulture) + " GiB" :
                (n.Value / 1048576d).ToString("0.0", CultureInfo.InvariantCulture) + " MiB";
        }
        public void Set(WatchDetail view, WatchMemoryMetric? mode)
        {
            if (view == null || detail == null || view.Target.Id != detail.Target.Id || mode != metric)
            { frozen = null; cursor = null; }
            detail = view; metric = mode; Invalidate();
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (selecting)
            {
                selectionPoint = DragFraction(e.X);
                Invalidate();
                return;
            }
            float w = Width / scale - 3, x = e.X / scale;
            float col = (w - 38) / 2, a = 16, b = a + col + 12;
            float xLeft = x >= b ? b : a;
            if (detail == null || e.Y / scale < 89 || e.Y / scale > Height / scale - 24 || x < xLeft || x >= xLeft + col - 3)
            { ResetPreview(); return; }
            double next = (x - xLeft) / Math.Max(1, col - 3);
            if (cursor.HasValue && Math.Abs(cursor.Value - next) < .002) return;
            if (frozen == null) frozen = detail;
            cursor = next; Invalidate();
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || detail == null || detail.History.Length < 2) return;
            float x = e.X / scale, w = Width / scale - 3, col = (w - 38) / 2;
            float a = 16, b = a + col + 12;
            if (e.Y / scale < 89 || e.Y / scale > Height / scale - 24) return;
            activeSide = x >= b ? 1 : 0;
            float start = activeSide == 0 ? a : b;
            if (x < start || x > start + col - 3) return;
            frozen = frozen ?? detail; cursor = null;
            selecting = true; selectionStart = selectionPoint = DragFraction(e.X); Capture = true;
            Invalidate();
        }
        private double DragFraction(int x)
        {
            float col = (Width / scale - 41) / 2;
            float start = activeSide == 0 ? 16 : 16 + col + 12;
            return Math.Max(0, Math.Min(1, (x / scale - start) / Math.Max(1, col - 3)));
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!selecting) return;
            var selected = frozen;
            selectionPoint = DragFraction(e.X); selecting = false; Capture = false; frozen = null;
            Invalidate();
            if (selected == null || selected.Last == null || SegmentChosen == null || Math.Abs(selectionStart - selectionPoint) < .012) return;
            long span = WatchTrend.Seconds * System.Diagnostics.Stopwatch.Frequency;
            long min = selected.Last.Tick - span;
            long from = min + (long)(span * Math.Min(selectionStart, selectionPoint));
            long to = min + (long)(span * Math.Max(selectionStart, selectionPoint));
            if (to > Math.Max(from, selected.History[0].Tick)) SegmentChosen(selected, from, to);
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && selecting) { selecting = false; frozen = null; Invalidate(); }
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (!selecting) ResetPreview(); }
        private void ResetPreview()
        { if (cursor.HasValue) { cursor = null; frozen = null; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PageUnit = GraphicsUnit.Pixel;
            var state = g.Save();
            try
            {
                scale = g.DpiX / 96F;
                g.ScaleTransform(scale, scale);
                MarketPaint.WatchCard(g, new Rectangle(1, 1, (int)(Width / scale) - 3, (int)(Height / scale) - 3),
                    frozen ?? detail, metric, false, false, cursor);
                if (selecting)
                {
                    float chartWidth = Math.Max(1, ((Width / scale - 41) / 2) - 3);
                    float lo = (float)Math.Min(selectionStart, selectionPoint) * chartWidth;
                    float hi = (float)Math.Max(selectionStart, selectionPoint) * chartWidth;
                    using (var highlight = new SolidBrush(Color.FromArgb(44, MarketPaint.Accent)))
                    using (var edge = new Pen(Color.FromArgb(176, MarketPaint.Accent)))
                    {
                        foreach (float x in new[] { 16f, 16 + chartWidth + 15 })
                        {
                            var rect = new RectangleF(x + lo, 89, Math.Max(1, hi - lo), Math.Max(1, Height / scale - 113));
                            g.FillRectangle(highlight, rect);
                            g.DrawLine(edge, rect.Left, rect.Top, rect.Left, rect.Bottom);
                            g.DrawLine(edge, rect.Right, rect.Top, rect.Right, rect.Bottom);
                        }
                    }
                }
            }
            finally { g.Restore(state); }
        }
    }

    // Hover and click both read the exact stored sample. While reading a point, the x-axis doesn't move.
    internal sealed class RecentCpuChart : Control
    {
        private RecentCpuTimeline newest, shown;
        private Snapshot selected;
        private long sequence = -1;
        private int slot = -1;
        public event Action SampleSelectionChanged;
        public bool IsPinned { get; private set; }
        public bool IsHovering { get { return slot >= 0; } }
        public Snapshot Current { get { return selected; } }
        public RecentCpuChart()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw |
                ControlStyles.AllPaintingInWmPaint, true);
            AccessibleName = "最近五分钟 CPU；可用上方按钮读取峰值或回到实时";
        }
        public void Set(Snapshot[] samples)
        {
            long id = samples.Length == 0 ? 0 : samples[samples.Length - 1].Sequence;
            if (sequence == id) return;
            sequence = id; newest = new RecentCpuTimeline(samples);
            if (IsPinned || IsHovering) return;
            shown = newest; Invalidate();
        }
        public bool PinHighest()
        {
            if (newest == null) return false;
            shown = newest;
            var peak = shown.Peaks.Where(x => x != null).OrderByDescending(x => x.Cpu).FirstOrDefault();
            if (peak == null) { Clear(); return false; }
            slot = Array.IndexOf(shown.Peaks, peak); IsPinned = true; selected = peak; NotifyCursor(); return true;
        }
        public void Clear()
        { shown = newest; slot = -1; selected = null; IsPinned = false; NotifyCursor(); }
        private void NotifyCursor()
        { if (SampleSelectionChanged != null) SampleSelectionChanged(); Invalidate(); }
        private Rectangle Area { get { return new Rectangle(12, 13, Math.Max(0, Width - 57), Math.Max(0, Height - 30)); } }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var box = Area;
            if (shown == null || IsPinned) return;
            if (!box.Contains(e.Location)) { if (IsHovering) Clear(); return; }
            int next = RecentCpuTimeline.Slot((e.X - box.Left) / (double)Math.Max(1, box.Width));
            if (next == slot) return;
            slot = next; selected = shown.Peaks[slot]; NotifyCursor();
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (!IsPinned) Clear(); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && selected != null && Area.Contains(e.Location))
            { IsPinned = true; NotifyCursor(); }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var box = Area;
            if (shown == null || box.Width < 100 || box.Height < 18) return;
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            var rows = shown.Peaks;
            double axis = IoMath.Scale(ChartMetric.Cpu, rows.Where(x => x != null)
                .Select(x => x.Cpu.Value).DefaultIfEmpty().Max());
            using (var grid = new Pen(MarketPaint.Line))
                for (int i = 0; i <= 4; i++)
                {
                    int y = box.Top + i * box.Height / 4, x = box.Left + i * box.Width / 4;
                    g.DrawLine(grid, box.Left, y, box.Right, y); g.DrawLine(grid, x, box.Top, x, box.Bottom);
                }
            int step = box.Width / rows.Length;
            PointF? prior = null;
            using (var line = new Pen(MarketPaint.Accent, 1.45f))
            using (var dot = new SolidBrush(MarketPaint.Accent))
            {
                for (int i = 0; i < rows.Length; i++)
                {
                    if (rows[i] == null) { prior = null; continue; }
                    float x = box.Left + (i + .5f) * box.Width / rows.Length, y = box.Bottom - (float)(rows[i].Cpu.Value / axis) * box.Height;
                    var p = new PointF(x, y);
                    if (prior.HasValue) g.DrawLine(line, prior.Value, p);
                    else g.FillEllipse(dot, x - 1.5f, y - 1.5f, 3, 3);
                    prior = p;
                }
            }
            if (slot >= 0)
            {
                float x = box.Left + (slot + .5f) * box.Width / rows.Length;
                using (var mark = new Pen(MarketPaint.Focus, Math.Max(1, step / 4f)) { DashStyle = DashStyle.Dot })
                    g.DrawLine(mark, x, box.Top, x, box.Bottom);
            }
            MarketPaint.Draw(g, MarketPaint.Pct(axis), Font, MarketPaint.Muted, box.Right + 4, box.Top - 5);
            MarketPaint.Draw(g, "0%", Font, MarketPaint.Muted, box.Right + 4, box.Bottom - 10);
        }
    }
}
