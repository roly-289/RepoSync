using System.IO;
using System.Text.RegularExpressions;
using NuGet.Versioning;

namespace RepoSync;

/// <summary>Merging a branch into the default branch and tagging a release, with the git CLI. Each method returns "OK" or why not.</summary>
public static partial class GitRelease
{
    [GeneratedRegex(@"^[A-Za-z0-9._/\-]+$")]
    private static partial Regex SafeName();

    /// <summary>Branch and tag names are put on a command line, so only plain characters are accepted.</summary>
    public static bool IsSafeName(string name) => name.Length > 0 && name.Length <= 100 && SafeName().IsMatch(name) && !name.StartsWith('-') && !name.Contains("..");

    /// <summary>The remote's default branch (origin/HEAD), else master or main, else the current branch.</summary>
    public static string DefaultBranch(string dir)
    {
        var head = GitService.Run(dir, "symbolic-ref --short refs/remotes/origin/HEAD");
        if (head.code == 0 && head.output.StartsWith("origin/")) return head.output["origin/".Length..].Trim();
        foreach (var name in new[] { "master", "main" })
            if (GitService.Run(dir, $"rev-parse -q --verify refs/remotes/origin/{name}").code == 0) return name;
        return CurrentBranch(dir);
    }

    public static string CurrentBranch(string dir) => GitService.Run(dir, "rev-parse --abbrev-ref HEAD").output.Trim();

    public static string ShortCommit(string dir) => GitService.Run(dir, "rev-parse --short HEAD").output.Trim();

    /// <summary>True if there is nothing uncommitted.</summary>
    public static bool IsClean(string dir) => GitService.Run(dir, "status --porcelain").output.Trim() == "";

    /// <summary>The newest version tag (v*), or "" if there is none.</summary>
    public static string LatestTag(string dir) =>
        GitService.Run(dir, "tag --list \"v*\" --sort=-v:refname").output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).FirstOrDefault() ?? "";

    /// <summary>The next tag to offer: the latest one with the minor version raised (v1.3.2 → v1.4.0), or v1.0.0.</summary>
    public static string SuggestTag(string dir)
    {
        var m = Regex.Match(LatestTag(dir), @"^v(\d+)\.(\d+)");
        return m.Success ? $"v{m.Groups[1].Value}.{int.Parse(m.Groups[2].Value) + 1}.0" : "v1.0.0";
    }

    /// <summary>
    /// Merges <c>origin/branch</c> into the default branch with a merge commit and pushes it. A conflict aborts the merge and
    /// leaves the repo as it was; nothing is ever resolved automatically.
    /// </summary>
    /// <summary>
    /// Says whether <paramref name="version"/> of the project still matches its code. Commits have no versions, so it finds the commit the
    /// version belongs to (<paramref name="knownCommit"/> from the publish history, else the tag <c>v&lt;version&gt;</c>, else the commit that
    /// put the version in the project file) and counts the commits since that touched the project's folder.
    /// </summary>
    public static string CodeVsVersion(string dir, string projectPath, string version, string knownCommit = "", string package = "")
    {
        var relDir = Path.GetRelativePath(dir, Path.GetDirectoryName(projectPath)!).Replace('\\', '/');
        var project = relDir == "." ? "the repo" : relDir + "/";
        var spec = relDir == "." ? "." : relDir;

        var (source, commit) = ("", "");
        if (FindVersionTag(dir, version, package) is { } found) (source, commit) = ($"tagged {found.Tag}", found.Commit);
        if (commit == "" && knownCommit != "" && GitService.Run(dir, $"rev-parse -q --verify {knownCommit}^{{commit}}").code == 0) (source, commit) = ("published from", knownCommit);
        if (commit == "")
        {
            // The version may be set in the project file or in a Directory.Build.props above it (up to the repo root).
            var files = new List<string> { Path.GetRelativePath(dir, projectPath).Replace('\\', '/') };
            for (var d = Path.GetDirectoryName(projectPath); d != null && Path.GetRelativePath(dir, d) is var up && !up.StartsWith(".."); d = Path.GetDirectoryName(d))
            {
                if (File.Exists(Path.Combine(d, "Directory.Build.props"))) files.Add(Path.GetRelativePath(dir, Path.Combine(d, "Directory.Build.props")).Replace('\\', '/'));
                if (Path.GetFullPath(d).TrimEnd('\\', '/') == Path.GetFullPath(dir).TrimEnd('\\', '/')) break;
            }
            var rel = string.Join(" ", files.Select(f => $"\"{f}\""));
            foreach (var needle in new[] { $"<Version>{version}</Version>", $"<VersionPrefix>{version}</VersionPrefix>", version })
            {
                var log = GitService.Run(dir, $"log -S\"{needle}\" --format=%H -- {rel}");
                var last = log.output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
                if (log.code == 0 && last != null) { (source, commit) = ("set in the project", last); break; }
            }
        }
        if (commit == "") return $"Can't tell which commit {version} belongs to: no publish record, no tag for it, and no commit that set it in the project file or Directory.Build.props.";

        var shortSha = commit.Length > 7 ? commit[..7] : commit;
        var count = GitService.Run(dir, $"rev-list --count {commit}..HEAD -- \"{spec}\"");
        _ = int.TryParse(count.output.Trim(), out var since);
        if (count.code != 0) return $"{version} ({source} {shortSha}): could not compare with HEAD.";
        if (since == 0) return $"Matches the code: {version} ({source} {shortSha}) and nothing in {project} has changed since.";

        var latest = GitService.Run(dir, $"log -1 --format=%h%x1f%s%x1f%cs -- \"{spec}\"").output.Split('\x1f');
        var tail = latest.Length >= 3 ? $"; latest {latest[0]} \"{latest[1]}\" ({latest[2].Trim()})" : "";
        return $"Code has changed: {since} commit{(since == 1 ? "" : "s")} to {project} since {version} ({source} {shortSha}){tail}. Bump the version, then Publish.";
    }

    /// <summary>
    /// The tag that marks a version: <c>v1.2.0</c>, <c>1.2.0</c>, or one that names the package (<c>Lib-v1.2.0</c>, <c>Lib/1.2.0</c>…), in that order.
    /// A tag only counts if it ends with the whole version (1.2.0 is not 11.2.0). Returns the tag and the commit it points to.
    /// </summary>
    public static (string Tag, string Commit)? FindVersionTag(string dir, string version, string package = "")
    {
        if (version == "" || version.Contains('*') || version.Contains('?') || version.Contains('[')) return null;
        var (code, list) = GitService.Run(dir, $"tag --list \"*{version}\"");
        if (code != 0) return null;
        bool Whole(string t) => t.Length == version.Length || !(char.IsDigit(t[t.Length - version.Length - 1]) || t[t.Length - version.Length - 1] == '.');
        int Rank(string t) => t == "v" + version ? 0 : t == version ? 1
            : package != "" && t.StartsWith(package, StringComparison.OrdinalIgnoreCase) ? 2 : 3;
        foreach (var tag in list.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                     .Where(t => IsSafeName(t) && Whole(t)).OrderBy(Rank).ThenBy(t => t, StringComparer.Ordinal))
        {
            var sha = GitService.Run(dir, $"rev-parse -q --verify \"refs/tags/{tag}^{{commit}}\"");
            if (sha.code == 0 && sha.output.Trim() != "") return (tag, sha.output.Trim());
        }
        return null;
    }

    /// <summary>A branch on GitHub other than the default one, and how far it is from it.</summary>
    /// <param name="Ahead">Commits on the branch that the default branch lacks (0 = already merged).</param>
    /// <param name="Behind">Commits on the default branch that the branch lacks.</param>
    public sealed record BranchInfo(string Name, string Target, int Ahead, int Behind, DateTime When, string Subject);

    /// <summary>
    /// The remote branches (origin/*) except the default one, newest first (at most <paramref name="max"/>), compared with
    /// origin/&lt;default&gt;. Uses what was last fetched; it does not touch the network.
    /// </summary>
    public static List<BranchInfo> Branches(string dir, int max = 40)
    {
        var target = DefaultBranch(dir);
        var (code, list) = GitService.Run(dir, "for-each-ref --sort=-committerdate --format=%(refname:short)%x1f%(committerdate:unix)%x1f%(subject) refs/remotes/origin");
        var result = new List<BranchInfo>();
        if (code != 0) return result;
        var hasTarget = GitService.Run(dir, $"rev-parse -q --verify refs/remotes/origin/{target}").code == 0;
        foreach (var line in list.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.TrimEnd('\r').Split('\x1f');
            if (f.Length < 3 || !f[0].StartsWith("origin/")) continue;
            var name = f[0]["origin/".Length..];
            if (name == "HEAD" || name == target || !IsSafeName(name)) continue;
            int ahead = 0, behind = 0;
            if (hasTarget)
            {
                var (c, counts) = GitService.Run(dir, $"rev-list --left-right --count \"origin/{target}...origin/{name}\"");
                var parts = counts.Split(['\t', ' '], StringSplitOptions.RemoveEmptyEntries);
                if (c == 0 && parts.Length == 2) { int.TryParse(parts[0], out behind); int.TryParse(parts[1], out ahead); }
            }
            var when = long.TryParse(f[1], out var unix) ? DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime : default;
            result.Add(new BranchInfo(name, target, ahead, behind, when, f[2]));
            if (result.Count >= max) break;
        }
        return result;
    }

    public static string Merge(string root, RepoItem r, string branch)
    {
        var dir = Path.Combine(root, r.Name);
        if (!Directory.Exists(Path.Combine(dir, ".git"))) return "Not cloned";
        if (!IsSafeName(branch)) return $"'{branch}' is not a valid branch name";
        if (!IsClean(dir)) return "There are uncommitted changes: commit or stash them first";

        var fetch = GitService.Run(dir, "fetch --all --prune");
        if (fetch.code != 0) return "Fetch failed: " + fetch.output;
        var target = DefaultBranch(dir);
        if (branch == target) return $"Choose a branch other than {target}";
        if (GitService.Run(dir, $"rev-parse -q --verify refs/remotes/origin/{branch}").code != 0) return $"There is no branch '{branch}' on GitHub";

        var checkout = GitService.Run(dir, $"checkout \"{target}\"");
        if (checkout.code != 0) return $"Checkout {target} failed: {checkout.output}";
        var pull = GitService.Run(dir, "pull --ff-only");
        if (pull.code != 0) return $"{target} is not up to date with GitHub: {pull.output}";

        var merge = GitService.Run(dir, $"merge --no-ff -m \"Merge branch '{branch}'\" \"origin/{branch}\"");
        if (merge.code != 0)
        {
            GitService.Run(dir, "merge --abort");
            return $"The merge could not be completed (aborted, nothing changed): {merge.output}";
        }
        var push = GitService.Run(dir, $"push origin \"{target}\"");
        r.Branch = target;
        return push.code == 0 ? "OK" : $"Merged locally but the push failed: {push.output}";
    }

    [GeneratedRegex(@"<Version>\s*([^<\s]+)\s*</Version>")]
    private static partial Regex VersionElement();

    /// <summary>
    /// Tags every commit where the project version changed (a <c>&lt;Version&gt;</c> in a .csproj or Directory.Build.props),
    /// as <c>v&lt;version&gt;</c>, and pushes the tags. Only the default branch's own history (first parents) is looked at, and only
    /// commits after the latest existing v* tag, so an old repo is not given a tag for every release it ever had: with no tag
    /// yet, just the latest version change is tagged. At most 10 tags per run; a tag that exists is left alone.
    /// With <paramref name="dryRun"/> nothing is created. Returns the tags (made, or that would be) and an error if one stopped the run.
    /// </summary>
    public static (List<string> Tags, string? Error) AutoTag(string root, RepoItem r, bool dryRun)
    {
        var tags = new List<string>();
        var dir = Path.Combine(root, r.Name);
        if (!Directory.Exists(Path.Combine(dir, ".git"))) return (tags, "not cloned");
        var target = DefaultBranch(dir);
        var current = CurrentBranch(dir);
        if (current != target) return (tags, $"{current} is checked out, not {target}");
        if (!IsClean(dir)) return (tags, "there are uncommitted changes");

        var latest = LatestTag(dir);
        var range = latest == "" ? "-n 1 HEAD" : $"\"{latest}..HEAD\"";
        var commits = GitService.Run(dir, $"log {range} --first-parent --reverse --format=%H -G\"<Version>\" -- \"*.csproj\" \"Directory.Build.props\"").output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(c => c.Trim()).ToList();

        foreach (var sha in commits)
        {
            var files = GitService.Run(dir, $"diff-tree --no-commit-id --name-only -r --root {sha}").output
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Where(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || f.EndsWith("Directory.Build.props", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var after = HighestVersion(dir, sha, files);
            var before = HighestVersion(dir, sha + "^", files);
            if (after == null || (before != null && before.Equals(after))) continue; // the version did not change in this commit
            var name = "v" + after.ToNormalizedString();
            if (!IsSafeName(name) || GitService.Run(dir, $"rev-parse -q --verify refs/tags/{name}").code == 0) continue;
            if (tags.Count >= 10) break;

            tags.Add(name);
            if (dryRun) continue;
            var tag = GitService.Run(dir, $"tag -a \"{name}\" {sha} -m \"Release {name}\"");
            if (tag.code != 0) { tags.Remove(name); return (tags, $"tag {name} failed: {tag.output}"); }
            var push = GitService.Run(dir, $"push origin \"{name}\"");
            if (push.code != 0)
            {
                GitService.Run(dir, $"tag -d \"{name}\"");
                tags.Remove(name);
                return (tags, $"push of {name} failed (the local tag was removed): {push.output}");
            }
        }
        return (tags, null);
    }

    // The highest <Version> in the given files as they were at a revision; null if none has one (or the revision does not exist).
    static NuGetVersion? HighestVersion(string dir, string rev, IEnumerable<string> files)
    {
        NuGetVersion? best = null;
        foreach (var file in files)
        {
            var show = GitService.Run(dir, $"show \"{rev}:{file}\"");
            if (show.code != 0) continue;
            var m = VersionElement().Match(show.output);
            if (m.Success && NuGetVersion.TryParse(m.Groups[1].Value, out var v) && (best == null || v > best)) best = v;
        }
        return best;
    }

    /// <summary>Creates an annotated tag on the checked-out commit and pushes it. An existing tag is never moved or replaced.</summary>
    public static string Tag(string root, RepoItem r, string name, string message)
    {
        var dir = Path.Combine(root, r.Name);
        if (!Directory.Exists(Path.Combine(dir, ".git"))) return "Not cloned";
        if (!IsSafeName(name)) return $"'{name}' is not a valid tag name";
        if (!IsClean(dir)) return "There are uncommitted changes: commit or stash them first";
        if (GitService.Run(dir, $"rev-parse -q --verify refs/tags/{name}").code == 0) return $"The tag {name} already exists";

        var fetch = GitService.Run(dir, "fetch --tags");
        if (fetch.code != 0) return "Fetch failed: " + fetch.output;
        if (GitService.Run(dir, $"rev-parse -q --verify refs/tags/{name}").code == 0) return $"The tag {name} already exists on GitHub";

        var tag = GitService.Run(dir, $"tag -a \"{name}\" -m \"{message.Replace("\"", "'")}\"");
        if (tag.code != 0) return "Tag failed: " + tag.output;
        var push = GitService.Run(dir, $"push origin \"{name}\"");
        if (push.code != 0)
        {
            GitService.Run(dir, $"tag -d \"{name}\"");
            return $"Push failed (the local tag was removed): {push.output}";
        }
        return "OK";
    }
}
