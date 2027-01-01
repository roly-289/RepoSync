using System.Diagnostics;
using System.IO;
using System.Text;

namespace RepoSync;

/// <summary>Which branch Update ends on.</summary>
public enum UpdateBranch { Latest, Current }
/// <summary>What Update does when the working tree has uncommitted changes.</summary>
public enum UpdateLocal { Stash, Skip, Try }
/// <summary>How Update brings in new commits.</summary>
public enum UpdatePull { FastForward, Rebase, Merge }
/// <summary>The Update settings (see Settings tab).</summary>
public sealed record UpdateOptions(UpdateBranch Branch = UpdateBranch.Latest, UpdateLocal Local = UpdateLocal.Stash, UpdatePull Pull = UpdatePull.FastForward)
{
    /// <summary>When stashed changes clash with the new work, apply them anyway and leave the conflicts for the user to resolve.</summary>
    public bool KeepConflicts { get; init; }
    // Setting: "Apply" turns KeepConflicts on for every update.
}

/// <summary>Why an update stopped and needs the user to choose.</summary>
public enum SyncProblem
{
    None,
    /// <summary>Uncommitted changes stop the checkout or pull.</summary>
    LocalChanges,
    /// <summary>The update worked, but the stashed changes clash with it; they are in the stash.</summary>
    StashClash,
    /// <summary>The local commits and the new ones diverge, or merging them conflicts.</summary>
    Diverged,
}

public sealed record SyncResult(string Status, SyncProblem Problem = SyncProblem.None);

/// <summary>Runs git and implements the per-repo operations: sync (clone/fetch/checkout/pull) and remote check.</summary>
public static class GitService
{
    /// <summary>GitHub profile name. Passed to git so Git Credential Manager doesn't ask which account to use.</summary>
    public static string? User { get; set; }

    // Fetches, then compares the checked-out branch with its upstream.
    public static string CheckRemote(string root, RepoItem r)
    {
        var state = CheckUpstream(root, r);
        if (state.StartsWith("Not cloned") || state.StartsWith("Fetch failed")) return state;

        // Also flag when another remote branch has newer commits than the one checked out
        var dir = Path.Combine(root, r.Name);
        var cur = Run(dir, "rev-parse --abbrev-ref HEAD").output;
        r.Branch = cur;
        r.LastCommit = Run(dir, "log -1 --format=%s").output;
        var latest = Run(dir, "for-each-ref --sort=-committerdate --count=3 --format=%(refname:short) refs/remotes/origin").output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim())
            .FirstOrDefault(x => x != "origin" && x != "origin/HEAD");
        var contract = WorkflowContract.Find(dir)?.Contract;
        if (contract != null)
        {
            var target = contract.Target(dir);
            if (target != cur) state += target == contract.Trunk ? $" · contract: back to {target}" : $" · new work on: {target}";
            foreach (var issue in contract.Check(dir)) state += " · ⚠ " + issue;
        }
        else if (latest != null && latest["origin/".Length..] != cur)
            state += $" · newer branch: {latest["origin/".Length..]}";
        return state;
    }

    static string CheckUpstream(string root, RepoItem r)
    {
        var dir = Path.Combine(root, r.Name);
        if (!Directory.Exists(Path.Combine(dir, ".git"))) return "Not cloned";
        var f = Run(dir, "fetch --all --prune");
        if (f.code != 0) return "Fetch failed: " + f.output;
        var (c, o) = Run(dir, "rev-list --left-right --count HEAD...@{u}");
        if (c != 0) return "No upstream branch";
        var p = o.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int ahead = int.Parse(p[0]), behind = int.Parse(p[1]);
        return (ahead, behind) switch
        {
            (0, 0) => "Up to date",
            (0, _) => $"Behind {behind}",
            (_, 0) => $"Ahead {ahead}",
            _ => $"Ahead {ahead}, behind {behind}",
        };
    }

    /// <summary>
    /// Clones if needed, then updates. <paramref name="o"/> says what to do about local changes, which branch to end on and how to bring in
    /// new commits; nothing is lost: a conflicting merge or rebase is aborted, and stashed changes that can't be re-applied stay in the stash.
    /// </summary>
    public static string Sync(string root, RepoItem r, UpdateOptions? o = null) => SyncDetailed(root, r, o).Status;

    /// <summary>Like <see cref="Sync"/>, but says why it stopped when the user has to choose (see <see cref="Resolve"/>).</summary>
    public static SyncResult SyncDetailed(string root, RepoItem r, UpdateOptions? o = null)
    {
        o ??= new();
        var dir = Path.Combine(root, r.Name);
        if (!Directory.Exists(Path.Combine(dir, ".git")))
        {
            var (c, o2) = Run(root, $"clone \"{r.CloneUrl}\" \"{r.Name}\"");
            if (c != 0) return new("Clone failed: " + o2);
        }
        var f = Run(dir, "fetch --all --prune");
        if (f.code != 0) return new("Fetch failed: " + f.output);

        var current = Run(dir, "rev-parse --abbrev-ref HEAD").output;
        var latest = Run(dir, "for-each-ref --sort=-committerdate --format=%(refname:short) refs/remotes/origin").output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim()).Where(x => x != "origin" && !x.EndsWith("/HEAD")).Select(x => x["origin/".Length..]).ToList();
        if (latest.Count == 0) return new("No remote branches");

        // Which branch to end on: the most recently updated one, or the one already checked out (when it still has an upstream).
        var hasUpstream = Run(dir, "rev-parse --abbrev-ref @{u}").code == 0;
        var branch = o.Branch == UpdateBranch.Current && current != "HEAD" && hasUpstream ? current : latest[0];
        var note = o.Branch == UpdateBranch.Current && branch == current && latest[0] != current ? $" (newer branch: {latest[0]})" : "";
        // A repo with a workflow contract says where Update ends up, whatever the setting.
        var contract = WorkflowContract.Find(dir)?.Contract;
        if (contract != null)
        {
            branch = contract.Target(dir);
            note = branch == contract.Trunk ? " (contract: trunk)" : $" (contract: newest unmerged branch, trunk is {contract.Trunk})";
            if (!latest.Contains(branch)) return new($"The contract's branch '{branch}' is not on the remote");
            // Keep the local trunk current too without switching to it (only a fast-forward, so it can never lose work).
            if (branch != contract.Trunk && current != contract.Trunk) Run(dir, $"fetch origin {contract.Trunk}:{contract.Trunk}");
        }

        // Local changes: stash them (including new files), leave the repo alone, or just try.
        var stashed = false;
        if (Run(dir, "status --porcelain").output != "")
        {
            if (o.Local == UpdateLocal.Skip) return new("Skipped: local changes (✎); commit or stash them, or change the setting");
            if (o.Local == UpdateLocal.Stash)
            {
                var st = Run(dir, $"stash push --include-untracked -m \"RepoSync auto-stash {DateTime.Now:yyyy-MM-dd HH:mm}\"");
                if (st.code != 0) return new("Could not stash local changes: " + st.output);
                stashed = true;
            }
        }

        SyncResult Finish(string result, bool ok, SyncProblem problem = SyncProblem.None)
        {
            if (!stashed) return new(result, problem);
            var pop = Run(dir, "stash pop");
            if (pop.code == 0) return new(result + (ok ? " (local changes kept)" : " — your local changes were put back"), problem);
            if (o.KeepConflicts)
            {
                var n = Run(dir, "diff --name-only --diff-filter=U").output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
                return new($"{result} — your changes are applied with conflicts in {n} file(s): resolve them in your editor (the stash is kept until you drop it)", SyncProblem.None);
            }
            // The changes clash with the new work: leave a clean tree and keep them in the stash; the user chooses what next.
            Run(dir, "reset --hard HEAD"); Run(dir, "clean -fd");
            return new(result + " — your local changes clash with it and are kept in the stash (RepoSync auto-stash)", SyncProblem.StashClash);
        }

        if (branch != current)
        {
            var co = Run(dir, $"checkout \"{branch}\"");
            if (co.code != 0) return Finish($"Checkout {branch} failed: {co.output}", false, Blocked(co.output));
        }
        var pull = o.Pull switch
        {
            UpdatePull.Rebase => Run(dir, "pull --rebase"),
            UpdatePull.Merge => Run(dir, "pull --no-rebase --no-edit"),
            _ => Run(dir, "pull --ff-only"),
        };
        if (pull.code != 0)
        {
            if (o.Pull == UpdatePull.Rebase) Run(dir, "rebase --abort");
            if (o.Pull == UpdatePull.Merge) Run(dir, "merge --abort");
            var why = o.Pull == UpdatePull.FastForward ? "your commits and the new ones diverge" : "conflicts, so it was stopped and nothing was changed";
            return Finish($"Pull failed on {branch}: {why}", false, Blocked(pull.output) is var b3 && b3 != SyncProblem.None ? b3 : SyncProblem.Diverged);
        }
        r.Branch = branch;
        var done = Finish("OK", true);
        return done with { Status = done.Status + note };
    }

    // Git says changes would be overwritten when uncommitted work stands in the way.
    static SyncProblem Blocked(string output) =>
        output.Contains("would be overwritten", StringComparison.OrdinalIgnoreCase) || output.Contains("local changes", StringComparison.OrdinalIgnoreCase)
            ? SyncProblem.LocalChanges : SyncProblem.None;

    /// <summary>The choices offered for each problem, in the order <see cref="Resolve"/> takes them. The last one always leaves things as they are.</summary>
    public static string[] Choices(SyncProblem p) => p switch
    {
        SyncProblem.LocalChanges => ["Stash my changes and take the new work (mine stay in the stash)", "Stash, take the new work, then apply mine (I'll resolve conflicts)", "Leave the repo as it is"],
        SyncProblem.StashClash => ["Keep my changes in the stash", "Apply my changes now (I'll resolve conflicts)"],
        SyncProblem.Diverged => ["Rebase my commits onto the new work", "Merge the new work into mine", "Leave the repo as it is"],
        _ => [],
    };

    /// <summary>Carries out choice <paramref name="choice"/> (an index into <see cref="Choices"/>) and returns the new status.</summary>
    public static SyncResult Resolve(string root, RepoItem r, SyncProblem problem, int choice, UpdateOptions? o = null)
    {
        o ??= new();
        var dir = Path.Combine(root, r.Name);
        switch (problem, choice)
        {
            case (SyncProblem.LocalChanges, 0):
                var st = Run(dir, $"stash push --include-untracked -m \"RepoSync auto-stash {DateTime.Now:yyyy-MM-dd HH:mm}\"");
                if (st.code != 0) return new("Could not stash local changes: " + st.output);
                var res = SyncDetailed(root, r, o with { Local = UpdateLocal.Try });
                return res with { Status = res.Status + " — your changes are in the stash (RepoSync auto-stash)" };
            case (SyncProblem.LocalChanges, 1):
                return SyncDetailed(root, r, (o with { Local = UpdateLocal.Stash }) with { KeepConflicts = true });
            case (SyncProblem.StashClash, 1):
                var pop = Run(dir, "stash pop");
                if (pop.code == 0) return new("OK — your changes are back on top of the new work");
                var n = Run(dir, "diff --name-only --diff-filter=U").output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
                return new($"Your changes are applied with conflicts in {n} file(s): resolve them in your editor (the stash is kept until you drop it)");
            case (SyncProblem.Diverged, 0 or 1):
                var rebase = choice == 0;
                var pull = Run(dir, rebase ? "pull --rebase" : "pull --no-rebase --no-edit");
                if (pull.code == 0) { r.Branch = Run(dir, "rev-parse --abbrev-ref HEAD").output; return new("OK — " + (rebase ? "rebased onto" : "merged with") + " the new work"); }
                return new($"Stopped on conflicts: resolve them in your editor, then {(rebase ? "git rebase --continue" : "commit the merge")} (or {(rebase ? "git rebase --abort" : "git merge --abort")} to undo)");
            default:
                return new("Left as it is");
        }
    }

    public static (int code, string output) Run(string dir, string args)
    {
        if (!string.IsNullOrEmpty(User))
            args = $"-c credential.https://github.com.username={User} " + args;
        var psi = new ProcessStartInfo("git", args)
        {
            WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var outp = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, (outp + err.Result).Trim());
    }
}
