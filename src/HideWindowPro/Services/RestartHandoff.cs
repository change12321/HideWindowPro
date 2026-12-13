using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace HideWindowPro.Services;

internal sealed class RestartHandoff : IDisposable
{
    internal const string Argument = "--restart-after";
    private const string EventPrefix = "HideWindowPro_Restart_";
    private readonly string _token = Guid.NewGuid().ToString("N");
    private readonly EventWaitHandle _ready;

    public RestartHandoff() => _ready = new EventWaitHandle(false, EventResetMode.ManualReset, EventPrefix + _token);

    public void SetArguments(ProcessStartInfo start)
    {
        using var current = Process.GetCurrentProcess();
        start.ArgumentList.Add(Argument);
        start.ArgumentList.Add(_token);
        start.ArgumentList.Add(current.Id.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));
    }

    public async Task<bool> WaitForReadyAsync(Process child)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        try
        {
            while (!child.HasExited)
            {
                if (_ready.WaitOne(0)) return true;
                await Task.Delay(100, timeout.Token);
            }
        }
        catch (OperationCanceledException) { }
        return false;
    }

    public static Task<bool> WaitForPreviousAsync(string[] args) => Task.Run(() =>
    {
        int index = Array.IndexOf(args, Argument);
        if (index < 0 || args.Length - index != 4 ||
            !Guid.TryParseExact(args[index + 1], "N", out var token) ||
            !int.TryParse(args[index + 2], NumberStyles.None, CultureInfo.InvariantCulture, out int pid) ||
            !long.TryParse(args[index + 3], NumberStyles.None, CultureInfo.InvariantCulture, out long started))
            return false;

        try
        {
            using var previous = Process.GetProcessById(pid);
            if (pid == Environment.ProcessId || previous.StartTime.ToUniversalTime().Ticks != started)
                return false;
            using var ready = EventWaitHandle.OpenExisting(EventPrefix + token.ToString("N"));
            ready.Set();
            return previous.WaitForExit(25000);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or
            WaitHandleCannotBeOpenedException or UnauthorizedAccessException)
        {
            return false;
        }
    });

    public void Dispose() => _ready.Dispose();
}
