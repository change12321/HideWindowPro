using System.IO;
using System.Text.Json;

namespace HideWindowPro.Services;

/// <summary>
/// 「我们改过哪些窗口」的责任账本。
///
/// 两类改动的善后策略必须分开，不能一概而论：
///  · 透明度 —— 改的是目标窗口的 WS_EX_LAYERED。程序一旦崩溃 / 被强杀，
///    那个窗口会永久卡在半透明，用户自己救不回来（没法从界面上取消）。
///    所以必须落盘，下次启动第一件事是还原，再从账本里划掉。
///  · 置顶 —— 本身无害且可见（窗口就浮在上面），但用户重启后仍然需要知道
///    "这些是我设的"才能撤回。所以保留记录；只有窗口没了、或已被别的程序
///    取消置顶，才划掉，避免留下撤不掉的僵尸条目。
/// </summary>
public class WindowStateStore
{
    public class Rec
    {
        public long Hwnd { get; set; }
        public uint Pid { get; set; }
        public int WindowMarker { get; set; }
        /// <summary>我们动手之前的 GWL_EXSTYLE，保留以兼容旧账本</summary>
        public int OldExStyle { get; set; }
        /// <summary>
        /// 我们动手之前的 alpha。窗口本来就分层（不是我们加的）时，还原必须把这个值还回去，
        /// 一律按 255 还原等于把别人的半透明改成不透明。
        /// </summary>
        public int OldAlpha { get; set; } = 255;
        /// <summary>
        /// WS_EX_LAYERED 是我们加的；false = 窗口本来就分层，我们只改 alpha。
        /// 默认 true：老版本账本里没有这个字段，而那时我们只会给自己加的分层记账。
        /// </summary>
        public bool LayeredByUs { get; set; } = true;
        /// <summary>我们设的百分比，0 = 没调过透明度</summary>
        public int Alpha { get; set; }
        /// <summary>置顶是我们设的</summary>
        public bool Topmost { get; set; }
        public bool TopmostPending { get; set; }
        internal Rec Copy() => (Rec)MemberwiseClone();
        [System.Text.Json.Serialization.JsonIgnore]
        public string Title { get; set; } = "";
    }

    private readonly List<Rec> _recs = new();
    internal bool PendingWrite => _dirty;
    internal bool ReadFailed { get; private set; }
    private bool _dirty;
    public IReadOnlyList<Rec> Items => _recs;
    public int Count => _recs.Count;

    public static string FilePath => Path.Combine(AppSettings.Dir, "windowstate.json");

    public Rec? Find(IntPtr h)
    {
        long k = h.ToInt64();
        foreach (var r in _recs)
            if (r.Hwnd == k && IsCurrentWindow(r)) return r;
        return null;
    }

    internal event Action? TopmostChanged;
    public bool HasTopmost => _recs.Any(r => r.Topmost);
    public bool HasAlpha => _recs.Any(r => r.Alpha > 0);

    internal bool TryPrepareTopmost(IntPtr h, uint pid, string title)
    {
        var record = CopyForChange(h, pid, title);
        record.Topmost = true;
        record.TopmostPending = true;
        return TryReplace(record);
    }

    internal void FinishTopmost(IntPtr h)
    {
        if (Find(h) is not { } record) return;
        record.TopmostPending = false;
        Save();
        TopmostChanged?.Invoke();
    }

    public void ClearTopmost(IntPtr h)
    {
        var r = Find(h);
        if (r == null) return;
        r.Topmost = false;
        r.TopmostPending = false;
        if (r.Alpha == 0) _recs.Remove(r);
        Save();
        TopmostChanged?.Invoke();
    }

    internal bool TryPrepareAlpha(IntPtr h, uint pid, int oldExStyle, int oldAlpha, bool layeredByUs, int percent, string title)
    {
        var record = CopyForChange(h, pid, title);
        record.OldExStyle = oldExStyle;
        record.OldAlpha = oldAlpha;
        record.LayeredByUs = layeredByUs;
        record.Alpha = percent;
        return TryReplace(record);
    }

    public void ClearAlpha(IntPtr h)
    {
        var r = Find(h);
        if (r == null) return;
        r.Alpha = 0;
        if (!r.Topmost) _recs.Remove(r);
        Save();
    }

    private Rec CopyForChange(IntPtr handle, uint pid, string title)
    {
        var record = Find(handle)?.Copy() ?? new Rec
        {
            Hwnd = handle.ToInt64(),
            Pid = pid,
            WindowMarker = WindowIdentity.Mark(handle),
        };
        record.Title = title;
        return record;
    }

    private bool TryReplace(Rec record)
    {
        var previous = _recs.FirstOrDefault(item => item.Hwnd == record.Hwnd);
        int index = previous == null ? _recs.Count : _recs.IndexOf(previous);
        if (previous != null) _recs.RemoveAt(index);
        _recs.Insert(index, record);
        if (Save()) return true;

        _recs.RemoveAt(index);
        if (previous != null) _recs.Insert(index, previous);
        return false;
    }

    internal void RollBackChange(IntPtr handle, Rec? previous)
    {
        _recs.RemoveAll(record => record.Hwnd == handle.ToInt64());
        if (previous != null) _recs.Add(previous);
        Save();
    }

    internal void RetryPendingSave()
    {
        if (_dirty) Save();
    }

    /// <summary>
    /// 把一个窗口的透明度还原到我们动手之前的样子。
    /// 三种路径（启动兜底 / 退出还原 / 单条恢复）必须共用这一段，
    /// 否则迟早出现「从界面恢复是好的、崩溃兜底却把别人的半透明抹成不透明」。
    /// </summary>
    public static bool RestoreAlpha(Rec r)
    {
        var h = new IntPtr(r.Hwnd);
        if (!IsCurrentWindow(r) || Win32.IsHungAppWindow(h)) return false;

        if (r.LayeredByUs)
        {
            // 只撤掉本程序添加的分层位，保留当前置顶和其他扩展样式。
            if (Win32.HasLayered(h)) Win32.SetLayered(h, false);
            return IsCurrentWindow(r) && !Win32.HasLayered(h);
        }

        byte previous = (byte)Math.Clamp(r.OldAlpha, 0, 255);
        return Win32.HasLayered(h) && (Win32.GetAlpha(h) == previous ||
            (Win32.SetAlpha(h, previous) && Win32.GetAlpha(h) == previous)) && IsCurrentWindow(r);
    }

    public int RecoverOnStart() => RestoreAllAlpha();

    /// <summary>还原透明度并核对结果，失败的记录留待重试。</summary>
    public int RestoreAllAlpha()
    {
        int restored = 0;
        bool changed = false;
        foreach (var record in _recs.ToList())
        {
            if (!IsCurrentWindow(record))
            {
                _recs.Remove(record);
                changed = true;
                continue;
            }
            if (record.Alpha <= 0 || !RestoreAlpha(record)) continue;
            record.Alpha = 0;
            if (!record.Topmost) _recs.Remove(record);
            restored++;
            changed = true;
        }
        if (changed) Save();
        return restored;
    }

    public static bool IsCurrentWindow(Rec record)
    {
        var h = new IntPtr(record.Hwnd);
        return WindowIdentity.Matches(h, record.Pid, record.WindowMarker);
    }

    public void Prune()
    {
        if (_recs.RemoveAll(record => !IsCurrentWindow(record)) == 0) return;
        Save();
        TopmostChanged?.Invoke();
    }


    public void Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            var list = JsonSerializer.Deserialize<List<Rec>>(File.ReadAllText(FilePath));
            if (list == null || list.Any(r => r == null)) throw new JsonException();
            _recs.Clear();
            _recs.AddRange(list);
            foreach (var record in _recs.Where(item => item.TopmostPending).ToList())
            {
                record.TopmostPending = false;
                record.Topmost = IsCurrentWindow(record) && Win32.IsTopmost(new IntPtr(record.Hwnd));
                if (!record.Topmost && record.Alpha == 0) _recs.Remove(record);
                _dirty = true;
            }
            RetryPendingSave();
        }
        catch
        {
            ReadFailed = true;
            // 账本是「哪些窗口还卡在半透明」的唯一依据。解析失败时绝不能静默当成空账本
            // —— 那会让这些窗口永久救不回来。先留一份损坏副本，RecoverOnStart() 随后的
            // Save() 会覆盖原文件，副本是唯一能人工排查/找回记录的凭据。
            try
            {
                if (File.Exists(FilePath))
                    File.Copy(FilePath, FilePath + ".corrupt", overwrite: true);
            }
            catch { }
        }
    }

    private bool Save()
    {
        if (ReadFailed) return false;
        try
        {
            Directory.CreateDirectory(AppSettings.Dir);
            var json = JsonSerializer.Serialize(_recs);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, FilePath, overwrite: true);
            _dirty = false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dirty = true;
            return false;
        }
    }
}
