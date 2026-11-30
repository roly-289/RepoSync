using System.IO;

namespace RepoSync;

public static class SolutionFinder
{
    /// <summary>Solution files in the repo root; if there are none, the nearest ones within two folders down. Empty if not cloned.</summary>
    public static List<string> Find(string repo)
    {
        var result = new List<string>();
        if (!Directory.Exists(Path.Combine(repo, ".git"))) return result;
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "packages", "node_modules" };

        IEnumerable<string> Level(string folder) => Directory.EnumerateFiles(folder, "*.sln*", options)
            .Where(f => f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase);

        try
        {
            var current = new List<string> { repo };
            for (int depth = 0; depth <= 2 && result.Count == 0; depth++)
            {
                result.AddRange(current.SelectMany(Level));
                if (result.Count > 0) break;
                current = current.SelectMany(f => Directory.EnumerateDirectories(f, "*", options))
                    .Where(d => !skip.Contains(Path.GetFileName(d)) && !Path.GetFileName(d).StartsWith('.'))
                    .ToList();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return result;
    }
}
