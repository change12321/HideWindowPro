using System.IO;
using System.Text.RegularExpressions;

namespace HideWindowPro.Services;

public partial class AppSettings
{
    internal static string StandardDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "隐窗助手");
    internal static string PortableDir => Path.Combine(Path.GetDirectoryName(Environment.ProcessPath!)!, "baibaiwin-data");
    internal static string Marker => Path.Combine(PortableDir, "portable.flag");
    internal static bool Portable { get; } = System.IO.File.Exists(Marker);
    public static string Dir => Portable ? PortableDir : StandardDir;
    internal static string OtherDir => Portable ? StandardDir : PortableDir;

    internal static bool IsBackup(string name) =>
        Regex.IsMatch(name, @"^settings\.backup\.[0-9]{21}-[a-f0-9]{32}\.json$");
    internal static string[] Backups(string dir) => Directory.Exists(dir)
        ? Directory.GetFiles(dir, "settings.backup.*.json").Where(f => IsBackup(Path.GetFileName(f)))
            .OrderByDescending(f => f, StringComparer.Ordinal).ToArray() : [];

    internal static AppSettings ReadBackup(string path) => Deserialize(System.IO.File.ReadAllText(path));

    private static void SaveConfig(string path, string json)
    {
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        string? previous = System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path) : null;
        if (previous == json) return;
        var temp = path + ".tmp";
        if (System.IO.File.Exists(temp) && (System.IO.File.GetAttributes(temp) & FileAttributes.ReparsePoint) != 0)
            throw new IOException(temp);
        System.IO.File.WriteAllText(temp, json);
        if (previous == null) { System.IO.File.Move(temp, path); return; }
        bool valid = true;
        try { Deserialize(previous); }
        catch (System.Text.Json.JsonException) { valid = false; }
        string backup = Path.Combine(dir, $"settings.backup.{DateTime.UtcNow:yyyyMMddHHmmssfffffff}-{Guid.NewGuid():N}.json");
        if (!valid) backup = path + "." + Guid.NewGuid().ToString("N") + ".corrupt";
        // Copy then rename also works on portable media without ReplaceFile support.
        System.IO.File.Copy(path, backup);
        try { System.IO.File.Move(temp, path, overwrite: true); }
        catch { System.IO.File.Delete(backup); throw; }
        foreach (string old in Backups(dir).Skip(3))
        {
            try { System.IO.File.Delete(old); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* retry on the next change */ }
        }
    }

    internal void SwitchStorage()
    {
        EnsureWritable();
        SaveOrThrow();
        Directory.CreateDirectory(OtherDir);
        if ((System.IO.File.GetAttributes(OtherDir) & FileAttributes.ReparsePoint) != 0)
            throw new IOException(OtherDir);
        foreach (var name in new[] { "hidden.json", "windowstate.json", "reference.json" })
        {
            string path = Path.Combine(OtherDir, name);
            if (System.IO.File.Exists(path) && System.IO.File.ReadAllText(path).Trim() != "[]")
                throw new IOException(L.T("目标目录仍有恢复记录，请先恢复窗口。"));
        }
        SaveConfig(Path.Combine(OtherDir, "settings.json"), ToJson());
        if (Portable) System.IO.File.Delete(Marker);
        else { using var marker = System.IO.File.Open(Marker, FileMode.CreateNew, FileAccess.Write); }
    }
}
