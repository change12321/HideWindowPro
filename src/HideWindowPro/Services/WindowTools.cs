namespace HideWindowPro.Services;

/// <summary>
/// 对「别人的窗口」做三种改动。三条实现各自都有一处必须防的坑，写在对应方法上。
/// </summary>
public static class WindowTools
{
    // ---------- 置顶 ----------
    /// <summary>
    /// 切换置顶。必须在设置后读回 EXSTYLE 校验：
    /// 独占全屏、部分 UWP / WinUI 窗口会自己把 TOPMOST 位抢回去，
    /// 不校验就会提示"已置顶"而画面毫无变化。
    /// </summary>
    public static bool ToggleTopmost(IntPtr h, WindowStateStore store, uint pid, string title, out string msg)
    {
        if (Win32.IsHungAppWindow(h))
        {
            msg = L.T("窗口暂未响应，请稍后重试");
            return false;
        }

        var previous = store.Find(h);
        bool target = previous is not { Topmost: true } && !Win32.IsTopmost(h);
        if (target && !store.TryPrepareTopmost(h, pid, title))
        {
            msg = L.T("无法保存窗口调节记录，窗口未更改。");
            return false;
        }
        if (target && store.Find(h) == null)
        {
            store.RollBackChange(h, previous);
            msg = L.T("原窗口已关闭");
            return false;
        }
        if (!Win32.SetTopmost(h, target, true, out int err))
        {
            if (target) store.RollBackChange(h, previous);
            // 5 = ERROR_ACCESS_DENIED：对方完整性级别比我们高（任务管理器、以管理员运行的程序）。
            // 这不是 bug，是 Windows 的 UIPI 拦着 —— 只能让本程序也提权。
            msg = err == 5
                ? L.T("该窗口以管理员权限运行，需以管理员身份启动本程序才能置顶")
                : L.T("该窗口拒绝置顶");
            return false;
        }
        if (Win32.IsTopmost(h) != target)
        {
            if (target) store.RollBackChange(h, previous);
            msg = target ? L.T("该窗口拒绝置顶") : L.T("该窗口要求保持置顶");
            return false;
        }

        if (target) store.FinishTopmost(h);
        else store.ClearTopmost(h);
        msg = target ? L.T("已置顶") : L.T("已取消置顶");
        return true;
    }

    // ---------- 透明度 ----------
    /// <summary>
    /// 这个窗口能不能调透明度。
    /// 非分层窗口可以（分层样式我们自己加）；已经分层但读得到 alpha 也可以
    /// （只改 alpha、记下原值，还原时按原值还回去）；
    /// 分层但读不到 alpha = 用的是色键透明（LWA_COLORKEY），alpha 对它没有意义，
    /// 硬改会跟它自己的实现打架 —— 明确拒绝。
    /// </summary>
    public static bool CanAdjustOpacity(IntPtr h)
    {
        if (!Win32.HasLayered(h)) return true;
        return Win32.GetAlpha(h) != null;
    }

    public static bool SetOpacity(IntPtr h, int percent, WindowStateStore store, uint pid, string title, out string msg)
    {
        percent = Math.Clamp(percent, 1, 100);
        if (percent >= 100) return ResetOpacity(h, store, out msg);

        var rec = store.Find(h);
        if (Win32.IsHungAppWindow(h))
        {
            msg = L.T("窗口暂未响应，请稍后重试");
            return false;
        }

        int? previousAppliedAlpha = Win32.GetAlpha(h);
        int oldEx;
        int oldAlpha = 255;
        bool layeredByUs = true;
        bool addLayered = !Win32.HasLayered(h);

        // 判据是「我们真的给它调过透明度」，不是「账本里有这条」：
        // 只置顶过的窗口账本里也有记录，但它的分层样式是我们还没加过的，
        // 按 rec != null 走「已有分层」分支会直接调 SetAlpha 到一个非分层窗口上，
        // 结果就是怎么拖都不生效（而且不报错）。
        if (rec != null && rec.Alpha > 0)
        {
            oldEx = rec.OldExStyle;             // 这个窗口的分层样式是我们加的，只改 alpha
            oldAlpha = rec.OldAlpha;
            layeredByUs = rec.LayeredByUs;
        }
        else if (Win32.HasLayered(h))
        {
            // 窗口本来就分层（别的程序 / 它自己）。读得到 alpha 就接管：
            // 记下原始 alpha，还原时按原值还回去 —— CAD 这种窗口就是这么被落在 72% 的，
            // 以前一律按 255 还原 / 或者干脆拒绝，两种都不对。
            int? cur = Win32.GetAlpha(h);
            if (cur is not int ca)
            {
                msg = L.T("该窗口自己管理透明度");
                return false;
            }
            oldEx = Win32.GetExStyle(h);
            oldAlpha = ca;
            layeredByUs = false;
        }
        else
        {
            oldEx = Win32.GetExStyle(h);
        }

        if (!store.TryPrepareAlpha(h, pid, oldEx, oldAlpha, layeredByUs, percent, title))
        {
            msg = L.T("无法保存窗口调节记录，窗口未更改。");
            return false;
        }

        if (store.Find(h) == null)
        {
            store.RollBackChange(h, rec);
            msg = L.T("原窗口已关闭");
            return false;
        }

        if (addLayered)
        {
            Win32.SetLayered(h, true);
            if (!Win32.HasLayered(h))
            {
                store.RollBackChange(h, rec);
                msg = L.T("该窗口不支持透明度调节");
                return false;
            }
        }

        byte a = (byte)Math.Round(percent * 255 / 100.0);
        bool ok = Win32.SetAlpha(h, a);
        int? back = ok ? Win32.GetAlpha(h) : null;
        if (back is not int got || Math.Abs(got - a) > 2)
        {
            // 没生效：把我们刚加的样式退回去，别留一个"半成品"窗口
            if (addLayered) Win32.SetLayered(h, false);
            else if (previousAppliedAlpha is int previous) Win32.SetAlpha(h, (byte)previous);
            if (addLayered ? !Win32.HasLayered(h) : Win32.GetAlpha(h) == previousAppliedAlpha)
                store.RollBackChange(h, rec);
            msg = L.T("该窗口不支持透明度调节（设置未生效）");
            return false;
        }

        msg = L.F($"不透明度 {percent}%");
        return true;
    }

    public static bool ResetOpacity(IntPtr h, WindowStateStore store, out string msg)
    {
        var rec = store.Find(h);
        if (rec == null || rec.Alpha == 0)
        {
            msg = L.T("不透明度 100%");
            return true;
        }
        // 共用的还原：分层是我们加的 → 去掉并回原样式；本来就是别人的 → 只把原 alpha 还回去
        if (!WindowStateStore.RestoreAlpha(rec))
        {
            msg = !WindowStateStore.IsCurrentWindow(rec)
                ? L.T("原窗口已关闭")
                : Win32.IsHungAppWindow(h)
                    ? L.T("窗口暂未响应，透明度记录已保留，请稍后重试")
                    : L.T("无法还原透明度，可能权限不足或窗口样式已变化；记录已保留");
            return false;
        }
        store.ClearAlpha(h);
        msg = L.F($"不透明度 {(rec.LayeredByUs ? 100 : Math.Round(rec.OldAlpha * 100 / 255.0))}%");
        return true;
    }

    // ---------- 换显示器 ----------
    public static string? MoveToNextMonitor(IntPtr h) => Win32.MoveToNextMonitor(h);

    /// <summary>窗口所在显示器的编号（1 起），读不到返回 0</summary>
    public static int MonitorNumber(IntPtr h)
    {
        int i = Win32.MonitorIndexOf(h);
        return i < 0 ? 0 : i + 1;
    }

    public static int MonitorCount => Win32.GetMonitors().Count;

    /// <summary>百分比 → 255 制 alpha</summary>
    public static byte ToAlpha(int percent) => (byte)Math.Round(Math.Clamp(percent, 1, 100) * 255 / 100.0);
}
