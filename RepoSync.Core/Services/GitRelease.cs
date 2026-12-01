using System.IO;
using System.Text.RegularExpressions;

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
