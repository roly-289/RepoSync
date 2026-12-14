using Xunit;

namespace RepoSync.Tests;

/// <summary>Merge and tag against a local bare "GitHub" (so pushes work), with real git.</summary>
public sealed class ReleaseTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "RepoSyncRelease-" + Guid.NewGuid().ToString("N"));
    string Bare => Path.Combine(_root, "github.git");
    string Clone => Path.Combine(_root, "work");
    readonly FakeServices _ui = new();

    public ReleaseTests()
    {
        foreach (var (k, v) in new[] { ("GIT_AUTHOR_NAME", "t"), ("GIT_AUTHOR_EMAIL", "t@t"), ("GIT_COMMITTER_NAME", "t"), ("GIT_COMMITTER_EMAIL", "t@t") })
            Environment.SetEnvironmentVariable(k, v);
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(Bare);
        Git(Bare, "init --bare -b master");
        var seed = Path.Combine(_root, "seed");
        Directory.CreateDirectory(seed);
        Git(seed, "init -b master");
        Git(seed, "commit --allow-empty -m first");
        Git(seed, $"remote add origin \"{Bare}\"");
        Git(seed, "push origin master");
        Git(seed, "checkout -b feature");
        Git(seed, "commit --allow-empty -m feature-work");
        Git(seed, "push origin feature");
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch { /* temp folder */ }
    }

    static void Git(string dir, string args)
    {
        var (code, output) = GitService.Run(dir, args);
        Assert.True(code == 0, $"git {args}: {output}");
    }

    RepoItem Cloned()
    {
        var r = new RepoItem { Name = "work", CloneUrl = Bare };
        Assert.Equal("OK", GitService.Sync(_root, r));   // checks out the newest branch: feature
        Assert.Equal("feature", r.Branch);
        return r;
    }

    [Theory]
    [InlineData("v1.4.0", true)]
    [InlineData("feature/x-1", true)]
    [InlineData("", false)]
    [InlineData("-rf", false)]
    [InlineData("a b", false)]
    [InlineData("a;b", false)]
    [InlineData("a..b", false)]
    [InlineData("a\"b", false)]
    public void Names_are_checked_before_they_reach_a_command_line(string name, bool safe) => Assert.Equal(safe, GitRelease.IsSafeName(name));

    [Fact]
    public void Default_branch_is_the_remotes()
    {
        Cloned();
        Assert.Equal("master", GitRelease.DefaultBranch(Clone));
    }

    [Fact]
    public void Merge_puts_the_branch_into_master_with_a_merge_commit_and_pushes()
    {
        var r = Cloned();
        Assert.Equal("OK", GitRelease.Merge(_root, r, "feature"));
        Assert.Equal("master", r.Branch);
        Assert.Equal("1", GitService.Run(Bare, "rev-list --count --merges master").output); // one merge commit on GitHub's master
        Assert.Contains("feature-work", GitService.Run(Bare, "log master --format=%s").output);
    }

    [Fact]
    public void Merge_refuses_the_default_branch_a_missing_branch_and_a_dirty_tree()
    {
        var r = Cloned();
        Assert.StartsWith("Choose a branch other than master", GitRelease.Merge(_root, r, "master"));
        Assert.StartsWith("There is no branch 'nope'", GitRelease.Merge(_root, r, "nope"));
        File.WriteAllText(Path.Combine(Clone, "dirty.txt"), "x");
        Git(Clone, "add dirty.txt");
        Assert.StartsWith("There are uncommitted changes", GitRelease.Merge(_root, r, "feature"));
    }

    [Fact]
    public void A_conflict_aborts_the_merge_and_changes_nothing()
    {
        // master and feature both change the same file
        var seed = Path.Combine(_root, "seed");
        Git(seed, "checkout master");
        File.WriteAllText(Path.Combine(seed, "f.txt"), "master");
        Git(seed, "add f.txt"); Git(seed, "commit -m m"); Git(seed, "push origin master");
        Git(seed, "checkout feature");
        File.WriteAllText(Path.Combine(seed, "f.txt"), "feature");
        Git(seed, "add f.txt"); Git(seed, "commit -m f"); Git(seed, "push origin feature");

        var r = Cloned();
        var before = GitService.Run(Bare, "rev-parse master").output;
        var result = GitRelease.Merge(_root, r, "feature");

        Assert.StartsWith("The merge could not be completed", result);
        Assert.Equal(before, GitService.Run(Bare, "rev-parse master").output);          // nothing pushed
        Assert.True(GitRelease.IsClean(Clone));                                         // nothing half-merged left behind
        Assert.False(File.Exists(Path.Combine(Clone, ".git", "MERGE_HEAD")));
    }

    [Theory]
    [InlineData("", "v1.0.0")]
    [InlineData("v1.3.2", "v1.4.0")]
    public void Suggested_tag_raises_the_minor_version(string existing, string expected)
    {
        Cloned();
        if (existing != "") Git(Clone, $"tag {existing}");
        Assert.Equal(expected, GitRelease.SuggestTag(Clone));
    }

    [Fact]
    public void Tag_creates_an_annotated_tag_and_pushes_it_and_never_replaces_one()
    {
        var r = Cloned();
        Assert.Equal("OK", GitRelease.Tag(_root, r, "v1.4.0", "Release v1.4.0"));
        Assert.Contains("v1.4.0", GitService.Run(Bare, "tag --list").output);
        Assert.Equal("tag", GitService.Run(Clone, "cat-file -t v1.4.0").output);        // annotated, not lightweight

        Assert.StartsWith("The tag v1.4.0 already exists", GitRelease.Tag(_root, r, "v1.4.0", "again"));
        Assert.StartsWith("'a b' is not a valid tag name", GitRelease.Tag(_root, r, "a b", "x"));
    }

    [Fact]
    public void Tag_refuses_a_dirty_tree()
    {
        var r = Cloned();
        File.WriteAllText(Path.Combine(Clone, "dirty.txt"), "x");
        Assert.StartsWith("There are uncommitted changes", GitRelease.Tag(_root, r, "v9.9.9", "x"));
    }

    // ---- auto-tag ----

    RepoItem OnMaster()
    {
        var r = Cloned();
        Git(Clone, "checkout master");
        return r;
    }

    string Bump(string version, string file = "App/App.csproj")
    {
        Directory.CreateDirectory(Path.Combine(Clone, Path.GetDirectoryName(file)!));
        File.WriteAllText(Path.Combine(Clone, file), $"<Project><PropertyGroup><Version>{version}</Version></PropertyGroup></Project>");
        Git(Clone, $"add \"{file}\"");
        Git(Clone, $"commit -m \"v{version}\"");
        Git(Clone, "push origin master");
        return GitService.Run(Clone, "rev-parse HEAD").output;
    }

    [Fact]
    public void Auto_tag_with_no_tags_yet_tags_only_the_latest_version_change()
    {
        var r = OnMaster();
        Bump("1.0.0"); Bump("1.1.0");
        Git(Clone, "commit --allow-empty -m unrelated");
        Git(Clone, "push origin master");

        var (tags, error) = GitRelease.AutoTag(_root, r, dryRun: false);

        Assert.Null(error);
        Assert.Equal(["v1.1.0"], tags);
        Assert.Equal("v1.1.0", GitService.Run(Bare, "tag --list").output);
    }

    [Fact]
    public void Auto_tag_tags_each_change_since_the_latest_tag_on_the_commit_that_made_it()
    {
        var r = OnMaster();
        Bump("1.1.0");
        Git(Clone, "tag v1.1.0"); Git(Clone, "push origin v1.1.0");
        var c2 = Bump("1.2.0");
        Git(Clone, "commit --allow-empty -m x"); Git(Clone, "push origin master");
        var c3 = Bump("1.3.0");

        var (tags, error) = GitRelease.AutoTag(_root, r, dryRun: false);

        Assert.Null(error);
        Assert.Equal(["v1.2.0", "v1.3.0"], tags);
        Assert.Equal(c2, GitService.Run(Bare, "rev-list -n 1 v1.2.0").output);   // on the commit that changed it, not on HEAD
        Assert.Equal(c3, GitService.Run(Bare, "rev-list -n 1 v1.3.0").output);
        Assert.Equal("tag", GitService.Run(Bare, "cat-file -t v1.2.0").output);

        Assert.Empty(GitRelease.AutoTag(_root, r, dryRun: false).Tags);          // a second run finds nothing new
    }

    [Fact]
    public void Auto_tag_ignores_commits_that_do_not_change_the_version_and_dry_run_creates_nothing()
    {
        var r = OnMaster();
        Bump("1.1.0");
        Git(Clone, "tag v1.1.0"); Git(Clone, "push origin v1.1.0");
        File.AppendAllText(Path.Combine(Clone, "App", "App.csproj"), "<!-- edit -->");   // touches the file, not the version
        Git(Clone, "commit -am edit"); Git(Clone, "push origin master");
        Assert.Empty(GitRelease.AutoTag(_root, r, dryRun: false).Tags);

        Bump("1.2.0");
        Assert.Equal(["v1.2.0"], GitRelease.AutoTag(_root, r, dryRun: true).Tags);
        Assert.Equal("v1.1.0", GitService.Run(Bare, "tag --list").output);               // dry run: nothing created
    }

    [Fact]
    public void Auto_tag_only_runs_on_the_default_branch()
    {
        var r = Cloned();                                                                 // feature is checked out
        var (tags, error) = GitRelease.AutoTag(_root, r, dryRun: false);
        Assert.Empty(tags);
        Assert.Contains("feature is checked out, not master", error);
    }

    [Fact]
    public async Task Vm_auto_tags_after_a_merge_when_the_checkbox_is_on()
    {
        var r = Cloned();
        Git(Clone, "checkout feature");
        Directory.CreateDirectory(Path.Combine(Clone, "App"));
        File.WriteAllText(Path.Combine(Clone, "App", "App.csproj"), "<Project><PropertyGroup><Version>2.0.0</Version></PropertyGroup></Project>");
        Git(Clone, "add App/App.csproj"); Git(Clone, "commit -m bump"); Git(Clone, "push origin feature");
        var vm = Vm();
        vm.Repos.Add(r);
        vm.AutoTag = true;
        _ui.Answers.Enqueue("feature");

        await vm.MergeRepo(r);

        Assert.Equal("OK — merged feature into master · tagged v2.0.0", r.Status);
        Assert.Equal("v2.0.0", GitService.Run(Bare, "tag --list").output);
    }

    // ---- through the view model ----

    MainViewModel Vm() => new(_ui, "9.9.9", new Settings { LocalFolder = _root }, _ => { });

    [Fact]
    public async Task Vm_merges_after_asking_which_branch_and_confirming()
    {
        var r = Cloned();
        var vm = Vm();
        vm.Repos.Add(r);
        _ui.Answers.Enqueue("feature");

        await vm.MergeRepo(r);

        Assert.Equal("OK — merged feature into master", r.Status);
        Assert.Contains(_ui.Asked, q => q.StartsWith("Merge origin/feature into master"));
    }

    [Fact]
    public async Task Vm_does_nothing_when_the_user_declines_or_cancels()
    {
        var r = Cloned();
        var vm = Vm();
        vm.Repos.Add(r);
        var before = GitService.Run(Bare, "rev-parse master").output;

        _ui.Answers.Enqueue(null);                      // cancelled the question
        await vm.MergeRepo(r);
        _ui.Answers.Enqueue("feature"); _ui.Agree = false;   // said no to the confirmation
        await vm.MergeRepo(r);
        await vm.TagRepo(r);

        Assert.Equal(before, GitService.Run(Bare, "rev-parse master").output);
        Assert.Equal("", GitService.Run(Bare, "tag --list").output);
    }

    [Fact]
    public async Task Vm_tags_with_a_suggested_name_and_dry_run_changes_nothing()
    {
        var r = Cloned();
        var vm = Vm();
        vm.Repos.Add(r);

        vm.DryRun = true;
        await vm.TagRepo(r);
        Assert.StartsWith("OK — dry run, would tag", r.Status);
        Assert.Equal("", GitService.Run(Bare, "tag --list").output);

        vm.DryRun = false;
        _ui.Answers.Enqueue("v2.0.0");
        await vm.TagRepo(r);                             // feature is checked out, not master: asks, and the fake agrees
        Assert.Equal("OK — tagged v2.0.0 and pushed", r.Status);
        Assert.Equal("v2.0.0", GitService.Run(Bare, "tag --list").output);
    }

    [Fact]
    public async Task Branches_lists_what_is_not_merged_and_a_branch_can_be_merged_from_the_row()
    {
        var r = Cloned();
        var dir = Path.Combine(_root, r.Name);
        var list = GitRelease.Branches(dir);
        var feature = Assert.Single(list);
        Assert.Equal(("feature", "master", 1, 0), (feature.Name, feature.Target, feature.Ahead, feature.Behind));
        var row = new BranchRow(feature);
        Assert.True(row.CanMerge);
        Assert.StartsWith("1 commit not in master", row.Text);
        Assert.Contains("feature-work", row.Text);

        var vm = new MainViewModel(_ui, "9.9.9", new Settings { LocalFolder = _root }, _ => { });
        vm.Repos.Add(r);
        await vm.MergeRepo(r, "feature");   // no prompt: the branch comes from the row

        Assert.DoesNotContain(_ui.Asked, q => q.StartsWith("Merge which branch"));
        Assert.StartsWith("OK — merged feature into master", r.Status);
        Assert.False(new BranchRow(Assert.Single(GitRelease.Branches(dir))).CanMerge);
        Assert.StartsWith("merged into master", new BranchRow(GitRelease.Branches(dir)[0]).Text);
    }

    [Theory]
    [InlineData("HEAD -> master, origin/master, origin/HEAD", "Fix", "◉ master  ◆ origin/master   ▸   Fix")]
    [InlineData("tag: v1.2.0, feature", "Add", "⚑ v1.2.0  ◆ feature   ▸   Add")]
    [InlineData("", "Plain", "Plain")]
    public void Graph_labels_put_branch_and_tag_names_first(string refs, string subject, string expected) =>
        Assert.Equal(expected, CommitGraph.Label(refs, subject));

    [Fact]
    public void Code_vs_version_counts_commits_to_the_project_since_the_version_was_set()
    {
        var dir = Path.Combine(_root, "solo");
        Directory.CreateDirectory(Path.Combine(dir, "Lib"));
        Directory.CreateDirectory(Path.Combine(dir, "Other"));
        Git(dir, "init -b master");
        var proj = Path.Combine(dir, "Lib", "Lib.csproj");
        File.WriteAllText(proj, "<Project><PropertyGroup><Version>1.0.0</Version></PropertyGroup></Project>");
        Git(dir, "add -A");
        Git(dir, "commit -m set-version");

        // No tag and no publish record: found from the commit that put the version in the project file.
        Assert.StartsWith("Matches the code: 1.0.0 (set in the project", GitRelease.CodeVsVersion(dir, proj, "1.0.0"));

        File.WriteAllText(Path.Combine(dir, "Other", "x.txt"), "x");   // elsewhere in the repo: the package is unaffected
        Git(dir, "add -A");
        Git(dir, "commit -m elsewhere");
        Assert.StartsWith("Matches the code", GitRelease.CodeVsVersion(dir, proj, "1.0.0"));

        File.WriteAllText(Path.Combine(dir, "Lib", "A.cs"), "class A { }");
        Git(dir, "add -A");
        Git(dir, "commit -m change-lib");
        var changed = GitRelease.CodeVsVersion(dir, proj, "1.0.0");
        Assert.StartsWith("Code has changed: 1 commit to Lib/ since 1.0.0", changed);
        Assert.Contains("change-lib", changed);

        Git(dir, "tag v1.0.0");   // a tag on HEAD wins over the version-change commit
        Assert.StartsWith("Matches the code: 1.0.0 (tagged v1.0.0", GitRelease.CodeVsVersion(dir, proj, "1.0.0"));
        var first = GitService.Run(dir, "rev-list --max-parents=0 HEAD").output.Trim();
        Assert.Contains("tagged v1.0.0", GitRelease.CodeVsVersion(dir, proj, "1.0.0", first));   // …and over a publish record

        Git(dir, "tag -d v1.0.0");
        Git(dir, "tag Lib-1.0.0 " + first);   // a tag naming the package, on the first commit
        Assert.Contains("tagged Lib-1.0.0", GitRelease.CodeVsVersion(dir, proj, "1.0.0", package: "Lib"));
        Git(dir, "tag -d Lib-1.0.0");
        Git(dir, "tag v11.0.0");   // 1.0.0 must not match 11.0.0
        Assert.DoesNotContain("tagged", GitRelease.CodeVsVersion(dir, proj, "1.0.0"));
        Assert.Contains("published from", GitRelease.CodeVsVersion(dir, proj, "1.0.0", first));   // no tag: the publish record is used
        Assert.StartsWith("Can't tell which commit 9.9.9", GitRelease.CodeVsVersion(dir, proj, "9.9.9"));
    }
}

public sealed class TagGraphTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "RepoSyncTagGraph-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* temp folder */ } }

    [Fact]
    public async Task Tagging_refreshes_the_graph_so_the_tag_shows_on_its_commit()
    {
        foreach (var (k, v) in new[] { ("GIT_AUTHOR_NAME", "t"), ("GIT_AUTHOR_EMAIL", "t@t"), ("GIT_COMMITTER_NAME", "t"), ("GIT_COMMITTER_EMAIL", "t@t") })
            Environment.SetEnvironmentVariable(k, v);
        var bare = Path.Combine(_root, "github.git");
        var work = Path.Combine(_root, "work");
        Directory.CreateDirectory(bare);
        Directory.CreateDirectory(work);
        Assert.Equal(0, GitService.Run(bare, "init --bare -b master").code);
        Assert.Equal(0, GitService.Run(work, "init -b master").code);
        Assert.Equal(0, GitService.Run(work, "commit --allow-empty -m first").code);
        Assert.Equal(0, GitService.Run(work, $"remote add origin \"{bare}\"").code);
        Assert.Equal(0, GitService.Run(work, "push origin master").code);

        var ui = new FakeServices();
        ui.Answers.Enqueue("v1.0.0");
        var vm = new MainViewModel(ui, "9.9.9", new Settings { LocalFolder = _root }, _ => { });
        var r = new RepoItem { Name = "work", Branch = "master" };
        vm.Repos.Add(r);
        vm.SelectedRepo = r;
        await Task.Delay(1500); // the graph for the selected repo loads in the background

        await vm.TagRepo(r);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && !(vm.GraphTree?.Nodes.Any(n => n.Label.Contains("⚑ v1.0.0")) ?? false)) await Task.Delay(100);
        Assert.Contains(vm.GraphTree!.Nodes, n => n.Label.Contains("⚑ v1.0.0"));
    }
}
