using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HideWindowPro.Services;

public class HotkeySetting
{
    public uint Mods { get; set; }
    public uint Key { get; set; }
    public string Display { get; set; } = "";
    public bool IsSet => Key != 0;
}

public class GroupInfo
{
    public string Name { get; set; } = L.T("新分组");
    public HotkeySetting Hotkey { get; set; } = new() { Mods = Win32.MOD_ALT, Key = 0, Display = "" };
    public List<string> Programs { get; set; } = new();
    public bool PreventShow { get; set; } = false;
    public bool MuteOnHide { get; set; } = false;
}

/// <summary>场景：一键切换多个分组的组合</summary>
public class SceneInfo
{
    public string Name { get; set; } = L.T("新场景");
    public List<int> Groups { get; set; } = new();
    public HotkeySetting Hotkey { get; set; } = new() { Mods = Win32.MOD_CONTROL | Win32.MOD_ALT, Key = 0, Display = "" };
}

public partial class AppSettings
{
    public HotkeySetting Hide { get; set; } = new();
    public HotkeySetting ShowLast { get; set; } = new();
    public HotkeySetting ShowAll { get; set; } = new();
    public HotkeySetting Summon { get; set; } = new();
    public string Language { get; set; } = L.Chinese;

    public bool CloseToTray { get; set; } = true;
    public bool AutoStart { get; set; } = false;
    public bool SilentStart { get; set; } = false;
    public bool RClickCloseHide { get; set; } = true;
    public bool MuteOnHide { get; set; } = false;
    public List<GroupInfo> Groups { get; set; } = new();
    public List<SceneInfo> Scenes { get; set; } = new();
    public Dictionary<string, string> ProgramPaths { get; set; } = new();  // token -> 已知 exe 路径

    // ---- v1.2 新增 ----
    public bool ProtectCoreWindows { get; set; } = true;  // 误藏保护
    public int AutoShowMinutes { get; set; } = 0;         // 隐藏后自动恢复分钟数，0=关闭
    public string Theme { get; set; } = "Dark";           // Dark / Light

    public HotkeySetting Topmost { get; set; } = new();
    public HotkeySetting Opacity { get; set; } = new();
    public HotkeySetting Reference { get; set; } = new();
    public int ReferenceOpacity { get; set; } = 60;
    public bool SnapWindows { get; set; }
    public bool TrayHide { get; set; } = true;
    public bool TrayShow { get; set; } = true;
    public bool TrayGroups { get; set; } = true;
    public bool TrayScenes { get; set; } = true;
    public int TrayDouble { get; set; } = 1;
    public int TrayMiddle { get; set; }

    public HotkeySetting MoveMonitor { get; set; } = new();

    // ---- v1.3.3 新增：置顶描边外观 ----
    // Accent = 跟随主题（默认）；Blue/Green/Amber/Violet/Red/Cyan = 固定色；None = 不描边
    public string OutlineColor { get; set; } = "Accent";



    /// <summary>改名前的旧目录（配置还在里面，需要一次性迁移）</summary>
    private static string LegacyDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HideWindowPro");

    public static string UndoFile => Path.Combine(Dir, "settings.before-import.json");

    private static string File => Path.Combine(Dir, "settings.json");

    /// <summary>首次运行新版时，把旧目录的配置搬到中文目录，避免用户的设置/隐藏记录丢失</summary>
    public static void MigrateLegacy()
    {
        try
        {
            if (Portable || System.IO.File.Exists(File)) return;          // 已是新目录，无需迁移
            if (!Directory.Exists(LegacyDir)) return;
            Directory.CreateDirectory(Dir);
            foreach (var name in new[] { "settings.json", "hidden.json" })
            {
                var src = Path.Combine(LegacyDir, name);
                var dest = Path.Combine(Dir, name);
                if (System.IO.File.Exists(src) && !System.IO.File.Exists(dest))
                    System.IO.File.Copy(src, dest);
            }
        }
        catch { }
    }

    public static AppSettings Load()
    {
        try
        {
            return Deserialize(System.IO.File.ReadAllText(File));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new AppSettings();
        }
        catch (JsonException)
        {
            // Preserve the original before a later settings change can replace it.
            var backup = File + "." + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + ".corrupt";
            try { System.IO.File.Copy(File, backup); }
            catch { return new AppSettings { _blockOverwrite = true, LoadFailed = true }; }
            return new AppSettings { LoadFailed = true };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new AppSettings { _blockOverwrite = true, LoadFailed = true };
        }
    }

    public static AppSettings Import(string json, AppSettings current, out bool includesStartup)
    {
        if (JsonNode.Parse(json) is not JsonObject imported)
            throw new JsonException(L.T("配置文件应包含一个 JSON 对象。"));

        includesStartup = imported.ContainsKey(nameof(AutoStart)) || imported.ContainsKey(nameof(SilentStart));

        // 旧版文件可能没有新设置。只用文件中的已知字段覆盖当前值。
        var merged = JsonSerializer.SerializeToNode(current)!.AsObject();
        int count = 0;
        foreach (var (name, value) in imported)
        {
            if (!merged.ContainsKey(name)) continue;
            merged[name] = value?.DeepClone();
            count++;
        }
        if (count == 0) throw new JsonException(L.T("文件中没有可导入的设置。"));
        return Deserialize(merged.ToJsonString());
    }

    private static AppSettings Deserialize(string json)
    {
        var settings = JsonSerializer.Deserialize<AppSettings>(json)
            ?? throw new JsonException(L.T("配置不能为空。"));

        settings.Language = L.Normalize(settings.Language);
        settings.Hide ??= new HotkeySetting();
        settings.ShowLast ??= new HotkeySetting();
        settings.ShowAll ??= new HotkeySetting();
        settings.Summon ??= new HotkeySetting();
        settings.Topmost ??= new HotkeySetting();
        settings.Opacity ??= new HotkeySetting();
        settings.Reference ??= new HotkeySetting();
        if (settings.ReferenceOpacity is < 15 or > 95) settings.ReferenceOpacity = 60;
        if (settings.TrayDouble is < 0 or > 4) settings.TrayDouble = 1;
        if (settings.TrayMiddle is < 0 or > 4) settings.TrayMiddle = 0;
        settings.MoveMonitor ??= new HotkeySetting();
        settings.Groups ??= new List<GroupInfo>();
        settings.Scenes ??= new List<SceneInfo>();
        settings.ProgramPaths ??= new Dictionary<string, string>();
        settings.Theme = string.Equals(settings.Theme, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
        settings.OutlineColor = string.IsNullOrEmpty(settings.OutlineColor) ? "Accent" : settings.OutlineColor;
        settings.AutoShowMinutes = Math.Clamp(settings.AutoShowMinutes, 0, 1440);

        foreach (var group in settings.Groups)
        {
            if (group == null) throw new JsonException(L.T("分组不能为空。"));
            group.Programs ??= new List<string>();
            if (group.Programs.Any(string.IsNullOrWhiteSpace))
                throw new JsonException(L.T("分组程序名称不能为空。"));
            group.Hotkey ??= new HotkeySetting();
        }
        foreach (var scene in settings.Scenes)
        {
            if (scene == null) throw new JsonException(L.T("场景不能为空。"));
            scene.Groups ??= new List<int>();
            scene.Hotkey ??= new HotkeySetting();
        }
        return settings;
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOpts);

    private bool _blockOverwrite;
    internal bool LoadFailed { get; private set; }
    internal event Action<bool>? SaveCompleted;

    public bool Save()
    {
        try { SaveOrThrow(); }
        catch { SaveCompleted?.Invoke(false); return false; }
        SaveCompleted?.Invoke(true);
        return true;
    }

    public void EnsureWritable()
    {
        if (_blockOverwrite) throw new IOException(L.T("未能读取原配置，已停止覆盖。请检查配置目录后重启。"));
    }

    public void SaveOrThrow()
    {
        EnsureWritable();
        SaveConfig(File, ToJson());
    }

    public void SaveUndo() => WriteSnapshot(UndoFile);

    public static AppSettings ReadUndo() => Deserialize(System.IO.File.ReadAllText(UndoFile));

    private void WriteSnapshot(string path)
    {
        Directory.CreateDirectory(Dir);
        // 先写临时文件再替换，避免中途退出损坏配置。
        var tmp = path + ".tmp";
        System.IO.File.WriteAllText(tmp, ToJson());
        System.IO.File.Move(tmp, path, overwrite: true);
    }

    public List<string> DescribeChanges(AppSettings next)
    {
        var before = JsonSerializer.SerializeToNode(this)!.AsObject();
        var after = JsonSerializer.SerializeToNode(next)!.AsObject();
        var labels = new Dictionary<string, string>
        {
            [nameof(Hide)] = L.T("隐藏当前窗口"), [nameof(ShowLast)] = L.T("显示最近隐藏"),
            [nameof(ShowAll)] = L.T("全部显示"), [nameof(Summon)] = L.T("呼出主窗口"),
            [nameof(Topmost)] = L.T("置顶热键"), [nameof(Opacity)] = L.T("透明度热键"),
            [nameof(Reference)] = L.T("参考层热键"), [nameof(ReferenceOpacity)] = L.T("参考层不透明度"),
            [nameof(SnapWindows)] = L.T("窗口吸附"), [nameof(TrayDouble)] = L.T("托盘双击"),
            [nameof(TrayMiddle)] = L.T("托盘中键"), [nameof(TrayHide)] = L.T("托盘显示隐藏操作"),
            [nameof(TrayShow)] = L.T("托盘显示全部恢复"), [nameof(TrayGroups)] = L.T("托盘显示分组"),
            [nameof(TrayScenes)] = L.T("托盘显示场景"),
            [nameof(MoveMonitor)] = L.T("换屏热键"), [nameof(CloseToTray)] = L.T("关闭到托盘"),
            [nameof(AutoStart)] = L.T("开机自动启动"), [nameof(SilentStart)] = L.T("静默启动"),
            [nameof(RClickCloseHide)] = L.T("右键关闭时隐藏"), [nameof(MuteOnHide)] = L.T("隐藏时静音"),
            [nameof(ProtectCoreWindows)] = L.T("误藏保护"), [nameof(AutoShowMinutes)] = L.T("自动恢复分钟数"),
            [nameof(Language)] = L.T("界面语言"), [nameof(Theme)] = L.T("主题"), [nameof(OutlineColor)] = L.T("置顶描边"),
            [nameof(Groups)] = L.T("隐藏分组"), [nameof(Scenes)] = L.T("场景"), [nameof(ProgramPaths)] = L.T("程序路径")
        };
        var changes = new List<string>();
        foreach (var (name, description) in labels)
        {
            if (JsonNode.DeepEquals(before[name], after[name])) continue;
            string oldValue = name == nameof(Language) ? L.LanguageName(Language) : Format(before[name]);
            string newValue = name == nameof(Language) ? L.LanguageName(next.Language) : Format(after[name]);
            changes.Add(oldValue == newValue
                ? L.F($"{description}：内容更新（{newValue}）")
                : $"{description}：{oldValue} → {newValue}");
        }
        return changes;

        static string Format(JsonNode? node)
        {
            if (node is JsonArray list)
            {
                var names = list.OfType<JsonObject>().Take(3)
                    .Select(item => item["Name"]?.GetValue<string>())
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Select(name => name!.Length > 24 ? name[..24] + "…" : name);
                string summary = string.Join("、", names);
                return summary.Length == 0 ? L.F($"{list.Count} 项") : L.F($"{list.Count} 项（{summary}{(list.Count > 3 ? "…" : "")}）");
            }
            if (node is JsonObject obj)
            {
                if (obj.TryGetPropertyValue(nameof(HotkeySetting.Key), out var key))
                    return key?.GetValue<uint>() > 0
                        ? obj[nameof(HotkeySetting.Display)]?.GetValue<string>() ?? L.T("已设置")
                        : L.T("未设置");
                return L.F($"{obj.Count} 项");
            }
            if (node is JsonValue value && value.TryGetValue<bool>(out bool enabled))
                return enabled ? L.T("开启") : L.T("关闭");
            return node?.ToString() switch { "Light" => L.T("浅色"), "Dark" => L.T("深色"), string text => text, _ => L.T("未设置") };
        }
    }
}
