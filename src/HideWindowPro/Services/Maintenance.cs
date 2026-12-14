using System.IO;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;

namespace HideWindowPro.Services;

internal static class Maintenance
{
    internal sealed record Cache(string Path, string Version, long Bytes, string State)
    {
        public override string ToString() => $"{Version}   ·   {Bytes / 1048576d:F1} MiB   ·   {L.T(State)}   ·   {System.IO.Path.GetFileName(Path)}";
    }

    internal static string CacheRoot => Path.Combine(Path.GetTempPath(), ".net", "baibaiwin");
    private static bool Linked(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    private static readonly string[] Cultures = ["cs","de","es","fr","it","ja","ko","pl","pt-BR","ru","tr","zh-Hans","zh-Hant","en","en-US","ru-RU"];

    internal static IEnumerable<Cache> Scan()
    {
        string root = CacheRoot;
        if (!Directory.Exists(root) || Linked(root) || Linked(Path.GetDirectoryName(root)!)) yield break;
        foreach (string path in Directory.GetDirectories(root))
        {
            Cache? entry;
            try { entry = Inspect(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            if (entry != null) yield return entry;
        }
    }

    private static Cache? Inspect(string path)
    {
        if (!Regex.IsMatch(Path.GetFileName(path), @"^[A-Za-z0-9_+=-]{8,64}$") || Linked(path)) return null;
        string app = Path.Combine(path, "baibaiwin.dll");
        if (!File.Exists(app) || Linked(app) || !File.Exists(Path.Combine(path, "baibaiwin.runtimeconfig.json"))) return null;
        var info = FileVersionInfo.GetVersionInfo(app);
        if (info.ProductName != "baibaiwin" || info.FileVersion == null) return null;
        string state = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory).Equals(path, StringComparison.OrdinalIgnoreCase)
            ? "当前版本" : "可清理";
        var files = Directory.GetFiles(path).ToList();
        foreach (var sub in Directory.GetDirectories(path))
        {
            if (Linked(sub) || !Cultures.Contains(Path.GetFileName(sub)) || Directory.GetDirectories(sub).Length != 0) return null;
            var resources = Directory.GetFiles(sub);
            if (resources.Any(f => !f.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(Path.Combine(AppContext.BaseDirectory, "ru", Path.GetFileName(f))))) return null;
            files.AddRange(resources);
        }
        long size = 0;
        foreach (var file in files)
        {
            if (Linked(file)) return null;
            size += new FileInfo(file).Length;
            if (state is "含未知文件" or "正在使用") continue;
            string name = Path.GetFileName(file);
            if (Path.GetDirectoryName(file) == path &&
                (Path.GetExtension(name) is not (".dll" or ".json") || !File.Exists(Path.Combine(AppContext.BaseDirectory, name))))
                state = "含未知文件";
            else if (state == "可清理")
            {
                try { using var handle = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { state = "正在使用"; }
            }
        }
        return new Cache(path, info.FileVersion, size, state);
    }

    internal static void Clean(Cache item)
    {
        if (item.State != "可清理" || Path.GetDirectoryName(item.Path) != CacheRoot ||
            Linked(CacheRoot) || Linked(Path.GetDirectoryName(CacheRoot)!) || Inspect(item.Path) != item)
            throw new IOException(L.T("缓存状态已变化，请重新检查。"));
        FileSystem.DeleteDirectory(item.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
    }

    internal static bool Restore(HiddenStore hidden, WindowStateStore windows)
    {
        hidden.BeginBatch();
        try
        {
            foreach (var item in hidden.Items.ToArray())
            {
                if (item.IsCurrentWindow && !Win32.IsWindowVisible(item.Handle))
                {
                    if (Win32.IsHungAppWindow(item.Handle)) continue;
                    WindowPlacement.Restore(item.Handle, item.Placement, true);
                    for (int n = 0; n < 10 && !Win32.IsWindowVisible(item.Handle); n++) Thread.Sleep(20);
                    if (item.IsCurrentWindow && !Win32.IsWindowVisible(item.Handle)) continue;
                }
                hidden.Remove(item);
                if (item.MutedByUs && item.CanReleaseMute && !hidden.Items.Any(x => x.Pid == item.Pid && x.MutedByUs))
                    AudioMute.Restore(item.Pid, item.MutedAudioSessions);
            }
        }
        finally { hidden.EndBatch(); }
        windows.RestoreAllAlpha();
        foreach (var record in windows.Items.Where(r => r.Topmost).ToArray())
        {
            var h = new IntPtr(record.Hwnd);
            if (!WindowStateStore.IsCurrentWindow(record) || Win32.IsHungAppWindow(h)) continue;
            if (Win32.IsTopmost(h)) Win32.SetTopmost(h, false, false, out _);
            if (!Win32.IsTopmost(h)) windows.ClearTopmost(h);
        }
        hidden.RetryPendingSave();
        windows.RetryPendingSave();
        return hidden.Items.Count == 0 && windows.Count == 0 && !hidden.PendingWrite &&
            !windows.PendingWrite && !hidden.ReadFailed && !windows.ReadFailed;
    }

    internal static bool Rescue()
    {
        if (!new ReferenceLayer().Restore()) return false;
        var hidden = new HiddenStore();
        var windows = new WindowStateStore();
        hidden.LoadFromDisk();
        windows.Load();
        return Restore(hidden, windows);
    }

    internal static IEnumerable<string> ProfileFiles()
    {
        string dir = AppSettings.Dir;
        if (!Directory.Exists(dir)) yield break;
        if (Linked(dir)) throw new IOException(dir);
        foreach (var file in Directory.GetFiles(dir))
        {
            var name = Path.GetFileName(file);
            if (!Linked(file) && (name is "settings.json" or "settings.before-import.json" or "error.log" or
                "error.log.old" or "windowstate.json" or "hidden.json" or "windowstate.json.corrupt" or
                "reference.json.tmp" or "settings.json.tmp" or "hidden.json.tmp" or "windowstate.json.tmp" ||
                AppSettings.IsBackup(name) || Regex.IsMatch(name, @"^settings\.json\.(\d{17}|[a-f0-9]{32})\.corrupt$") ||
                (AppSettings.Portable && name == "portable.flag"))) yield return file;
        }
    }
}
