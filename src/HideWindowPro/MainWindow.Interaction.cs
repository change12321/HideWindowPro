using HideWindowPro.Services;
using System.Windows;
using System.Windows.Controls;

namespace HideWindowPro;

public partial class MainWindow
{
    private readonly ReferenceLayer _reference = new();
    private readonly WindowSnap _snap = new();
    private TextBox txtReferenceKey = null!;

    private void ToggleReference(IntPtr target = default)
    {
        if (_reference.Active)
        {
            ReleaseReference();
            return;
        }
        EndOpacityAdjust(applyPending: true);
        _opApplyTimer?.Stop();
        opacityPop.IsOpen = false;
        if (target == IntPtr.Zero && !TryGetTargetWindow(out target, out _, out _)) return;
        bool enabled = _reference.Enable(target, _settings.ReferenceOpacity);
        RefreshTray();
        RefreshWindowList();
        if (enabled && IsVisible && PanelWindows.Visibility == Visibility.Visible) SetSegment(true);
        string msg = L.T(enabled ? "参考层已开启，再按热键或从托盘退出" : "无法开启参考层，请检查窗口权限和透明度支持。");
        if (IsVisible) ShowStatus(msg);
        else Flash(msg);
    }

    private bool ReleaseReference()
    {
        bool ok = _reference.Restore();
        RefreshTray();
        RefreshWindowList();
        if (!ok) NotifyRecoveryProblem(L.T("参考层未恢复，请检查权限后重试。"));
        else if (IsVisible) ShowStatus(L.T("已退出参考层"));
        else QueueAdjustmentTrim();
        return ok;
    }

    private void Reference_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is not WindowRow row || !WindowIdentity.Matches(row.Handle, row.Pid, 0)) return;
        if (_reference.Active && !_reference.Owns(row.Handle))
        {
            ShowStatus(L.T("请先退出当前参考层。"));
            return;
        }
        ToggleReference(row.Handle);
    }

    private void RefreshInteraction()
    {
        MaintenanceControl<CheckBox>("snapWindows").IsChecked = _settings.SnapWindows;
        MaintenanceControl<CheckBox>("trayHide").IsChecked = _settings.TrayHide;
        MaintenanceControl<CheckBox>("trayShow").IsChecked = _settings.TrayShow;
        MaintenanceControl<CheckBox>("trayGroups").IsChecked = _settings.TrayGroups;
        MaintenanceControl<CheckBox>("trayScenes").IsChecked = _settings.TrayScenes;
        MaintenanceControl<ComboBox>("trayDouble").SelectedIndex = _settings.TrayDouble;
        MaintenanceControl<ComboBox>("trayMiddle").SelectedIndex = _settings.TrayMiddle;
        MaintenanceControl<Slider>("layerAlpha").Value = _settings.ReferenceOpacity;
    }

    private void Interaction_Click(object sender, RoutedEventArgs e) => SaveInteraction();
    private void Interaction_Selected(object sender, SelectionChangedEventArgs e) => SaveInteraction();
    private void Interaction_Alpha(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!((Slider)sender).IsMouseCaptureWithin) SaveInteraction();
    }

    private void AlphaReleased(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if ((int)((Slider)sender).Value != _settings.ReferenceOpacity) SaveInteraction();
    }

    private void SaveInteraction()
    {
        if (_loading || PanelSettings.Content == null) return;
        _settings.SnapWindows = MaintenanceControl<CheckBox>("snapWindows").IsChecked == true;
        _settings.TrayHide = MaintenanceControl<CheckBox>("trayHide").IsChecked == true;
        _settings.TrayShow = MaintenanceControl<CheckBox>("trayShow").IsChecked == true;
        _settings.TrayGroups = MaintenanceControl<CheckBox>("trayGroups").IsChecked == true;
        _settings.TrayScenes = MaintenanceControl<CheckBox>("trayScenes").IsChecked == true;
        _settings.TrayDouble = Math.Max(0, MaintenanceControl<ComboBox>("trayDouble").SelectedIndex);
        _settings.TrayMiddle = Math.Max(0, MaintenanceControl<ComboBox>("trayMiddle").SelectedIndex);
        _settings.ReferenceOpacity = (int)MaintenanceControl<Slider>("layerAlpha").Value;
        ConfigureSnap();
        RefreshTray();
        _settings.Save();
    }

    private void ConfigureSnap()
    {
        if (_snap.Configure(_settings.SnapWindows)) return;
        _settings.SnapWindows = false;
        if (PanelSettings.Content != null) MaintenanceControl<CheckBox>("snapWindows").IsChecked = false;
        NotifyRecoveryProblem(L.T("无法启用窗口吸附。"));
    }
}
