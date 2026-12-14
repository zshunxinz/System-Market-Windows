using System;
using System.Runtime.InteropServices;
using System.Text;

namespace SystemMarket
{
    // Centralized interop. Keep all handles IntPtr: HWND and WPARAM are pointer-sized on x64.
    internal static class Native
    {
        public const int WM_PAINT = 0x000f, WM_NCHITTEST = 0x0084, WM_MOUSEACTIVATE = 0x0021, WM_ERASEBKGND = 0x0014;
        public const int WS_CHILD = 0x40000000, WS_DISABLED = 0x08000000, WS_CLIPSIBLINGS = 0x04000000;
        public const int WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
        public const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040;
        public static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
        internal delegate bool EnumProc(IntPtr hwnd, IntPtr arg);
        [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct Paint
        {
            public IntPtr Hdc;
            public int Erase;
            public Rect Dirty;
            public int Restore, IncUpdate;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Reserved;
        }
        [StructLayout(LayoutKind.Explicit, Size = 16)]
        internal struct PdhValue
        {
            [FieldOffset(0)] public uint Status;
            [FieldOffset(8)] public double Number;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct MemoryStatus
        {
            public uint Length, Load;
            public ulong TotalPhysical, AvailablePhysical, TotalPagefile, AvailablePagefile;
            public ulong TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct ProcessMemEx
        {
            public uint Length, Faults;
            public UIntPtr PeakWorkingSet, WorkingSet, PeakPaged, Paged, PeakNonPaged, NonPaged, Pagefile, PeakPagefile, PrivateCommit;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct ProcessMemEx2
        {
            public ProcessMemEx Base;
            public UIntPtr PrivateWorkingSet;
            public ulong SharedCommit;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct ProcessEntry
        {
            public uint Size, Usage, Pid;
            public UIntPtr DefaultHeap;
            public uint Module, Threads, ParentPid;
            public int BasePriority;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Executable;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct SystemPower
        {
            public byte Ac, BatteryFlag, BatteryPercent, Saver;
            public uint BatteryLifetime, FullLifetime;
        }
        [DllImport("kernel32.dll", EntryPoint = "GetApplicationUserModelId", ExactSpelling = true, CharSet = CharSet.Unicode)]
        internal static extern int GetApplicationUserModelId(IntPtr h, ref uint length, StringBuilder value);
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool ProcessIdToSessionId(uint pid, out uint session);
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        internal static extern bool Process32First(IntPtr snap, ref ProcessEntry process);
        [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        internal static extern bool Process32Next(IntPtr snap, ref ProcessEntry process);
        [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo", ExactSpelling = true, SetLastError = true)]
        internal static extern bool GetPrivateMemory(IntPtr process, ref ProcessMemEx info, uint bytes);
        [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo", ExactSpelling = true, SetLastError = true)]
        internal static extern bool GetPrivateMemory2(IntPtr process, ref ProcessMemEx2 info, uint bytes);
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool GetSystemPowerStatus(out SystemPower status);
        [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr RegisterPowerSettingNotification(IntPtr handle, ref Guid setting, uint flags);
        [DllImport("user32.dll")] internal static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
        [DllImport("dwmapi.dll")] internal static extern int DwmSetWindowAttribute(IntPtr hwnd, uint attribute, ref int value, uint size);

        [DllImport("kernel32.dll")] internal static extern uint GetActiveProcessorCount(ushort group);
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhOpenQueryW", ExactSpelling = true)] internal static extern uint PdhOpenQuery(string source, IntPtr userData, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhAddEnglishCounterW", ExactSpelling = true)] internal static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);
        [DllImport("pdh.dll")] internal static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")] internal static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PdhValue value);
        [DllImport("pdh.dll")] internal static extern uint PdhCloseQuery(IntPtr query);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern IntPtr FindWindow(string className, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);
        [DllImport("user32.dll")] internal static extern bool EnumWindows(EnumProc callback, IntPtr arg);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")] internal static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")] internal static extern bool ScreenToClient(IntPtr hwnd, ref Point point);
        [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern IntPtr GetParent(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", SetLastError = true)] internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] internal static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);
        [DllImport("user32.dll")] internal static extern IntPtr BeginPaint(IntPtr hwnd, out Paint paint);
        [DllImport("user32.dll")] internal static extern bool EndPaint(IntPtr hwnd, ref Paint paint);
        [DllImport("user32.dll")] internal static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] internal static extern bool SetProcessDPIAware();
    }
}
