using System.Windows;

namespace HideWindowPro.Services;

/// <summary>深色/浅色主题切换（替换第一个合并字典，界面用 DynamicResource 实时响应）</summary>
public static class ThemeService
{
    public static string Current { get; private set; } = "Dark";

    public static void Apply(string name)
    {
        try
        {
            var file = string.Equals(name, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
            var assemblyName = typeof(ThemeService).Assembly.GetName().Name;
            var dict = new ResourceDictionary { Source = new Uri($"/{assemblyName};component/Themes/{file}.xaml", UriKind.Relative) };
            var md = Application.Current.Resources.MergedDictionaries;
            if (md.Count > 0) md[0] = dict;
            else md.Add(dict);
            Current = file;
        }
        catch { /* 主题加载失败时保持默认，不影响功能 */ }
    }
}
