using System.IO;
using System.Text.Json;

namespace HideWindowPro.Services;

// A reference layer is temporary, independent of the user's previous pin/opacity.
internal sealed class ReferenceLayer
{
    private sealed record Snapshot(long Handle, uint Pid, int Marker, bool Pinned, int? Alpha);
    private static string Journal => Path.Combine(AppSettings.Dir, "reference.json");
    private Snapshot? _snapshot;
    internal bool Active => _snapshot != null;
    internal bool Owns(IntPtr h) => _snapshot is { } s && h.ToInt64() == s.Handle &&
        WindowIdentity.Matches(h, s.Pid, s.Marker);
    internal bool Expired => _snapshot is { } s && (!Win32.IsWindow(new IntPtr(s.Handle)) || Win32.GetRealPid(new IntPtr(s.Handle)) != s.Pid);

    internal bool Enable(IntPtr h, int opacity)
    {
        if (Active || File.Exists(Journal) || !Win32.IsWindowVisible(h) || Win32.IsIconic(h) ||
            Win32.IsProtectedWindow(h) || Win32.IsHungAppWindow(h) ||
            (Win32.GetExStyle(h) & Win32.WS_EX_TRANSPARENT) != 0) return false;
        uint pid = Win32.GetRealPid(h);
        if (pid == 0 || pid == Environment.ProcessId) return false;
        int? alpha = Win32.GetAlpha(h);
        if (Win32.HasLayered(h) && alpha == null) return false;
        int marker = WindowIdentity.Mark(h);
        if (marker <= 0 || !WindowIdentity.Matches(h, pid, marker)) return false;
        var snapshot = new Snapshot(h.ToInt64(), pid, marker, Win32.IsTopmost(h), alpha);
        try
        {
            Directory.CreateDirectory(AppSettings.Dir);
            File.WriteAllText(Journal + ".tmp", JsonSerializer.Serialize(snapshot));
            File.Move(Journal + ".tmp", Journal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        _snapshot = snapshot;
        bool complete = false;
        try
        {
            if (!Owns(h)) return false;
            if (alpha == null) Win32.SetLayered(h, true);
            byte value = (byte)Math.Round(Math.Clamp(opacity, 15, 95) * 2.55);
            if (!Win32.HasLayered(h) || !Win32.SetAlpha(h, value) || Win32.GetAlpha(h) != value) return false;
            if (!snapshot.Pinned && !Win32.SetTopmost(h, true, false, out _)) return false;
            if (!Owns(h)) return false;
            Win32.AddExStyle(h, Win32.WS_EX_TRANSPARENT);
            complete = Win32.IsTopmost(h) && Win32.GetAlpha(h) == value &&
                (Win32.GetExStyle(h) & Win32.WS_EX_TRANSPARENT) != 0;
            return complete;
        }
        finally { if (!complete) Restore(); }
    }

    internal bool Restore()
    {
        try
        {
            if (_snapshot == null && File.Exists(Journal))
                _snapshot = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(Journal)) ?? throw new JsonException();
            if (_snapshot is not { } s) return true;
            if (s.Marker <= 0 || s.Pid == 0 || s.Alpha is < 0 or > 255) return false;
            var h = new IntPtr(s.Handle);
            if (Win32.IsWindow(h) && Win32.GetRealPid(h) == s.Pid)
            {
                if (!Owns(h) || Win32.IsHungAppWindow(h) || Win32.IsProtectedWindow(h)) return false;
                int style = Win32.GetExStyle(h);
                if ((style & Win32.WS_EX_TRANSPARENT) != 0)
                    Win32.SetExStyle(h, style & ~Win32.WS_EX_TRANSPARENT);
                if ((Win32.GetExStyle(h) & Win32.WS_EX_TRANSPARENT) != 0) return false;
                if (s.Alpha is int original)
                {
                    if (!Win32.SetAlpha(h, (byte)original) || Win32.GetAlpha(h) != original) return false;
                }
                else
                {
                    Win32.SetLayered(h, false);
                    if (Win32.HasLayered(h)) return false;
                }
                if (Win32.IsTopmost(h) != s.Pinned)
                    Win32.SetTopmost(h, s.Pinned, false, out _);
                if (Win32.IsTopmost(h) != s.Pinned) return false;
            }
            File.Delete(Journal);
            _snapshot = null;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }
}
