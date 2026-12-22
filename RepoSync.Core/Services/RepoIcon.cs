using System.Text.RegularExpressions;

namespace RepoSync;

/// <summary>Finds the icon that goes with a cloned repo: a project's ApplicationIcon, else its PackageIcon, else an .ico or an icon/logo image.</summary>
public static partial class RepoIcon
{
    static readonly string[] Skip = ["bin", "obj", "node_modules", ".git", ".vs", "packages", "TestResults"];
    static readonly string[] Images = [".ico", ".png"];

    [GeneratedRegex(@"<(ApplicationIcon|PackageIcon)>\s*([^<]+?)\s*</\1>", RegexOptions.IgnoreCase)]
    private static partial Regex IconProperty();

    /// <summary>The full path of the icon file, or "" when the repo has none (or is not cloned).</summary>
    public static string Find(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return "";
            var name = Path.GetFileName(dir.TrimEnd('\\', '/'));
            var files = Walk(dir, 0).ToList();

            // 1. What a project says: its own ApplicationIcon first, then its PackageIcon; a project named like the repo goes first.
            var projects = files.Where(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || f.EndsWith("Directory.Build.props", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => Path.GetFileNameWithoutExtension(f).Equals(name, StringComparison.OrdinalIgnoreCase))
                .ThenBy(f => f.Length).ToList();
            foreach (var kind in new[] { "ApplicationIcon", "PackageIcon" })
                foreach (var p in projects)
                    foreach (Match m in IconProperty().Matches(File.ReadAllText(p)))
                    {
                        if (!m.Groups[1].Value.Equals(kind, StringComparison.OrdinalIgnoreCase)) continue;
                        var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(p)!, m.Groups[2].Value.Replace('\\', Path.DirectorySeparatorChar)));
                        if (File.Exists(path) && Images.Contains(Path.GetExtension(path).ToLowerInvariant())) return path;
                    }

            // 2. Any .ico; 3. a file called icon / logo.
            string Rank(string f) => Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
            var ico = files.Where(f => f.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => Rank(f).Contains(name.ToLowerInvariant())).ThenBy(f => f.Length).FirstOrDefault();
            if (ico != null) return ico;
            return files.Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && Rank(f) is "icon" or "logo" or "appicon" or "app-icon")
                .OrderBy(f => f.Length).FirstOrDefault() ?? "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    static IEnumerable<string> Walk(string dir, int depth)
    {
        foreach (var f in Directory.EnumerateFiles(dir)) yield return f;
        if (depth >= 4) yield break;
        foreach (var d in Directory.EnumerateDirectories(dir))
            if (!Skip.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
                foreach (var f in Walk(d, depth + 1)) yield return f;
    }
}
