using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;

namespace HideWindowPro.Services;

/// <summary>按 exe token 缓存图标：优先已知路径，其次在运行中的进程里找</summary>
public static class IconCache
{
    private static readonly Dictionary<string, object?> _cache = new();
    private const int MaxEntries = 96;
    internal static void Clear() => _cache.Clear();

    public static System.Windows.Media.ImageSource? Get(string token, string? knownPath)
    {
        if (_cache.TryGetValue(token, out var v)) return v as System.Windows.Media.ImageSource;
        var v2 = Load(FindPath(token, knownPath));
        // 防御性上限：token 空间本应有界，但别让这个静态缓存无限长
        if (_cache.Count >= MaxEntries) _cache.Clear();
        _cache[token] = v2;
        return v2;
    }

    private static string? FindPath(string token, string? knownPath)
    {
        if (!string.IsNullOrEmpty(knownPath) && File.Exists(knownPath)) return knownPath;

        // 只按名字取进程：Process.GetProcesses() 会把全系统进程都造一遍 Process 对象，
        // 每个都要 OpenProcess 再读 MainModule，既慢又会漏进程句柄。
        var name = Path.GetFileNameWithoutExtension(token);
        if (string.IsNullOrEmpty(name)) return null;

        Process[] procs;
        try { procs = Process.GetProcessesByName(name); }
        catch { return null; }
        if (procs.Length == 0) return null;

        try
        {
            foreach (var p in procs)
            {
                try
                {
                    var f = p.MainModule?.FileName;
                    if (f != null && Path.GetFileName(f).Equals(token, StringComparison.OrdinalIgnoreCase))
                        return f;
                }
                catch { }
            }
        }
        finally
        {
            foreach (var p in procs) p.Dispose();
        }
        return null;
    }

    private static System.Windows.Media.ImageSource? Load(string? path)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            using var ico = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (ico == null) return null;
            var bs = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                ico.Handle, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bs.Freeze();
            return bs;
        }
        catch { return null; }
    }
}
