using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace HideWindowPro.Services;

public class HiddenItem
{
    public IntPtr Handle { get; set; }
    public uint Pid { get; set; }
    public int WindowMarker { get; set; }
    public long ProcessStart { get; set; }
    public string Title { get; set; } = "";
    public string Process { get; set; } = "";
    public int? GroupId { get; set; }
    // 隐藏前的窗口布局（恢复位置 / 最小化 / 最大化用）
    public PlacementRec Placement { get; set; } = new();
    public DateTime HiddenAt { get; set; } = DateTime.Now;
    [JsonIgnore] public bool RestoreRequested { get; set; }

    /// <summary>这个窗口的静音是"我们加的"（隐藏前它本来是未静音状态），恢复时才该由我们解开。
    /// 用户本来就静音的程序必须保持静音，不能被我们强行放出声音。</summary>
    public bool MutedByUs { get; set; }
    public List<string>? MutedAudioSessions { get; set; }

    /// <summary>隐藏前抓的窗口缩略图（不持久化）</summary>
    [JsonIgnore] public ImageSource? Thumb { get; set; }

    [JsonIgnore] public bool HasThumb => Thumb != null;
    internal bool IsCurrentWindow => WindowIdentity.Matches(Handle, Pid, WindowMarker);
    internal bool CanReleaseMute => ProcessStart == 0 ? IsCurrentWindow : WindowIdentity.ProcessStart(Pid) == ProcessStart;
    public string Initial => string.IsNullOrEmpty(Process) ? "?" : Process[..1].ToUpperInvariant();
}

/// <summary>持久化用的精简记录（IntPtr 存成 long，缩略图不存）</summary>
public class HiddenRecord
{
    public long Handle { get; set; }
    public uint Pid { get; set; }
    public int WindowMarker { get; set; }
    public long ProcessStart { get; set; }
    public string Process { get; set; } = "";
    public int? GroupId { get; set; }
    public bool HasPlacement { get; set; }
    public int Nl { get; set; }
    public int Nt { get; set; }
    public int Nr { get; set; }
    public int Nb { get; set; }
    public int ShowCmd { get; set; }
    // v1.2.1 新增：GetWindowRect 口径的真实矩形（旧配置里没有，读出来是 0 → HasRect=false，自动回退到 HasPlacement）
    public bool HasRect { get; set; }
    public int Rl { get; set; }
    public int Rt { get; set; }
    public int Rr { get; set; }
    public int Rb { get; set; }
    public DateTime HiddenAt { get; set; }
    public bool MutedByUs { get; set; }
    public List<string>? MutedAudioSessions { get; set; }
}

public class HiddenStore
{
    public ObservableCollection<HiddenItem> Items { get; } = new();

    /// <summary>批量操作（全部显示、切换分组/场景）时把多次落盘合并成一次。
    /// 之前每个窗口单独 Save，恢复 8 个窗口就是 8 次完整 JSON 序列化 + 8 次写盘。</summary>
    private int _batchDepth;
    internal bool PendingWrite => _dirty;
    internal bool ReadFailed { get; private set; }
    private bool _dirty;
    private bool _saveFailureReported;

    internal event Action? SaveFailed;

    public static string FilePath => Path.Combine(AppSettings.Dir, "hidden.json");

    public void BeginBatch() => _batchDepth++;

    public void EndBatch()
    {
        if (_batchDepth > 0) _batchDepth--;
        if (_batchDepth == 0 && _dirty) SaveNow();
    }

    // Write the new record even inside a group batch, before changing the real window.
    internal bool TryAdd(HiddenItem item)
    {
        item.WindowMarker = WindowIdentity.Mark(item.Handle);
        var previous = Items.FirstOrDefault(i => i.Handle == item.Handle);
        int previousIndex = previous == null ? -1 : Items.IndexOf(previous);
        if (previous != null) Items.RemoveAt(previousIndex);
        Items.Insert(0, item);
        if (SaveNow(notifyOnFailure: false)) return true;

        Items.RemoveAt(0);
        if (previous != null) Items.Insert(previousIndex, previous);
        return false;
    }

    internal void RetryPendingSave()
    {
        if (_dirty && _batchDepth == 0) SaveNow();
    }

    public HiddenItem? Last(Action<HiddenItem>? onRemoved = null)
    {
        Cleanup(onRemoved);
        return Items.Count > 0 ? Items[0] : null;
    }

    public void Remove(HiddenItem item)
    {
        Items.Remove(item);
        Save();
    }

    public void Cleanup(Action<HiddenItem>? onRemoved = null)
    {
        bool changed = false;
        foreach (var dead in Items.Where(i => !i.IsCurrentWindow).ToList())
        {
            onRemoved?.Invoke(dead);
            Items.Remove(dead);
            changed = true;
        }
        if (changed) Save();
    }

    /// <summary>标记需要落盘；批量期间只记脏，批次结束时写一次</summary>
    public void Save()
    {
        _dirty = true;
        if (_batchDepth > 0) return;
        SaveNow();
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private bool SaveNow(bool notifyOnFailure = true)
    {
        if (ReadFailed) return false;
        try
        {
            Directory.CreateDirectory(AppSettings.Dir);
            var recs = Items.Select(i => new HiddenRecord
            {
                Handle = i.Handle.ToInt64(),
                Pid = i.Pid,
                WindowMarker = i.WindowMarker,
                ProcessStart = i.ProcessStart,
                Process = i.Process,
                GroupId = i.GroupId,
                HasPlacement = i.Placement.HasPlacement,
                Nl = i.Placement.Nl, Nt = i.Placement.Nt, Nr = i.Placement.Nr, Nb = i.Placement.Nb,
                ShowCmd = i.Placement.ShowCmd,
                HasRect = i.Placement.HasRect,
                Rl = i.Placement.Rl, Rt = i.Placement.Rt, Rr = i.Placement.Rr, Rb = i.Placement.Rb,
                HiddenAt = i.HiddenAt,
                MutedByUs = i.MutedByUs,
                MutedAudioSessions = i.MutedAudioSessions,
            }).ToList();
            // 原子写：隐藏记录是"窗口能不能找回来"的唯一依据，写坏一份就等于丢窗口
            var tmp = FilePath + ".tmp";
            System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(recs, JsonOpts));
            System.IO.File.Move(tmp, FilePath, overwrite: true);
            _dirty = false;
            _saveFailureReported = false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (notifyOnFailure && !_saveFailureReported)
            {
                _saveFailureReported = true;
                SaveFailed?.Invoke();
            }
            return false;
        }
    }

    /// <summary>启动时恢复上次的隐藏记录：仅保留仍然存在、仍然隐藏、且进程匹配的窗口</summary>
    public int LoadFromDisk()
    {
        int restored = 0;
        try
        {
            if (!System.IO.File.Exists(FilePath)) return 0;
            var recs = JsonSerializer.Deserialize<List<HiddenRecord>>(System.IO.File.ReadAllText(FilePath));
            if (recs == null || recs.Any(r => r == null)) throw new JsonException();
            var list = new List<HiddenItem>();
            var releaseMute = new List<HiddenRecord>();
            foreach (var r in recs)
            {
                var h = new IntPtr(r.Handle);
                // 窗口还在、且句柄没有被复用给别的进程，才算这条记录仍然有效
                bool alive = WindowIdentity.Matches(h, r.Pid, r.WindowMarker);
                if (!alive || Win32.IsWindowVisible(h))
                {
                    // 记录已失效（窗口没了 / 句柄被复用 / 用户已自行恢复可见）：
                    // 若当初是我们静音的，兜底解一次，避免上次崩溃后用户的应用永久静音。
                    if (r.MutedByUs && (alive || (r.ProcessStart != 0 &&
                        WindowIdentity.ProcessStart(r.Pid) == r.ProcessStart)))
                        releaseMute.Add(r);
                    continue;
                }
                list.Add(new HiddenItem
                {
                    Handle = h, Pid = r.Pid, Title = Win32.GetWindowTitle(h), Process = r.Process, GroupId = r.GroupId,
                    WindowMarker = r.WindowMarker, ProcessStart = r.ProcessStart,
                    Placement = new PlacementRec
                    {
                        HasPlacement = r.HasPlacement,
                        Nl = r.Nl, Nt = r.Nt, Nr = r.Nr, Nb = r.Nb, ShowCmd = r.ShowCmd,
                        HasRect = r.HasRect,
                        Rl = r.Rl, Rt = r.Rt, Rr = r.Rr, Rb = r.Rb,
                    },
                    HiddenAt = r.HiddenAt, MutedByUs = r.MutedByUs, MutedAudioSessions = r.MutedAudioSessions,
                });
            }
            // 同进程仍有隐藏窗口负责静音时，丢弃的记录不能提前解除静音。
            var stillMuted = list.Where(item => item.MutedByUs).Select(item => item.Pid).ToHashSet();
            foreach (var record in releaseMute.DistinctBy(record => record.Pid))
                if (!stillMuted.Contains(record.Pid)) AudioMute.Restore(record.Pid, record.MutedAudioSessions);

            // 按隐藏时间倒序，最近隐藏的在最前
            foreach (var it in list.OrderBy(i => i.HiddenAt))
                Items.Insert(0, it);
            restored = list.Count;
            Save();
        }
        catch { ReadFailed = true; }
        return restored;
    }
}
