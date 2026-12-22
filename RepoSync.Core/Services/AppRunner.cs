using System.ComponentModel;
using System.Diagnostics;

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
    /// For an app replacing itself. No scripts: the app starts a copy of itself that waits for this process to exit. With a staged build
    /// (<paramref name="copyFrom"/>) the new build runs from the staging folder, copies itself over the old files and starts the real exe;
    /// without one, a second instance of the same exe simply waits and then carries on as the app. The caller then quits.
    /// </summary>
    public static void RelaunchAfterExit(int pid, string exe, string? copyFrom)
    {
        var dir = Path.GetDirectoryName(exe)!;
        var helper = copyFrom == null ? exe : Path.Combine(copyFrom, Path.GetFileName(exe));
        var args = copyFrom == null ? $"{AfterExit} {pid}" : $"{FinishUpgrade} {pid} \"{dir}\"";
        Log($"starting {helper} {args}");
        Process.Start(new ProcessStartInfo(helper, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(helper)! });
    }

    const string AfterExit = "--after-exit", FinishUpgrade = "--finish-upgrade";

    static void Log(string text)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RepoSync");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "upgrade.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static void WaitFor(int pid)
    {
        try { using var p = Process.GetProcessById(pid); p.WaitForExit(60000); }
        catch (ArgumentException) { /* already gone */ }
    }

    /// <summary>
    /// Call first thing at startup. Handles the two helper modes (waiting for the old instance, or finishing an upgrade by copying this
    /// build over the old one and starting it): returns true when this process is only a helper and must exit without showing a window.
    /// Also clears old staging folders. Problems go to %APPDATA%\RepoSync\upgrade.log.
    /// </summary>
    public static bool HandleStartup(string[] args)
    {
        try
        {
            if (args.Length >= 2 && args[0] == AfterExit && int.TryParse(args[1], out var waitPid))
            {
                WaitFor(waitPid);
                Log("restart: old instance gone, carrying on");
                return false;
            }
            if (args.Length >= 3 && args[0] == FinishUpgrade && int.TryParse(args[1], out var pid))
            {
                var target = args[2];
                var me = Environment.ProcessPath!;
                var from = AppContext.BaseDirectory;
                WaitFor(pid);
                Exception? last = null;
                for (var i = 0; i < 20; i++)
                {
                    try { CopyAll(from, target); last = null; break; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { last = ex; Thread.Sleep(1000); }
                }
                if (last != null) Log("copy failed: " + last.Message); else Log($"copied {from} over {target}");
                var exe = Path.Combine(target, Path.GetFileName(me));
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = target });
                Log("started " + exe);
                return true;
            }
        }
        catch (Exception ex) { Log("helper failed: " + ex); return args.Length > 0 && args[0] == FinishUpgrade; }

        // A normal start: remove staging folders left by earlier upgrades (the helper has long exited by the time this runs).
        _ = Task.Run(async () =>
        {
            await Task.Delay(10000);
            foreach (var d in Directory.EnumerateDirectories(Path.GetTempPath(), "RepoSync-upgrade-*"))
                try { Directory.Delete(d, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        });
        return false;
    }

    static void CopyAll(string from, string to)
    {
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: true);
    }
}
