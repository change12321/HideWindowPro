using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using HideWindowPro.Services;

namespace HideWindowPro;

public partial class MainWindow
{
    private void About_Click(object sender, RoutedEventArgs e) => new AboutDialog { Owner = this }.ShowDialog();
}

public partial class AboutDialog : Window
{
    private CancellationTokenSource? _pending;

    public AboutDialog()
    {
        InitializeComponent();
        version.Text = $"v{ReleaseCheck.Current}   ·   Windows x64   ·   .NET {Environment.Version}";
        SourceInitialized += (_, _) => Win32.RoundCorners(new WindowInteropHelper(this).Handle);
        Closed += (_, _) => _pending?.Cancel();
    }

    private void Header_Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void OpenLink(object sender, RoutedEventArgs e)
    {
        var path = ((Button)sender).Tag switch
        {
            "history" => "/releases",
            "issues" => "/issues",
            "latest" => "/releases/latest",
            _ => ""
        };
        try { Process.Start(new ProcessStartInfo(ReleaseCheck.Project + path) { UseShellExecute = true }); }
        catch { status.Text = L.T("无法打开浏览器，请手动访问项目地址。"); }
    }

    internal void ShowRelease(Version latest)
    {
        download.Visibility = latest > ReleaseCheck.Current ? Visibility.Visible : Visibility.Collapsed;
        status.Text = latest > ReleaseCheck.Current ? L.F($"发现新版本 v{latest}，可前往 GitHub 下载。") :
            latest == ReleaseCheck.Current ? L.T("当前已是最新正式版。") :
            L.F($"本地版本高于 GitHub 正式版 v{latest}，无需更新。");
    }

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        if (_pending != null) return;
        using var request = new CancellationTokenSource();
        _pending = request;
        check.IsEnabled = false;
        download.Visibility = Visibility.Collapsed;
        status.Text = L.T("正在检查 GitHub 正式版…");
        try
        {
            var latest = await ReleaseCheck.QueryAsync(request.Token);
            if (!request.IsCancellationRequested) ShowRelease(latest);
        }
        catch (OperationCanceledException)
        {
            if (!request.IsCancellationRequested) status.Text = L.T("连接超时，请稍后重试。");
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        { status.Text = L.T("GitHub 限制了访问，请稍后重试。"); }
        catch (Exception)
        { status.Text = L.T("检查失败，请检查网络或手动查看发布记录。"); }
        finally { _pending = null; check.IsEnabled = true; }
    }
}
