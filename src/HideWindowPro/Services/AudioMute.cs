using System.Runtime.InteropServices;

namespace HideWindowPro.Services;

/// <summary>按进程静音（基于 Windows Core Audio 会话）</summary>
public static class AudioMute
{
    // A null list is the legacy process-wide record. New records always name
    // the exact session instances that were unmuted before we intervened.
    internal static void Restore(uint pid, IReadOnlyCollection<string>? sessions)
    {
        if (sessions == null) SetProcessMute(pid, false);
        else SetSessionsMute(pid, sessions, false);
    }

    internal static List<string> CaptureUnmutedSessions(uint pid)
    {
        var sessions = new List<string>();
        VisitSessions(pid, (control, volume) =>
        {
            if (volume.GetMute(out bool muted) >= 0 && !muted &&
                control.GetAudioSessionInstanceIdentifier(out string id) >= 0 && !string.IsNullOrEmpty(id))
                sessions.Add(id);
        });
        return sessions;
    }

    internal static void SetSessionsMute(uint pid, IReadOnlyCollection<string> sessions, bool mute)
    {
        if (sessions.Count == 0) return;
        var ids = sessions.ToHashSet(StringComparer.Ordinal);
        VisitSessions(pid, (control, volume) =>
        {
            if (control.GetAudioSessionInstanceIdentifier(out string id) >= 0 && ids.Contains(id))
            {
                var context = Guid.Empty;
                volume.SetMute(mute, ref context);
            }
        });
    }

    public static void SetProcessMute(uint pid, bool mute)
    {
        VisitSessions(pid, (_, volume) =>
        {
            var context = Guid.Empty;
            volume.SetMute(mute, ref context);
        });
    }

    public static bool? GetProcessMute(uint pid)
    {
        bool? allMuted = null;
        VisitSessions(pid, (_, volume) =>
        {
            if (volume.GetMute(out bool muted) >= 0) allMuted = (allMuted ?? true) && muted;
        });
        return allMuted;
    }

    private static void VisitSessions(uint pid, Action<IAudioSessionControl2, ISimpleAudioVolume> visit)
    {
        IAudioSessionManager2? manager = null;
        IAudioSessionEnumerator? enumerator = null;
        try
        {
            manager = CreateSessionManager2();
            if (manager == null || manager.GetSessionEnumerator(out enumerator) < 0 ||
                enumerator.GetCount(out int count) < 0) return;

            for (int index = 0; index < count; index++)
            {
                if (enumerator.GetSession(index, out var control) < 0) continue;
                try
                {
                    if (control.GetProcessId(out uint owner) >= 0 && owner == pid)
                        visit(control, (ISimpleAudioVolume)control);
                }
                finally { Marshal.ReleaseComObject(control); }
            }
        }
        catch (COMException) { }
        finally
        {
            if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            if (manager != null) Marshal.ReleaseComObject(manager);
        }
    }

    private static IAudioSessionManager2? CreateSessionManager2()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(0 /*eRender*/, 1 /*eMultimedia*/, out device) < 0) return null;
            var guid = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref guid, 0x17 /*CLSCTX_ALL*/, IntPtr.Zero, out var obj) < 0) return null;
            return (IAudioSessionManager2)obj;
        }
        catch { return null; }
        finally
        {
            if (device != null) Marshal.ReleaseComObject(device);
            if (enumerator != null)
            {
                try { Marshal.ReleaseComObject(enumerator); } catch { }
            }
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        int GetDevice(string id, out IMMDevice device);
        int RegisterEndpointNotificationCallback(IntPtr cb);
        int UnregisterEndpointNotificationCallback(IntPtr cb);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        int OpenPropertyStore(int access, out IntPtr store);
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        int GetState(out int state);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        // IAudioSessionManager
        int GetAudioSessionControl(IntPtr guid, int flags, out IntPtr ctl);
        int GetSimpleAudioVolume(IntPtr guid, int flags, out IntPtr vol);
        // IAudioSessionManager2
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator en);
        int RegisterSessionNotification(IntPtr cb);
        int UnregisterSessionNotification(IntPtr cb);
        int RegisterDuckNotification(IntPtr unused1, IntPtr unused2);
        int UnregisterDuckNotification(IntPtr unused);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 ctl);
    }

    // 注意：这里用的是 IAudioSessionControl2 的 IID 和方法表（GetProcessId 等属于 Control2，
    // 不是 Control）。用错了会 E_NOINTERFACE 或读到错误的槽位。
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        int GetState(out int state);
        int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid ctx);
        int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid ctx);
        int GetGroupingParam(out Guid group);
        int SetGroupingParam(ref Guid group, ref Guid ctx);
        // IAudioSessionControl 末尾还有这两个方法，漏掉会让后面所有槽位左移一位，
        // GetProcessId 就会读到 GetSessionIdentifier 的字符串指针（表现为 pid 是天文数字）
        int RegisterAudioSessionNotification(IntPtr cb);
        int UnregisterAudioSessionNotification(IntPtr cb);
        int GetAudioSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetAudioSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
        int IsSystemSoundsSession();
        int SetDuckingPriority(bool optOut);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        int SetMasterVolume(float level, ref Guid ctx);
        int GetMasterVolume(out float level);
        [PreserveSig] int SetMute(bool mute, ref Guid ctx);
        [PreserveSig] int GetMute(out bool mute);
    }
}
