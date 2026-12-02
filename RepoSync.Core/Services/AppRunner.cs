using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace RepoSync;

/// <summary>Finds, stops and starts the applications a repo builds (Windows apps: the apphost .exe next to the built dll).</summary>
public static class AppRunner
{
    /// <summary>The exe a project builds: the TargetPath dll's apphost.</summary>
    public static string ExeOf(string targetPath) => Path.ChangeExtension(targetPath, ".exe");

    public static bool IsThisProcess(string exe) =>
        Environment.ProcessPath is { } me && string.Equals(Path.GetFullPath(exe), Path.GetFullPath(me), StringComparison.OrdinalIgnoreCase);

    /// <summary>Running processes started from exactly this exe.</summary>
    public static List<Process> Running(string exe)
    {
        var found = new List<Process>();
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
        {
            try
            {
                if (string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) { found.Add(p); continue; }
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { /* exited, or not ours to inspect */ }
            p.Dispose();
        }
        return found;
    }

    /// <summary>Asks each process to close and waits; one that won't is killed only if <paramref name="askKill"/> agrees. False if any is still running.</summary>
    public static async Task<bool> StopAsync(List<Process> processes, Func<string, bool> askKill)
    {
        foreach (var p in processes)
        {
            using (p)
            {
                try
                {
                    if (p.HasExited) continue;
                    p.CloseMainWindow();
                    if (!await Task.Run(() => p.WaitForExit(5000)))
                    {
                        if (!askKill(p.ProcessName)) return false;
                        p.Kill(entireProcessTree: true);
                        await Task.Run(() => p.WaitForExit(5000));
                    }
                }
                catch (InvalidOperationException) { /* already gone */ }
            }
        }
        return true;
    }

    public static void Start(string exe) =>
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! });

    /// <summary>
    /// For an app replacing itself: a hidden helper waits for this process to exit, copies a fresh build over the old files (if
    /// <paramref name="copyFrom"/> is given, then deletes it) and starts the exe again. The caller then quits.
    /// </summary>
    public static void RelaunchAfterExit(int pid, string exe, string? copyFrom)
    {
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var dir = Path.GetDirectoryName(exe)!;
        var script = new StringBuilder();
        script.AppendLine($"try {{ Wait-Process -Id {pid} -Timeout 60 -ErrorAction SilentlyContinue }} catch {{}}");
        if (copyFrom != null)
        {
            script.AppendLine($"for ($i = 0; $i -lt 15; $i++) {{ try {{ Copy-Item -Path (Join-Path {Q(copyFrom)} '*') -Destination {Q(dir)} -Recurse -Force -ErrorAction Stop; break }} catch {{ Start-Sleep 1 }} }}");
            script.AppendLine($"Remove-Item {Q(copyFrom)} -Recurse -Force -ErrorAction SilentlyContinue");
        }
        script.AppendLine($"Start-Process -FilePath {Q(exe)} -WorkingDirectory {Q(dir)}");
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script.ToString()));
        Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -WindowStyle Hidden -EncodedCommand {encoded}")
        { UseShellExecute = false, CreateNoWindow = true });
    }
}
