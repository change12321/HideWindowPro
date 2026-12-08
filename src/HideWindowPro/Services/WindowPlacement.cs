namespace HideWindowPro.Services;

/// <summary>
/// 窗口"藏起来之前长什么样"的记录。
/// 两套坐标都要存，因为它们口径不同、各有不可替代的用途：
///  · Nl/Nt/Nr/Nb（WINDOWPLACEMENT.rcNormalPosition）：唯一能表达"最小化 / 最大化"这类状态，
///    但它的坐标与屏幕上看到的窗口矩形不完全一致（Win11 下不带 DWM 的不可见缩放边框）。
///  · Rl/Rt/Rr/Rb（GetWindowRect）：屏幕上肉眼所见的真实矩形，与 SetWindowPos 同一口径，
///    用它还原才能像素级回到原处。吸附（Aero Snap）窗口也靠它才对——吸附时
///    rcNormalPosition 存的是"取消吸附后"的尺寸，拿它还原窗口会突然变样。
/// </summary>
public class PlacementRec
{
    public bool HasPlacement { get; set; }
    public int Nl, Nt, Nr, Nb, ShowCmd;

    public bool HasRect { get; set; }
    public int Rl, Rt, Rr, Rb;
}

/// <summary>隐藏前采集布局、恢复时精确还原。产品与测试程序共用这一份实现。</summary>
public static class WindowPlacement
{
    /// <summary>采集隐藏前的布局（位置 + 最小化/最大化状态）</summary>
    public static void Capture(IntPtr h, PlacementRec p)
    {
        // 必须先填 length，否则 GetWindowPlacement 直接失败
        if (Win32.TryGetPlacement(h, out var wp))
        {
            p.HasPlacement = true;
            p.Nl = wp.NL; p.Nt = wp.NT; p.Nr = wp.NR; p.Nb = wp.NB;
            p.ShowCmd = wp.showCmd;
        }
        if (Win32.TryGetBounds(h, out var rc))
        {
            p.HasRect = true;
            p.Rl = rc.L; p.Rt = rc.T; p.Rr = rc.R; p.Rb = rc.B;
        }
    }

    /// <summary>隐藏前是否为最小化（这类窗口恢复后应仍留在任务栏，不该弹出来）</summary>
    public static bool WasIconic(PlacementRec p, IntPtr h)
        => p.HasPlacement
            ? p.ShowCmd is Win32.SW_SHOWMINIMIZED or Win32.SW_SHOWMINNOACTIVE
            : Win32.IsWindow(h) && Win32.IsIconic(h);

    /// <summary>恢复窗口：尽量像素级回到隐藏前的位置与状态（最小化还给最小化，最大化还给最大化）</summary>
    public static void Restore(IntPtr h, PlacementRec p, bool silent)
    {
        if (!Win32.IsWindow(h)) return;

        // 1) 先让窗口重新可见，但不抢焦点、不改动它当前的状态
        Win32.ShowWindowAsync(h, Win32.SW_SHOWNA);

        bool iconic = WasIconic(p, h);

        // 2) 有记录则按记录还原位置 + 状态
        if (p.HasPlacement)
        {
            int cmd = p.ShowCmd switch
            {
                Win32.SW_SHOWMINIMIZED => Win32.SW_SHOWMINNOACTIVE,   // 原来最小化 → 仍留在任务栏
                Win32.SW_SHOWMINNOACTIVE => Win32.SW_SHOWMINNOACTIVE,
                Win32.SW_SHOWMAXIMIZED => Win32.SW_SHOWMAXIMIZED,     // 原来最大化 → 仍最大化
                _ => Win32.SW_SHOWNORMAL,                             // 原来正常大小 → 回到原位置
            };

            if (cmd == Win32.SW_SHOWNORMAL && p.HasRect)
            {
                // 普通窗口：以 GetWindowRect 的记录为准，SetWindowPos 精确落位。
                // 只校正"普通大小"：最大/最小化交给系统摆位，硬改坐标反而会出错。
                // 副屏被拔掉后记录坐标可能落在可见区域外，不校正窗口就"找不回来"了。
                var (l, t, r, b) = Win32.FitToVisible(p.Rl, p.Rt, p.Rr, p.Rb);
                Win32.TrySetPlacement(h, Win32.SW_SHOWNORMAL, l, t, r, b);  // 先解除最大/最小化状态
                Win32.SetWindowBounds(h, l, t, r, b);                       // 再按真实矩形精确落位
            }
            else
            {
                Win32.TrySetPlacement(h, cmd, p.Nl, p.Nt, p.Nr, p.Nb);
            }
        }
        else if (Win32.IsIconic(h))
        {
            // 没有位置记录但当前是最小化：保持最小化，不要把它弹出来
            Win32.ShowWindowAsync(h, Win32.SW_SHOWMINNOACTIVE);
        }

        // 最小化的窗口不能被置前台（置前台会把它还原成正常窗口）
        if (!silent && !iconic) Win32.SetForegroundWindow(h);
    }
}
