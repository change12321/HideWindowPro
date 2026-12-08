using System.Runtime.InteropServices;

namespace HideWindowPro.Services;

/// <summary>
/// 全局鼠标低级钩子。两种用途：
///  · 右键点标题栏关闭按钮 → 改为隐藏窗口（返回 true 吞掉这次右键）
///  · 调透明度时接管滚轮（返回 true 吞掉滚动，否则目标窗口的页面会跟着滚走）
/// 钩子回调运行在系统的输入链上，必须立刻返回，不能在里面做耗时操作。
/// </summary>
public class MouseHook : IDisposable
{
    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? lpModuleName);

    private const int WH_MOUSE_LL = 14;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_MOUSEWHEEL = 0x020A;

    private readonly IntPtr _hook;
    private readonly Func<Win32.NativePoint, IntPtr, bool>? _handler;
    private readonly Func<int, bool>? _wheelHandler;
    private readonly LowLevelMouseProc _proc;   // 必须持有委托引用，防止 GC 回收导致回调崩溃

    /// <param name="handler">参数：光标位置、命中的窗口句柄；返回 true 表示已处理（吞掉点击）</param>
    /// <param name="wheelHandler">参数：滚轮增量（正=上滚）；返回 true 表示吞掉这次滚动</param>
    public MouseHook(Func<Win32.NativePoint, IntPtr, bool>? handler, Func<int, bool>? wheelHandler = null)
    {
        _handler = handler;
        _wheelHandler = wheelHandler;
        _proc = Proc;
        _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
    }

    public bool IsInstalled => _hook != IntPtr.Zero;

    private IntPtr Proc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            long msg = wParam.ToInt64();

            if (msg == WM_MOUSEWHEEL && _wheelHandler != null)
            {
                var ms = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                int delta = (short)((ms.mouseData >> 16) & 0xFFFF);
                if (delta != 0 && _wheelHandler(delta))
                    return (IntPtr)1;   // 吞掉滚动，别让目标窗口跟着滚
            }
            else if (msg == WM_RBUTTONDOWN && _handler != null)
            {
                var ms = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                var pt = new Win32.NativePoint { X = ms.pt.x, Y = ms.pt.y };
                var hwnd = Win32.WindowFromPoint(pt);
                if (hwnd != IntPtr.Zero && _handler(pt, hwnd))
                    return (IntPtr)1;   // 吞掉本次右键，阻止触发系统菜单/关闭
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public NativePointRaw pt;
        public uint mouseData, flags, time;
        public IntPtr extraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePointRaw { public int x, y; }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
    }
}
