using System.Runtime.InteropServices;

namespace HideWindowPro.Services;

/// <summary>按进程静音（基于 Windows Core Audio 会话）</summary>
public static class AudioMute
{
    public static void SetProcessMute(uint pid, bool mute)
    {
        try
        {
            var mgr = CreateSessionManager2();
            if (mgr == null) return;
            mgr.GetSessionEnumerator(out var en);
            en.GetCount(out int count);
            var ctx = Guid.Empty;
            for (int i = 0; i < count; i++)
            {
                en.GetSession(i, out var ctl);
                try
                {
                    ctl.GetProcessId(out uint spid);
                    if (spid == pid)
                    {
                        var vol = (ISimpleAudioVolume)ctl;
                        vol.SetMute(mute, ref ctx);
                    }
                }
                finally { Marshal.ReleaseComObject(ctl); }
            }
            Marshal.ReleaseComObject(en);
            Marshal.ReleaseComObject(mgr);
        }
        catch { /* 无音频会话等，忽略 */ }
    }

    /// <summary>
    /// 读取进程当前的静音状态，用于"恢复时还原到隐藏前"而不是一刀切取消静音。
    /// 返回 null = 该进程此刻没有音频会话（无法判断），true = 全部会话已静音，false = 至少一个会话未静音。
    /// </summary>
    public static bool? GetProcessMute(uint pid)
    {
        try
        {
            var mgr = CreateSessionManager2();
            if (mgr == null) return null;
            mgr.GetSessionEnumerator(out var en);
            en.GetCount(out int count);
            int total = 0, muted = 0;
            for (int i = 0; i < count; i++)
            {
                en.GetSession(i, out var ctl);
                try
                {
                    ctl.GetProcessId(out uint spid);
                    if (spid != pid) continue;
                    total++;
                    var vol = (ISimpleAudioVolume)ctl;
                    vol.GetMute(out bool m);
                    if (m) muted++;
                }
                finally { Marshal.ReleaseComObject(ctl); }
            }
            Marshal.ReleaseComObject(en);
            Marshal.ReleaseComObject(mgr);
            return total == 0 ? null : muted == total;
        }
        catch { return null; }
    }

    private static IAudioSessionManager2? CreateSessionManager2()
    {
        IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            enumerator.GetDefaultAudioEndpoint(0 /*eRender*/, 1 /*eMultimedia*/, out var dev);
            var guid = typeof(IAudioSessionManager2).GUID;
            dev.Activate(ref guid, 0x17 /*CLSCTX_ALL*/, IntPtr.Zero, out var obj);
            Marshal.ReleaseComObject(dev);
            return (IAudioSessionManager2)obj;
        }
        catch { return null; }
        finally
        {
            // 设备枚举器每次都用完即弃，不释放会随每次隐藏/恢复累积 COM 引用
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
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        int GetDevice(string id, out IMMDevice device);
        int RegisterEndpointNotificationCallback(IntPtr cb);
        int UnregisterEndpointNotificationCallback(IntPtr cb);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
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
        int GetSessionEnumerator(out IAudioSessionEnumerator en);
        int RegisterSessionNotification(IntPtr cb);
        int UnregisterSessionNotification(IntPtr cb);
        int RegisterDuckNotification(IntPtr unused1, IntPtr unused2);
        int UnregisterDuckNotification(IntPtr unused);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        int GetCount(out int count);
        int GetSession(int index, out IAudioSessionControl2 ctl);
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
        int GetAudioSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        int GetProcessId(out uint pid);
        int IsSystemSoundsSession();
        int SetDuckingPriority(bool optOut);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        int SetMasterVolume(float level, ref Guid ctx);
        int GetMasterVolume(out float level);
        int SetMute(bool mute, ref Guid ctx);
        int GetMute(out bool mute);
    }
}
