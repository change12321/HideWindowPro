using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace HideWindowPro.Services;

/// <summary>
/// 窗口调节页的一行。
/// 全部走 INotifyPropertyChanged 而不是每次刷新重建集合：
/// 重建会让滚动位置跳动、鼠标下的按钮闪一下、正在看的那一行被换掉。
/// 按 hwnd 做差异合并、只更新变了的属性，列表就不会闪。
/// </summary>
public class WindowRow : INotifyPropertyChanged
{
    public IntPtr Handle { get; init; }
    public uint Pid { get; init; }
    internal string? IconToken { get; init; }
    // Only materialized rows request icons. The shared cache owns the bitmap.
    public System.Windows.Media.ImageSource? Icon => string.IsNullOrEmpty(IconToken) ? null : IconCache.Get(IconToken, null);

    public event PropertyChangedEventHandler? PropertyChanged;

    private string _title = "";
    public string Title { get => _title; private set => Set(ref _title, value); }

    private string _process = "";
    public string Process { get => _process; private set => Set(ref _process, value); }

    private string _initial = "";
    public string Initial { get => _initial; private set => Set(ref _initial, value); }

    private bool _topmost;
    public bool IsTopmost { get => _topmost; private set { if (Set(ref _topmost, value)) { Notify(nameof(TopmostText)); Notify(nameof(SubText)); } } }

    private int _alpha = 100;
    public int Alpha
    {
        get => _alpha;
        private set
        {
            if (!Set(ref _alpha, value)) return;
            Notify(nameof(AlphaText));
            Notify(nameof(SubText));
            Notify(nameof(IsLow));
        }
    }

    private int _monitor;
    public int Monitor { get => _monitor; private set { if (Set(ref _monitor, value)) Notify(nameof(MonitorText)); } }

    private bool _minimized;
    public bool IsMinimized { get => _minimized; private set { if (Set(ref _minimized, value)) Notify(nameof(SubText)); } }

    private bool _canOpacity = true;
    public bool CanOpacity
    {
        get => _canOpacity;
        private set { if (Set(ref _canOpacity, value)) { Notify(nameof(AlphaText)); Notify(nameof(SubText)); } }
    }

    private string _note = "";
    /// <summary>"自带分层样式" 之类的说明，非空时优先显示在副标题末尾</summary>
    public string Note { get => _note; private set { if (Set(ref _note, value)) Notify(nameof(SubText)); } }

    private bool _adjusted;
    /// <summary>
    /// 这一条是否由我们改过 —— 以账本为准，而不是看窗口当前是不是置顶。
    /// 有些程序自己就把窗口设成 topmost（播放器、悬浮工具），那不是我们改的，
    /// 不该混进「已调节」让用户去"取消"，更不该被「全部取消置顶」一锅端。
    /// </summary>
    public bool IsAdjusted { get => _adjusted; private set => Set(ref _adjusted, value); }

    private bool _reference;
    public bool Reference { get => _reference; set { if (Set(ref _reference, value)) Notify(nameof(ReferenceText)); } }
    public string ReferenceText => L.T(Reference ? "退出参考层" : "参考层");
    public bool IsLow => _alpha < 15;

    public string TopmostText => _topmost ? L.T("取消置顶") : L.T("置顶");
    public string AlphaText => !_canOpacity ? "—" : (_alpha >= 100 ? "100%" : $"{_alpha}%");
    public string MonitorText => _monitor > 0 ? $"{_monitor}" : "—";

    public string SubText
    {
        get
        {
            var bits = new List<string>();
            if (!string.IsNullOrEmpty(_process)) bits.Add(_process);
            if (_minimized) bits.Add(L.T("最小化"));
            if (_topmost) bits.Add(L.T("已置顶"));
            if (_alpha < 100) bits.Add(L.F($"不透明度 {_alpha}%"));
            if (!string.IsNullOrEmpty(_note)) bits.Add(_note);
            return string.Join(" · ", bits);
        }
    }

    /// <summary>滑条拖动时只更新这一行的显示，不去重扫全系统窗口</summary>
    public void SetAlphaLocal(int percent)
    {
        Alpha = Math.Clamp(percent, 1, 100);
        if (percent < 100) IsAdjusted = true;
    }

    public void Update(string title, string process, bool topmost, int alpha,
                       int monitor, bool minimized, bool canOpacity, string note, bool adjusted)
    {
        Title = title;
        Process = process;
        IsTopmost = topmost;
        Alpha = alpha;
        Monitor = monitor;
        IsMinimized = minimized;
        CanOpacity = canOpacity;
        Note = note;
        IsAdjusted = adjusted;

        if (!string.IsNullOrWhiteSpace(title))
        {
            var c = title.TrimStart()[0];
            Initial = char.IsLetterOrDigit(c) ? char.ToUpperInvariant(c).ToString() : "·";
        }
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Notify(name);
        return true;
    }

    private void Notify(string? name)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
