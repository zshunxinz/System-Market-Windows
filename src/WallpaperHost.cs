using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace SystemMarket
{
    // 改动挂载逻辑请从这里开始：只接经典 Explorer 层级。
    // 不能确认 WorkerW 在图标下面时保持未挂载，不退回覆盖桌面的窗口。
    internal sealed class WallpaperHost : IDisposable
    {
        private readonly uint ownPid;
        private DesktopSurface surface;
        private IntPtr parent, iconHost, progman;
        private Rectangle lastScreen;
        private long retryAfter, nextShellMessage;
        private bool previouslyPaused;
        private long lastDrawnSequence = -1;
        public string Status { get; private set; }
        public bool Requested { get; private set; }
        public bool FullscreenPaused { get; private set; }
        public bool IsAttached { get { return surface != null; } }
        public WallpaperHost()
        {
            using (Process p = Process.GetCurrentProcess()) ownPid = (uint)p.Id;
            Status = "未挂载";
        }

        public void SetRequested(bool requested)
        {
            Requested = requested;
            FullscreenPaused = false;
            if (!requested) { Detach(); SetStatus("未挂载"); }
            else { retryAfter = 0; SetStatus("正在查找桌面背景层…"); }
        }

        public void Tick(bool locked, Snapshot[] records)
        {
            if (!Requested || locked) return;
            var screen = Screen.PrimaryScreen;
            if (screen == null) return;
            Rectangle bounds = screen.Bounds;
            long now = Stopwatch.GetTimestamp();
            if (surface != null && !StillAttached()) { Detach(); SetStatus("Explorer 桌面重建，等待重新挂载…"); }
            if (surface == null)
            {
                FullscreenPaused = false;
                if (now < retryAfter) return;
                retryAfter = now + Stopwatch.Frequency * 2;
                TryAttach(bounds, now);
                if (surface == null) return;
            }
            if (lastScreen != bounds && !Place(bounds)) { Detach(); SetStatus("显示器布局变化，等待重新挂载…"); return; }

            FullscreenPaused = IsFullscreen(bounds);
            if (FullscreenPaused)
            {
                surface.SetPaused(true);
                previouslyPaused = true;
                SetStatus("全屏窗口：暂停绘制，继续采样");
                return;
            }
            if (previouslyPaused)
            {
                surface.SetPaused(false); previouslyPaused = false;
                lastDrawnSequence = -1;
            }
            SetStatus("已挂载主屏 · 实时更新");
            long seq = records.Length == 0 ? 0 : records[records.Length - 1].Sequence;
            if (lastDrawnSequence != seq) { surface.Update(records); lastDrawnSequence = seq; }
        }

        // Repaint the active wallpaper on a palette/layout change without touching its shell parent.
        public void Redraw() { lastDrawnSequence = -1; }

        public void PausePaint()
        {
            if (surface != null) surface.SetPaused(true);
            previouslyPaused = true;
        }

        private bool StillAttached()
        {
            return surface != null && surface.Handle != IntPtr.Zero &&
                Native.IsWindow(parent) && Native.IsWindow(iconHost) &&
                Native.GetParent(surface.Handle) == parent && Native.FindWindow("Progman", null) == progman &&
                Native.FindWindowEx(iconHost, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero;
        }

        private void TryAttach(Rectangle bounds, long now)
        {
            progman = Native.FindWindow("Progman", null);
            IntPtr shell = Native.GetShellWindow();
            uint shellPid, progPid;
            if (progman == IntPtr.Zero || shell == IntPtr.Zero ||
                Native.GetWindowThreadProcessId(shell, out shellPid) == 0 ||
                Native.GetWindowThreadProcessId(progman, out progPid) == 0 || shellPid != progPid)
            { SetStatus("未找到 Explorer 桌面，保留原壁纸"); return; }
            IntPtr host;
            IntPtr candidate = FindClassicLayer(shellPid, bounds, out host);
            if (candidate == IntPtr.Zero && now >= nextShellMessage)
            {
                // Undocumented Explorer request used only when the user explicitly enabled wallpaper.
                // It asks Explorer to prepare the layer; never changes the selected wallpaper file.
                nextShellMessage = now + Stopwatch.Frequency * 12;
                IntPtr result;
                Native.SendMessageTimeout(progman, 0x052c, IntPtr.Zero, IntPtr.Zero, 0x0002, 350, out result);
                candidate = FindClassicLayer(shellPid, bounds, out host);
            }
            if (candidate == IntPtr.Zero)
            { SetStatus("未识别兼容的 WorkerW，保留原壁纸；托盘终端可用"); return; }

            parent = candidate; iconHost = host;
            try
            {
                // Create the passive window as a child from the start (hidden until verified).
                // This avoids re-parenting a previously shown, focusable top-level Form.
                surface = new DesktopSurface(parent);
                if (!StillAttached() || !Place(bounds)) throw new InvalidOperationException("invalid desktop placement");
                lastDrawnSequence = -1;
            }
            catch (Win32Exception) { Detach(); SetStatus("壁纸窗口创建失败；托盘终端可用"); }
            catch (InvalidOperationException) { Detach(); SetStatus("壁纸层验证未通过；托盘终端可用"); }
        }

        private static IntPtr FindClassicLayer(uint shellPid, Rectangle screen, out IntPtr iconHost)
        {
            IntPtr found = IntPtr.Zero, root = IntPtr.Zero;
            Native.EnumWindows(delegate(IntPtr current, IntPtr unused)
            {
                uint owner;
                Native.GetWindowThreadProcessId(current, out owner);
                if (owner != shellPid || !Native.IsWindowVisible(current) ||
                    Native.FindWindowEx(current, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero) return true;
                // FindWindowEx with a null parent searches later top-level windows in Z-order.
                // Reject anything with another icon view, foreign owner or implausible bounds.
                IntPtr candidate = Native.FindWindowEx(IntPtr.Zero, current, "WorkerW", null);
                uint candidateOwner;
                Native.GetWindowThreadProcessId(candidate, out candidateOwner);
                Native.Rect r;
                if (candidate == IntPtr.Zero || candidateOwner != shellPid || !Native.IsWindowVisible(candidate) ||
                    Native.FindWindowEx(candidate, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero ||
                    !Native.GetWindowRect(candidate, out r)) return true;
                if (r.Left <= screen.Left + 2 && r.Top <= screen.Top + 2 &&
                    r.Right >= screen.Right - 2 && r.Bottom >= screen.Bottom - 2)
                { found = candidate; root = current; return false; }
                return true;
            }, IntPtr.Zero);
            iconHost = root; return found;
        }

        private bool Place(Rectangle bounds)
        {
            if (surface == null || parent == IntPtr.Zero) return false;
            var left = new Native.Point { X = bounds.Left, Y = bounds.Top };
            var right = new Native.Point { X = bounds.Right, Y = bounds.Bottom };
            if (!Native.ScreenToClient(parent, ref left) || !Native.ScreenToClient(parent, ref right)) return false;
            int w = right.X - left.X, h = right.Y - left.Y;
            if (w < 320 || h < 240 || w > 16384 || h > 16384) return false;
            // HWND_BOTTOM inside this isolated WorkerW. Never use TOPMOST on the desktop.
            bool ok = Native.SetWindowPos(surface.Handle, Native.HWND_BOTTOM, left.X, left.Y, w, h, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            if (ok) lastScreen = bounds;
            return ok;
        }

        public bool IsPrimaryCovered()
        {
            var screen = Screen.PrimaryScreen;
            return screen != null && IsFullscreen(screen.Bounds);
        }

        private bool IsFullscreen(Rectangle screen)
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == progman || fg == iconHost || fg == parent || fg == Native.GetShellWindow() ||
                Native.IsIconic(fg) || !Native.IsWindowVisible(fg)) return false;
            uint pid;
            Native.GetWindowThreadProcessId(fg, out pid);
            if (pid == ownPid) return false;
            Native.Rect r;
            if (!Native.GetWindowRect(fg, out r)) return false;
            return r.Left <= screen.Left + 2 && r.Top <= screen.Top + 2 &&
                r.Right >= screen.Right - 2 && r.Bottom >= screen.Bottom - 2;
        }

        private void SetStatus(string status)
        { if (status != Status) { Status = status; DiagnosticsLog.Write("shell", status); } }

        private void Detach()
        {
            if (surface != null) surface.Dispose();
            surface = null; parent = IntPtr.Zero; iconHost = IntPtr.Zero; previouslyPaused = false;
        }

        public void Dispose() { SetRequested(false); }
    }

    internal sealed class DesktopSurface : NativeWindow, IDisposable
    {
        private Snapshot[] records = new Snapshot[0];
        private bool paused;
        public DesktopSurface(IntPtr parent)
        {
            IntPtr previous = IntPtr.Zero;
            try
            {
                // Windows 10: match the thread context to the parent while creating the child.
                try
                {
                    IntPtr context = Native.GetWindowDpiAwarenessContext(parent);
                    if (context != IntPtr.Zero) previous = Native.SetThreadDpiAwarenessContext(context);
                }
                catch (EntryPointNotFoundException) { }
                CreateHandle(new CreateParams
                {
                    Caption = "System Market passive wallpaper",
                    Parent = parent,
                    Width = 1,
                    Height = 1,
                    Style = Native.WS_CHILD | Native.WS_DISABLED | Native.WS_CLIPSIBLINGS,
                    ExStyle = Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW
                });
            }
            finally { if (previous != IntPtr.Zero) Native.SetThreadDpiAwarenessContext(previous); }
        }

        public void SetPaused(bool value) { paused = value; }
        public void Update(Snapshot[] records)
        { this.records = records; if (Handle != IntPtr.Zero && !paused) Native.InvalidateRect(Handle, IntPtr.Zero, false); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_NCHITTEST) { m.Result = new IntPtr(-1); return; } // HTTRANSPARENT
            if (m.Msg == Native.WM_MOUSEACTIVATE) { m.Result = new IntPtr(3); return; } // MA_NOACTIVATE
            if (m.Msg == Native.WM_ERASEBKGND) { m.Result = new IntPtr(1); return; }
            if (m.Msg == Native.WM_PAINT)
            {
                Native.Paint paint;
                IntPtr hdc = Native.BeginPaint(m.HWnd, out paint);
                try
                {
                    Native.Rect size;
                    if (hdc != IntPtr.Zero && !paused && Native.GetClientRect(m.HWnd, out size) &&
                        size.Right > 0 && size.Bottom > 0)
                    {
                        using (Graphics g = Graphics.FromHdc(hdc))
                        using (var buffer = BufferedGraphicsManager.Current.Allocate(g, new Rectangle(0, 0, size.Right, size.Bottom)))
                        { MarketPaint.Wallpaper(buffer.Graphics, new Size(size.Right, size.Bottom), records); buffer.Render(g); }
                    }
                }
                catch (ArgumentException ex) { DiagnosticsLog.Write("paint", ex.GetType().Name); }
                catch (System.Runtime.InteropServices.ExternalException ex) { DiagnosticsLog.Write("paint", ex.GetType().Name); }
                finally { Native.EndPaint(m.HWnd, ref paint); }
                m.Result = IntPtr.Zero; return;
            }
            base.WndProc(ref m);
        }
        public void Dispose() { if (Handle != IntPtr.Zero) DestroyHandle(); }
    }
}
