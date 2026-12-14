using System.IO;
using Microsoft.Win32;

namespace HideWindowPro.Services;

internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Entry = "隐窗助手";
    private static readonly string[] LegacyEntries = { "HideWindowPro", "隐藏助手", "WindowHider" };

    internal static void RemoveOwned()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key == null) return;
        foreach (var name in LegacyEntries.Append(Entry))
            if (key.GetValue(name) is string value && Environment.ProcessPath is string exe &&
                string.Equals(Parse(value).Path, exe, StringComparison.OrdinalIgnoreCase))
                key.DeleteValue(name, false);
    }

    public static void Apply(AppSettings settings, string? executable)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (settings.AutoStart)
        {
            if (string.IsNullOrEmpty(executable)) throw new InvalidOperationException(L.T("无法获取当前程序路径。"));
            key.SetValue(Entry, $"\"{executable}\"" + (settings.SilentStart ? " --silent" : ""));
        }
        else key.DeleteValue(Entry, false);

        // Only retire legacy names whose command still points to this executable.
        foreach (string legacy in LegacyEntries)
            if (key.GetValue(legacy) is string value &&
                string.Equals(Parse(value).Path, executable, StringComparison.OrdinalIgnoreCase))
                key.DeleteValue(legacy, false);
    }

    public static (string Message, bool NeedsSync) Read(AppSettings settings, string? executable)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        var result = Check(settings, executable, key?.GetValue(Entry) as string);
        if (key != null && LegacyEntries.Any(name => key.GetValue(name) is string value &&
            string.Equals(Parse(value).Path, executable, StringComparison.OrdinalIgnoreCase)))
            return (result.Message + L.T(" 另有指向当前程序的旧启动项。"), true);

        using var approved = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
        if (settings.AutoStart && !result.NeedsSync &&
            approved?.GetValue(Entry) is byte[] { Length: > 0 } state && state[0] is 3 or 7)
            return (L.T("注册表路径正确，但该启动项在 Windows 中已禁用。"), false);
        return result;
    }

    internal static (string Message, bool NeedsSync) Check(AppSettings settings, string? executable, string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return settings.AutoStart ? (L.T("启动项缺失。"), true) : (L.T("启动项已关闭。"), false);
        if (!settings.AutoStart) return (L.T("开关已关闭，但注册表仍有启动项。"), true);

        var (path, arguments) = Parse(command);
        if (path == null) return (L.T("启动命令格式有误。"), true);
        if (!File.Exists(path)) return (L.F($"启动路径已失效：{path}"), true);
        if (!string.Equals(path, executable, StringComparison.OrdinalIgnoreCase))
            return (L.F($"启动项指向其他位置：{path}"), true);
        if (!string.Equals(arguments, settings.SilentStart ? "--silent" : "", StringComparison.OrdinalIgnoreCase))
            return (L.T("启动项参数与静默启动设置不一致。"), true);
        return (settings.SilentStart ? L.T("注册表配置正确 · 静默启动") : L.T("注册表配置正确 · 显示主窗口"), false);
    }

    private static (string? Path, string Arguments) Parse(string command)
    {
        command = command.Trim();
        int end = command.StartsWith('"') ? command.IndexOf('"', 1) : command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) + 4;
        if (end < 4) return (null, "");
        string path = command[..end].Trim('"');
        if (end < command.Length && command[end] == '"') end++;
        return (path, command[end..].Trim());
    }
}
