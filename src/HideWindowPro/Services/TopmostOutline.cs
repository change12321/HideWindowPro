using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
// WinForms / Drawing 的隐式 using 也带了 Brush / Color，两个同名类型必须显式指定
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace HideWindowPro.Services;

/// <summary>
/// 给「被我们置顶的窗口」画一圈细边。
///
/// 为什么不用标题栏角标：那个位置正好是最小化 / 最大化 / 关闭三个按钮。
/// 覆盖窗即使设了鼠标穿透，按钮也是被盖住看不见的；不设穿透则直接让人关不掉窗口。
/// 边缘描边不占任何内容像素，就没有这个问题。
///
/// 每个置顶窗口配四条无焦点、鼠标穿透的边。位置用 SetWindowPos 按物理像素设，
/// 不走 WPF 的 Left/Top —— 后者是 DIP，在 150% 缩放的屏上会整体偏移并缩小。
/// </summary>
public class TopmostOutline : IDisposable
{
    /// <summary>可选描边颜色。null 的 Hex = 跟随主题（用 DynamicResource Accent）</summary>
    public static readonly (string Key, string Name, string? Hex)[] Palette =
    {
        ("Accent", "跟随主题", null),
        ("Blue",   "蓝",       "#3B82F6"),
        ("Green",  "绿",       "#10B981"),
        ("Amber",  "橙",       "#F59E0B"),
        ("Violet", "紫",       "#A855F7"),
        ("Red",    "红",       "#EF4444"),
        ("Cyan",   "青",       "#06B6D4"),
    };

    /// <summary>不描边。放在 Palette 之外，所以界面上要单独画一个「无边框」按钮</summary>
    public const string NoneKey = "None";

    private readonly Dictionary<IntPtr, OutlineWindow> _wins = new();
    private readonly DispatcherTimer _timer;
    private readonly Func<IReadOnlyList<WindowStateStore.Rec>> _provider;
    private readonly Action _onFramesReleased;
    private readonly HashSet<IntPtr> _wanted = new();
    private readonly List<IntPtr> _expired = new();
    private Brush? _brush;
    private string _colorKey;

    /// <param name="provider">每 tick 调一次，返回当前账本</param>
    /// <param name="colorKey">初始颜色键，见 Palette / NoneKey</param>
    public TopmostOutline(Func<IReadOnlyList<WindowStateStore.Rec>> provider, string colorKey, Action onFramesReleased)
    {
        _provider = provider;
        _colorKey = Normalize(colorKey);
        _brush = BrushFor(_colorKey);
        _onFramesReleased = onFramesReleased;
        // 60ms ≈ 一帧多一点的余量：拖动时边框跟得上，又不必每帧都去读窗口矩形
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        _timer.Tick += (_, _) => Refresh();
    }

    public static string Normalize(string? key)
    {
        if (string.Equals(key, NoneKey, StringComparison.OrdinalIgnoreCase)) return NoneKey;
        foreach (var p in Palette)
            if (string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)) return p.Key;
        return "Accent";
    }

    /// <summary>换颜色。已经在屏幕上的描边立即改，不用等下一次 tick 重建</summary>
    public void SetColor(string? key)
    {
        key = Normalize(key);
        if (key == _colorKey) return;
        _colorKey = key;
        SetActive(_provider().Any(r => r.Topmost));

        if (key == NoneKey)
        {
            ClearAll();
            return;
        }

        _brush = BrushFor(key);
        foreach (var w in _wins.Values) w.SetBrush(_brush);
    }

    public void SetActive(bool active)
    {
        _timer.IsEnabled = active && _colorKey != NoneKey;
        if (!_timer.IsEnabled) ClearAll();
    }

    public void Dispose()
    {
        _timer.Stop();
        ClearAll();
    }

    private void ClearAll()
    {
        if (_wins.Count == 0) return;
        foreach (var w in _wins.Values)
        {
            w.Dispose();
        }
        _wins.Clear();
        _onFramesReleased();
    }

    /// <summary>null = 跟随主题</summary>
    private static Brush? BrushFor(string key)
    {
        foreach (var p in Palette)
        {
            if (p.Key != key) continue;
            if (p.Hex == null) return null;
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(p.Hex));
            b.Freeze();
            return b;
        }
        return null;
    }

    private void Refresh()
    {
        try
        {
            if (_colorKey == NoneKey)
            {
                if (_wins.Count > 0) ClearAll();
                return;
            }

            _wanted.Clear();
            foreach (var r in _provider())
            {
                if (!r.Topmost) continue;
                var h = new IntPtr(r.Hwnd);
                if (!Win32.IsWindow(h) || !Win32.IsTopmost(h)) continue;
                if (!Win32.IsWindowVisible(h) || Win32.IsIconic(h)) continue;
                _wanted.Add(h);
            }

            bool hadFrames = _wins.Count > 0;
            _expired.Clear();
            foreach (var key in _wins.Keys)
                if (!_wanted.Contains(key)) _expired.Add(key);
            foreach (var key in _expired)
            {
                _wins[key].Dispose();
                _wins.Remove(key);
            }

            foreach (var h in _wanted)
            {
                if (!Win32.TryGetFrameBounds(h, out var rc)) continue;
                if (!_wins.TryGetValue(h, out var frame))
                {
                    try { _wins[h] = frame = new OutlineWindow(_brush); }
                    catch { continue; }
                }
                frame.Place(rc.L, rc.T, rc.R - rc.L, rc.B - rc.T);
            }
            if (hadFrames && _wins.Count == 0) _onFramesReleased();
        }
        catch { }
    }

    private sealed class OutlineWindow : IDisposable
    {
        private const int Thickness = 2;
        private readonly List<HwndSource> _edges = new(4);
        private (int X, int Y, int Width, int Height)? _position;

        public OutlineWindow(Brush? brush)
        {
            // 只给细边分配渲染表面。透明中心不需要一块和目标窗口等大的位图。
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    var parameters = new HwndSourceParameters("隐窗助手置顶描边", 1, 1)
                    {
                        WindowStyle = unchecked((int)0x80000000), // WS_POPUP
                        ExtendedWindowStyle = Win32.WS_EX_TRANSPARENT | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW,
                        UsesPerPixelOpacity = true,
                    };
                    var edge = new HwndSource(parameters);
                    _edges.Add(edge);
                    edge.RootVisual = new Border { IsHitTestVisible = false };
                }
                SetBrush(brush);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void SetBrush(Brush? brush)
        {
            foreach (var edge in _edges)
            {
                var border = (Border)edge.RootVisual;
                if (brush == null)
                    border.SetResourceReference(Border.BackgroundProperty, "Accent");
                else
                    border.Background = brush;
            }
        }

        public void Place(int x, int y, int width, int height)
        {
            if (width <= 0 || height <= 0 || _position == (x, y, width, height)) return;
            int horizontal = Math.Min(Thickness, height);
            int vertical = Math.Min(Thickness, width);
            Win32.PlaceTopmostFrame(_edges[0].Handle, x, y, width, horizontal);
            Win32.PlaceTopmostFrame(_edges[1].Handle, x, y + height - horizontal, width, horizontal);
            Win32.PlaceTopmostFrame(_edges[2].Handle, x, y, vertical, height);
            Win32.PlaceTopmostFrame(_edges[3].Handle, x + width - vertical, y, vertical, height);
            _position = (x, y, width, height);
        }

        public void Dispose()
        {
            foreach (var edge in _edges) edge.Dispose();
            _edges.Clear();
        }
    }
}
