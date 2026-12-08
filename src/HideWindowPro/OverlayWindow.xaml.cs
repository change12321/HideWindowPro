using System.Windows;
using System.Windows.Interop;

namespace HideWindowPro;

/// <summary>
/// 屏幕右下角的小浮层，两种用途：
///  · 调透明度时显示百分比与进度条（调节期间一直存在）
///  · 置顶 / 换屏等一次性操作后闪一秒
/// 不抢焦点是关键：一旦抢了焦点，目标窗口就不是前台了，
/// 用户随后按的滚轮、Esc 全会落到我们自己身上。
/// </summary>
public partial class OverlayWindow : Window
{
    public OverlayWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => Reposition();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var h = new WindowInteropHelper(this).Handle;
        Services.Win32.AddExStyle(h, Services.Win32.WS_EX_NOACTIVATE | Services.Win32.WS_EX_TOOLWINDOW);
    }

    public void ShowOpacity(int percent, string target)
    {
        panelOpacity.Visibility = Visibility.Visible;
        panelMessage.Visibility = Visibility.Collapsed;
        SetPercent(percent);
        UpdateLayout();
        Reposition();
    }

    public void SetPercent(int percent)
    {
        percent = Math.Clamp(percent, 1, 100);
        txtPercent.Text = $"{percent}%";
        colFill.Width = new GridLength(percent, GridUnitType.Star);
        colRest.Width = new GridLength(100 - percent, GridUnitType.Star);
    }

    public void ShowMessage(string text, string sub = "")
    {
        panelOpacity.Visibility = Visibility.Collapsed;
        panelMessage.Visibility = Visibility.Visible;
        txtMessage.Text = text;
        txtMessageSub.Text = sub;
        txtMessageSub.Visibility = string.IsNullOrEmpty(sub) ? Visibility.Collapsed : Visibility.Visible;
        UpdateLayout();
        Reposition();
    }

    /// <summary>贴在主屏工作区右下角，避开任务栏</summary>
    public void Reposition()
    {
        var wa = SystemParameters.WorkArea;
        double h = ActualHeight > 0 ? ActualHeight : 60;
        double w = ActualWidth > 0 ? ActualWidth : Width;
        Left = wa.Right - w - 16;
        Top = wa.Bottom - h - 16;
    }
}
