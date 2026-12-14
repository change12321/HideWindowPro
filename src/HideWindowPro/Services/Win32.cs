using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace HideWindowPro.Services;

public static class Win32
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    public static bool RequestClose(IntPtr hwnd) => PostMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE

    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] public static extern bool IsHungAppWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc lpEnumFunc, IntPtr lParam);
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(NativePoint p);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out NativePoint p);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")] private static extern int GetClassNameRaw(IntPtr hWnd, System.Text.StringBuilder sb, int max);
    public static string GetClassName(IntPtr hWnd)
    {
        var sb = new System.Text.StringBuilder(256);
        GetClassNameRaw(hWnd, sb, 256);
        return sb.ToString();
    }
    public const uint GA_ROOT = 2, GA_ROOTOWNER = 1;
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? cls, string? title);

    /// <summary>
    /// 取窗口「真实」所属进程。UWP / 应用商店应用的顶层窗口类为 ApplicationFrameWindow，
    /// 其宿主进程固定是 ApplicationFrameHost.exe，真正应用跑在子 CoreWindow 上。
    /// 直接拿顶层窗口的 pid 会得到 ApplicationFrameHost，导致误藏保护、静音、结束进程全部作用错对象。
    /// </summary>
    public static uint GetRealPid(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        if (GetClassName(hwnd) != "ApplicationFrameWindow") return pid;

        IntPtr child = IntPtr.Zero;
        while ((child = FindWindowEx(hwnd, child, null, null)) != IntPtr.Zero)
        {
            var cc = GetClassName(child);
            if (cc is "Windows.UI.Core.CoreWindow" or "Windows.UI.Composition.DesktopWindowContentBridge")
            {
                GetWindowThreadProcessId(child, out var cpid);
                if (cpid != 0) return cpid;
            }
        }
        return pid;
    }
    [DllImport("user32.dll")] public static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] public static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int nIndex);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT val, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int val, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);
    [DllImport("kernel32.dll")] public static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr min, IntPtr max);

    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWCP_ROUND = 2;

    /// <summary>给无边框窗口设置系统圆角（Win11），替代 AllowsTransparency 裁剪</summary>
    public static void RoundCorners(IntPtr hwnd)
    {
        try
        {
            int pref = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
        }
        catch { }
    }

    [DllImport("kernel32.dll")]
    private static extern bool HeapSetInformation(IntPtr heap, int infoClass, ref HeapOptions options, nuint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct HeapOptions { public uint Version, Flags; }

    // HeapOptimizeResources asks Windows to decommit unused native heap pages.
    private static void ReleaseFreeHeapPages()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(6, 3)) return;
        var options = new HeapOptions { Version = 1 };
        HeapSetInformation(IntPtr.Zero, 3, ref options, 8);
    }


    /// <summary>释放工作集内存（托盘常驻工具常用：把不活跃页换出，任务管理器数字更真实）</summary>
    public static void TrimWorkingSet()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            ReleaseFreeHeapPages();
            using var self = Process.GetCurrentProcess();
            SetProcessWorkingSetSize(self.Handle, (IntPtr)(-1), (IntPtr)(-1));
        }
        catch { }
    }

    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TOOLWINDOW = 0x80;
    // DWMWA 的真实编号：CAPTION_BUTTON_BOUNDS 是 5，9 是 EXTENDED_FRAME_BOUNDS。
    // 之前把 5 写成了 9，等于拿"整个窗口矩形"去当"标题按钮矩形"，合理性校验必然不通过，
    // 于是 IsPointOnCloseButton 一直走启发式兜底 —— 能用，但不是设计意图。
    public const int DWMWA_CAPTION_BUTTON_BOUNDS = 5;
    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    public const int WPF_RESTORETOMAXIMIZED = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int L, T, R, B; }

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPLACEMENT
    {
        public int length, flags, showCmd;
        public int MinX, MinY, MaxX, MaxY;
        public int NL, NT, NR, NB;
    }

    // 判断屏幕坐标是否在窗口标题栏的「关闭」按钮上
    // DWM 在部分系统返回屏幕绝对坐标、部分返回窗口相对坐标，故自适应 + 合理性校验 + 启发式兜底
    public static bool IsPointOnCloseButton(IntPtr hwnd, NativePoint pt)
    {
        if (!GetWindowRect(hwnd, out RECT win)) return false;
        int winW = win.R - win.L, winH = win.B - win.T;
        if (winW <= 0 || winH <= 0) return false;

        if (DwmGetWindowAttribute(hwnd, DWMWA_CAPTION_BUTTON_BOUNDS, out RECT cap, Marshal.SizeOf<RECT>()) == 0
            && cap.R > cap.L)
        {
            bool absolute = Math.Abs(cap.L - win.L) < 60 && Math.Abs(cap.T - win.T) < 60;
            int capL = absolute ? cap.L : cap.L + win.L;
            int capT = absolute ? cap.T : cap.T + win.T;
            int capR = absolute ? cap.R : cap.R + win.L;
            int capB = absolute ? cap.B : cap.B + win.T;
            // 按钮区应位于窗口上部且宽度有限，否则视为不可信
            bool sane = capB - capT <= Math.Max(140, winH / 4) && capR - capL <= Math.Max(420, winW / 2);
            if (sane)
            {
                int zoneL = capR - (capR - capL) / 3;   // 最右侧 1/3 = 关闭按钮
                return pt.X >= zoneL && pt.X <= capR && pt.Y >= capT && pt.Y <= capB;
            }
        }

        // 启发式兜底：窗口右上角三个标题按钮的区域
        int bw = GetSystemMetrics(30) * 3 + 12;                 // SM_CXSIZE × 3
        int bh = GetSystemMetrics(4) + GetSystemMetrics(51) + 12; // SM_CYCAPTION + SM_CYSMSIZE
        return pt.X >= win.R - bw && pt.X <= win.R && pt.Y >= win.T && pt.Y <= win.T + bh;
    }

    public static List<IntPtr> EnumCandidateWindows()
    {
        int myPid = Environment.ProcessId;
        var list = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || IsCloaked(h)) return true;
            if ((GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0) return true;
            if (GetWindowTitle(h).Length == 0) return true;
            // 「可见但钉在屏幕外」的幽灵窗口：AutoCAD 的绘图选项卡宿主（AcTaskBarWin）就是这样，
            // 它带着图纸名、Size 237x39、位置 (-32000,-32000)。列进列表会变成和主窗口
            // 同名的一行，怎么调都看不出变化，还会往账本里写一条没意义的记录。
            if (TryGetBounds(h, out var r) &&
                (r.L <= -30000 || r.T <= -30000 || r.R - r.L < 40 || r.B - r.T < 20))
                return true;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == myPid) return true;      // 自己弹出的浮层 / 描边窗不该出现在列表里
            list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    // 宽松枚举（含工具窗口）：分组隐藏用，尽量把目标进程的所有可见窗口都收进来
    public static List<IntPtr> EnumWindowsLoose()
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            if (IsWindowVisible(h) && !IsCloaked(h) && GetWindowTitle(h).Length > 0)
                list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public const int SW_HIDE = 0, SW_SHOWNORMAL = 1, SW_SHOWMINIMIZED = 2, SW_SHOWMAXIMIZED = 3,
                     SW_SHOWNOACTIVATE = 4, SW_SHOW = 5, SW_SHOWMINNOACTIVE = 7, SW_SHOWNA = 8,
                     SW_RESTORE = 9;

    /// <summary>读取窗口布局（位置 + 最小化/最大化状态）。必须先填 length，否则 API 直接失败</summary>
    public static bool TryGetPlacement(IntPtr hwnd, out WINDOWPLACEMENT wp)
    {
        wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        return GetWindowPlacement(hwnd, ref wp);
    }

    /// <summary>按记录精确还原窗口位置与状态。showCmd 传 SW_SHOWMINNOACTIVE 即可保持最小化</summary>
    public static bool TrySetPlacement(IntPtr hwnd, int showCmd, int l, int t, int r, int b)
    {
        var wp = new WINDOWPLACEMENT
        {
            length = Marshal.SizeOf<WINDOWPLACEMENT>(),
            flags = 0,
            showCmd = showCmd,
            NL = l, NT = t, NR = r, NB = b,
        };
        return SetWindowPlacement(hwnd, ref wp);
    }

    /// <summary>读取窗口在屏幕上的真实矩形（含 DWM 不可见缩放边框，与 SetWindowPos 同口径）</summary>
    public static bool TryGetBounds(IntPtr hwnd, out RECT r) => GetWindowRect(hwnd, out r);

    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004,
                       SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200;

    /// <summary>
    /// 按屏幕像素矩形摆放窗口。坐标口径与 GetWindowRect 完全一致（都含 DWM 的不可见缩放边框），
    /// 所以「记 GetWindowRect → SetWindowBounds 还原」是像素级无损的往返。
    /// SetWindowPlacement 的 rcNormalPosition 与 GetWindowRect 口径不同（不带不可见边框 / 受 DPI 虚拟化影响），
    /// 以它还原会稳定偏出几十像素，这正是隐藏后恢复总会挪位的原因。
    /// </summary>
    public static bool SetWindowBounds(IntPtr hwnd, int l, int t, int r, int b)
    {
        int w = Math.Max(1, r - l), h = Math.Max(1, b - t);
        return SetWindowPos(hwnd, IntPtr.Zero, l, t, w, h, SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref RECT r, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr hMon, ref MONITORINFO mi);
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
    }

    /// <summary>
    /// 把即将还原的窗口矩形收进当前显示器的工作区。
    /// 典型场景：在副屏上隐藏窗口 → 拔掉副屏或改分辨率 → 记录里的坐标已在可见区域之外，
    /// 直接还原会让窗口"消失"（任务栏上也点不出来），用户会以为窗口丢了。
    /// </summary>
    public static (int L, int T, int R, int B) FitToVisible(int l, int t, int r, int b)
    {
        int w = Math.Max(1, r - l), h = Math.Max(1, b - t);
        try
        {
            var rc = new RECT { L = l, T = t, R = r, B = b };
            var mon = MonitorFromRect(ref rc, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref mi)) return (l, t, r, b);

            var wa = mi.rcWork;
            // 标题栏中点必须落在工作区内，否则用户抓不到这个窗口
            int capX = l + w / 2, capY = t + 8;
            if (capX >= wa.L && capX < wa.R && capY >= wa.T && capY < wa.B) return (l, t, r, b);

            int nl = Math.Clamp(l, wa.L, Math.Max(wa.L, wa.R - w));
            int nt = Math.Clamp(t, wa.T, Math.Max(wa.T, wa.B - h));
            return (nl, nt, nl + w, nt + h);
        }
        catch { return (l, t, r, b); }
    }
    public const int DWMWA_CLOAKED = 14;
    public const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;

    public static bool IsCloaked(IntPtr hWnd)
    {
        int v;
        return DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out v, 4) == 0 && v != 0;
    }

    public static string GetWindowTitle(IntPtr hWnd)
    {
        var sb = new StringBuilder(512);
        return GetWindowText(hWnd, sb, 512) > 0 ? sb.ToString() : "";
    }

    // ---------- v1.2 新增能力 ----------
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string? cls, string? title);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr d, int dx, int dy, int w, int h, IntPtr s, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr d, int dx, int dy, int dw, int dh, IntPtr s, int sx, int sy, int sw, int sh, uint rop);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr prev);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);

    private const uint SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;
    private const int HALFTONE = 4;

    /// <summary>系统关键窗口保护：避免误藏桌面、任务栏、任务管理器、自身窗口</summary>
    public static bool IsProtectedWindow(IntPtr hwnd)
    {
        if (!IsWindow(hwnd)) return true;
        var cls = GetClassName(hwnd);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "MsgrIMEWindowClass" or "SysShadow" or "ForegroundStaging") return true;
        if (cls.Contains("HandlesWindow") || cls.Contains("HwndWrapper[HideWindowPro")
            || cls.Contains("HwndWrapper[隐窗助手") || cls.Contains("HwndWrapper[baibaiwin")) return true;

        try
        {
            using var proc = Process.GetProcessById((int)GetRealPid(hwnd));
            var name = proc.ProcessName.ToLowerInvariant();
            if (name is "taskmgr" or "procexp" or "procexp64" or "systemsettings"
                or "shellexperiencehost" or "startmenuexperiencehost" or "searchhost"
                or "textinputhost" or "sihost" or "lockapp") return true;
        }
        catch { }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    /// <summary>
    /// 抓当前屏幕上该窗口区域的缩略图（不依赖目标进程响应，不会卡住）。
    /// 用 StretchBlt 从屏幕 DC 直接缩到目标尺寸，只创建目标大小的位图（128×67 ≈ 34KB）。
    /// 之前是先建窗口原始尺寸的位图（最大化窗口 1920×1080 = 8.3MB）再缩放，
    /// 且返回的缩放图持有那张全尺寸源图 → 每隐藏一个窗口常驻 8MB 以上。
    /// 位图用 CreateDIBSection 而非 CreateCompatibleBitmap：后者 alpha 全 0，
    /// 交给 WPF 按 Bgra32 解释会变成完全透明（图有内容却画不出来）。
    /// </summary>
    public static System.Windows.Media.ImageSource? CaptureThumbnail(IntPtr hwnd, int maxWidth = 160)
    {
        IntPtr screen = IntPtr.Zero, mem = IntPtr.Zero, bmp = IntPtr.Zero;
        try
        {
            if (!GetWindowRect(hwnd, out var r)) return null;
            int w = r.R - r.L, h = r.B - r.T;
            if (w <= 0 || h <= 0 || w > 20000 || h > 20000) return null;

            // 目标尺寸按宽度等比缩放，位图按目标尺寸创建 —— 这一步是省内存的关键
            int tw = Math.Min(maxWidth, w);
            int th = Math.Max(1, (int)Math.Round((double)h * tw / w));
            int stride = tw * 4;

            screen = GetDC(IntPtr.Zero);
            if (screen == IntPtr.Zero) return null;
            mem = CreateCompatibleDC(screen);
            if (mem == IntPtr.Zero) return null;

            var bi = new BITMAPINFO();
            bi.bmiHeader.biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>();
            bi.bmiHeader.biWidth = tw;
            bi.bmiHeader.biHeight = -th;   // 负数 = 自上而下，行序与 BitmapSource 一致
            bi.bmiHeader.biPlanes = 1;
            bi.bmiHeader.biBitCount = 32;
            bi.bmiHeader.biCompression = 0; // BI_RGB

            bmp = CreateDIBSection(mem, ref bi, 0, out var bits, IntPtr.Zero, 0);
            if (bmp == IntPtr.Zero || bits == IntPtr.Zero) return null;

            var old = SelectObject(mem, bmp);
            SetStretchBltMode(mem, HALFTONE);   // 缩小不锯齿；按文档要求配 SetBrushOrgEx
            SetBrushOrgEx(mem, 0, 0, IntPtr.Zero);
            bool ok = StretchBlt(mem, 0, 0, tw, th, screen, r.L, r.T, w, h, SRCCOPY | CAPTUREBLT);
            SelectObject(mem, old);
            if (!ok) return null;

            // 直接读 DIB 内存建 BitmapSource：用 Bgr32 忽略 alpha，避免整张图被当成透明
            var bs = System.Windows.Media.Imaging.BitmapSource.Create(
                tw, th, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null,
                bits, stride * th, stride);
            bs.Freeze();
            return bs;
        }
        catch { return null; }
        finally
        {
            if (bmp != IntPtr.Zero) DeleteObject(bmp);
            if (mem != IntPtr.Zero) DeleteDC(mem);
            if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
        }
    }

    // ==================== v1.3：置顶 / 透明度 / 换显示器 ====================

    public const int WS_EX_TOPMOST = 0x00000008, WS_EX_LAYERED = 0x00080000,
                     WS_EX_TRANSPARENT = 0x00000020, WS_EX_NOACTIVATE = 0x08000000;
    public const uint LWA_COLORKEY = 0x1, LWA_ALPHA = 0x2;

    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);
    [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint crKey, out byte bAlpha, out uint dwFlags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc cb, IntPtr data);
    private delegate bool MonitorEnumProc(IntPtr hMon, IntPtr hdc, ref RECT rect, IntPtr data);

    private static readonly IntPtr HWND_TOPMOST = new(-1), HWND_NOTOPMOST = new(-2);

    public static int GetExStyle(IntPtr h) => GetWindowLong(h, GWL_EXSTYLE);
    /// <summary>
    /// 写 GWL_EXSTYLE。这里有个必踩的坑：SetWindowLong 对 WS_EX_TOPMOST 位
    /// 只能清、不能设 —— 任何一次改扩展样式都会把窗口的置顶位悄悄抹掉。
    /// 所以传进来的值里还带着这一位时，必须用 SetWindowPos 补回来；
    /// 不补的话「先置顶再调透明度」会把置顶弄丢（用户看到的是自己刚设好的置顶莫名消失）。
    /// </summary>
    public static int SetExStyle(IntPtr h, int v)
    {
        int old = GetExStyle(h);
        SetWindowLong(h, GWL_EXSTYLE, v);
        if ((v & WS_EX_TOPMOST) != 0 && (old & WS_EX_TOPMOST) != 0) SetTopmost(h, true, false, out _);
        return old;
    }
    public static void AddExStyle(IntPtr h, int bits) => SetExStyle(h, GetExStyle(h) | bits);
    public static bool IsTopmost(IntPtr h) => (GetExStyle(h) & WS_EX_TOPMOST) != 0;
    public static bool HasLayered(IntPtr h) => (GetExStyle(h) & WS_EX_LAYERED) != 0;

    /// <summary>
    /// 置顶 / 取消置顶。SWP_NOACTIVATE 不能省 —— 否则按热键的瞬间目标窗口被抢到前台，
    /// 正在输入的内容会被打断，而用户只是想让它"浮在上面"。
    ///
    /// 但有些窗口会「接受调用、返回成功、样式位却纹丝不动」，实测就是资源管理器的
    /// CabinetWClass：带 SWP_NOACTIVATE 调一百次也是 0x100。它能认的只有一条路——
    /// 先把窗口激活，再置顶，然后把前台还给原来那个窗口。所以这里做两段式：
    /// 先按不抢焦点的方式试，失败才走激活那条路。
    /// </summary>
    public static bool SetTopmost(IntPtr h, bool on) => SetTopmost(h, on, true, out _);

    /// <param name="allowActivate">
    /// 允许用「临时激活」这条兜底路。定时守护必须传 false ——
    /// 否则一个补不上的窗口会每秒抢一次焦点，用户没法干活。
    /// </param>
    public static bool SetTopmost(IntPtr h, bool on, bool allowActivate, out int error)
    {
        const uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE;
        IntPtr band = on ? HWND_TOPMOST : HWND_NOTOPMOST;

        error = 0;
        if (!SetWindowPos(h, band, 0, 0, 0, 0, flags)) error = Marshal.GetLastWin32Error();
        if (IsTopmost(h) == on) return true;

        // 拒绝访问的窗口再试也没用，早点把错误码交上去。
        // 两个方向都要走激活兜底：Explorer / 任务栏这类窗口只有在自己处于前台时
        // 才接受 z 序改动，取消置顶同样是「返回成功但位不动」。若这里因为 !on
        // 提前返回，就会出现「置得上去、撤不下来」，再加上守护每秒补回，窗口会被焊死。
        if (!allowActivate || error == 5) return false;   // 5 = ERROR_ACCESS_DENIED

        IntPtr prev = GetForegroundWindow();
        bool activated = prev == h || TryActivate(h);
        if (!SetWindowPos(h, band, 0, 0, 0, 0, flags)) error = Marshal.GetLastWin32Error();
        if (activated && prev != IntPtr.Zero && prev != h) TryActivate(prev);
        return IsTopmost(h) == on;
    }

    /// <summary>
    /// 把窗口切到前台。直接 SetForegroundWindow 会被前台锁定挡回来，
    /// 所以先把本线程挂到当前前台窗口的输入队列上再调。
    /// 前台窗口如果是挂起的，就别挂 —— AttachThreadInput 会把我们自己一起拖住。
    /// </summary>
    public static bool TryActivate(IntPtr h)
    {
        if (h == IntPtr.Zero || !IsWindow(h)) return false;
        if (GetForegroundWindow() == h) return true;

        IntPtr fg = GetForegroundWindow();
        if (fg != IntPtr.Zero && IsHungAppWindow(fg)) return false;

        uint myTid = GetCurrentThreadId();
        uint fgTid = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, out _);
        bool attached = false;
        try
        {
            if (fgTid != 0 && fgTid != myTid) attached = AttachThreadInput(myTid, fgTid, true);
            if (!SetForegroundWindow(h))
            {
                // 换挂到目标自己的线程上再试一次
                uint tid = GetWindowThreadProcessId(h, out _);
                if (tid != 0 && tid != myTid && AttachThreadInput(myTid, tid, true))
                {
                    try { SetForegroundWindow(h); }
                    finally { AttachThreadInput(myTid, tid, false); }
                }
            }
            return GetForegroundWindow() == h;
        }
        finally
        {
            if (attached) AttachThreadInput(myTid, fgTid, false);
        }
    }

    /// <summary>加/去 WS_EX_LAYERED，返回改动前的原始样式（用于精确还原）</summary>
    public static int SetLayered(IntPtr h, bool on)
    {
        int old = GetExStyle(h);
        int now = on ? (old | WS_EX_LAYERED) : (old & ~WS_EX_LAYERED);
        if (now != old) SetExStyle(h, now);
        return old;
    }

    public static bool SetAlpha(IntPtr h, byte alpha)
    {
        // 有些窗口同时使用色键和 alpha，只修改 alpha。
        if (GetLayeredWindowAttributes(h, out uint key, out _, out uint flags) && (flags & LWA_COLORKEY) != 0)
            return SetLayeredWindowAttributes(h, key, alpha, flags | LWA_ALPHA);
        return SetLayeredWindowAttributes(h, 0, alpha, LWA_ALPHA);
    }

    /// <summary>色键透明：alpha 对这类窗口没有意义，用来验证「拒绝」分支</summary>
    public static bool SetColorKey(IntPtr h, uint colorKey) => SetLayeredWindowAttributes(h, colorKey, 0, LWA_COLORKEY);

    /// <summary>
    /// 读回真实 alpha。null 有两种含义：不是分层窗口，或者用的是色键透明（alpha 无意义）。
    /// 必须读回校验：部分 D3D / DirectComposition 窗口设了不生效，
    /// 不校验就会对用户显示"成功"但画面毫无变化。
    /// </summary>
    public static int? GetAlpha(IntPtr h)
    {
        if (!HasLayered(h)) return null;
        if (!GetLayeredWindowAttributes(h, out _, out byte a, out uint flags)) return null;
        return (flags & LWA_ALPHA) != 0 ? a : null;
    }

    /// <summary>
    /// 按物理像素摆放我们自己的覆盖窗，并保持它压在最上层。
    /// 不走 WPF 的 Left/Top：那是 DIP，在 150% 缩放的屏上位置和尺寸都会偏。
    /// </summary>
    public static bool PlaceTopmostFrame(IntPtr h, int x, int y, int w, int hh)
        => SetWindowPos(h, HWND_TOPMOST, x, y, Math.Max(1, w), Math.Max(1, hh),
                        SWP_NOACTIVATE | 0x0040 /* SWP_SHOWWINDOW */);

    /// <summary>肉眼可见的窗口矩形（不含 DWM 阴影和不可见缩放边框），描边按它定位才不会偏</summary>
    public static bool TryGetFrameBounds(IntPtr h, out RECT r)
    {
        if (DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf<RECT>()) == 0
            && r.R > r.L && r.B > r.T) return true;
        return GetWindowRect(h, out r);
    }

    public struct MonInfo
    {
        public IntPtr Handle;
        public RECT Work;   // 去掉任务栏后的可用区
        public RECT Full;
    }

    /// <summary>
    /// 枚举显示器，按坐标排序。
    /// EnumDisplayMonitors 的枚举顺序与显示设置里的 1 / 2 / 3 编号无关，
    /// 不排序的话"下一块屏"会跳到用户意料之外的地方。
    /// </summary>
    public static List<MonInfo> GetMonitors()
    {
        var list = new List<MonInfo>();
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr hdc, ref RECT rc, IntPtr data) =>
            {
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(h, ref mi))
                    list.Add(new MonInfo { Handle = h, Work = mi.rcWork, Full = mi.rcMonitor });
                return true;
            }, IntPtr.Zero);
            list.Sort((a, b) => a.Work.L != b.Work.L
                ? a.Work.L.CompareTo(b.Work.L)
                : a.Work.T.CompareTo(b.Work.T));
        }
        catch { }
        return list;
    }

    /// <summary>窗口在第几块屏（0 起）。找不到返回 -1</summary>
    public static int MonitorIndexOf(IntPtr hwnd)
    {
        var mons = GetMonitors();
        if (mons.Count == 0) return -1;
        var mon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        for (int i = 0; i < mons.Count; i++)
            if (mons[i].Handle == mon) return i;
        return 0;
    }

    /// <summary>
    /// 把窗口搬到下一块显示器。按「相对位置 + 相对大小」映射，而不是搬绝对坐标 ——
    /// 两块屏分辨率不同时，搬绝对坐标会让窗口跑到屏幕外或缩成一条。
    /// 返回提示文案；无法搬（只有一块屏 / 最小化）返回 null。
    /// </summary>
    public static string? MoveToNextMonitor(IntPtr hwnd)
    {
        var mons = GetMonitors();
        if (mons.Count < 2) return null;
        if (IsIconic(hwnd)) return null;                 // 最小化窗口没有"位置"可搬
        int idx = MonitorIndexOf(hwnd);
        if (idx < 0) return null;

        var src = mons[idx].Work;
        var dst = mons[(idx + 1) % mons.Count].Work;
        if (!TryGetFrameBounds(hwnd, out var rc)) return null;

        int w = rc.R - rc.L, h = rc.B - rc.T;
        if (w <= 0 || h <= 0) return null;
        int sw = Math.Max(1, src.R - src.L), sh = Math.Max(1, src.B - src.T);
        int dw = Math.Max(1, dst.R - dst.L), dh = Math.Max(1, dst.B - dst.T);

        double rx = Math.Clamp((rc.L - src.L) / (double)sw, 0, 1);
        double ry = Math.Clamp((rc.T - src.T) / (double)sh, 0, 1);

        if (IsZoomed(hwnd))
        {
            // 最大化窗口不能直接 SetWindowPos：会与最大化状态打架，落点诡异。
            // 先还原、搬到新屏、再最大化，最大化的落点自然跟着新屏走。
            ShowWindowAsync(hwnd, SW_RESTORE);
            int nw = Math.Max(1, (int)Math.Round(w * dw / (double)sw));
            int nh = Math.Max(1, (int)Math.Round(h * dh / (double)sh));
            int nl = dst.L + (int)Math.Round(rx * dw);
            int nt = dst.T + (int)Math.Round(ry * dh);
            SetWindowBounds(hwnd, nl, nt, nl + nw, nt + nh);
            ShowWindowAsync(hwnd, SW_SHOWMAXIMIZED);
        }
        else
        {
            // 尺寸等比缩放到目标屏，并保证完整落在工作区内
            int nw = Math.Clamp((int)Math.Round(w * dw / (double)sw), 200, dw);
            int nh = Math.Clamp((int)Math.Round(h * dh / (double)sh), 120, dh);
            int nl = dst.L + (int)Math.Round(rx * Math.Max(0, dw - nw));
            int nt = dst.T + (int)Math.Round(ry * Math.Max(0, dh - nh));
            SetWindowBounds(hwnd, nl, nt, nl + nw, nt + nh);
        }
        return L.F($"已移到显示器 {(idx + 1) % mons.Count + 1}");
    }
}
