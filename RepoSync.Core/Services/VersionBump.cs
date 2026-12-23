using System.Text;
using System.Text.RegularExpressions;

namespace RepoSync;

/// <summary>Raises the patch number of a project's version: the &lt;Version&gt; or &lt;VersionPrefix&gt; in the project file, else in the nearest Directory.Build.props above it.</summary>
public static partial class VersionBump
{
    [GeneratedRegex(@"<(Version|VersionPrefix)>(\s*)(\d+)\.(\d+)\.(\d+)([^<]*)</\1>")]
    private static partial Regex Property();

    /// <summary>Returns what it did ("1.1.0 → 1.1.1 in Directory.Build.props"), or why it could not.</summary>
    public static string Bump(string projectPath, string repoDir)
    {
        var files = new List<string> { projectPath };
        for (var d = Path.GetDirectoryName(projectPath); d != null; d = Path.GetDirectoryName(d))
        {
            var props = Path.Combine(d, "Directory.Build.props");
            if (File.Exists(props)) files.Add(props);
            if (Directory.Exists(Path.Combine(d, ".git")) || Path.GetFullPath(d).TrimEnd('\\', '/') == Path.GetFullPath(repoDir).TrimEnd('\\', '/')) break;
        }
        foreach (var file in files)
        {
            var bytes = File.ReadAllBytes(file);
            var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            var text = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
            // <Version> wins over <VersionPrefix> when both are there.
            var m = Property().Matches(text).OrderBy(x => x.Groups[1].Value == "Version" ? 0 : 1).FirstOrDefault();
            if (m == null) continue;
            var old = $"{m.Groups[3].Value}.{m.Groups[4].Value}.{m.Groups[5].Value}";
            var now = $"{m.Groups[3].Value}.{m.Groups[4].Value}.{int.Parse(m.Groups[5].Value) + 1}";
            var changed = text[..m.Index] + $"<{m.Groups[1].Value}>{m.Groups[2].Value}{now}{m.Groups[6].Value}</{m.Groups[1].Value}>" + text[(m.Index + m.Length)..];
            File.WriteAllText(file, changed, new UTF8Encoding(bom));
            return $"{old} → {now} in {Path.GetRelativePath(repoDir, file)}";
        }
        return "Could not find a plain <Version> or <VersionPrefix> (like 1.2.3) to change; the version is set some other way.";
    }
}
