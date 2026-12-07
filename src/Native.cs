using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Goblin
{
    static class Native
    {
        // ---- job accounting: CPU time + live process ids of one tab's tree ----
        public static bool JobCpu(SafeFileHandle job, out long cpu100ns, out int active)
        {
            cpu100ns = 0; active = 0;
            if (job == null || job.IsInvalid || job.IsClosed) return false;
            if (!QueryInformationJobObject(job, 1, out BasicAccounting a, (uint)Marshal.SizeOf(typeof(BasicAccounting)), IntPtr.Zero)) return false;
            cpu100ns = a.TotalUserTime + a.TotalKernelTime; active = (int)a.ActiveProcesses;
            return true;
        }

        public static List<int> JobPids(SafeFileHandle job)
        {
            var list = new List<int>();
            if (job == null || job.IsInvalid || job.IsClosed) return list;
            int cap = 64, size = 8 + cap * IntPtr.Size;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                if (QueryInformationJobObjectRaw(job, 3, buf, (uint)size, IntPtr.Zero) || Marshal.GetLastWin32Error() == 234)
                {
                    int n = Marshal.ReadInt32(buf, 4);
                    for (int i = 0; i < Math.Min(n, cap); i++) list.Add((int)Marshal.ReadIntPtr(buf, 8 + i * IntPtr.Size));
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return list;
        }

        public static long PrivateBytes(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid); // QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return 0;
            try
            {
                var c = new MemCounters { cb = (uint)Marshal.SizeOf(typeof(MemCounters)) };
                return K32GetProcessMemoryInfo(h, ref c, c.cb) ? (long)c.PrivateUsage : 0;
            }
            finally { CloseHandle(h); }
        }

        // ---- system ----
        static long lastIdle, lastTotal;
        public static double SystemCpu()
        {
            if (!GetSystemTimes(out long idle, out long kernel, out long user)) return 0;
            long total = kernel + user, dIdle = idle - lastIdle, dTotal = total - lastTotal;
            lastIdle = idle; lastTotal = total;
            return dTotal <= 0 ? 0 : Math.Max(0, Math.Min(1, 1.0 - (double)dIdle / dTotal));
        }
        public static void SystemMem(out ulong total, out ulong avail)
        {
            var m = new MemStatus { dwLength = (uint)Marshal.SizeOf(typeof(MemStatus)) };
            GlobalMemoryStatusEx(ref m); total = m.ullTotalPhys; avail = m.ullAvailPhys;
        }

        // ---- window chrome ----
        public static void Dwm(IntPtr hwnd, uint borderBgr)
        {
            int on = 1, round = 1; // DWMWCP_DONOTROUND
            DwmSetWindowAttribute(hwnd, 20, ref on, 4);     // immersive dark
            DwmSetWindowAttribute(hwnd, 33, ref round, 4);  // square corners
            int border = (int)borderBgr;
            DwmSetWindowAttribute(hwnd, 34, ref border, 4); // 1px border colour (Win11)
            var m = new Margins { Top = 1 };
            DwmExtendFrameIntoClientArea(hwnd, ref m);      // keeps the DWM shadow
        }

        // see-through window: null = opaque; "clear" = per-pixel alpha, no blur (blur-behind with an
        // empty region); "blur" / "mica" = the Win11 system backdrop under the page's alpha
        public static void Glass(IntPtr hwnd, string mode)
        {
            bool backdrop = mode == "blur" || mode == "mica";
            var m = backdrop ? new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 } : new Margins { Top = 1 };
            DwmExtendFrameIntoClientArea(hwnd, ref m);
            int type = mode == "blur" ? 3 : mode == "mica" ? 2 : 1; // DWMSBT_TRANSIENTWINDOW / MAINWINDOW / NONE
            DwmSetWindowAttribute(hwnd, 38, ref type, 4);
            IntPtr rgn = mode == "clear" ? CreateRectRgn(0, 0, -1, -1) : IntPtr.Zero;
            var bb = new BlurBehind { dwFlags = mode == "clear" ? 3u : 1u, fEnable = mode == "clear", hRgnBlur = rgn };
            DwmEnableBlurBehindWindow(hwnd, ref bb);
            if (rgn != IntPtr.Zero) DeleteObject(rgn);
        }

        public static void Flash(IntPtr hwnd)
        {
            var f = new FlashInfo { cbSize = (uint)Marshal.SizeOf(typeof(FlashInfo)), hwnd = hwnd, dwFlags = 2 | 12, uCount = 3 };
            FlashWindowEx(ref f);
        }

        static ITaskbarList3 taskbar;
        public static void Progress(IntPtr hwnd, int state)
        {
            try
            {
                if (taskbar == null) { taskbar = (ITaskbarList3)new TaskbarList(); taskbar.HrInit(); }
                taskbar.SetProgressState(hwnd, state);
                if (state == 2 || state == 8) taskbar.SetProgressValue(hwnd, 100, 100);
            }
            catch { }
        }

        // Win+H: Windows voice typing into whatever has keyboard focus (the active terminal)
        public static void WinH()
        {
            var keys = new[] { Key(0x5B, false), Key(0x48, false), Key(0x48, true), Key(0x5B, true) };
            SendInput((uint)keys.Length, keys, Marshal.SizeOf(typeof(Input)));
        }
        static Input Key(ushort vk, bool up) => new Input { type = 1, ki = new KeybdInput { wVk = vk, dwFlags = (up ? 2u : 0u) | (vk == 0x5B ? 1u : 0u) } };
        [StructLayout(LayoutKind.Sequential)] struct KeybdInput { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Explicit, Size = 40)] struct Input { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KeybdInput ki; }
        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, Input[] inputs, int size);

        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);

        [StructLayout(LayoutKind.Sequential)] struct BasicAccounting
        {
            public long TotalUserTime, TotalKernelTime, ThisPeriodUser, ThisPeriodKernel;
            public uint PageFaults, TotalProcesses, ActiveProcesses, Terminated;
        }
        [StructLayout(LayoutKind.Sequential)] struct MemCounters
        {
            public uint cb, PageFaultCount; public UIntPtr PeakWorkingSet, WorkingSet, QuotaPeakPaged, QuotaPaged,
                QuotaPeakNonPaged, QuotaNonPaged, PagefileUsage, PeakPagefileUsage, PrivateUsage;
        }
        [StructLayout(LayoutKind.Sequential)] struct MemStatus
        {
            public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile,
                ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [StructLayout(LayoutKind.Sequential)] struct Margins { public int Left, Right, Top, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct BlurBehind { public uint dwFlags; [MarshalAs(UnmanagedType.Bool)] public bool fEnable; public IntPtr hRgnBlur; [MarshalAs(UnmanagedType.Bool)] public bool fTransitionOnMaximized; }
        [DllImport("dwmapi.dll")] static extern int DwmEnableBlurBehindWindow(IntPtr h, ref BlurBehind b);
        [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [StructLayout(LayoutKind.Sequential)] struct FlashInfo { public uint cbSize; public IntPtr hwnd; public uint dwFlags, uCount, dwTimeout; }

        [DllImport("kernel32.dll", SetLastError = true)] static extern bool QueryInformationJobObject(SafeFileHandle j, int c, out BasicAccounting i, uint n, IntPtr r);
        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "QueryInformationJobObject")] static extern bool QueryInformationJobObjectRaw(SafeFileHandle j, int c, IntPtr i, uint n, IntPtr r);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint a, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool K32GetProcessMemoryInfo(IntPtr p, ref MemCounters c, uint cb);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemStatus m);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref Margins m);
        [DllImport("user32.dll")] static extern bool FlashWindowEx(ref FlashInfo f);

        [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ITaskbarList3
        {
            void HrInit(); void AddTab(IntPtr h); void DeleteTab(IntPtr h); void ActivateTab(IntPtr h); void SetActiveAlt(IntPtr h);
            void MarkFullscreenWindow(IntPtr h, [MarshalAs(UnmanagedType.Bool)] bool f);
            void SetProgressValue(IntPtr h, ulong done, ulong total); void SetProgressState(IntPtr h, int flags);
        }
        [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090"), ClassInterface(ClassInterfaceType.None)] class TaskbarList { }
    }
}
