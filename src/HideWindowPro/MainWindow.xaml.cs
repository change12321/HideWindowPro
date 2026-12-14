using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using HideWindowPro.Services;
using Microsoft.Win32;

namespace HideWindowPro;

public partial class MainWindow : Window
{
    private AppSettings _settings;
    private readonly HiddenStore _store = new();
    private TrayIconService? _tray;
    private MouseHook? _mouseHook;
    private IntPtr _hwnd;
    private const int HotHide = 1, HotShowLast = 2, HotShowAll = 3, HotSummon = 4,
                      HotTopmost = 5, HotOpacity = 6, HotMoveMonitor = 7, HotEndOpacity = 8, HotReference = 9;
    private const int HotGroupBase = 100, HotSceneBase = 300;
    private readonly Dictionary<int, bool> _hkStatus = new();
    private readonly List<Func<string>> _hkFailed = new();   // 被别的程序占用、注册失败的热键名

    // ---------- v1.3 窗口调节 ----------
    private readonly WindowStateStore _winStore = new();
    private readonly System.Collections.ObjectModel.ObservableCollection<WindowRow> _rows = new();
    private System.ComponentModel.ICollectionView? _winView;
    private TopmostOutline? _outline;
    private OverlayWindow? _overlay;
    private MouseHook? _wheelHook;
    private bool _showAdjusted = true;          // 分段：已调节 / 未调节
    private WindowRow? _popRow;                 // 滑条当前作用的行
    private bool _suppressSlider;
    private bool _editingPop;                   // 用户正在弹层里手打百分比，别用滑条的值覆盖他
    private System.Windows.Threading.DispatcherTimer? _opApplyTimer;

    // 透明度调节态（按下热键后，滚轮连续调；再按一次或 4 秒不动结束）
    private IntPtr _opTarget;
    private uint _opPid;
    private string _opTitle = "";
    private int _opPercent = 100;
    private System.Windows.Threading.DispatcherTimer? _opEndTimer;
    private System.Windows.Threading.DispatcherTimer? _flashTimer;
    private DispatcherTimer? _adjustmentTrimTimer;
    private DispatcherTimer? _escapePollTimer;
    private bool _escapeRegistered;
    private int _opSession;
    private bool _wheelUpdateQueued;

    // 置顶守护：外部程序会把 WS_EX_TOPMOST 位悄悄抹掉，我们负责补回去
    private System.Windows.Threading.DispatcherTimer? _guardTimer;
    private readonly Dictionary<IntPtr, (int Fails, DateTime NextTry)> _guardRetry = new();
    private System.Windows.Threading.DispatcherTimer? _mainTimer;      // 2 秒主循环，退出时要停
    private System.Windows.Threading.DispatcherTimer? _wheelApplyTimer; // 滚轮合并下发

    // 导航悬停提示
    private System.Windows.Threading.DispatcherTimer? _navTipTimer;
    private bool _loading = true;
    private readonly Dictionary<int, Func<string>> _hotkeyErrors = new();
    private Button btnUndoImport = null!;
    private Button btnRepairStartup = null!;
    private TextBlock txtStartupStatus = null!;

    private ListBox lstGroups = null!;
    private StackPanel GroupDetail = null!;
    private TextBox txtGroupName = null!;
    private TextBox txtGroupKey = null!;
    private CheckBox chkGroupMute = null!;
    private CheckBox chkPreventShow = null!;
    private ItemsControl lstGroupPrograms = null!;
    private TextBlock txtGroupHint = null!;
    private Border segAdjusted = null!;
    private TextBlock txtSegAdjusted = null!;
    private Border segTodo = null!;
    private TextBlock txtSegTodo = null!;
    private Button btnResetTop = null!;
    private Button btnResetAlpha = null!;
    private ItemsControl lstWindows = null!;
    private Button showAvailable = null!;
    private TextBlock txtWinEmpty = null!;
    private ComboBox cmbLanguage = null!;
    private TextBox txtHideKey = null!;
    private TextBox txtShowLastKey = null!;
    private TextBox txtShowAllKey = null!;
    private TextBox txtSummonKey = null!;
    private TextBox txtTopmostKey = null!;
    private TextBox txtOpacityKey = null!;
    private TextBox txtMoveKey = null!;
    private StackPanel pnlOutlineColors = null!;
    private TextBlock txtAdminState = null!;
    private Button btnElevate = null!;
    private CheckBox chkRClickClose = null!;
    private CheckBox chkMuteOnHide = null!;
    private CheckBox chkCloseToTray = null!;
    private CheckBox chkProtect = null!;
    private CheckBox chkAutoStart = null!;
    private CheckBox chkSilentStart = null!;
    private TextBox txtAutoShow = null!;
    private CheckBox chkLight = null!;
    private ItemsControl lstScenes = null!;

    public MainWindow(AppSettings settings)
    {
        L.Apply(settings.Language);
        _store.SaveFailed += () => NotifyRecoveryProblem(L.T("无法保存窗口恢复记录，请检查配置目录。"));
        InitializeComponent();
        appVersion.ToolTip = AppSettings.Dir;
        appVersion.Text = $"baibaiwin   ·   v{typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";
        try   // 用 exe 内嵌图标作为窗口/任务栏图标
        {
            using var ico = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
            if (ico != null)
                Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                    ico.Handle, System.Windows.Int32Rect.Empty,
                    System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
        }
        catch { }

        _settings = settings;
        _settings.SaveCompleted += SettingsSaveCompleted;
        if (_settings.LoadFailed)
        {
            txtConfigWarning.Text = L.T("配置读取失败，正在使用默认设置。请检查配置目录。");
            txtConfigWarning.Visibility = Visibility.Visible;
        }
        opacityPop.Closed += (_, _) =>
        {
            _popRow = null;
            RefreshWindowList();
        };

        RefreshHiddenView();
        UpdateNav();
        _loading = false;

        // 启动时直接打开指定页面（HWP_START_PANEL=main|groups|windows|settings）。
        // 只是省掉一次点击，命令行 / 快捷方式里都能用。
        var startPanel = Environment.GetEnvironmentVariable("HWP_START_PANEL");
        if (!string.IsNullOrEmpty(startPanel))
            Dispatcher.BeginInvoke(() => SwitchPanel(startPanel));

        _mainTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _mainTimer.Tick += (_, _) => OnTick();
        _mainTimer.Start();
        Activated += (_, _) => { if (PanelSettings.IsVisible) RefreshStartupStatus(); };
    }

    private void LoadPanel(ContentControl panel)
    {
        if (panel.Content != null) return;

        var template = (DataTemplate)FindResource(panel.Name + "Template");
        var content = (FrameworkElement)template.LoadContent();
        panel.Content = content;
        switch (panel.Name)
        {
            case nameof(PanelGroups):
                lstGroups = (ListBox)content.FindName(nameof(lstGroups));
                btnUndoImport = (Button)content.FindName(nameof(btnUndoImport));
                btnUndoImport.IsEnabled = File.Exists(AppSettings.UndoFile);
                GroupDetail = (StackPanel)content.FindName(nameof(GroupDetail));
                txtGroupName = (TextBox)content.FindName(nameof(txtGroupName));
                txtGroupKey = (TextBox)content.FindName(nameof(txtGroupKey));
                chkGroupMute = (CheckBox)content.FindName(nameof(chkGroupMute));
                chkPreventShow = (CheckBox)content.FindName(nameof(chkPreventShow));
                lstGroupPrograms = (ItemsControl)content.FindName(nameof(lstGroupPrograms));
                txtGroupHint = (TextBlock)content.FindName(nameof(txtGroupHint));

                break;
            case nameof(PanelWindows):
                segAdjusted = (Border)content.FindName(nameof(segAdjusted));
                txtSegAdjusted = (TextBlock)content.FindName(nameof(txtSegAdjusted));
                segTodo = (Border)content.FindName(nameof(segTodo));
                txtSegTodo = (TextBlock)content.FindName(nameof(txtSegTodo));
                btnResetTop = (Button)content.FindName(nameof(btnResetTop));
                btnResetAlpha = (Button)content.FindName(nameof(btnResetAlpha));
                lstWindows = (ItemsControl)content.FindName(nameof(lstWindows));
                showAvailable = (Button)content.FindName(nameof(showAvailable));
                txtWinEmpty = (TextBlock)content.FindName(nameof(txtWinEmpty));
                _winView = System.Windows.Data.CollectionViewSource.GetDefaultView(_rows);
                _winView.Filter = o => o is WindowRow row && row.IsAdjusted == _showAdjusted;
                lstWindows.ItemsSource = _winView;
                RefreshSegments();
                break;
            case nameof(PanelSettings):
                cmbLanguage = (ComboBox)content.FindName(nameof(cmbLanguage));
                txtHideKey = (TextBox)content.FindName(nameof(txtHideKey));
                txtShowLastKey = (TextBox)content.FindName(nameof(txtShowLastKey));
                txtShowAllKey = (TextBox)content.FindName(nameof(txtShowAllKey));
                txtSummonKey = (TextBox)content.FindName(nameof(txtSummonKey));
                txtTopmostKey = (TextBox)content.FindName(nameof(txtTopmostKey));
                txtOpacityKey = (TextBox)content.FindName(nameof(txtOpacityKey));
                txtReferenceKey = (TextBox)content.FindName(nameof(txtReferenceKey));
                txtMoveKey = (TextBox)content.FindName(nameof(txtMoveKey));
                pnlOutlineColors = (StackPanel)content.FindName(nameof(pnlOutlineColors));
                txtAdminState = (TextBlock)content.FindName(nameof(txtAdminState));
                btnElevate = (Button)content.FindName(nameof(btnElevate));
                chkRClickClose = (CheckBox)content.FindName(nameof(chkRClickClose));
                chkMuteOnHide = (CheckBox)content.FindName(nameof(chkMuteOnHide));
                chkCloseToTray = (CheckBox)content.FindName(nameof(chkCloseToTray));
                chkProtect = (CheckBox)content.FindName(nameof(chkProtect));
                chkAutoStart = (CheckBox)content.FindName(nameof(chkAutoStart));
                txtStartupStatus = (TextBlock)content.FindName(nameof(txtStartupStatus));
                btnRepairStartup = (Button)content.FindName(nameof(btnRepairStartup));
                chkSilentStart = (CheckBox)content.FindName(nameof(chkSilentStart));
                txtAutoShow = (TextBox)content.FindName(nameof(txtAutoShow));
                chkLight = (CheckBox)content.FindName(nameof(chkLight));
                lstScenes = (ItemsControl)content.FindName(nameof(lstScenes));
                RefreshSettingsControls();
                RefreshKeyBoxes();
                BuildOutlineColorPicker();
                RefreshAdminState();
                break;
        }
    }

    private void RefreshSettingsControls()
    {
        if (PanelSettings.Content == null) return;
        _loading = true;
        try
        {
            RefreshInteraction();
            cmbLanguage.SelectedValue = _settings.Language;
            chkCloseToTray.IsChecked = _settings.CloseToTray;
            chkAutoStart.IsChecked = _settings.AutoStart;
            chkSilentStart.IsChecked = _settings.SilentStart;
            chkRClickClose.IsChecked = _settings.RClickCloseHide;
            chkMuteOnHide.IsChecked = _settings.MuteOnHide;
            chkProtect.IsChecked = _settings.ProtectCoreWindows;
            chkLight.IsChecked = _settings.Theme == "Light";
            txtAutoShow.Text = _settings.AutoShowMinutes.ToString();
        }
        finally { _loading = false; }
    }

    internal void StartHidden()
    {
        // 建立热键和托盘所需的句柄，避免静默启动先绘制主窗口。
        new WindowInteropHelper(this).EnsureHandle();
        QueueAdjustmentTrim();
    }

    internal void RevealMainWindow()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (!Activate()) Win32.TryActivate(_hwnd);
        RefreshWindowList();
    }

    private void HideToTray()
    {
        Hide();
        EndOpacityAdjust();
        ReleaseWindowRows();
        QueueAdjustmentTrim();
    }

    private void ReleaseWindowRows()
    {
        opacityPop.IsOpen = false;
        if (_rows.Count != 0) _rows.Clear();
        IconCache.Clear();
    }

    private void OnTick()
    {
        if (_reference.Expired) ReleaseReference();
        _store.RetryPendingSave();
        _winStore.RetryPendingSave();
        bool winPageOpen = IsVisible && PanelWindows.Visibility == Visibility.Visible;

        // 没有隐藏项、也没开窗口调节页时，这个定时器无事可做 —— 而这恰恰是绝大部分时间。
        // 之前每 2 秒无条件跑 Cleanup + 两次 ToList 分配 + 刷新 UI，纯属空耗。
        if (_store.Items.Count == 0 && !winPageOpen) return;

        if (_store.Items.Count > 0)
        {
            _store.Cleanup(ReleaseMute);
            foreach (var item in _store.Items.Where(item => item.RestoreRequested && Win32.IsWindowVisible(item.Handle)).ToList())
                if (IsSameWindow(item)) CompleteRestore(item);
            if (_store.Items.Count > 0)
            {
                // 定时自动恢复（防忘记导致窗口找不回）
                if (_settings.AutoShowMinutes > 0)
                    foreach (var it in _store.Items.ToList())
                        if ((DateTime.Now - it.HiddenAt).TotalMinutes >= _settings.AutoShowMinutes)
                            ShowItem(it, silent: true);

                // 防止弹回：被分组隐藏的窗口若再次可见则重新隐藏
                foreach (var it in _store.Items.ToList())
                {
                    if (!it.RestoreRequested && it.GroupId is int gi && gi < _settings.Groups.Count
                        && _settings.Groups[gi].PreventShow
                        && IsSameWindow(it) && Win32.IsWindowVisible(it.Handle))
                        Win32.ShowWindowAsync(it.Handle, Win32.SW_HIDE);
                }
            }
            RefreshHiddenView();
            UpdateNav();
        }

        // 只在页面可见时扫：切走之后就该彻底安静，不该在后台每 2 秒枚举一遍全系统窗口
        if (winPageOpen) RefreshWindowList();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        Win32.RoundCorners(_hwnd);
        var src = HwndSource.FromHwnd(_hwnd)!;
        src.AddHook(WndProc);
        RegisterAllHotkeys();
        _tray = new TrayIconService(
            RevealMainWindow,
            () => ShowAll(), HideActive, ForceExit, _settings);
        InstallMouseHook();
        RefreshTray();

        // 恢复上次的隐藏记录（崩溃/重启后仍能找到窗口）
        int restored = _store.LoadFromDisk();
        if (restored > 0)
        {
            RefreshHiddenView();
            UpdateNav();
        }

        // 窗口调节账本。第一件事永远是「把上次遗留的半透明还原」：
        // 上一个进程可能是被强杀 / 蓝屏的，那些窗口还卡在半透明，用户自己救不回来。
        ConfigureSnap();
        bool recovered = _reference.Restore();
        if (!recovered) { RefreshTray(); NotifyRecoveryProblem(L.T("参考层未恢复，请检查权限后重试。")); }
        _winStore.Load();
        int fixedAlpha = recovered ? _winStore.RecoverOnStart() : 0;
        _outline = new TopmostOutline(() => _winStore.Items, _settings.OutlineColor, QueueAdjustmentTrim);
        StartTopmostGuard();
        _winStore.TopmostChanged += SyncTopmostTimers;
        SyncTopmostTimers();
        int unresolvedAlpha = _winStore.Items.Count(record => record.Alpha > 0);
        if (unresolvedAlpha > 0)
            Dispatcher.BeginInvoke(() => ShowStatus(L.F($"有 {unresolvedAlpha} 个窗口的透明度尚未恢复，可在窗口调节页重试。")));
        else if (fixedAlpha > 0)
            Dispatcher.BeginInvoke(() => ShowStatus(L.F($"已还原 {fixedAlpha} 个窗口的透明度")));
    }

    // ---------- 鼠标钩子回调 ----------
    private bool OnRightClickClose(Win32.NativePoint pt, IntPtr hwnd)
    {
        if (!_settings.RClickCloseHide) return false;
        // Win11 标题栏辅助窗口(TITLE_BAR_SCAFFOLDING)会挡住命中，向上追溯真实顶层窗口
        IntPtr[] candidates =
        {
            hwnd,
            Win32.GetAncestor(hwnd, Win32.GA_ROOT),
            Win32.GetAncestor(hwnd, Win32.GA_ROOTOWNER),
        };
        foreach (var c in candidates)
        {
            if (c == IntPtr.Zero || c == _hwnd) continue;
            if (!Win32.IsWindowVisible(c) || Win32.IsCloaked(c)) continue;
            if (string.IsNullOrEmpty(Win32.GetWindowTitle(c))) continue;
            if (!Win32.IsPointOnCloseButton(c, pt)) continue;
            return HideWindow(c, null);
        }
        return false;
    }

    // ---------- 托盘 / 热键 ----------
    private void RefreshTray()
    {
        try
        {
            _tray?.Update(
                _settings.Groups.Select((g, i) => (g.Name, (Action)(() => ToggleGroup(i)))).ToList(),
                _settings.Scenes.Select((s, i) => (s.Name, (Action)(() => ToggleScene(i)))).ToList(),
                _store.Items.Count, _settings, ShowLast, _reference.Active ? () => ReleaseReference() : null);
        }
        catch { }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0312) // WM_HOTKEY
        {
            int id = wParam.ToInt32();
            if (id >= HotSceneBase)
            {
                int idx = id - HotSceneBase;
                if (idx < _settings.Scenes.Count) ToggleScene(idx);
            }
            else if (id >= HotGroupBase)
            {
                int idx = id - HotGroupBase;
                if (idx < _settings.Groups.Count) ToggleGroup(idx);
            }
            else
            {
                switch (id)
                {
                    case HotHide: HideActive(); break;
                    case HotShowLast: ShowLast(); break;
                    case HotShowAll: ShowAll(); break;
                    case HotTopmost: HotkeyToggleTopmost(); break;
                    case HotOpacity: HotkeyOpacity(); break;
                    case HotEndOpacity: EndOpacityAdjust(applyPending: true); break;
                    case HotReference: ToggleReference(); break;
                    case HotMoveMonitor: HotkeyMoveMonitor(); break;
                    case HotSummon:
                        RevealMainWindow();
                        break;
                }
            }
            handled = true;
        }
        return IntPtr.Zero;
    }

    private int _registeredCount;
    private void RegisterAllHotkeys()
    {
        _registeredCount = 0;
        _hkFailed.Clear();
        _hotkeyErrors.Clear();
        for (int id = HotHide; id <= HotMoveMonitor; id++) Win32.UnregisterHotKey(_hwnd, id);
        for (int i = 0; i < 50; i++) Win32.UnregisterHotKey(_hwnd, HotGroupBase + i);
        for (int i = 0; i < 50; i++) Win32.UnregisterHotKey(_hwnd, HotSceneBase + i);

        Register(HotHide, "隐藏当前窗口", _settings.Hide);
        Register(HotShowLast, "显示最近隐藏", _settings.ShowLast);
        Register(HotShowAll, "全部显示", _settings.ShowAll);
        Register(HotSummon, "呼出主窗口", _settings.Summon);
        Register(HotTopmost, "置顶 / 取消置顶", _settings.Topmost);
        Register(HotOpacity, "透明度调节", _settings.Opacity);
        Win32.UnregisterHotKey(_hwnd, HotReference);
        Register(HotReference, "参考层", _settings.Reference);
        Register(HotMoveMonitor, "切换到下一块屏", _settings.MoveMonitor);

        _hkStatus.Clear();

        for (int i = 0; i < _settings.Groups.Count && i < 50; i++)
        {
            var hk = _settings.Groups[i].Hotkey;
            _hkStatus[i] = hk.IsSet && TryRegisterHotKey(HotGroupBase + i, hk.Mods, hk.Key);
            if (hk.IsSet && !_hkStatus[i] && HotkeyText.Danger(hk.Mods, hk.Key) == null)
                {
                    var name = _settings.Groups[i].Name;
                    _hkFailed.Add(() => L.F($"分组「{name}」"));
                }
        }
        for (int i = 0; i < _settings.Scenes.Count && i < 50; i++)
        {
            var hk = _settings.Scenes[i].Hotkey;
            if (hk.IsSet && !TryRegisterHotKey(HotSceneBase + i, hk.Mods, hk.Key)
                && HotkeyText.Danger(hk.Mods, hk.Key) == null)
                {
                    var name = _settings.Scenes[i].Name;
                    _hkFailed.Add(() => L.F($"场景「{name}」"));
                }
        }

        RefreshHotkeyHint();
    }

    private void RefreshHotkeyHint()
    {
        string hint = string.Join(" · ", new[]
        {
            (L.T("隐藏"), _settings.Hide), (L.T("恢复"), _settings.ShowLast),
            (L.T("全显"), _settings.ShowAll), (L.T("呼出"), _settings.Summon),
        }.Where(item => item.Item2.IsSet).Select(item => $"{item.Item1}：{item.Item2.Display}"));
        // 注册失败以前是静默的：界面显示着一个热键，按下去却毫无反应。
        // 把占用情况常驻在提示行里，用户才知道该换一个键。
        if (_hkFailed.Count > 0)
            hint += L.F($"{(hint.Length > 0 ? " · " : "")}热键被占用：{string.Join("、", _hkFailed.Select(name => name()))}");
        txtHint.Text = hint;
        if (_store.Items.Count == 0)
            txtEmptySub.Text = _settings.Hide.IsSet ? L.T("按全局热键即可瞬间隐藏当前窗口") : L.T("可在设置中绑定隐藏窗口热键");
    }

    private void Register(int id, string name, HotkeySetting s)
    {
        if (!s.IsSet) return;
        // 危险组合只跳过注册，绝不改写配置：用户在设置页里看到的是他自己设的值。
        string? error = HotkeyText.Danger(s.Mods, s.Key);
        if (error == null && TryRegisterHotKey(id, s.Mods, s.Key)) return;
        _hotkeyErrors[id] = () => HotkeyText.Danger(s.Mods, s.Key) ?? L.T("注册失败：此组合键可能已被其他程序占用。");
        _hkFailed.Add(() => L.T(name));
    }

    /// <summary>统一的注册入口：危险组合一律不注册，其余交给系统</summary>
    private bool TryRegisterHotKey(int id, uint mods, uint vk)
    {
        if (HotkeyText.Danger(mods, vk) != null || !Win32.RegisterHotKey(_hwnd, id, mods | Win32.MOD_NOREPEAT, vk)) return false;
        _registeredCount++;
        return true;
    }

    // ---------- 核心动作 ----------
    private void HideActive()
    {
        var hwnd = Win32.GetForegroundWindow();
        HideWindow(hwnd, null);
    }

    /// <summary>统一隐藏入口：校验、误藏保护、记住布局、抓缩略图、按需静音、执行隐藏并入列表</summary>
    private bool HideWindow(IntPtr hwnd, int? groupId)
    {
        if (hwnd == IntPtr.Zero || hwnd == _hwnd) return false;
        if (_reference.Owns(hwnd) && !ReleaseReference()) return false;
        if (!Win32.IsWindowVisible(hwnd) || Win32.IsCloaked(hwnd)) return false;

        var title = Win32.GetWindowTitle(hwnd);
        if (string.IsNullOrEmpty(title)) return false;

        if (_settings.ProtectCoreWindows && Win32.IsProtectedWindow(hwnd))
        {
            ShowStatus(L.T("已跳过：桌面 / 任务栏 / 任务管理器等关键窗口受保护"));
            return false;
        }

        var (pid, proc, _) = GetProcInfo(hwnd);

        var item = new HiddenItem
        {
            Handle = hwnd, Pid = pid, Title = title, Process = proc,
            GroupId = groupId, HiddenAt = DateTime.Now,
        };
        // 抓缩略图：仅当前台可见时抓（否则截到的可能是遮挡窗口）
        try
        {
            if (Win32.GetForegroundWindow() == hwnd) item.Thumb = Win32.CaptureThumbnail(hwnd, 128);
        }
        catch { }

        // 记住隐藏前的布局：屏幕真实矩形 + 最小化/最大化状态
        WindowPlacement.Capture(hwnd, item.Placement);
        bool mute = groupId is int gi && gi < _settings.Groups.Count && _settings.Groups[gi].MuteOnHide
                    || _settings.MuteOnHide;
        List<string>? sessionsToMute = null;
        if (mute)
        {
            item.ProcessStart = WindowIdentity.ProcessStart(pid);
            var shared = _store.Items.FirstOrDefault(other =>
                other.Pid == pid && other.MutedByUs && other.CanReleaseMute);
            if (shared != null)
            {
                item.MutedByUs = true;
                item.MutedAudioSessions = shared.MutedAudioSessions;
            }
            else
            {
                sessionsToMute = AudioMute.CaptureUnmutedSessions(pid);
                item.MutedByUs = sessionsToMute.Count > 0;
                item.MutedAudioSessions = sessionsToMute;
            }
        }

        if (!_store.TryAdd(item))
        {
            NotifyRecoveryProblem(L.T("无法写入恢复记录，窗口未隐藏。请检查配置目录。"));
            return false;
        }

        if (!IsSameWindow(item) || !Win32.ShowWindowAsync(hwnd, Win32.SW_HIDE))
        {
            _store.Remove(item);
            NotifyRecoveryProblem(L.T("窗口未隐藏，请重试。"));
            return false;
        }

        if (sessionsToMute is { Count: > 0 }) AudioMute.SetSessionsMute(pid, sessionsToMute, true);
        RefreshHiddenView();
        UpdateNav();
        return true;
    }

    private void ShowLast()
    {
        var item = _store.Last(ReleaseMute);
        if (item != null) ShowItem(item);
    }

    private bool ShowItem(HiddenItem item, bool silent = false)
    {
        if (!IsSameWindow(item))
        {
            ReleaseMute(item);
            _store.Remove(item);
            RefreshHiddenView();
            UpdateNav();
            if (!silent) ShowStatus(L.T("原窗口已关闭，已清理记录。"));
            return false;
        }
        if (Win32.IsHungAppWindow(item.Handle))
        {
            if (!silent) ShowStatus(L.T("窗口暂未响应，记录已保留，请稍后重试。"));
            return false;
        }

        WindowPlacement.Restore(item.Handle, item.Placement, silent);
        if (IsSameWindow(item) && Win32.IsWindowVisible(item.Handle))
        {
            CompleteRestore(item);
            return true;
        }

        // ShowWindowAsync returns before the target thread processes the request.
        item.RestoreRequested = true;
        if (!silent) ShowStatus(L.T("窗口尚未恢复，已保留记录，可以稍后重试。"));
        return false;
    }

    private void CompleteRestore(HiddenItem item)
    {
        ReleaseMute(item);
        _store.Remove(item);
        RefreshHiddenView();
        UpdateNav();
    }


    /// <summary>
    /// 归还这个窗口占用的"静音责任"。只有当初是我们静音的才动它；
    /// 同一进程还有隐藏记录负责静音时，保留对应会话的静音状态。
    /// </summary>
    private void ReleaseMute(HiddenItem item)
    {
        if (!item.MutedByUs) return;
        item.MutedByUs = false;
        if (item.CanReleaseMute && !_store.Items.Any(other =>
            other.Pid == item.Pid && other.MutedByUs && other.CanReleaseMute))
            AudioMute.Restore(item.Pid, item.MutedAudioSessions);
    }

    private void NotifyRecoveryProblem(string message)
    {
        if (IsVisible) ShowStatus(message);
        else _tray?.ShowWarning(message);
    }

    private void ShowAll()
    {
        _store.Cleanup(ReleaseMute);
        int total = _store.Items.Count;
        int restored = 0;
        _store.BeginBatch();
        try
        {
            foreach (var item in _store.Items.ToList())
                if (ShowItem(item, silent: total > 1)) restored++;
        }
        finally { _store.EndBatch(); }
        int pending = _store.Items.Count;
        if (pending > 0) ShowStatus(L.F($"已恢复 {restored} 个窗口，{pending} 个尚未恢复，记录已保留。"));
        else if (total > 0) ShowStatus(L.F($"已恢复 {restored} 个窗口"));
    }


    private System.Windows.Threading.DispatcherTimer? _statusTimer;

    /// <summary>
    /// 在窗口底部闪一行提示，取代会变成系统通知的托盘气泡。
    /// 主窗口不可见时直接静默 —— 这类操作反馈不值得打断用户。
    /// </summary>
    private void ShowStatus(string text)
    {
        if (!IsVisible) return;
        txtStatus.Text = text;
        txtStatus.Visibility = Visibility.Visible;
        _statusTimer?.Stop();
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (!ReferenceEquals(_statusTimer, t)) return;
            txtStatus.Text = "";
            txtStatus.Visibility = Visibility.Collapsed;
        };
        _statusTimer = t;
        t.Start();
    }

    // ==================== 窗口调节 ====================
    private int _totalWindows, _adjustedCount;

    /// <summary>
    /// 置顶守护。
    ///
    /// 起因：AutoCAD 置顶后，切到别的窗口 / 换图纸，TOPMOST 位会被它自己抹掉
    /// （MDI 框架在激活时重排 z 序，走的是 SetWindowPos + 重建样式）。
    /// 用户看到的就是「点了置顶，点别的地方就没了」。
    ///
    /// 这个位在窗口外部是随时可能被改的，所以不能只设一次就算完 ——
    /// 既然答应了「这个窗口置顶」，就得每秒钟确认一次，掉了就补回去。
    /// 用户主动取消置顶走的是按钮 / 热键，那条路径会先清账本，不会跟守护打架。
    /// </summary>
    private void StartTopmostGuard()
    {
        var t = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        t.Tick += (_, _) => GuardTopmost();
        _guardTimer = t;
    }

    private void SyncTopmostTimers()
    {
        bool active = _winStore.HasTopmost;
        _outline?.SetActive(active);
        if (_guardTimer != null) _guardTimer.IsEnabled = active;
        if (!active) _guardRetry.Clear();
        else if (_guardRetry.Count > 0)
            foreach (var h in _guardRetry.Keys.ToArray())
                if (_winStore.Find(h) is not { Topmost: true }) _guardRetry.Remove(h);
    }

    private void GuardTopmost()
    {
        _winStore.Prune();
        if (!_winStore.HasTopmost) return;
        bool refresh = false;

        foreach (var rec in _winStore.Items)
        {
            if (!rec.Topmost) continue;
            var h = new IntPtr(rec.Hwnd);
            // 窗口关掉后顺手清掉重试计数，别让这个字典跟着长驻进程一直涨
            if (!WindowStateStore.IsCurrentWindow(rec)) { _guardRetry.Remove(h); continue; }

            if (Win32.IsTopmost(h))
            {
                _guardRetry.Remove(h);
                continue;
            }

            if (_guardRetry.TryGetValue(h, out var st))
            {
                if (DateTime.Now < st.NextTry) continue;
            }

            // 守护不允许走「临时激活」那条兜底：它每秒跑一次，
            // 补不上的窗口会变成每秒抢一次焦点，用户就没法干活了。
            if (!Win32.IsHungAppWindow(h) && Win32.SetTopmost(h, true, false, out _) && Win32.IsTopmost(h))
            {
                _guardRetry.Remove(h);
                refresh = true;
            }
            else
            {
                int fails = Math.Min(st.Fails + 1, 5);
                // 递增退避：连败时越试越慢，避免和对方的 z 序重排打成拉锯
                _guardRetry[h] = (fails, DateTime.Now.AddSeconds(fails * 2));
            }
        }
        if (refresh) RefreshWindowList();
    }

    /// <summary>
    /// 扫一遍所有可见窗口，按 hwnd 做差异合并。
    /// 不做「清空再重建」：那会让滚动位置跳动、鼠标下的按钮闪一下，
    /// 而且正在看的那一行会突然消失。
    /// </summary>
    private void RefreshWindowList()
    {
        if (!IsVisible || PanelWindows.Visibility != Visibility.Visible) return;

        _winStore.Prune();

        var alive = new HashSet<IntPtr>();
        var existing = new Dictionary<IntPtr, WindowRow>();
        foreach (var r in _rows) existing[r.Handle] = r;

        int total = 0, adjusted = 0;

        foreach (var h in Win32.EnumCandidateWindows())
        {
            if (h == _hwnd) continue;
            var title = Win32.GetWindowTitle(h);
            if (string.IsNullOrEmpty(title)) continue;

            alive.Add(h);
            total++;

            var (pid, proc, exe) = GetProcInfo(h);
            var rec = _winStore.Find(h);
            bool reference = _reference.Owns(h);
            bool adjustedHere = reference || rec != null && (rec.Topmost || rec.Alpha > 0);
            if (adjustedHere) adjusted++;

            // 以账本为准：账本说「我们让它置顶」就一直显示为已置顶。
            // 外部程序抹掉 TOPMOST 位到守护补回之间有一秒空窗，
            // 若按实际位显示，按钮会「置顶 → 取消置顶」闪一下，看着像出 bug。
            bool topmost = rec is { Topmost: true } || Win32.IsTopmost(h);
            // 没入账的窗口也要显示它的真实不透明度：CAD 那种「本来就分层」的窗口
            // 会一直处在 72%，列表里却写 100%，用户看了会以为是自己眼花
            int alpha = !reference && rec is { Alpha: > 0 } ? rec.Alpha
                      : Win32.GetAlpha(h) is int raw ? Math.Clamp((int)Math.Round(raw * 100 / 255.0), 1, 100)
                      : 100;
            bool canOpacity = WindowTools.CanAdjustOpacity(h);
            string note = canOpacity ? "" : L.T("自己管理透明度");
            int mon = WindowTools.MonitorNumber(h);
            bool min = Win32.IsIconic(h);
            string label = string.IsNullOrEmpty(exe) ? proc : exe;

            if (existing.TryGetValue(h, out var row))
            {
                row.Reference = reference;
                row.Update(title, label, topmost, alpha, mon, min, canOpacity, note, adjustedHere);
            }
            else
            {
                var nr = new WindowRow
                {
                    Handle = h,
                    Pid = pid,
                    IconToken = exe,
                };
                nr.Reference = reference;
                nr.Update(title, label, topmost, alpha, mon, min, canOpacity, note, adjustedHere);
                _rows.Add(nr);
            }
        }

        foreach (var r in _rows.Where(r => !alive.Contains(r.Handle)).ToList())
            _rows.Remove(r);

        _totalWindows = total;
        _adjustedCount = adjusted;
        RefreshSegments();
        UpdateWinEmptyState();
    }

    private void RefreshSegments()
    {
        txtSegAdjusted.Text = L.F($"已调节 {_adjustedCount}");
        txtSegTodo.Text = L.F($"未调节 {Math.Max(0, _totalWindows - _adjustedCount)}");

        segAdjusted.Background = _showAdjusted
            ? (System.Windows.Media.Brush)FindResource("Soft") : System.Windows.Media.Brushes.Transparent;
        txtSegAdjusted.Foreground = (System.Windows.Media.Brush)FindResource(_showAdjusted ? "Text" : "Sub");
        segTodo.Background = _showAdjusted
            ? System.Windows.Media.Brushes.Transparent : (System.Windows.Media.Brush)FindResource("Soft");
        txtSegTodo.Foreground = (System.Windows.Media.Brush)FindResource(_showAdjusted ? "Sub" : "Text");

        // 没有可撤的东西就灰掉，比「点了没反应」清楚
        btnResetTop.IsEnabled = _reference.Active || _winStore.HasTopmost;
        btnResetAlpha.IsEnabled = _reference.Active || _winStore.HasAlpha;

        txtNavWindows.Text = _adjustedCount > 0 ? L.F($"窗口调节 ({_adjustedCount})") : L.T("窗口调节");
    }

    private void UpdateWinEmptyState()
    {
        bool empty = !_rows.Any(r => r.IsAdjusted == _showAdjusted);
        showAvailable.Visibility = empty && _showAdjusted && _totalWindows > _adjustedCount ? Visibility.Visible : Visibility.Collapsed;
        txtWinEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (!empty) return;
        txtWinEmpty.Text = _showAdjusted
            ? L.T("还没有调节过窗口\n用热键置顶当前窗口，或调低它的透明度")
            : L.T("所有可见窗口都已调节");
    }

    private void SetSegment(bool adjusted)
    {
        _showAdjusted = adjusted;
        _winView?.Refresh();
        RefreshSegments();
        UpdateWinEmptyState();
    }

    private void SegAdjusted_Click(object sender, MouseButtonEventArgs e) => SetSegment(true);
    private void ShowAvailable_Click(object sender, RoutedEventArgs e) => SetSegment(false);
    private void SegTodo_Click(object sender, MouseButtonEventArgs e) => SetSegment(false);

    private void BtnTopmost_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is not WindowRow row) return;
        if (_reference.Owns(row.Handle)) { ShowStatus(L.T("请先退出当前参考层。")); return; }
        if (!Win32.IsWindow(row.Handle))
        {
            ShowStatus(L.T("该窗口已经关闭"));
            RefreshWindowList();
            return;
        }
        var (pid, _, _) = GetProcInfo(row.Handle);
        bool ok = WindowTools.ToggleTopmost(row.Handle, _winStore, pid, row.Title, out string msg);
        ShowStatus(ok ? $"{msg}：{row.Title}" : msg);
        RefreshWindowList();
    }

    private void BtnOpacity_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.DataContext is not WindowRow row) return;
        if (_reference.Owns(row.Handle)) { ShowStatus(L.T("请先退出当前参考层。")); return; }
        if (!Win32.IsWindow(row.Handle))
        {
            ShowStatus(L.T("该窗口已经关闭"));
            RefreshWindowList();
            return;
        }
        if (!row.CanOpacity)
        {
            ShowStatus(L.T("该窗口自己管理透明度，无法调节"));
            return;
        }

        _popRow = row;
        opacityPop.PlacementTarget = btn;
        _suppressSlider = true;
        sldOpacity.Value = Math.Clamp(row.Alpha, 1, 100);
        txtPopPercent.Text = $"{Math.Round(sldOpacity.Value):0}%";
        _suppressSlider = false;
        opacityPop.IsOpen = true;

        // 打开就把焦点交给数字框并全选：用户点完百分比按钮直接打数字就能改，
        // 不用再点第二下。晚一拍再抢焦点 —— Popup 的视觉树这时才建好。
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!opacityPop.IsOpen) return;
            txtPopPercent.Focus();
            Keyboard.Focus(txtPopPercent);
            txtPopPercent.SelectAll();
        }), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void SldOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int v = (int)Math.Round(e.NewValue);
        if (!_editingPop) txtPopPercent.Text = $"{v}%";
        if (_suppressSlider || _popRow == null) return;

        // 拖动的每个像素都下发会打得目标窗口疯狂重绘、闪得难受。
        // 合并成「停下 90ms 后再设一次」，拖的过程中数字照常跟手。
        _opApplyTimer?.Stop();
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (!ReferenceEquals(_opApplyTimer, t)) return;
            ApplyPopupOpacity(v);
        };
        _opApplyTimer = t;
        t.Start();
    }

    private void ApplyPopupOpacity(int percent)
    {
        if (_popRow is not WindowRow row || !Win32.IsWindow(row.Handle)) return;
        var (pid, _, _) = GetProcInfo(row.Handle);
        if (!WindowTools.SetOpacity(row.Handle, percent, _winStore, pid, row.Title, out string msg))
            ShowStatus(msg);
        row.SetAlphaLocal(percent);
    }

    // ---------- 弹层里手打百分比 ----------
    private void PopPercent_GotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _editingPop = true;
        // 去掉 % 再全选：用户点进来直接打字就能覆盖，不用先删
        txtPopPercent.Text = ((int)Math.Round(sldOpacity.Value)).ToString();
        txtPopPercent.SelectAll();
    }

    private void PopPercent_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        // 只收数字。粘贴、输入法走的也是这里，一起挡掉
        foreach (char ch in e.Text)
        {
            if (ch is < '0' or > '9')
            {
                e.Handled = true;
                return;
            }
        }
    }

    private void PopPercent_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitPopPercent();
            Keyboard.ClearFocus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _editingPop = false;
            txtPopPercent.Text = $"{(int)Math.Round(sldOpacity.Value)}%";
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void PopPercent_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!_editingPop) return;
        CommitPopPercent();
    }

    private void CommitPopPercent()
    {
        _editingPop = false;
        string raw = (txtPopPercent.Text ?? "").Trim().TrimEnd('%', ' ');
        if (!int.TryParse(raw, out int v)) v = (int)Math.Round(sldOpacity.Value);
        v = Math.Clamp(v, 1, 100);

        txtPopPercent.Text = $"{v}%";
        if (Math.Abs(sldOpacity.Value - v) > 0.4)
        {
            _suppressSlider = true;      // 别让 ValueChanged 把同一件事再下发一遍
            sldOpacity.Value = v;
            _suppressSlider = false;
        }
        // 手输的数字立刻生效，不走 90ms 防抖 —— 用户打完回车就是要它马上変
        ApplyPopupOpacity(v);
    }

    // ---------- 置顶标识颜色 ----------
    private void BuildOutlineColorPicker()
    {
        pnlOutlineColors.Children.Clear();
        foreach (var (key, name, hex) in TopmostOutline.Palette)
            pnlOutlineColors.Children.Add(MakeColorChip(key, L.T(name), hex));
        pnlOutlineColors.Children.Add(MakeColorChip(TopmostOutline.NoneKey, L.T("无边框"), null, isNone: true));
        SyncOutlineChipSelection();
    }

    // ---------- 管理员权限 ----------
    private static bool IsRunningAsAdmin()
    {
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id)
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private void RefreshAdminState()
    {
        if (PanelSettings.Content == null) return;
        bool admin = IsRunningAsAdmin();
        txtAdminState.Text = admin
            ? L.T("已提权，任务管理器这类窗口也能置顶")
            : L.T("未提权：任务管理器等以管理员运行的程序无法置顶");
        btnElevate.Visibility = admin ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool _exiting;

    private async void BtnElevate_Click(object sender, RoutedEventArgs e)
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            ShowStatus(L.T("找不到本程序的路径"));
            return;
        }

        btnElevate.IsEnabled = false;
        try
        {
            using var handoff = new RestartHandoff();
            var start = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(exe),
            };
            handoff.SetArguments(start);
            using var child = Process.Start(start);
            if (child == null || !await handoff.WaitForReadyAsync(child))
            {
                ShowStatus(L.T("管理员实例未能接管，当前实例仍在运行。"));
                return;
            }

            _exiting = true;
            try { ShutdownCleanup(preserveHiddenWindows: true); }
            finally { Application.Current.Shutdown(); }
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            ShowStatus(L.T("已取消提权"));
        }
        catch (Exception ex)
        {
            ShowStatus(L.F($"提权失败：{ex.Message}"));
        }
        finally
        {
            if (!_exiting) btnElevate.IsEnabled = true;
        }
    }

    /// <summary>
    /// 一个色块 = 外层选中圈 + 内层色块。
    /// 不用 Button 是为了躲开主题里那套按钮模板（有背景、内边距、悬停变色），
    /// 在这里全都碍事。
    /// </summary>
    private Border MakeColorChip(string key, string name, string? hex, bool isNone = false)
    {
        var chip = new Border
        {
            Width = 24,
            Height = 16,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = (System.Windows.Media.Brush)FindResource("Line2"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (isNone)
        {
            chip.Background = (System.Windows.Media.Brush)FindResource("Card");
            chip.Child = new TextBlock
            {
                Text = "／",
                FontSize = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (System.Windows.Media.Brush)FindResource("Sub"),
            };
        }
        else if (hex == null)
        {
            // 跟随主题：用主题的 Accent，换主题时自动跟着变
            chip.SetResourceReference(Border.BackgroundProperty, "Accent");
        }
        else
        {
            var brush = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            chip.Background = brush;
        }

        // 固定尺寸的外圈：不靠内容撑开，选中时描边才不会把相邻块挤偏
        var ring = new Border
        {
            Width = 34,
            Height = 26,
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(2),
            BorderBrush = System.Windows.Media.Brushes.Transparent,
            Margin = new Thickness(0, 0, 4, 0),
            Tag = key,
            ToolTip = name,
            Cursor = Cursors.Hand,
            Child = chip,
        };
        ring.MouseLeftButtonUp += OutlineColor_Click;
        return ring;
    }

    private void SyncOutlineChipSelection()
    {
        if (PanelSettings.Content == null) return;
        string cur = TopmostOutline.Normalize(_settings.OutlineColor);
        Border? hit = null;

        foreach (var child in pnlOutlineColors.Children)
        {
            if (child is not Border ring) continue;
            ring.BorderBrush = System.Windows.Media.Brushes.Transparent;
            if (hit == null && ring.Tag is string k && k == cur) hit = ring;
        }

        if (hit != null)
            hit.BorderBrush = (System.Windows.Media.Brush)FindResource("Text");
    }

    private void OutlineColor_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border ring || ring.Tag is not string key) return;
        _settings.OutlineColor = TopmostOutline.Normalize(key);
        _settings.Save();
        _outline?.SetColor(_settings.OutlineColor);
        SyncOutlineChipSelection();
        ShowStatus(key == TopmostOutline.NoneKey ? L.T("置顶标识：不描边") : L.T("置顶标识已更新"));
    }

    private void BtnResetTop_Click(object sender, RoutedEventArgs e)
    {
        if (_reference.Active && !ReleaseReference()) return;
        int n = 0;
        int failed = 0;
        foreach (var rec in _winStore.Items.Where(r => r.Topmost).ToList())
        {
            var h = new IntPtr(rec.Hwnd);
            if (!WindowStateStore.IsCurrentWindow(rec))
            {
                _winStore.ClearTopmost(h);
                continue;
            }
            // 必须真的撤下来才划掉记录：否则窗口仍置顶、账本却已失联，
            // 「全部取消置顶」就再也救不回来了（守护也不会再管它）。
            if (!Win32.IsHungAppWindow(h) && Win32.SetTopmost(h, false, true, out _) && !Win32.IsTopmost(h)) { n++; _winStore.ClearTopmost(h); }
            else failed++;
        }
        ShowStatus(failed > 0 ? L.F($"已取消 {n} 个，{failed} 个窗口拒绝取消置顶")
                              : n > 0 ? L.F($"已取消 {n} 个窗口的置顶") : L.T("没有可取消的置顶"));
        RefreshWindowList();
    }

    private void BtnResetAlpha_Click(object sender, RoutedEventArgs e)
    {
        if (_reference.Active && !ReleaseReference()) return;
        _winStore.Prune();
        int count = _winStore.RestoreAllAlpha();
        int failed = _winStore.Items.Count(record => record.Alpha > 0);
        ShowStatus(failed > 0 ? L.F($"已恢复 {count} 个窗口，{failed} 个恢复失败，记录已保留。")
                           : count > 0 ? L.F($"已恢复 {count} 个窗口的透明度") : L.T("没有可恢复的透明度"));
        RefreshWindowList();
    }

    // ---------- 热键入口 ----------
    /// <summary>
    /// 取「热键按下那一刻」的前台窗口。这一步必须做，而且必须当场校验：
    /// 热键是全局的，可能落在桌面、任务栏、我们自己的窗口上。
    /// </summary>
    private bool TryGetTargetWindow(out IntPtr h, out string title, out uint pid)
    {
        h = Win32.GetForegroundWindow();
        title = "";
        pid = 0;

        if (h == IntPtr.Zero || h == _hwnd) { Flash(L.T("请先切到要调节的窗口")); return false; }
        if (_reference.Owns(h)) { Flash(L.T("请先退出当前参考层。")); return false; }
        if (!Win32.IsWindowVisible(h) || Win32.IsCloaked(h)) { Flash(L.T("当前窗口不可操作")); return false; }

        title = Win32.GetWindowTitle(h);
        if (title.Length == 0) { Flash(L.T("当前窗口没有标题，无法操作")); return false; }
        if (Win32.IsProtectedWindow(h)) { Flash(L.T("这是系统关键窗口，不受管理")); return false; }

        var (p, _, _) = GetProcInfo(h);
        pid = p;
        return true;
    }

    private void HotkeyToggleTopmost()
    {
        if (!TryGetTargetWindow(out var h, out var title, out var pid)) return;
        bool ok = WindowTools.ToggleTopmost(h, _winStore, pid, title, out string msg);
        Flash(msg, ok ? title : "");
        if (PanelWindows.Visibility == Visibility.Visible) RefreshWindowList();
    }

    private void HotkeyMoveMonitor()
    {
        if (!TryGetTargetWindow(out var h, out var title, out _)) return;
        string? r = WindowTools.MoveToNextMonitor(h);
        Flash(r ?? L.T("只有一块显示器，无需切换"), title);
        if (PanelWindows.Visibility == Visibility.Visible) RefreshWindowList();
    }

    private void HotkeyOpacity()
    {
        // 再按一次快捷键或按 Esc 都可以结束调节。
        if (_opTarget != IntPtr.Zero) { EndOpacityAdjust(applyPending: true); return; }

        if (!TryGetTargetWindow(out var h, out var title, out var pid)) return;
        if (!WindowTools.CanAdjustOpacity(h)) { Flash(L.T("该窗口自己管理透明度"), title); return; }

        _opTarget = h;
        _opPid = pid;
        _opTitle = title;
        _opPercent = Win32.GetAlpha(h) is int a
            ? Math.Clamp((int)Math.Round(a * 100 / 255.0), 1, 100)
            : 100;

        _flashTimer?.Stop();
        EnsureOverlay();
        _overlay!.ShowOpacity(_opPercent, title);
        _overlay.Show();
        InstallWheelHook(true);
        RegisterOpacityEscape();
        ResetOpEndTimer();
    }

    private void ApplyOpacityAdjust()
    {
        if (_opTarget == IntPtr.Zero) return;
        if (!Win32.IsWindow(_opTarget)) { EndOpacityAdjust(); return; }

        if (!WindowTools.SetOpacity(_opTarget, _opPercent, _winStore, _opPid, _opTitle, out string msg))
        {
            string title = _opTitle;
            EndOpacityAdjust();
            Flash(msg, title);
            return;
        }
        _overlay?.SetPercent(_opPercent);
        _overlay?.Show();
        ResetOpEndTimer();
    }

    private void RegisterOpacityEscape()
    {
        const int escape = 0x1B;
        _escapeRegistered = Win32.RegisterHotKey(_hwnd, HotEndOpacity, Win32.MOD_NOREPEAT, escape);
        if (_escapeRegistered) return;

        // 已有程序占用 Esc 时，不抢它的热键，只在调节期间检查物理按键。
        _escapePollTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Input,
            (_, _) =>
            {
                if ((Win32.GetAsyncKeyState(escape) & 0x8000) != 0)
                    EndOpacityAdjust(applyPending: true);
            }, Dispatcher);
        _escapePollTimer.Start();
    }

    private void EndOpacityAdjust(bool applyPending = false)
    {
        if (_opTarget == IntPtr.Zero) return;
        var target = _opTarget;
        bool pending = _wheelUpdateQueued || _wheelApplyTimer?.IsEnabled == true;

        _opTarget = IntPtr.Zero;
        _opSession++;
        _wheelUpdateQueued = false;
        _opEndTimer?.Stop();
        _wheelApplyTimer?.Stop();
        _escapePollTimer?.Stop();
        if (_escapeRegistered)
        {
            Win32.UnregisterHotKey(_hwnd, HotEndOpacity);
            _escapeRegistered = false;
        }

        InstallWheelHook(false);
        if (applyPending && pending && Win32.GetRealPid(target) == _opPid)
            WindowTools.SetOpacity(target, _opPercent, _winStore, _opPid, _opTitle, out _);
        _opTitle = "";
        CloseOverlay();
        RefreshWindowList();
    }

    private void ResetOpEndTimer()
    {
        _opEndTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(4), DispatcherPriority.Background,
            (_, _) => EndOpacityAdjust(applyPending: true), Dispatcher);
        _opEndTimer.Stop();
        _opEndTimer.Start();
    }


    /// <summary>调节期间：光标是否还压在被调节的那个窗口上（没有就放过这次滚动）</summary>
    private bool CursorOnTarget()
    {
        if (_opTarget == IntPtr.Zero) return false;
        if (Win32.GetForegroundWindow() == _opTarget) return true;
        if (!Win32.TryGetBounds(_opTarget, out var r)) return false;
        if (!Win32.GetCursorPos(out var p)) return false;
        return p.X >= r.L && p.X < r.R && p.Y >= r.T && p.Y < r.B;
    }

    /// <summary>滚轮钩子只在调节期间挂着 —— 它会把全系统每一次滚动都回调进来</summary>
    private void InstallWheelHook(bool on)
    {
        if (on) _wheelHook ??= new MouseHook(null, OnWheel);
        else { _wheelHook?.Dispose(); _wheelHook = null; }
    }

    private bool OnWheel(int delta)
    {
        if (_opTarget == IntPtr.Zero) return false;
        // 只在真对着目标窗口滚的时候才接管。否则这 4 秒里用户切到别的程序滚滚轮，
        // 每一下都被我们吃掉（页面不滚、透明度也没变），纯粹是干扰。
        if (!CursorOnTarget()) return false;

        // 钩子回调跑在系统的输入线程上，不能读 WPF 的 Keyboard.Modifiers：
        // 它依赖 UI 线程的 Dispatcher，在这里读到的往往是 None，Shift 加速会静默失效。
        bool shift = (Win32.GetAsyncKeyState(0x10) & 0x8000) != 0;   // VK_SHIFT
        int step = shift ? 5 : 1;
        _opPercent = Math.Clamp(_opPercent + (delta > 0 ? step : -step), 1, 100);

        // 合并滚轮事件，避免每一格都创建计时器或把账本重新写一次。
        if (_wheelUpdateQueued) return true;
        _wheelUpdateQueued = true;
        int session = _opSession;
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (session != _opSession || _opTarget == IntPtr.Zero) return;
                _wheelUpdateQueued = false;
                _overlay?.SetPercent(_opPercent);
                _wheelApplyTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(70), DispatcherPriority.Normal,
                    (_, _) =>
                    {
                        _wheelApplyTimer!.Stop();
                        ApplyOpacityAdjust();
                    }, Dispatcher);
                _wheelApplyTimer.Stop();
                _wheelApplyTimer.Start();
            }));
        }
        catch { _wheelUpdateQueued = false; return false; }
        return true;
    }

    private void EnsureOverlay() => _overlay ??= new OverlayWindow();

    private void CloseOverlay(bool trim = true)
    {
        if (_overlay == null) return;
        _overlay.Close();
        _overlay = null;
        if (trim) QueueAdjustmentTrim();
    }

    private void QueueAdjustmentTrim()
    {
        if (IsVisible) return;
        _adjustmentTrimTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(1400), DispatcherPriority.ApplicationIdle,
            (_, _) =>
            {
                _adjustmentTrimTimer!.Stop();
                if (!IsVisible && _overlay == null && !_exiting) Win32.TrimWorkingSet();
            }, Dispatcher);
        _adjustmentTrimTimer.Stop();
        _adjustmentTrimTimer.Start();
    }

    /// <summary>一次性操作的短暂反馈（不弹系统通知）</summary>
    private void Flash(string text, string sub = "")
    {
        if (_opTarget != IntPtr.Zero) return;
        EnsureOverlay();
        _overlay!.ShowMessage(text, sub);
        _overlay.Show();
        _flashTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) =>
        {
            _flashTimer!.Stop();
            if (_opTarget == IntPtr.Zero) CloseOverlay();
        }, Dispatcher);
        _flashTimer.Stop();
        _flashTimer.Start();
    }


    // ---------- 导航悬停提示 ----------
    /// <summary>
    /// 快捷键不放在导航里常驻（12px 项名 / 11px 键位交替会把导航节奏打乱），
    /// 改成鼠标停住 400ms 才浮出来，静息时导航只有四个词。
    /// </summary>
    private void NavItem_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement item || item.Tag is not string tag) return;
        var items = NavTipContent(tag);
        if (items.Count == 0) return;

        _navTipTimer?.Stop();
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (!ReferenceEquals(_navTipTimer, t)) return;
            BuildNavTip(tag, items);
            navTip.PlacementTarget = item;
            navTip.IsOpen = true;
        };
        _navTipTimer = t;
        t.Start();
    }

    private void NavItem_MouseLeave(object sender, MouseEventArgs e)
    {
        _navTipTimer?.Stop();
        navTip.IsOpen = false;
    }

    /// <summary>按功能归属组织，而不是按导航项机械挂：Alt+F3 是"显示全部"，本来就不属于某个页面</summary>
    private List<(string Name, string Key)> NavTipContent(string tag)
    {
        var list = new List<(string Name, string Key)>();
        switch (tag)
        {
            case "nav:main":
                list.Add((L.T("隐藏当前窗口"), _settings.Hide.Display));
                list.Add((L.T("显示最近隐藏"), _settings.ShowLast.Display));
                list.Add((L.T("全部显示"), _settings.ShowAll.Display));
                list.Add((L.T("呼出主窗口"), _settings.Summon.Display));
                break;
            case "nav:windows":
                list.Add((L.T("置顶 / 取消置顶"), _settings.Topmost.Display));
                list.Add((L.T("透明度（滚轮调）"), _settings.Opacity.Display));
                list.Add((L.T("参考层"), _settings.Reference.Display));
                list.Add((L.T("切换到下一块屏"), _settings.MoveMonitor.Display));
                break;
        }
        // 未设置的也留下：浮层的用处是告诉人"这里有个热键"，把没设的整条抹掉会让人以为这页没功能
        return list;
    }

    private void BuildNavTip(string tag, List<(string Name, string Key)> items)
    {
        navTipBody.Children.Clear();
        navTipBody.Children.Add(new TextBlock
        {
            Text = tag == "nav:main" ? L.T("隐藏") : L.T("窗口调节"),
            FontSize = 11,
            Foreground = (System.Windows.Media.Brush)FindResource("Sub"),
            Margin = new Thickness(0, 0, 0, 8),
        });

        foreach (var (name, key) in items)
        {
            bool unset = string.IsNullOrEmpty(key) || key == L.T("未设置");
            var g = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var n = new TextBlock
            {
                Text = name, FontSize = 12,
                Foreground = (System.Windows.Media.Brush)FindResource(unset ? "Sub" : "Text"),
                Opacity = unset ? 0.75 : 1.0,
            };
            var k = new TextBlock
            {
                Text = unset ? L.T("未设置") : key, FontSize = 11,
                Foreground = (System.Windows.Media.Brush)FindResource("Sub"),
                HorizontalAlignment = HorizontalAlignment.Right,
                FontFamily = unset
                    ? new System.Windows.Media.FontFamily("Segoe UI")
                    : new System.Windows.Media.FontFamily("Consolas"),
                Opacity = unset ? 0.7 : 1.0,
                Margin = new Thickness(16, 0, 0, 0),
            };
            Grid.SetColumn(k, 1);
            g.Children.Add(n);
            g.Children.Add(k);
            navTipBody.Children.Add(g);
        }
    }

    // ---------- 分组 ----------
    private int _selGroup = -1;
    private bool _updatingDetail;

    private (uint Pid, string ProcName, string ExeFile) GetProcInfo(IntPtr hwnd)
    {
        // UWP 应用的顶层窗口宿主是 ApplicationFrameHost，这里取真实应用进程
        var pid = Win32.GetRealPid(hwnd);
        string procName = "", exe = "";
        try
        {
            // 必须 Dispose：Process 持有进程句柄，分组隐藏时这里会对每个窗口调用一次
            using var p = Process.GetProcessById((int)pid);
            procName = p.ProcessName;
            try { exe = p.MainModule?.FileName ?? ""; } catch { }
        }
        catch { }
        string exeFile = string.IsNullOrEmpty(exe) ? "" : Path.GetFileName(exe);
        return (pid, procName, exeFile);
    }

    private void ToggleGroup(int idx)
    {
        if (idx < 0 || idx >= _settings.Groups.Count) return;
        var hiddenItems = _store.Items.Where(i => i.GroupId == idx && IsSameWindow(i)).ToList();
        _store.BeginBatch();
        try
        {
            if (hiddenItems.Count > 0)
                foreach (var it in hiddenItems) ShowItem(it, silent: true);
            else
                HideGroupWindows(idx);
        }
        finally { _store.EndBatch(); }
        RefreshHiddenView();
        UpdateNav();
    }

    private int HideGroupWindows(int idx)
    {
        var g = _settings.Groups[idx];
        var tokens = g.Programs.Select(p => p.ToLowerInvariant()).ToHashSet();
        if (tokens.Count == 0) return 0;
        int n = 0;
        foreach (var h in Win32.EnumWindowsLoose())
        {
            if (h == _hwnd) continue;
            var (_, procName, exeFile) = GetProcInfo(h);
            if (tokens.Contains(procName.ToLowerInvariant()) || tokens.Contains(exeFile.ToLowerInvariant()))
                if (HideWindow(h, idx)) n++;
        }
        return n;
    }

    // ---------- 场景 ----------
    public class SceneRowVM
    {
        public int Index { get; set; }
        public string Name { get; set; } = "";
        public string HotkeyDisplay { get; set; } = "";
        public string Tag => $"scene:{Index}";
    }

    private void RefreshScenes()
    {
        if (PanelSettings.Content == null) return;
        lstScenes.ItemsSource = null;
        lstScenes.ItemsSource = _settings.Scenes.Select((s, i) => new SceneRowVM
        {
            Index = i,
            Name = s.Name,
            HotkeyDisplay = s.Hotkey.IsSet ? s.Hotkey.Display : L.T("未设置"),
        }).ToList();
    }

    private void ToggleScene(int idx)
    {
        if (idx < 0 || idx >= _settings.Scenes.Count) return;
        var groups = _settings.Scenes[idx].Groups
            .Where(g => g >= 0 && g < _settings.Groups.Count).Distinct().ToList();
        if (groups.Count == 0) return;

        var hidden = _store.Items
            .Where(i => i.GroupId is int g && groups.Contains(g) && IsSameWindow(i)).ToList();
        _store.BeginBatch();
        try
        {
            if (hidden.Count > 0)
                foreach (var it in hidden) ShowItem(it, silent: true);
            else
                foreach (var g in groups) HideGroupWindows(g);
        }
        finally { _store.EndBatch(); }

        RefreshHiddenView();
        UpdateNav();
    }

    private void BtnNewScene_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.Groups.Count == 0)
        {
            MessageBox.Show(L.T("请先创建至少一个分组，再新建场景。"), L.T("baibaiwin"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new SceneDialog(_settings.Groups.Select(g => g.Name).ToList(),
            Enumerable.Range(0, _settings.Groups.Count)) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        _settings.Scenes.Add(new SceneInfo { Name = dlg.SceneName, Groups = dlg.SelectedGroups });
        _settings.Save();
        RegisterAllHotkeys();
        RefreshScenes();
        RefreshTray();
    }

    private void BtnSceneToggle_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is SceneRowVM vm) ToggleScene(vm.Index);
    }

    private void BtnSceneDelete_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is not SceneRowVM vm) return;
        _settings.Scenes.RemoveAt(vm.Index);
        _settings.Save();
        RegisterAllHotkeys();
        RefreshScenes();
        RefreshTray();
    }

    // ---------- 分组详情 ----------
    private void RefreshGroups()
    {
        if (PanelGroups.Content == null) return;
        int sel = lstGroups.SelectedIndex;
        lstGroups.ItemsSource = null;
        lstGroups.ItemsSource = _settings.Groups
            .Select(g => new { g.Name, KeyLabel = g.Hotkey.IsSet ? g.Hotkey.Display : L.T("未设置") }).ToList();
        ((TextBlock)((FrameworkElement)PanelGroups.Content).FindName("groupEmpty")).Visibility = _settings.Groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        GroupDetail.Visibility = _settings.Groups.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        txtNavGroups.Text = L.F($"隐藏分组 ({_settings.Groups.Count})");
        if (_settings.Groups.Count > 0)
        {
            if (sel < 0 || sel >= _settings.Groups.Count) sel = 0;
            lstGroups.SelectedIndex = sel;
        }
        else _selGroup = -1;
        RefreshTray();
        UpdateNav();
    }

    private void RefreshGroupDetail()
    {
        _updatingDetail = true;
        if (_selGroup >= 0 && _selGroup < _settings.Groups.Count)
        {
            var g = _settings.Groups[_selGroup];
            txtGroupName.Text = g.Name;
            txtGroupKey.Text = g.Hotkey.IsSet ? g.Hotkey.Display : L.T("未设置");
            chkPreventShow.IsChecked = g.PreventShow;
            chkGroupMute.IsChecked = g.MuteOnHide;
            lstGroupPrograms.ItemsSource = null;
            lstGroupPrograms.ItemsSource = g.Programs.Select(p => new ProgramRowVM
            {
                Token = p,
                Name = p,
                Icon = IconCache.Get(p, _settings.ProgramPaths.TryGetValue(p, out var path) ? path : null),
                Path = _settings.ProgramPaths.TryGetValue(p, out var p2) ? p2 : "",
            }).ToList();
            txtGroupHint.Text =
                (_hkStatus.TryGetValue(_selGroup, out var ok)
                    ? (ok ? L.T("热键已生效") : L.F($"⚠ 热键 {g.Hotkey.Display} 注册失败（可能被其它软件占用），请换一个组合键"))
                    : L.T("热键未设置"))
                + L.F($" · 组内 {g.Programs.Count} 个程序");
        }
        _updatingDetail = false;
    }

    public class ProgramRowVM
    {
        public string Token { get; set; } = "";
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public System.Windows.Media.ImageSource? Icon { get; set; }
    }

    private void LstGroups_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selGroup = lstGroups.SelectedIndex;
        RefreshGroupDetail();
    }

    private void BtnNewGroup_Click(object sender, RoutedEventArgs e)
    {
        int n = _settings.Groups.Count;
        var g = new GroupInfo { Name = L.F($"组 {n + 1}") };
        if (n < 9)
        {
            var hk = new HotkeySetting
            {
                Mods = Win32.MOD_ALT,
                Key = (uint)(0x31 + n),          // 0x31 = '1'
                Display = $"Alt + {n + 1}"
            };
            if (FindConflict(null, hk.Mods, hk.Key) == null)  // 热键冲突提示前移
                g.Hotkey = hk;
        }
        _settings.Groups.Add(g);
        _settings.Save();
        RegisterAllHotkeys();
        RefreshGroups();
        lstGroups.SelectedIndex = n;
    }

    private void BtnDelGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_selGroup < 0 || _selGroup >= _settings.Groups.Count) return;
        // GroupId 存的是列表索引：删掉中间一个分组后，排在它后面的分组索引整体前移 1，
        // 已隐藏项的归属必须跟着改，否则会错绑到相邻分组（恢复错窗口、防弹回压错进程）
        foreach (var it in _store.Items)
        {
            if (it.GroupId == _selGroup) it.GroupId = null;
            else if (it.GroupId > _selGroup) it.GroupId -= 1;
        }
        _settings.Groups.RemoveAt(_selGroup);
        // 场景里引用的分组索引要跟着调整
        foreach (var sc in _settings.Scenes)
        {
            sc.Groups = sc.Groups.Where(g => g != _selGroup).Select(g => g > _selGroup ? g - 1 : g).ToList();
        }
        _settings.Save();
        _store.Save();          // GroupId 变了，隐藏记录也要落盘，否则重启后又错回去
        RegisterAllHotkeys();
        RefreshGroups();
        RefreshScenes();
        RefreshHiddenView();
    }

    private System.Windows.Threading.DispatcherTimer? _nameTimer;

    private void TxtGroupName_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingDetail || _selGroup < 0 || _selGroup >= _settings.Groups.Count) return;
        _settings.Groups[_selGroup].Name = txtGroupName.Text;

        // 之前每敲一个字符就 Save() 一次（全量 JSON 写盘）并重建整个分组列表，
        // 输入四五个字就要写盘四五次、重排四五次。这里合并成「停止输入 500ms 后」处理一次。
        _nameTimer?.Stop();
        int sel = _selGroup;
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (!ReferenceEquals(_nameTimer, t)) return;
            _settings.Save();
            if (sel < _settings.Groups.Count)
            {
                lstGroups.ItemsSource = _settings.Groups
                    .Select(g => new { g.Name, KeyLabel = g.Hotkey.IsSet ? g.Hotkey.Display : L.T("未设置") }).ToList();
                lstGroups.SelectedIndex = sel;
            }
            RefreshTray();   // 托盘菜单里的分组名也要跟着更新
        };
        _nameTimer = t;
        t.Start();
    }

    private void ChkPreventShow_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingDetail || _selGroup < 0 || _selGroup >= _settings.Groups.Count) return;
        _settings.Groups[_selGroup].PreventShow = chkPreventShow.IsChecked == true;
        _settings.Save();
    }

    private void ChkGroupMute_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingDetail || _selGroup < 0 || _selGroup >= _settings.Groups.Count) return;
        _settings.Groups[_selGroup].MuteOnHide = chkGroupMute.IsChecked == true;
        _settings.Save();
    }

    private void BtnAddPrograms_Click(object sender, RoutedEventArgs e)
    {
        if (_selGroup < 0 || _selGroup >= _settings.Groups.Count) return;
        AddProgramsDialog.SetOwner(_hwnd);
        var dlg = new AddProgramsDialog(_settings.Groups[_selGroup].Programs) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            var g = _settings.Groups[_selGroup];
            foreach (var t in dlg.SelectedTokens)
                if (!g.Programs.Contains(t)) g.Programs.Add(t);
            foreach (var kv in dlg.SelectedPaths)
                _settings.ProgramPaths[kv.Key] = kv.Value;
            _settings.Save();
            RefreshGroupDetail();
        }
    }

    private void BtnRemoveProgram_Click(object sender, RoutedEventArgs e)
    {
        if (_selGroup < 0 || _selGroup >= _settings.Groups.Count) return;
        if (((Button)sender).DataContext is ProgramRowVM vm)
        {
            _settings.Groups[_selGroup].Programs.Remove(vm.Token);
            _settings.Save();
            RefreshGroupDetail();
        }
    }

    private void BtnLaunchProgram_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is not ProgramRowVM vm) return;
        string path = vm.Path;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            path = _settings.ProgramPaths.TryGetValue(vm.Token, out var p) ? p : "";
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            MessageBox.Show(L.F($"找不到 {vm.Name} 的可执行文件路径。\n请在「添加程序」里重新选择该程序，以记录路径。"),
                L.T("baibaiwin"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            ShowStatus(L.F($"已启动 {vm.Name}"));
        }
        catch (Exception ex)
        {
            MessageBox.Show(L.T("启动失败：") + ex.Message, L.T("baibaiwin"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnTestGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_selGroup >= 0 && _selGroup < _settings.Groups.Count)
            ToggleGroup(_selGroup);
    }

    // ---------- 配置导入导出 ----------
    private void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = L.T("导出baibaiwin配置"),
            FileName = L.T("baibaiwin-settings.json"),
            Filter = L.T("配置文件 (*.json)|*.json"),
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, _settings.ToJson());
            ShowStatus(L.T("配置已导出"));
        }
        catch (Exception ex)
        {
            MessageBox.Show(L.T("导出失败：") + ex.Message, L.T("baibaiwin"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnImport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = L.T("导入baibaiwin配置"),
            Filter = L.T("配置文件 (*.json)|*.json"),
        };
        if (dlg.ShowDialog() != true) return;
        AppSettings imported;
        bool includesStartup;
        try
        {
            imported = AppSettings.Import(File.ReadAllText(dlg.FileName), _settings, out includesStartup);
        }
        catch (Exception ex)
        {
            MessageBox.Show(L.T("配置文件读取失败：") + ex.Message, L.T("baibaiwin"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var changes = _settings.DescribeChanges(imported);
        if (changes.Count == 0)
        {
            ShowStatus(L.T("配置没有变化。"));
            return;
        }

        if (!ConfirmSettingsChanges(L.T("导入配置预览"), changes, L.T("确认后可用「撤销上次导入」恢复。"))) return;
        try
        {
            _settings.EnsureWritable();
            _settings.SaveUndo();
            imported.SaveOrThrow();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, L.T("配置保存失败：") + ex.Message, L.T("baibaiwin"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ApplyImportedSettings(imported, includesStartup);
        btnUndoImport.IsEnabled = true;
        ShowStatus(L.T("配置已导入，可撤销上次导入。"));
    }

    private void BtnUndoImport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var previous = AppSettings.ReadUndo();
            var changes = _settings.DescribeChanges(previous);
            if (changes.Count > 0 && !ConfirmSettingsChanges(L.T("撤销上次导入"), changes, L.T("将恢复导入前保存的配置。"))) return;
            _settings.EnsureWritable();
            previous.SaveOrThrow();
            ApplyImportedSettings(previous, includesStartup: true);
            File.Delete(AppSettings.UndoFile);
            btnUndoImport.IsEnabled = false;
            ShowStatus(L.T("已恢复上次导入前的配置。"));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, L.T("撤销未完成：") + ex.Message, L.T("baibaiwin"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private bool ConfirmSettingsChanges(string title, List<string> changes, string note) =>
        MessageBox.Show(this, string.Join(Environment.NewLine, changes) + Environment.NewLine + Environment.NewLine + note,
            title, MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    private void SettingsSaveCompleted(bool saved)
    {
        txtConfigWarning.Text = saved ? "" : L.T("配置未保存。请检查配置目录的写入权限和磁盘空间。");
        txtConfigWarning.Visibility = saved ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ApplyImportedSettings(AppSettings imported, bool includesStartup)
    {
        var previous = _settings;
        previous.SaveCompleted -= SettingsSaveCompleted;
        _settings = imported;
        _settings.SaveCompleted += SettingsSaveCompleted;
        SettingsSaveCompleted(true);
        RefreshInterfaceLanguage();
        if (previous.Groups.Count != imported.Groups.Count ||
            previous.Groups.Where((group, index) => group.Name != imported.Groups[index].Name ||
                !group.Programs.SequenceEqual(imported.Groups[index].Programs, StringComparer.OrdinalIgnoreCase)).Any())
        {
            // 新分组和旧账本无法可靠对应时，保留隐藏记录，清除关联。
            foreach (var item in _store.Items) item.GroupId = null;
            _store.Save();
        }
        if (previous.MuteOnHide && !_settings.MuteOnHide) UnmuteAll();
        if (includesStartup && (previous.AutoStart != imported.AutoStart ||
            (imported.AutoStart && previous.SilentStart != imported.SilentStart))) ApplyAutoStart();
        else RefreshStartupStatus();

        ThemeService.Apply(_settings.Theme);
        RefreshSettingsControls();
        InstallMouseHook();
        ConfigureSnap();
        SyncOutlineChipSelection();
        _outline?.SetColor(_settings.OutlineColor);
        RegisterAllHotkeys();
        RefreshKeyBoxes();
        RefreshGroups();
        RefreshScenes();
        RefreshHiddenView();
        RefreshTray();
        UpdateNav();
    }

    private void RefreshHiddenView()
    {
        // 直接绑定可观察集合，让增删自动更新 UI。
        // 之前每次「置 null 再塞一个新 List」会让旧容器异步销毁，
        // 期间的按钮 DataContext 已变成 UnsetValue，点中就会抛 InvalidCastException。
        if (!ReferenceEquals(lstHidden.ItemsSource, _store.Items))
            lstHidden.ItemsSource = _store.Items;

        bool empty = _store.Items.Count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.IsHitTestVisible = false;
        Grid.SetRow(mainActions, empty ? 0 : 1);
        mainActions.VerticalAlignment = empty ? VerticalAlignment.Center : VerticalAlignment.Bottom;
        mainActions.Margin = empty ? new Thickness(12,184,12,0) : new Thickness(0,12,0,0);
        showRecent.Visibility = showEveryone.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (empty)
        {
            txtEmptyTitle.Text = L.T("暂无隐藏的窗口");
            txtEmptySub.Text = _settings.Hide.IsSet ? L.T("按全局热键即可瞬间隐藏当前窗口") : L.T("可在设置中绑定隐藏窗口热键");
        }
        txtBadge.Text = _store.Items.Count.ToString();
    }

    private void BtnHide_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = btnHide, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        foreach (var hwnd in Win32.EnumCandidateWindows())
        {
            if (hwnd == _hwnd || (_settings.ProtectCoreWindows && Win32.IsProtectedWindow(hwnd))) continue;
            var title = Win32.GetWindowTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title)) continue;
            uint pid = Win32.GetRealPid(hwnd);

            var heading = new TextBlock { Text = title, MaxWidth = 480, TextTrimming = TextTrimming.CharacterEllipsis };
            var choice = new MenuItem { Header = heading, ToolTip = title };
            System.Windows.Automation.AutomationProperties.SetName(choice, title);
            choice.Click += (_, _) =>
            {
                if (!WindowIdentity.Matches(hwnd, pid, 0) || Win32.GetWindowTitle(hwnd) != title)
                {
                    ShowStatus(L.T("窗口已变化，请重新选择。"));
                    return;
                }
                HideWindow(hwnd, null);
            };
            menu.Items.Add(choice);
        }

        if (menu.Items.Count == 0)
        {
            ShowStatus(L.T("没有可隐藏的窗口。"));
            return;
        }

        btnHide.ContextMenu = menu;
        menu.Closed += (_, _) => btnHide.ContextMenu = null;
        menu.IsOpen = true;
    }
    private void BtnShowLast_Click(object sender, RoutedEventArgs e) => ShowLast();
    private void BtnShowAll_Click(object sender, RoutedEventArgs e) => ShowAll();
    private void BtnShowOne_Click(object sender, RoutedEventArgs e)
    {
        // 列表刷新瞬间可能命中已失效的容器（DataContext 是 UnsetValue），直接忽略即可
        if (((Button)sender).DataContext is not HiddenItem item) return;
        ShowItem(item);
    }

    private static bool IsSameWindow(HiddenItem item) =>
        item.IsCurrentWindow;

    private void BtnCloseOne_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: HiddenItem item }) return;
        if (!IsSameWindow(item))
        {
            ShowStatus(L.T("原窗口已不存在。"));
            return;
        }

        // 先恢复窗口，让应用自己显示保存提示，再发送普通关闭请求。
        if (!ShowItem(item)) return;
        if (!IsSameWindow(item) || !Win32.RequestClose(item.Handle))
            ShowStatus(L.T("无法发送关闭请求，窗口已显示。"));
    }

    private void BtnWindowMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.IsOpen = true;
    }

    private void BtnKillOne_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: HiddenItem item } || !IsSameWindow(item)) return;
        try
        {
            using var process = Process.GetProcessById((int)item.Pid);
            // 在确认前取得句柄，防止确认期间 PID 被回收后误结束其他程序。
            _ = process.Handle;
            if (!IsSameWindow(item)) return;
            if (MessageBox.Show(this, L.F($"强制结束「{item.Process}」会关闭该进程的所有窗口，未保存的内容可能丢失。继续吗？"),
                L.T("强制结束进程"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (process.HasExited || !IsSameWindow(item)) return;
            process.Kill();
            ShowStatus(L.T("已请求强制结束进程。"));
        }
        catch (Exception ex)
        {
            ShowStatus(L.T("无法强制结束进程：") + ex.Message);
        }
    }

    // ---------- 窗口/导航 ----------
    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1) DragMove();
    }

    private void BtnMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.CloseToTray) HideToTray();
        else ForceExit();
    }

    private void NavMain_Click(object sender, RoutedEventArgs e) => SwitchPanel("main");
    private void NavGroups_Click(object sender, RoutedEventArgs e) => SwitchPanel("groups");
    private void NavWindows_Click(object sender, RoutedEventArgs e) => SwitchPanel("windows");
    private void NavSettings_Click(object sender, RoutedEventArgs e) => SwitchPanel("settings");

    private void SwitchPanel(string panel)
    {
        switch (panel)
        {
            case "groups": LoadPanel(PanelGroups); break;
            case "windows": LoadPanel(PanelWindows); break;
            case "settings": LoadPanel(PanelSettings); break;
        }
        bool leavingWindows = PanelWindows.Visibility == Visibility.Visible && panel != "windows";
        PanelMain.Visibility = panel == "main" ? Visibility.Visible : Visibility.Collapsed;
        PanelGroups.Visibility = panel == "groups" ? Visibility.Visible : Visibility.Collapsed;
        PanelWindows.Visibility = panel == "windows" ? Visibility.Visible : Visibility.Collapsed;
        PanelSettings.Visibility = panel == "settings" ? Visibility.Visible : Visibility.Collapsed;
        if (leavingWindows) ReleaseWindowRows();
        if (panel == "groups") RefreshGroups();
        if (panel == "settings")
        {
            RefreshScenes();
            RefreshStartupStatus();
        }
        if (panel == "windows") RefreshWindowList();
        UpdateNav();
    }

    private void UpdateNav()
    {
        void SelectNav(Button button, UIElement panel, string title)
        {
            bool selected = panel.Visibility == Visibility.Visible;
            button.Background = selected ? (System.Windows.Media.Brush)FindResource("Soft") : System.Windows.Media.Brushes.Transparent;
            button.Foreground = (System.Windows.Media.Brush)FindResource(selected ? "Text" : "Sub");
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            if (selected) pageTitle.SetResourceReference(TextBlock.TextProperty, title);
        }
        SelectNav(NavMain, PanelMain, "UiHiddenWindows");
        SelectNav(NavGroups, PanelGroups, "UiGroups");
        SelectNav(NavWindows, PanelWindows, "UiWindowControls");
        SelectNav(NavSettings, PanelSettings, "UiSettings");
        txtBadge.Text = _store.Items.Count.ToString();
    }

    // ---------- 热键捕获 ----------
    private void ClearShortcut_Click(object sender, RoutedEventArgs e) => ClearShortcut((string)((Button)sender).Tag);

    private void ClearShortcut(string tag)
    {
        var s0 = ResolveHotkeySetting(tag);
        if (s0 == null) return;
        s0.Mods = 0; s0.Key = 0; s0.Display = "未设置";
        _settings.Save();
        RegisterAllHotkeys();
        RefreshKeyBoxes();
        RefreshScenes();
        if (tag == "group")
        {
            txtGroupKey.Text = L.T("未设置");
            RefreshGroups();
            RefreshGroupDetail();
        }
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var box = (TextBox)sender;
        var tag = (string)box.Tag;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Tab) return;

        if (!box.IsReadOnly)
        {
            // 可编辑框要同时容纳两种录入方式，靠「有没有 Ctrl / Alt / Win」分流：
            // 有 → 当作组合键录入；没有 → 当作普通打字，原样交给 TextBox。
            // F1–F12 允许单独录入，所以它们也走捕获分支。
            var md = Keyboard.Modifiers;
            bool modifier = (md & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0;
            bool fnKey = key is >= Key.F1 and <= Key.F12;
            if (!modifier && !fnKey)
            {
                e.Handled = false;
                return;
            }

            // Ctrl+A / C / V / X / Z / Y 是文本框自己的编辑操作，不能当成热键捕获：
            // 否则用户没法全选、也没法粘贴一串 "Ctrl+Alt+T" 进来，手打输入形同虚设。
            // 想把这些组合设成热键仍然可以手打，只是不能靠按键录入。
            bool editKey = md.HasFlag(ModifierKeys.Control)
                           && !md.HasFlag(ModifierKeys.Alt)
                           && !md.HasFlag(ModifierKeys.Windows)
                           && !md.HasFlag(ModifierKeys.Shift)
                           && key is Key.A or Key.C or Key.V or Key.X or Key.Z or Key.Y;
            if (editKey)
            {
                e.Handled = false;
                return;
            }
        }

        e.Handled = true;

        // Delete / Backspace：清除热键（变空）
        if (key is Key.Delete or Key.Back)
        {
            ClearShortcut(tag);
            return;
        }

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.Escape or Key.Tab)
        {
            return; // 等待正式按键
        }

        var mods = Keyboard.Modifiers;
        // F1–F12 允许不配修饰键（设计如此：功能键单按已经够独特）
        if (mods == ModifierKeys.None && key is not (>= Key.F1 and <= Key.F12)) return;

        uint m = 0;
        if (mods.HasFlag(ModifierKeys.Alt)) m |= Win32.MOD_ALT;
        if (mods.HasFlag(ModifierKeys.Control)) m |= Win32.MOD_CONTROL;
        if (mods.HasFlag(ModifierKeys.Shift)) m |= Win32.MOD_SHIFT;
        if (mods.HasFlag(ModifierKeys.Windows)) m |= Win32.MOD_WIN;

        var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        var parts = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        // 方向键按组合键录入时要显示成箭头，和手打解析（HotkeyText）的显示保持一致。
        // 以前 Key.Right.ToString() 会写成 "Alt + Right"，用户以为和框里的 "→" 是两个东西。
        var keyName = key switch
        {
            Key.Left => "←", Key.Up => "↑", Key.Right => "→", Key.Down => "↓",
            >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
            >= Key.NumPad0 and <= Key.NumPad9 => ((char)('0' + (key - Key.NumPad0))).ToString(),
            _ => key.ToString(),
        };
        parts.Add(keyName);
        var display = string.Join(" + ", parts);

        // 危险组合：注册得成功，但按下去会引发系统级副作用，直接拦掉并说明原因
        var danger = HotkeyText.Danger(m, vk);
        if (danger != null)
        {
            if (!box.IsReadOnly) box.Text = HotkeyBoxText(tag, ResolveHotkeySetting(tag));
            SetHotkeyFeedback(box, danger);
            return;
        }

        // 冲突检测（提示前移）
        var conflict = FindConflict(tag, m, vk);
        if (conflict != null)
        {
            if (!box.IsReadOnly) box.Text = HotkeyBoxText(tag, ResolveHotkeySetting(tag));
            SetHotkeyFeedback(box, L.F($"{display} 已被「{conflict}」占用，已保留原热键。"));
            return;
        }

        var setting = ResolveHotkeySetting(tag);
        if (setting == null) return;
        setting.Mods = m;
        setting.Key = vk;
        setting.Display = display;

        _settings.Save();
        RegisterAllHotkeys();
        RefreshKeyBoxes();
        RefreshScenes();
        if (tag == "group")
        {
            txtGroupKey.Text = setting.Display;
            RefreshGroups();
            RefreshGroupDetail();
        }
    }

    private HotkeySetting? ResolveHotkeySetting(string tag)
    {
        if (tag.StartsWith("scene:", StringComparison.Ordinal))
        {
            var idx = int.Parse(tag["scene:".Length..]);
            return idx >= 0 && idx < _settings.Scenes.Count ? _settings.Scenes[idx].Hotkey : null;
        }
        return tag switch
        {
            "hide" => _settings.Hide,
            "showlast" => _settings.ShowLast,
            "showall" => _settings.ShowAll,
            "summon" => _settings.Summon,
            "topmost" => _settings.Topmost,
            "opacity" => _settings.Opacity,
            "reference" => _settings.Reference,
            "movemonitor" => _settings.MoveMonitor,
            "group" => _selGroup >= 0 && _selGroup < _settings.Groups.Count
                ? _settings.Groups[_selGroup].Hotkey : null,
            _ => null,
        };
    }

    /// <summary>检查 (mods, key) 是否与其它已配置热键冲突；返回占用者名称，无冲突返回 null</summary>
    private string? FindConflict(string? tag, uint mods, uint key)
    {
        if (key == 0) return null;
        var items = new List<(string Name, HotkeySetting S, string T)>
        {
            (L.T("隐藏当前窗口"), _settings.Hide, "hide"),
            (L.T("显示最近隐藏"), _settings.ShowLast, "showlast"),
            (L.T("全部显示"), _settings.ShowAll, "showall"),
            (L.T("呼出主窗口"), _settings.Summon, "summon"),
            (L.T("置顶 / 取消置顶"), _settings.Topmost, "topmost"),
            (L.T("透明度调节"), _settings.Opacity, "opacity"),
            (L.T("参考层"), _settings.Reference, "reference"),
            (L.T("切换到下一块屏"), _settings.MoveMonitor, "movemonitor"),
        };
        items.AddRange(_settings.Groups.Select((g, i) => (L.F($"分组「{g.Name}」"), g.Hotkey, $"group:{i}")));
        items.AddRange(_settings.Scenes.Select((s, i) => (L.F($"场景「{s.Name}」"), s.Hotkey, $"scene:{i}")));

        bool IsSelf(string t)
        {
            if (tag == null) return false;
            if (tag == "group" && t.StartsWith("group:"))
                return int.Parse(t["group:".Length..]) == _selGroup;
            return string.Equals(tag, t, StringComparison.Ordinal);
        }

        foreach (var (name, s, t) in items)
        {
            if (!s.IsSet) continue;
            if (IsSelf(t)) continue;
            if (s.Mods == mods && s.Key == key) return name;
        }
        return null;
    }

    private void RefreshKeyBoxes()
    {
        if (PanelSettings.Content == null) return;
        txtHideKey.Text = _settings.Hide.IsSet ? _settings.Hide.Display : "";
        txtShowLastKey.Text = _settings.ShowLast.IsSet ? _settings.ShowLast.Display : "";
        txtShowAllKey.Text = _settings.ShowAll.IsSet ? _settings.ShowAll.Display : "";
        txtSummonKey.Text = _settings.Summon.IsSet ? _settings.Summon.Display : "";
        txtTopmostKey.Text = _settings.Topmost.IsSet ? _settings.Topmost.Display : "";
        txtOpacityKey.Text = _settings.Opacity.IsSet ? _settings.Opacity.Display : "";
        txtReferenceKey.Text = _settings.Reference.IsSet ? _settings.Reference.Display : "";
        txtMoveKey.Text = _settings.MoveMonitor.IsSet ? _settings.MoveMonitor.Display : "";
        SetHotkeyFeedback(txtHideKey, _hotkeyErrors.GetValueOrDefault(HotHide)?.Invoke());
        SetHotkeyFeedback(txtShowLastKey, _hotkeyErrors.GetValueOrDefault(HotShowLast)?.Invoke());
        SetHotkeyFeedback(txtShowAllKey, _hotkeyErrors.GetValueOrDefault(HotShowAll)?.Invoke());
        SetHotkeyFeedback(txtSummonKey, _hotkeyErrors.GetValueOrDefault(HotSummon)?.Invoke());
        SetHotkeyFeedback(txtTopmostKey, _hotkeyErrors.GetValueOrDefault(HotTopmost)?.Invoke());
        SetHotkeyFeedback(txtOpacityKey, _hotkeyErrors.GetValueOrDefault(HotOpacity)?.Invoke());
        SetHotkeyFeedback(txtReferenceKey, _hotkeyErrors.GetValueOrDefault(HotReference)?.Invoke());
        SetHotkeyFeedback(txtMoveKey, _hotkeyErrors.GetValueOrDefault(HotMoveMonitor)?.Invoke());
    }

    private void SetHotkeyFeedback(TextBox box, string? message)
    {
        if (box.Parent is StackPanel panel && panel.Children.Count == 2 &&
            panel.Children[1] is TextBlock feedback)
        {
            feedback.Text = message ?? "";
            feedback.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
            box.ToolTip = message;
        }
        else if (message != null) ShowStatus(message);
    }


    /// <summary>
    /// 手打录入：失焦时解析输入框里的文字。
    /// 解析不出就当场说明并回滚，不猜 —— 猜错了用户会得到一个按不响的键。
    /// </summary>
    private void HotkeyBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox box || box.Tag is not string tag) return;
        var setting = ResolveHotkeySetting(tag);
        if (setting == null) return;

        var text = box.Text.Trim();
        var previousText = HotkeyBoxText(tag, setting);
        if (text == previousText) return;      // 没改动，不必解析

        if (!HotkeyText.TryParse(text, out uint mods, out uint vk, out string display, out string error))
        {
            box.Text = previousText;
            SetHotkeyFeedback(box, error);
            return;
        }

        var danger = HotkeyText.Danger(mods, vk);
        if (danger != null)
        {
            box.Text = previousText;
            SetHotkeyFeedback(box, danger);
            return;
        }

        if (mods == 0 && vk == 0)
        {
            setting.Mods = 0; setting.Key = 0; setting.Display = "未设置";
        }
        else
        {
            var conflict = FindConflict(tag, mods, vk);
            if (conflict != null)
            {
                box.Text = previousText;
                SetHotkeyFeedback(box, L.F($"{display} 已被「{conflict}」占用，已保留原热键。"));
                return;
            }
            setting.Mods = mods; setting.Key = vk; setting.Display = display;
        }

        _settings.Save();
        RegisterAllHotkeys();
        RefreshKeyBoxes();
        RefreshScenes();
    }

    private static string HotkeyBoxText(string tag, HotkeySetting? setting)
        => setting is { IsSet: true } ? setting.Display : tag == "group" ? L.T("未设置") : "";

    // ---------- 设置 ----------
    private void Language_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || sender is not ComboBox { SelectedValue: string language } ||
            language == _settings.Language) return;

        _settings.Language = language;
        _settings.Save();
        RefreshInterfaceLanguage();
    }

    private void RefreshInterfaceLanguage()
    {
        if (L.Current == _settings.Language) return;
        EndOpacityAdjust(applyPending: true);
        navTip.IsOpen = false;
        opacityPop.IsOpen = false;
        CloseOverlay();
        txtStatus.Visibility = Visibility.Collapsed;
        L.Apply(_settings.Language);

        RefreshHotkeyHint();
        RefreshKeyBoxes();
        RefreshGroups();
        RefreshScenes();
        RefreshHiddenView();
        RefreshAdminState();
        RefreshStartupStatus();
        if (PanelSettings.Content != null) BuildOutlineColorPicker();
        _rows.Clear();
        if (PanelWindows.Content != null) RefreshSegments();
        RefreshWindowList();
        RefreshTray();
        UpdateNav();
    }

    private void ChkAuto_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SaveStartupOptions();
    }

    private void ApplyAutoStart()
    {
        try { StartupRegistration.Apply(_settings, Environment.ProcessPath); }
        catch (Exception ex) { ShowStatus(L.T("启动项写入失败：") + ex.Message); }
        RefreshStartupStatus();
    }

    private void BtnRepairStartup_Click(object sender, RoutedEventArgs e) => ApplyAutoStart();

    private void RefreshStartupStatus()
    {
        if (PanelSettings.Content == null) return;
        try
        {
            var status = StartupRegistration.Read(_settings, Environment.ProcessPath);
            txtStartupStatus.Text = status.Message;
            btnRepairStartup.Visibility = status.NeedsSync ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            txtStartupStatus.Text = L.T("无法读取启动项：") + ex.Message;
            btnRepairStartup.Visibility = Visibility.Visible;
        }
    }

    private void ChkTray_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.CloseToTray = chkCloseToTray.IsChecked == true;
        _settings.Save();
    }

    private void ChkRClick_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.RClickCloseHide = chkRClickClose.IsChecked == true;
        _settings.Save();
        InstallMouseHook();
    }

    /// <summary>
    /// 全局低级鼠标钩子只在需要时才装：它会把全系统每一次鼠标事件都回调到本进程，
    /// 功能关掉后继续挂着纯属白耗 CPU。所以随设置即时装卸。
    /// </summary>
    private void InstallMouseHook()
    {
        if (_settings.RClickCloseHide)
        {
            _mouseHook ??= new MouseHook(OnRightClickClose);
        }
        else
        {
            _mouseHook?.Dispose();
            _mouseHook = null;
        }
    }

    private void ChkMute_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.MuteOnHide = chkMuteOnHide.IsChecked == true;
        _settings.Save();
        if (!_settings.MuteOnHide) UnmuteAll();
    }

    private void ChkProtect_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.ProtectCoreWindows = chkProtect.IsChecked == true;
        _settings.Save();
    }

    private void ChkSilent_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        SaveStartupOptions();
    }

    private void SaveStartupOptions()
    {
        var previous = (_settings.AutoStart, _settings.SilentStart);
        _settings.AutoStart = chkAutoStart.IsChecked == true;
        _settings.SilentStart = chkSilentStart.IsChecked == true;
        if (_settings.Save())
        {
            ApplyAutoStart();
            return;
        }
        (_settings.AutoStart, _settings.SilentStart) = previous;
        _loading = true;
        try
        {
            chkAutoStart.IsChecked = _settings.AutoStart;
            chkSilentStart.IsChecked = _settings.SilentStart;
        }
        finally { _loading = false; }
    }

    private void ChkLight_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Theme = chkLight.IsChecked == true ? "Light" : "Dark";
        _settings.Save();
        ThemeService.Apply(_settings.Theme);
        UpdateNav();
        RefreshScenes();
    }

    private void TxtAutoShow_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        var t = txtAutoShow.Text.Trim();
        int v = 0;
        if (t.Length > 0) int.TryParse(t, out v);
        if (v < 0) v = 0;
        if (v > 1440) v = 1440;
        _settings.AutoShowMinutes = v;
        _settings.Save();
    }

    private void UnmuteAll()
    {
        foreach (var item in _store.Items.Where(item => item.MutedByUs && item.CanReleaseMute).DistinctBy(item => item.Pid))
            AudioMute.Restore(item.Pid, item.MutedAudioSessions);
        if (_store.Items.Any(item => item.MutedByUs))
        {
            foreach (var item in _store.Items) item.MutedByUs = false;
            _store.Save();
        }
    }

    /// <summary>
    /// 两条退出路径共用的完整清理。
    /// 以前只有托盘「退出」走 ForceExit 才释放鼠标钩子 / 托盘图标 / 热键；
    /// 关掉「关闭时收进托盘」后点 X，托盘图标会留在通知区（要等鼠标划过才消失），
    /// 全局低级钩子也只能靠进程退出被系统回收。现在统一走这里。
    /// </summary>
    private void ShutdownCleanup(bool preserveHiddenWindows = false)
    {
        if (!preserveHiddenWindows)
        {
            try { ShowAll(); } catch { }
            UnmuteAll();
        }
        if (_store.Items.Count > 0) _store.Save();
        CleanupWindowTools();
        _mouseHook?.Dispose();
        _mouseHook = null;
        _tray?.Dispose();
        _tray = null;
        for (int i = 0; i < 400; i++) Win32.UnregisterHotKey(_hwnd, i);
        // 显式停掉所有定时器：清理过程中不该再有一次 tick 去碰已经释放的对象
        _mainTimer?.Stop();
        _guardTimer?.Stop();
        _navTipTimer?.Stop();
        _statusTimer?.Stop();
        _flashTimer?.Stop();
        _opApplyTimer?.Stop();
        _opEndTimer?.Stop();
        _wheelApplyTimer?.Stop();
        _adjustmentTrimTimer?.Stop();
        _escapePollTimer?.Stop();
        _guardRetry.Clear();
    }

    private void ForceExit()
    {
        _exiting = true;
        ShutdownCleanup();
        Application.Current.Shutdown();
    }

    /// <summary>
    /// 退出前把改过的窗口收拾干净。
    /// 透明度必须还原 —— 否则那些窗口会永久卡在半透明，用户自己没办法救。
    /// 置顶保留（它是无害的窗口属性，账本下次启动会重新认领并继续描边）。
    /// </summary>
    private void CleanupWindowTools()
    {
        _snap.Dispose();
        try { if (_reference.Restore()) _winStore.RestoreAllAlpha(); } catch { }
        EndOpacityAdjust();
        _winStore.TopmostChanged -= SyncTopmostTimers;
        _outline?.Dispose();
        _outline = null;
        CloseOverlay(trim: false);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // 兜底：分组改名走的是 500ms 防抖，这里补一次落盘，别让最后一次编辑丢掉
        if (!_removing) _settings.Save();
        if (_exiting)
        {
            base.OnClosing(e);
            return;
        }
        if (_settings.CloseToTray)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        // 真正退出：和托盘「退出」走同一套清理，别留钩子 / 托盘图标 / 定时器
        ShutdownCleanup();
        base.OnClosing(e);
    }
}
