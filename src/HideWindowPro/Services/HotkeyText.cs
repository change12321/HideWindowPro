namespace HideWindowPro.Services;

/// <summary>
/// 把「手打的一串文字」解析成热键。
/// 和「按下组合键」是两条并列的录入方式，互不干扰：
/// 带 Ctrl / Alt / Win 的按键走捕获，纯字符输入留在这里解析。
/// 解析不出就明确报错，不做模糊猜测 —— 猜错了用户会得到一个永远按不响的键，
/// 而且他自己看不出哪里错了。
/// </summary>
public static class HotkeyText
{
    private static readonly Dictionary<string, uint> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["space"] = 0x20, ["空格"] = 0x20,
        ["tab"] = 0x09,
        ["enter"] = 0x0D, ["return"] = 0x0D, ["回车"] = 0x0D,
        ["home"] = 0x24, ["end"] = 0x23,
        ["pgup"] = 0x21, ["pageup"] = 0x21,
        ["pgdn"] = 0x22, ["pagedown"] = 0x22,
        ["insert"] = 0x2D, ["ins"] = 0x2D,
        ["delete"] = 0x2E, ["del"] = 0x2E,
        ["←"] = 0x25, ["left"] = 0x25,
        ["↑"] = 0x26, ["up"] = 0x26,
        ["→"] = 0x27, ["right"] = 0x27,
        ["↓"] = 0x28, ["down"] = 0x28,
    };

    /// <summary>解析失败时 mods / vk 为 0，error 给出具体哪一段看不懂</summary>
    public static bool TryParse(string input, out uint mods, out uint vk, out string display, out string error)
    {
        mods = 0; vk = 0; display = "未设置"; error = "";

        var text = (input ?? "").Trim();
        if (text.Length == 0 || text == "未设置") return true;      // 空 = 清除热键

        // 分隔符统一成 '+'：允许 "ctrl + alt + t"、"Ctrl+Alt+T"、"Ctrl Alt T"
        var raw = text.Replace(" ", "").Replace("　", "");
        var parts = raw.Split(new[] { '+', '＋' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            error = L.T("内容为空");
            return false;
        }

        uint main = 0;
        string mainName = "";
        var modNames = new List<string>();

        foreach (var p in parts)
        {
            var t = p.Trim();
            if (t.Length == 0) continue;

            switch (t.ToLowerInvariant())
            {
                case "ctrl": case "control": case "ctl":
                    mods |= Win32.MOD_CONTROL; modNames.Add("Ctrl"); continue;
                case "alt":
                    mods |= Win32.MOD_ALT; modNames.Add("Alt"); continue;
                case "shift":
                    mods |= Win32.MOD_SHIFT; modNames.Add("Shift"); continue;
                case "win": case "windows": case "super": case "meta":
                    mods |= Win32.MOD_WIN; modNames.Add("Win"); continue;
            }

            if (main != 0)
            {
                error = L.F($"只能有一个主键，「{mainName}」和「{t}」重复了");
                return false;
            }

            if (t.Length == 1)
            {
                char c = char.ToUpperInvariant(t[0]);
                if (c is >= 'A' and <= 'Z') { main = (uint)('A' + (c - 'A')); mainName = c.ToString(); continue; }
                if (c is >= '0' and <= '9') { main = (uint)('0' + (c - '0')); mainName = c.ToString(); continue; }
            }

            if (t.Length is 2 or 3 && (t[0] is 'F' or 'f') && int.TryParse(t[1..], out int fn) && fn is >= 1 and <= 12)
            {
                main = (uint)(0x70 + fn - 1); mainName = "F" + fn; continue;
            }

            if (Named.TryGetValue(t, out uint nv))
            {
                main = nv;
                // Named 字典是忽略大小写的，这里的显示映射也必须忽略大小写：
                // 否则手打 "Right" 能查到键、却显示成 "Alt + Right"，
                // 而按组合键录入显示 "Alt + →"，同一个键两种写法。
                mainName = t.ToLowerInvariant() switch
                {
                    "←" or "left" => "←",
                    "↑" or "up" => "↑",
                    "→" or "right" => "→",
                    "↓" or "down" => "↓",
                    _ => t.Length <= 3 ? char.ToUpperInvariant(t[0]) + t[1..].ToLowerInvariant() : t,
                };
                continue;
            }

            error = L.F($"无法识别的键名：{t}");
            return false;
        }

        if (main == 0)
        {
            error = L.T("缺少主键（比如 T、F5、→）");
            return false;
        }
        if (mods == 0 && main is < 0x70 or > 0x7B)
        {
            error = L.T("至少要有一个 Ctrl / Alt / Shift / Win（F1–F12 可以单独用）");
            return false;
        }
        if (mods == Win32.MOD_ALT && main == 0x73)   // Alt+F4 会关窗口
        {
            error = L.T("Alt + F4 会直接关掉窗口，不能用作热键");
            return false;
        }

        vk = main;
        var seq = new List<string>();
        if ((mods & Win32.MOD_CONTROL) != 0) seq.Add("Ctrl");
        if ((mods & Win32.MOD_ALT) != 0) seq.Add("Alt");
        if ((mods & Win32.MOD_SHIFT) != 0) seq.Add("Shift");
        if ((mods & Win32.MOD_WIN) != 0) seq.Add("Win");
        seq.Add(mainName);
        display = string.Join(" + ", seq);
        return true;
    }

    /// <summary>危险组合：注册得成功，但按下会引发系统级副作用，直接拦掉并说明原因</summary>
    public static string? Danger(uint mods, uint vk)
    {
        bool ctrl = (mods & Win32.MOD_CONTROL) != 0, alt = (mods & Win32.MOD_ALT) != 0,
             shift = (mods & Win32.MOD_SHIFT) != 0, win = (mods & Win32.MOD_WIN) != 0;

        if (ctrl && alt && !shift && !win && vk is >= 0x25 and <= 0x28)
            return L.T("Ctrl + Alt + 方向键 是显卡驱动的屏幕旋转快捷键，按下去可能把桌面转成竖屏");
        if (ctrl && alt && vk == 0x2E)   // Ctrl+Alt+Delete
            return L.T("Ctrl + Alt + Delete 是系统保留组合，注册必然失败");
        if (win && vk == 0x4C)           // Win+L
            return L.T("Win + L 会锁定电脑");
        if (ctrl && alt && vk == 0x1B)   // Ctrl+Alt+Esc
            return L.T("Ctrl + Alt + Esc 是系统级组合，无法占用");
        return null;
    }
}
