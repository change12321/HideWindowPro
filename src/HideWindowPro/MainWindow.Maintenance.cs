using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using HideWindowPro.Services;
using Microsoft.VisualBasic.FileIO;

namespace HideWindowPro;

public partial class MainWindow
{
    private bool _removing;
    private int _reportId;
    private T MaintenanceControl<T>(string name) where T : FrameworkElement =>
        (T)((FrameworkElement)PanelSettings.Content).FindName(name);

    private async void Maintenance_Loaded(object sender, RoutedEventArgs e)
    {
        int request = ++_reportId;
        var info = MaintenanceControl<TextBlock>("maintenanceInfo");
        MaintenanceControl<Button>("storageSwitch").Content =
            L.T(AppSettings.Portable ? "切回本机模式" : "启用便携模式");
        try
        {
            string startup = StartupRegistration.Read(_settings, Environment.ProcessPath).Message;
            var configured = new[] { _settings.Hide, _settings.ShowLast, _settings.ShowAll, _settings.Summon,
                _settings.Topmost, _settings.Opacity, _settings.MoveMonitor, _settings.Reference }
                .Concat(_settings.Groups.Select(g => g.Hotkey)).Concat(_settings.Scenes.Select(s => s.Hotkey)).Count(k => k.IsSet);
            using var proc = Process.GetCurrentProcess();
            string errors = string.Join(" · ", _hkFailed.Select(f => f()));
            info.Text = $".NET {Environment.Version}   ·   {L.T(IsRunningAsAdmin() ? "管理员" : "普通权限")}   ·   " +
                L.F($"热键已注册 {_registeredCount}/{configured}") + (errors.Length == 0 ? "" : "   ·   " + errors) +
                "\n" + startup + "\n" + L.F($"工作集 {proc.WorkingSet64 / 1048576d:F1} MiB · 私有提交 {proc.PrivateMemorySize64 / 1048576d:F1} MiB") +
                "\n" + L.T(AppSettings.Portable ? "便携模式" : "本机模式") + "   ·   " + AppSettings.Dir;
            var caches = await Task.Run(() => Maintenance.Scan().ToArray());
            if (request != _reportId) return;
            var cleanup = MaintenanceControl<CheckBox>("removeCache");
            cleanup.IsEnabled = caches.Any(c => c.State == "当前版本");
            if (!cleanup.IsEnabled) cleanup.IsChecked = false;
            info.Text += "\n" + L.F($"已识别缓存 {caches.Sum(c => c.Bytes) / 1048576d:F1} MiB · 可清理 {caches.Where(c => c.State == "可清理").Sum(c => c.Bytes) / 1048576d:F1} MiB");
        }
        catch (Exception ex) { if (request == _reportId) info.Text += "\n" + ex.Message; }
    }

    private bool ConfirmMaintenance(string text) => MessageBox.Show(this, text, "baibaiwin",
        MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    private bool RescueNow()
    {
        EndOpacityAdjust();
        opacityPop.IsOpen = false;
        _opApplyTimer?.Stop();
        if (!ReleaseReference()) return false;
        bool ok = Maintenance.Restore(_store, _winStore);
        RefreshHiddenView();
        UpdateNav();
        RefreshWindowList();
        if (!ok) MessageBox.Show(this, L.T("部分项目未恢复，请保留记录并稍后重试。"), "baibaiwin");
        return ok;
    }

    private async void Maintenance_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.IsEnabled = false;
        try
        {
            switch (button.Tag as string)
            {
                case "rescue":
                    if (ConfirmMaintenance(L.T("显示所有隐藏窗口，解除本程序设置的静音、置顶和透明度？")) && RescueNow())
                        ShowStatus(L.T("恢复完成。"));
                    break;
                case "backups":
                    var backups = AppSettings.Backups(AppSettings.Dir);
                    if (backups.Length == 0) { ShowStatus(L.T("设置变更后会保留最近三份有效配置。")); break; }
                    var menu = new ContextMenu { PlacementTarget = button };
                    foreach (string file in backups)
                    {
                        var choice = new MenuItem { Header = File.GetLastWriteTime(file).ToString("yyyy-MM-dd HH:mm:ss.fff"), ToolTip = file };
                        choice.Click += (_, _) => RestoreSnapshot(file);
                        menu.Items.Add(choice);
                    }
                    menu.IsOpen = true;
                    break;
                case "cache":
                    var entries = await Task.Run(() => Maintenance.Scan().ToList());
                    if (_exiting || !IsVisible) return;
                    var eligible = entries.Where(c => c.State == "可清理").ToArray();
                    string preview = Maintenance.CacheRoot + "\n\n" + string.Join("\n", entries);
                    if (eligible.Length == 0) MessageBox.Show(this, preview + "\n\n" + L.T("没有可清理的缓存。"), "baibaiwin");
                    else if (ConfirmMaintenance(preview + "\n\n" + L.T("将可清理的旧缓存移到回收站？再次启动旧版时会重新解压。")))
                    {
                        foreach (var cache in eligible) Maintenance.Clean(cache);
                        ShowStatus(L.T("清理完成。"));
                    }
                    break;
                case "portable":
                    if (!ConfirmMaintenance(L.T("将当前配置复制到以下目录并替换目标配置。恢复窗口后退出，下次启动使用新目录。") + "\n\n" + AppSettings.OtherDir)) return;
                    if (!RescueNow()) return;
                    _settings.SwitchStorage();
                    ForceExit();
                    break;
                case "uninstall":
                    Uninstall(MaintenanceControl<CheckBox>("removeProfile").IsChecked == true);
                    break;
            }
            if (!_exiting) Maintenance_Loaded(sender, e);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "baibaiwin", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { button.IsEnabled = true; }
    }

    private void RestoreSnapshot(string file)
    {
        try
        {
            var snapshot = AppSettings.ReadBackup(file);
            var changes = _settings.DescribeChanges(snapshot);
            if (changes.Count == 0) { ShowStatus(L.T("与当前设置相同。")); return; }
            if (!ConfirmSettingsChanges(L.T("恢复配置备份"), changes, L.T("确认后可用「撤销上次导入」恢复。"))) return;
            _settings.EnsureWritable();
            _settings.SaveUndo();
            snapshot.SaveOrThrow();
            ApplyImportedSettings(snapshot, true);
            if (btnUndoImport != null) btnUndoImport.IsEnabled = true;
            Maintenance_Loaded(this, new RoutedEventArgs());
            ShowStatus(L.T("恢复完成。"));
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "baibaiwin"); }
    }

    private void Uninstall(bool removeProfile)
    {
        var exe = Environment.ProcessPath ?? throw new IOException(L.T("找不到本程序的路径"));
        var files = removeProfile ? Maintenance.ProfileFiles().ToArray() : [];
        var detail = removeProfile ? AppSettings.Dir + "\n" + string.Join("\n", files.Select(f => Path.GetFileName(f))) :
            L.T("保留配置、日志和备份。");
        var cache = MaintenanceControl<CheckBox>("removeCache").IsChecked == true
            ? Maintenance.Scan().SingleOrDefault(c => c.State == "当前版本") : null;
        if (cache == null && MaintenanceControl<CheckBox>("removeCache").IsChecked == true)
        {
            MessageBox.Show(this, L.T("缓存状态已变化，请重新检查。"), "baibaiwin");
            return;
        }
        if (cache != null) detail += "\n" + cache.Path;
        if (!ConfirmMaintenance(L.T("将恢复窗口、移除指向此文件的启动项并退出。Windows 将请求确认删除程序文件。") +
            "\n\n" + exe + "\n\n" + detail + "\n\n" + L.T("保留其他版本、源码和未勾选的内容。"))) return;
        if (!RescueNow()) return;
        StartupRegistration.RemoveOwned();
        if (removeProfile)
        {
            var safe = Maintenance.ProfileFiles().ToHashSet();
            foreach (string file in files.Where(safe.Contains).OrderBy(p => p == AppSettings.Marker))
                FileSystem.DeleteFile(file, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
        }
        else
        {
            _settings.AutoStart = false;
            _settings.SaveOrThrow();
        }
        _removing = true;
        try { UninstallPrompt.Open(exe, cache?.Path); }
        finally { ForceExit(); }
    }
}
