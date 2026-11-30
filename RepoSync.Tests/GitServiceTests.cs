using Xunit;

namespace RepoSync.Tests;

/// <summary>Runs the real git CLI against throw-away repositories in a temp folder.</summary>
public sealed class GitServiceTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "RepoSyncTests-" + Guid.NewGuid().ToString("N"));
    string Origin => Path.Combine(_root, "origin");

    public GitServiceTests()
    {
        Directory.CreateDirectory(Origin);
        Git(Origin, "init -b master");
        Commit(Origin, "first", "2026-01-01T10:00:00");
        Git(Origin, "checkout -b dev");
        Commit(Origin, "dev work", "2026-01-02T10:00:00");   // dev is the newest branch
        Git(Origin, "checkout master");
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal); // git objects are read-only
            Directory.Delete(_root, true);
        }
        catch { /* temp folder */ }
    }

    static void Git(string dir, string args)
    {
        var (code, output) = GitService.Run(dir, args);
        Assert.True(code == 0, $"git {args}: {output}");
    }

    static void Commit(string dir, string message, string iso)
    {
        Environment.SetEnvironmentVariable("GIT_COMMITTER_DATE", iso);
        Environment.SetEnvironmentVariable("GIT_AUTHOR_DATE", iso);
        try { Git(dir, $"-c user.name=t -c user.email=t@t commit --allow-empty -m \"{message}\""); }
        finally { Environment.SetEnvironmentVariable("GIT_COMMITTER_DATE", null); Environment.SetEnvironmentVariable("GIT_AUTHOR_DATE", null); }
    }

    RepoItem Repo() => new() { Name = "clone", CloneUrl = Origin };

    [Fact]
    public void Sync_clones_and_checks_out_the_branch_with_the_newest_commit()
    {
        var r = Repo();
        Assert.Equal("OK", GitService.Sync(_root, r));
        Assert.Equal("dev", r.Branch);
        Assert.Equal("dev", GitService.Run(Path.Combine(_root, "clone"), "rev-parse --abbrev-ref HEAD").output);
    }

    [Fact]
    public void CheckRemote_says_not_cloned_before_the_first_sync() =>
        Assert.StartsWith("Not cloned", GitService.CheckRemote(_root, Repo()));

    [Fact]
    public void CheckRemote_reports_up_to_date_then_behind()
    {
        var r = Repo();
        GitService.Sync(_root, r);
        Assert.Equal("Up to date", GitService.CheckRemote(_root, r));
        Assert.Equal("dev work", r.LastCommit);

        Git(Origin, "checkout dev");
        Commit(Origin, "more", "2026-01-03T10:00:00");
        Assert.Equal("Behind 1", GitService.CheckRemote(_root, r));

        Assert.Equal("OK", GitService.Sync(_root, r));
        Assert.Equal("Up to date", GitService.CheckRemote(_root, r));
        Assert.Equal("more", r.LastCommit);
    }

    [Fact]
    public void Sync_moves_to_a_newer_branch_when_one_appears()
    {
        var r = Repo();
        GitService.Sync(_root, r);

        Git(Origin, "checkout -b feature");
        Commit(Origin, "feature work", "2026-02-01T10:00:00");
        Assert.Contains("newer branch: feature", GitService.CheckRemote(_root, r));

        Assert.Equal("OK", GitService.Sync(_root, r));
        Assert.Equal("feature", r.Branch);
    }

    [Fact]
    public void Sync_reports_a_failed_clone() =>
        Assert.StartsWith("Clone failed", GitService.Sync(_root, new RepoItem { Name = "nope", CloneUrl = Path.Combine(_root, "does-not-exist") }));
}
