using System.Runtime.InteropServices;
using System.Drawing;

namespace HideWindowPro.Services;

internal sealed class WindowSnap : IDisposable
{
    private delegate void Callback(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr dll,
        Callback callback, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    private readonly Callback _callback;
    private IntPtr _hook, _drag;
    private Win32.RECT _before;
    private uint _pid;

    internal WindowSnap() => _callback = OnMove;
    internal bool Configure(bool enabled)
    {
        if (!enabled) Dispose();
        else if (_hook == IntPtr.Zero)
            _hook = SetWinEventHook(10, 11, IntPtr.Zero, _callback, 0, 0, 2); // MOVESIZESTART/END, skip own process
        return !enabled || _hook != IntPtr.Zero;
    }

    private void OnMove(IntPtr hook, uint evt, IntPtr h, int obj, int child, uint thread, uint time)
    {
        if (hook != _hook || h == IntPtr.Zero || obj != 0 || child != 0) return;
        try
        {
            if (evt == 10)
            {
                _drag = IntPtr.Zero;
                if (!Win32.TryGetBounds(h, out _before) || Win32.IsZoomed(h)) return;
                _pid = Win32.GetRealPid(h);
                _drag = h;
                return;
            }
            if (_drag != h) return;
            _drag = IntPtr.Zero;
            if (_pid == 0 || Win32.GetRealPid(h) != _pid || Win32.IsIconic(h) || Win32.IsZoomed(h) ||
                (Win32.GetAsyncKeyState(0x10) & 0x8000) != 0 || !Win32.TryGetBounds(h, out var r) ||
                r.R-r.L != _before.R-_before.L || r.B-r.T != _before.B-_before.T ||
                (r.L == _before.L && r.T == _before.T) || !Win32.IsWindowVisible(h) ||
                Win32.IsProtectedWindow(h) || Win32.IsHungAppWindow(h) || !Win32.TryGetFrameBounds(h, out var frame)) return;
            var area = System.Windows.Forms.Screen.FromHandle(h).WorkingArea;
            var others = new List<Rectangle>();
            foreach (var w in Win32.EnumCandidateWindows())
                if (w != h && !Win32.IsIconic(w) && !Win32.IsZoomed(w) && Win32.TryGetFrameBounds(w, out var o))
                    others.Add(Rectangle.FromLTRB(o.L,o.T,o.R,o.B));
            var delta = Offset(Rectangle.FromLTRB(frame.L,frame.T,frame.R,frame.B), area, others,
                Math.Max(10, (int)GetDpiForWindow(h) * 12 / 96));
            if (!delta.IsEmpty && Win32.GetRealPid(h) == _pid)
                Win32.SetWindowPos(h, IntPtr.Zero, r.L+delta.X, r.T+delta.Y, 0, 0, 0x4015); // async, no resize, activation or z-order change
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
    }

    internal static Point Offset(Rectangle r, Rectangle area, IEnumerable<Rectangle> others, int range)
    {
        int dx = range+1, dy = range+1;
        void X(int gap) { if (Math.Abs(gap) < Math.Abs(dx)) dx = gap; }
        void Y(int gap) { if (Math.Abs(gap) < Math.Abs(dy)) dy = gap; }
        X(area.Left-r.Left); X(area.Right-r.Right);
        Y(area.Top-r.Top); Y(area.Bottom-r.Bottom);
        foreach (var o in others)
        {
            if (Math.Min(o.Bottom,r.Bottom)-Math.Max(o.Top,r.Top) > 16)
            { X(o.Right-r.Left); X(o.Left-r.Right); }
            if (Math.Min(o.Right,r.Right)-Math.Max(o.Left,r.Left) > 16)
            { Y(o.Bottom-r.Top); Y(o.Top-r.Bottom); }
        }
        return new Point(Math.Abs(dx)<=range ? dx : 0, Math.Abs(dy)<=range && r.Top+dy>=area.Top ? dy : 0);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
        _hook = _drag = IntPtr.Zero;
    }
}
