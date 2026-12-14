using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace HideWindowPro.Services;

internal static class UninstallPrompt
{
    // Windows locks the running EXE. Ask the shell to show its recycle confirmation
    // after exit. No user-provided path is interpolated into the command.
    internal static void Open(string exe, string? cache)
    {
        if (Path.GetExtension(exe) != ".exe" || Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(exe);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false,
            WorkingDirectory = Environment.SystemDirectory
        };
        using var stream = File.OpenRead(exe);
        if (cache != null)
        {
            if (Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory) != cache ||
                !Maintenance.Scan().Any(c => c.Path == cache && c.State == "当前版本")) throw new IOException(cache);
            var names = Directory.GetFiles(cache, "*", System.IO.SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(cache, f)).ToArray();
            start.Environment["BBW_CONTENTS"] = string.Join("|", names);
        }
        start.Environment["BBW_CACHE"] = cache ?? "";
        start.Environment["BBW_FILE"] = exe;
        start.Environment["BBW_HASH"] = Convert.ToHexString(SHA256.HashData(stream));
        start.Environment["BBW_PID"] = Environment.ProcessId.ToString();
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("""
            $ErrorActionPreference = 'Stop'
            Add-Type -AssemblyName Microsoft.VisualBasic
            $file = $env:BBW_FILE
            try {
                $app = Get-Process -Id ([int]$env:BBW_PID) -ErrorAction SilentlyContinue
                if ($app -and !$app.WaitForExit(20000)) { throw 'baibaiwin' }
                if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $env:BBW_HASH) { throw $file }
                $dir = $env:BBW_CACHE
                if ($dir -and (Test-Path -LiteralPath $dir -PathType Container)) {
                    $base = [IO.Path]::Combine([IO.Path]::GetTempPath(), '.net', 'baibaiwin')
                    $folder = Get-Item -LiteralPath $dir -Force
                    if ($folder.Parent.FullName -ne $base -or $folder.Name -notmatch '^[a-z0-9_+=-]{8,64}$' -or
                        ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw $dir }
                    $allowed = $env:BBW_CONTENTS.Split('|')
                    foreach ($entry in Get-ChildItem -LiteralPath $dir -Force -Recurse) {
                        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw $dir }
                        if ($entry.PSIsContainer) { continue }
                        if ($entry.FullName.Substring($dir.Length + 1) -notin $allowed) { throw $entry.FullName }
                        if ($entry.Extension -notin '.dll','.json') { throw $entry.FullName }
                        $handle = $entry.Open('Open','Read','None')
                        $handle.Dispose()
                    }
                    [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteDirectory($dir, 'AllDialogs', 'SendToRecycleBin', 'DoNothing')
                }
                if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $env:BBW_HASH) { throw $file }
                [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile($file, 'AllDialogs', 'SendToRecycleBin', 'DoNothing')
            } catch {
                Add-Type -AssemblyName System.Windows.Forms
                [System.Windows.Forms.MessageBox]::Show($_.Exception.Message, 'baibaiwin')
            }
            """);
        using var prompt = Process.Start(start);
    }
}
