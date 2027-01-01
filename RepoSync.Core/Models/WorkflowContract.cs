using System.Text;
using System.Text.Json;

namespace RepoSync;

/// <summary>
/// The branching contract of a repo: kept in the solution folder as <c>reposync.workflow.json</c> (read by RepoSync's Update) and
/// <c>WORKFLOW.md</c> (read by Claude and by anyone committing), both written from this one record so they cannot disagree.
/// </summary>
public sealed record WorkflowContract
{
    public const string JsonName = "reposync.workflow.json", MarkdownName = "WORKFLOW.md";

    public int Version { get; init; } = 1;
    /// <summary>The single integration branch: only reviewed, merged work lives here.</summary>
    public string Trunk { get; init; } = "master";
    /// <summary>Every feature gets its own branch (and pull request); nothing is committed to the trunk directly.</summary>
    public bool BranchPerFeature { get; init; } = true;
    /// <summary>Feature branch names: lowercase words joined by - (slashes allowed for grouping).</summary>
    public string FeatureBranchPattern { get; init; } = "^[a-z0-9][a-z0-9._/-]*$";
    /// <summary>What RepoSync's Update checks out: "latest" (the branch with the newest commit), "current" (stay on the checked-out branch), "latest-feature" (the newest branch not yet merged into the trunk, else the trunk) or "trunk".</summary>
    public string Follow { get; init; } = "latest-feature";
    /// <summary>Branches nobody commits to or force-pushes (the trunk is always one).</summary>
    public List<string> Protected { get; init; } = [];

    /// <summary>Where a repo's contract came from.</summary>
    public enum Origin { File, Stored, Built }

    /// <summary>What Update follows in repos without a contract file (the Branch setting): "latest", "latest-feature", "current" or "trunk".</summary>
    public static string DefaultFollow { get; set; } = "latest";

    /// <summary>RepoSync's own store (set by the app); null means contracts built for repos without a file are not remembered.</summary>
    public static ContractStore? Store { get; set; }

    /// <summary>
    /// The contract to use for a repo: its file if it has one, else the one RepoSync has kept for it, else one built now (trunk from the
    /// remote; what Update follows comes from <see cref="DefaultFollow"/>) and kept in the store.
    /// </summary>
    public static (WorkflowContract Contract, Origin Origin) Resolve(string repoDir)
    {
        if (Find(repoDir) is { } file) return (file.Contract, Origin.File);
        var name = Path.GetFileName(repoDir.TrimEnd('\\', '/'));
        var follow = DefaultFollow; // for contracts RepoSync keeps, the Branch setting decides
        if (Store?.Get(name) is { } stored) return (stored with { Follow = follow }, Origin.Stored);
        var trunk = DetectTrunk(repoDir);
        var built = new WorkflowContract { Trunk = trunk, Protected = [trunk], Follow = follow };
        Store?.Put(name, built);
        return (built, Origin.Built);
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>The contract of a repo, or null when it has none. Looks in the repo folder and in the folders of its solutions.</summary>
    public static (WorkflowContract Contract, string Folder)? Find(string repoDir)
    {
        foreach (var folder in Folders(repoDir))
        {
            var path = Path.Combine(folder, JsonName);
            if (!File.Exists(path)) continue;
            try { return (JsonSerializer.Deserialize<WorkflowContract>(File.ReadAllText(path), Json) ?? new(), folder); }
            catch (JsonException) { return null; }
        }
        return null;
    }

    /// <summary>The solution folder first (where a .sln lives), then the repo folder.</summary>
    public static List<string> Folders(string repoDir)
    {
        var list = SolutionFinder.Find(repoDir).Select(s => Path.GetDirectoryName(s)!).Distinct().ToList();
        if (!list.Contains(repoDir)) list.Add(repoDir);
        return list;
    }

    /// <summary>The trunk git reports (origin/HEAD), else main or master, whichever exists.</summary>
    public static string DetectTrunk(string repoDir)
    {
        var head = GitService.Run(repoDir, "symbolic-ref --short refs/remotes/origin/HEAD");
        if (head.code == 0 && head.output.StartsWith("origin/")) return head.output["origin/".Length..];
        foreach (var name in new[] { "main", "master", "develop" })
            if (GitService.Run(repoDir, $"rev-parse --verify --quiet refs/remotes/origin/{name}").code == 0) return name;
        return "master";
    }

    /// <summary>Writes the two files (and a pointer in CLAUDE.md) into the solution folder; existing files are never overwritten. Returns what was written.</summary>
    public static List<string> Create(string repoDir)
    {
        var folder = Folders(repoDir)[0];
        var written = new List<string>();
        var contract = Resolve(repoDir).Contract; // what Update has been using, so the file says the same
        void Write(string name, string text)
        {
            var path = Path.Combine(folder, name);
            if (File.Exists(path)) return;
            File.WriteAllText(path, text, new UTF8Encoding(false));
            written.Add(Path.GetRelativePath(repoDir, path));
        }
        Write(JsonName, JsonSerializer.Serialize(contract, Json) + Environment.NewLine);
        Write(MarkdownName, contract.Markdown());
        var claude = Path.Combine(folder, "CLAUDE.md");
        const string pointer = "Follow the branching contract in WORKFLOW.md (new branch per feature; never commit to the trunk directly).";
        if (!File.Exists(claude)) { File.WriteAllText(claude, "# Notes for AI agents working in this repo\n\n- " + pointer + "\n", new UTF8Encoding(false)); written.Add(Path.GetRelativePath(repoDir, claude)); }
        else if (!File.ReadAllText(claude).Contains(MarkdownName)) { File.AppendAllText(claude, "\n- " + pointer + "\n"); written.Add(Path.GetRelativePath(repoDir, claude) + " (pointer added)"); }
        return written;
    }

    public string Markdown() => $"""
        # Workflow contract

        How new work is added to this repo. It binds Claude and anyone else who commits here. RepoSync's Update follows
        `{JsonName}` (same folder), which holds the same rules in machine-readable form.

        - **One trunk: `{Trunk}`.** Only reviewed, merged work lives there. Never commit or force-push to it directly.
        - **One branch per feature**, named for what it does (`tree-rows-open`): lowercase words joined by `-`, never named after the branch it starts from.
          Base it on the trunk, or on the unmerged branch it depends on.
        - **A fix to the work an open pull request is about** goes on that pull request's branch. Anything else is a new feature and a new branch.
        - **Each feature gets a pull request** into its base. Merge in dependency order, then delete the branch.
        - **Follow:** RepoSync's Update checks out {(Follow == "trunk" ? "the trunk" : "the newest branch not yet merged into the trunk (new work waiting for review), or the trunk when there is none")}.

        If a rule cannot be followed, say so in the pull request instead of working round it.
        """.Replace("\r\n", "\n") + "\n";

    /// <summary>Problems with the current state of a repo against this contract, for the status and Details notes.</summary>
    public List<string> Check(string repoDir)
    {
        var issues = new List<string>();
        var current = GitService.Run(repoDir, "rev-parse --abbrev-ref HEAD").output;
        if (current == "HEAD") return issues;
        if (BranchPerFeature && (current == Trunk || Protected.Contains(current)))
        {
            var ahead = GitService.Run(repoDir, $"rev-list --count origin/{current}..HEAD");
            if (ahead.code == 0 && int.TryParse(ahead.output, out var n) && n > 0)
                issues.Add($"{n} commit(s) on {current} that are not on the remote: the contract wants features on their own branch");
        }
        else if (BranchPerFeature && !System.Text.RegularExpressions.Regex.IsMatch(current, FeatureBranchPattern))
            issues.Add($"branch '{current}' does not match the naming in the contract");
        return issues;
    }

    /// <summary>The remote branch Update should end on: the newest unmerged feature branch when following features, else the trunk.</summary>
    public string Target(string repoDir)
    {
        if (Follow == "current")
        {
            var cur = GitService.Run(repoDir, "rev-parse --abbrev-ref HEAD").output;
            if (cur != "HEAD" && GitService.Run(repoDir, "rev-parse --abbrev-ref @{u}").code == 0) return cur;
            return Trunk;
        }
        if (Follow == "latest")
        {
            var newest = GitService.Run(repoDir, "for-each-ref --sort=-committerdate --format=%(refname:short) refs/remotes/origin").output
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).FirstOrDefault(x => x != "origin" && !x.EndsWith("/HEAD"));
            return newest != null ? newest["origin/".Length..] : Trunk;
        }
        if (Follow != "trunk")
        {
            var unmerged = GitService.Run(repoDir, $"for-each-ref --no-merged origin/{Trunk} --sort=-committerdate --format=%(refname:short) refs/remotes/origin").output
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim())
                .Where(x => x != "origin" && !x.EndsWith("/HEAD") && x["origin/".Length..] != Trunk && !Protected.Contains(x["origin/".Length..]));
            var first = unmerged.FirstOrDefault();
            if (first != null) return first["origin/".Length..];
        }
        return Trunk;
    }
}
