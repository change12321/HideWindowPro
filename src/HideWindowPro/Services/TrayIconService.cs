using System.Drawing;
using System.Runtime.InteropServices;

namespace HideWindowPro.Services;

public class TrayIconService : IDisposable
{
    private readonly System.Windows.Forms.NotifyIcon _icon;
    private readonly Action _openAction, _showAllAction, _hideCurrentAction, _exitAction;
    private List<(string Name, Action Toggle)> _groups = new();
    private List<(string Name, Action Toggle)> _scenes = new();
    private int _hiddenCount;

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr hIcon);

    public TrayIconService(Action openAction, Action showAllAction, Action hideCurrentAction, Action exitAction)
    {
        _openAction = openAction;
        _showAllAction = showAllAction;
        _hideCurrentAction = hideCurrentAction;
        _exitAction = exitAction;
        _icon = new System.Windows.Forms.NotifyIcon
        {
            Icon = CreateIcon(),
            Text = L.T("baibaiwin"),
            Visible = true
        };
        RebuildMenu();
        _icon.DoubleClick += (_, _) => _openAction();
    }

    /// <summary>统一刷新：分组/场景菜单、隐藏数量角标</summary>
    public void Update(List<(string Name, Action Toggle)> groups,
                       List<(string Name, Action Toggle)> scenes,
                       int hiddenCount)
    {
        _groups = groups;
        _scenes = scenes;
        _hiddenCount = hiddenCount;

        // 内容没变就不重建：ContextMenuStrip 是重量级对象，每重建一次旧的就多漏一份
        var sig = L.Current + "|" + hiddenCount + "|" + string.Join("\u0001", groups.Select(g => g.Name))
                   + "|" + string.Join("\u0001", scenes.Select(s => s.Name));
        if (sig != _menuSig)
        {
            _menuSig = sig;
            RebuildMenu();
        }

        var text = hiddenCount > 0 ? L.F($"baibaiwin - 已隐藏 {hiddenCount} 个窗口") : L.T("baibaiwin");
        if (_icon.Text != text) _icon.Text = text;
    }

    internal void ShowWarning(string message)
    {
        _icon.ShowBalloonTip(4000, L.T("baibaiwin"), message, System.Windows.Forms.ToolTipIcon.Warning);
    }

    private string _menuSig = "";

    private void RebuildMenu()
    {
        var old = _icon.ContextMenuStrip;
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add(_hiddenCount > 0 ? L.F($"打开主窗口（已隐藏 {_hiddenCount}）") : L.T("打开主窗口"), null, (_, _) => _openAction());
        menu.Items.Add(L.T("隐藏当前窗口"), null, (_, _) => _hideCurrentAction());
        menu.Items.Add(L.T("显示全部隐藏窗口"), null, (_, _) => _showAllAction());

        if (_groups.Count > 0)
        {
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            foreach (var (name, toggle) in _groups)
            {
                var captured = toggle;
                menu.Items.Add(L.F($"组：{name}（切换）"), null, (_, _) => captured());
            }
        }
        if (_scenes.Count > 0)
        {
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            foreach (var (name, toggle) in _scenes)
            {
                var captured = toggle;
                menu.Items.Add(L.F($"场景：{name}（切换）"), null, (_, _) => captured());
            }
        }
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(L.T("退出"), null, (_, _) => _exitAction());
        _icon.ContextMenuStrip = menu;

        // 旧菜单必须显式释放：只把属性指向新菜单，旧对象持有的 ToolStripItem / 字体 / GDI 资源不会因此归还
        if (old != null)
        {
            try { old.Dispose(); } catch { }
        }
    }

    private static Icon CreateIcon()
    {
        using var bmp = new Bitmap(64, 64);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var bg = new SolidBrush(Color.FromArgb(124, 106, 250));
            using var path = new System.Drawing.Drawing2D.GraphicsPath();
            int r = 16;
            path.AddArc(0, 0, r, r, 180, 90);
            path.AddArc(64 - r, 0, r, r, 270, 90);
            path.AddArc(64 - r, 64 - r, r, r, 0, 90);
            path.AddArc(0, 64 - r, r, r, 90, 90);
            path.CloseFigure();
            g.FillPath(bg, path);
            using var white = new Pen(Color.White, 5);
            g.DrawEllipse(white, 14, 22, 36, 20);
            using var pupil = new SolidBrush(Color.White);
            g.FillEllipse(pupil, 27, 27, 10, 10);
        }
        var hIcon = bmp.GetHicon();
        var icon = Icon.FromHandle(hIcon);
        var clone = (Icon)icon.Clone();
        DestroyIcon(hIcon);
        return clone;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        var menu = _icon.ContextMenuStrip;
        _icon.ContextMenuStrip = null;
        try { menu?.Dispose(); } catch { }
        _icon.Dispose();
    }
}
