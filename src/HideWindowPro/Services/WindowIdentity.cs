using System.Diagnostics;
using System.Runtime.InteropServices;

namespace HideWindowPro.Services;

internal static class WindowIdentity
{
    private const string PropertyName = "HideWindowPro.WindowIdentity";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetProp(IntPtr hwnd, string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetProp(IntPtr hwnd, string name, IntPtr value);

    // Windows removes the property when the window is destroyed, even if
    // a future window in the same process gets the same handle.
    public static int Mark(IntPtr hwnd)
    {
        long existing = GetProp(hwnd, PropertyName).ToInt64();
        if (existing is > 0 and <= int.MaxValue) return (int)existing;

        int marker = Random.Shared.Next(1, int.MaxValue);
        return SetProp(hwnd, PropertyName, new IntPtr(marker)) ? marker : 0;
    }

    public static bool Matches(IntPtr hwnd, uint pid, int marker) =>
        Win32.IsWindow(hwnd) && Win32.GetRealPid(hwnd) == pid &&
        (marker == 0 || GetProp(hwnd, PropertyName) == new IntPtr(marker));

    public static long ProcessStart(uint pid)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return 0;
        }
    }
}
