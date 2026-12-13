namespace RepoSync;

/// <summary>A plain-text log of what RepoSync did (updates, publishes, rebuilds), one line each, kept small by dropping the oldest half.</summary>
public sealed class ActivityLog(string path)
{
    const long MaxBytes = 512 * 1024;
    readonly object _gate = new();

    public string Path { get; } = path;

    public static ActivityLog Default() =>
        new(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RepoSync", "log.txt"));

    public void Write(string source, string text)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {source}  {text.ReplaceLineEndings(" ")}{Environment.NewLine}";
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                if (File.Exists(Path) && new FileInfo(Path).Length > MaxBytes)
                {
                    var lines = File.ReadAllLines(Path);
                    File.WriteAllLines(Path, lines.Skip(lines.Length / 2));
                }
                File.AppendAllText(Path, line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* logging must never break the app */ }
        }
    }
}
