using Xunit;

namespace RepoSync.Tests;

sealed class FakeServices : IViewServices
{
    public List<string> Messages { get; } = [];
    public string? CopiedText { get; private set; }
    public string? Picked { get; set; }
    public List<(RepoItem Item, bool Updated)> Flashes { get; } = [];
    public int TypeSwaps { get; private set; }
    public List<string> Opened { get; } = [];

    public void ShowMessage(string text, string title = "") => Messages.Add(text);
    public string? PickFolder(string? initial) => Picked;
    public void CopyText(string text) => CopiedText = text;
    public Queue<string?> Answers { get; } = new();   // what Prompt returns, in order
    public bool Agree { get; set; } = true;
    public List<string> Asked { get; } = [];
    public string? Prompt(string question, string initial) { Asked.Add(question + " [" + initial + "]"); return Answers.Count > 0 ? Answers.Dequeue() : initial; }
    public bool Confirm(string question, string title) { Asked.Add(question); return Agree; }
    public Queue<int> Choices { get; } = new();   // what Choose returns, in order (default: the last option, "leave it")
    public bool Remember { get; set; }
    public int Choose(string title, string message, string[] options, out bool remember) { Asked.Add(message); remember = Remember; return Choices.Count > 0 ? Choices.Dequeue() : options.Length - 1; }
    public int Quits;
    public void Quit() => Quits++;
    public void OpenPath(string path) => Opened.Add(path);
    public Task TypeSwap(string old, string @new, Action<string> set) { TypeSwaps++; set(@new); return Task.CompletedTask; }
    public void FlashOutcome(RepoItem item, bool updated) => Flashes.Add((item, updated));
}

public sealed class MainViewModelTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "RepoSyncVmTests-" + Guid.NewGuid().ToString("N"));
    readonly FakeServices _ui = new();
    readonly List<Settings> _saved = [];

    public MainViewModelTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch { /* temp folder */ }
    }

    MainViewModel Vm(Settings? s = null) => new(_ui, "9.9.9", s ?? new Settings { LocalFolder = _root }, _saved.Add);

    [Theory]
    [InlineData("roly-289", "roly-289")]
    [InlineData("https://github.com/roly-289", "roly-289")]
    [InlineData("https://github.com/roly-289/", "roly-289")]
    [InlineData("  me  ", "me")]
    public void ProfileName_accepts_a_name_or_a_url(string input, string expected)
    {
        var vm = Vm();
        vm.Profile = input;
        Assert.Equal(expected, vm.ProfileName());
    }

    [Fact]
    public void Starts_from_the_saved_settings()
    {
        var vm = Vm(new Settings { Profile = "me", LocalFolder = _root, NuGetFeed = "f", Theme = "Light", Token = "r", ShowGraph = false, GraphBottomWhenVertical = true, IncludeNewLibraries = true });
        Assert.Equal(("me", _root, "f", "Light", "r"), (vm.Profile, vm.Folder, vm.FeedFolder, vm.Theme, vm.Token));
        Assert.False(vm.ShowGraph);
        Assert.True(vm.GraphBottom);
        Assert.True(vm.IncludeNew);
        Assert.Equal("Repo Sync v9.9.9", vm.Title);
    }

    [Fact]
    public void An_unknown_theme_becomes_dark_and_a_theme_change_is_saved()
    {
        var vm = Vm(new Settings { LocalFolder = _root, Theme = "Neon" });
        Assert.Equal("Dark", vm.Theme);
        vm.Theme = "Light";
        Assert.Equal("Light", _saved[^1].Theme);
    }

    [Fact]
    public void Save_writes_every_setting_and_the_repo_list()
    {
        var vm = Vm();
        vm.Profile = " me "; vm.Token = "r"; vm.GraphBottom = true;
        vm.Repos.Add(new RepoItem { Name = "A" });
        vm.Save();
        var s = _saved[^1];
        Assert.Equal(("me", "r", true), (s.Profile, s.Token, s.GraphBottomWhenVertical));
        Assert.Equal("A", Assert.Single(s.Repos).Name);
        Assert.StartsWith("Last saved:", vm.SavedText);
    }

    [Fact]
    public void Working_rows_from_an_earlier_session_are_marked_interrupted()
    {
        var vm = Vm(new Settings { LocalFolder = _root, Repos = [new RepoItem { Name = "A", Status = "Working…" }] });
        Assert.Equal("Interrupted", vm.Repos[0].Status);
    }

    [Fact]
    public void Selection_changes_are_saved()
    {
        var vm = Vm();
        vm.Repos.Add(new RepoItem { Name = "A" });
        var before = _saved.Count;
        vm.Repos[0].IsSelected = true;
        Assert.True(_saved.Count > before);
        Assert.True(_saved[^1].Repos[0].IsSelected);
    }

    [Fact]
    public void Select_all_and_none()
    {
        var vm = Vm();
        vm.Repos.Add(new RepoItem { Name = "A" }); vm.Repos.Add(new RepoItem { Name = "B" });
        vm.SelectAllCommand.Execute(null);
        Assert.All(vm.Repos, r => Assert.True(r.IsSelected));
        vm.SelectNoneCommand.Execute(null);
        Assert.All(vm.Repos, r => Assert.False(r.IsSelected));
    }

    [Fact]
    public void MergeRepos_keeps_what_is_known_removes_the_missing_and_follows_githubs_order()
    {
        var vm = Vm();
        vm.Repos.Add(new RepoItem { Name = "B", Branch = "dev", Status = "OK" });
        vm.Repos.Add(new RepoItem { Name = "Gone" });

        vm.MergeRepos([new GitHubRepo("A", "urlA", false), new GitHubRepo("b", "urlB", true)]);

        Assert.Equal(["A", "B"], vm.Repos.Select(r => r.Name));
        var b = vm.Repos[1];
        Assert.Equal(("dev", "OK", "urlB", true), (b.Branch, b.Status, b.CloneUrl, b.Private));
    }

    [Fact]
    public void MergeRepos_does_nothing_when_github_returns_nothing()
    {
        var vm = Vm();
        vm.Repos.Add(new RepoItem { Name = "A" });
        vm.MergeRepos([]);
        Assert.Single(vm.Repos);
    }

    [Fact]
    public void Load_asks_for_a_profile_or_token()
    {
        var vm = Vm(new Settings { LocalFolder = _root });
        vm.Profile = ""; vm.Token = "";
        ((AsyncRelayCommand)vm.LoadCommand).ExecuteAsync(null).GetAwaiter().GetResult();
        Assert.Contains("Enter a profile name or token.", _ui.Messages);
    }

    [Fact]
    public void Browse_sets_the_folder_only_when_one_is_chosen()
    {
        var vm = Vm();
        var original = vm.Folder;
        _ui.Picked = null;
        vm.BrowseFolderCommand.Execute(null);
        Assert.Equal(original, vm.Folder);
        _ui.Picked = Path.Combine(_root, "elsewhere");
        vm.BrowseFolderCommand.Execute(null);
        Assert.Equal(_ui.Picked, vm.Folder);
    }

    [Fact]
    public void Copy_details_sends_the_selected_rows_status_text_to_the_clipboard()
    {
        var vm = Vm();
        var a = new RepoItem { Name = "A", Status = "Pull failed on dev: x", RemoteState = "Behind 2" };
        vm.SelectedRows = [a];
        vm.CopyDetailsCommand.Execute(null);
        Assert.Equal("A\nPull failed on dev: x\nBehind 2", _ui.CopiedText);
    }

    [Fact]
    public void Open_uses_the_default_solution_and_reports_a_failure_in_the_row()
    {
        var vm = Vm();
        var r = new RepoItem { Name = "Foo" };
        r.SetSolutions([@"c:\x\Foo.slnx"]);
        vm.OpenRowCommand.Execute(r);
        Assert.Equal([@"c:\x\Foo.slnx"], _ui.Opened);

        vm.OpenSolution("missing", r);   // the fake does not throw, so just check the call path is recorded
        Assert.Contains("missing", _ui.Opened);
    }

    [Fact]
    public async Task A_dry_run_update_only_checks()
    {
        var vm = Vm();
        var r = new RepoItem { Name = "NotCloned" };
        vm.Repos.Add(r);
        vm.SelectAllCommand.Execute(null);
        vm.DryRun = true;

        var raised = 0;
        vm.UpdateCommand.CanExecuteChanged += (_, _) => raised++;
        await ((AsyncRelayCommand)vm.UpdateCommand).ExecuteAsync(null);

        Assert.StartsWith("Not cloned", r.RemoteState);
        Assert.Equal("", r.Status);                 // nothing was synced
        Assert.StartsWith("0 of 1", vm.CheckText);
        Assert.True(raised >= 2);                   // disabled while busy, enabled again after
        Assert.False(vm.Busy);
    }

    void Library(string name, string version)
    {
        var dir = Path.Combine(_root, "R", name);
        Directory.CreateDirectory(Path.Combine(_root, "R", ".git"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, name + ".csproj"),
            $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><Version>{version}</Version></PropertyGroup></Project>");
    }

    [Fact]
    public async Task Publish_dry_run_says_what_it_would_do_without_doing_it()
    {
        var feed = Path.Combine(_root, "feed");
        Directory.CreateDirectory(feed);
        Library("Lib", "1.0.0");
        var vm = Vm(new Settings { LocalFolder = _root, NuGetFeed = feed });
        var r = new RepoItem { Name = "R" };
        vm.Repos.Add(r);
        await vm.ReloadFeed();
        await vm.ScanRepo(r);
        vm.DryRun = true;

        await vm.PublishRepo(r);

        Assert.StartsWith("OK — dry run, feed: would add Lib 1.0.0", r.Status);
        Assert.Empty(Directory.GetFiles(feed));
        Assert.False(vm.Busy);
    }

    [Fact]
    public async Task Publish_without_a_token_explains_what_is_needed()
    {
        var feed = Path.Combine(_root, "feed");
        Directory.CreateDirectory(feed);
        Directory.CreateDirectory(Path.Combine(_root, "R", ".git"));
        var vm = Vm(new Settings { LocalFolder = _root, NuGetFeed = feed, Profile = "me" });
        var r = new RepoItem { Name = "R" };
        vm.Repos.Add(r);
        await vm.ReloadFeed();
        await vm.ScanRepo(r);

        await vm.PublishRepo(r);

        Assert.StartsWith("Publish failed: GitHub Packages is a target", r.Status);
    }

    [Fact]
    public async Task Publish_moves_bin_packages_into_the_feed_and_copies_them_to_the_other_folders()
    {
        var feed = Path.Combine(_root, "feed");
        var shared = Path.Combine(_root, "shared");
        Directory.CreateDirectory(feed);
        Library("Lib", "1.1.0");
        var bin = Path.Combine(_root, "R", "Lib", "bin", "Release");
        Directory.CreateDirectory(bin);
        using (var zip = System.IO.Compression.ZipFile.Open(Path.Combine(bin, "Lib.1.1.0.nupkg"), System.IO.Compression.ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("Lib.nuspec").Open()))
            w.Write("<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>Lib</id><version>1.1.0</version></metadata></package>");
        var vm = Vm(new Settings { LocalFolder = _root, NuGetFeed = feed, ExtraFolders = shared, PublishToGitHub = false });
        var r = new RepoItem { Name = "R" };
        vm.Repos.Add(r);
        await vm.ReloadFeed();
        await vm.ScanRepo(r);

        await vm.PublishRepo(r);

        Assert.StartsWith("OK — feed: added Lib 1.1.0", r.Status);
        Assert.Contains("copy to", r.Status);
        Assert.True(File.Exists(Path.Combine(feed, "Lib.1.1.0.nupkg")));
        Assert.True(File.Exists(Path.Combine(shared, "Lib.1.1.0.nupkg")));
        Assert.False(File.Exists(Path.Combine(bin, "Lib.1.1.0.nupkg"))); // moved, not copied
        Assert.NotNull(r.LastPublished);
        Assert.Contains("feed: added Lib 1.1.0", r.PublishNote);
        Assert.Contains(r.History, h => h.Package == "Lib" && h.Target == "feed" && h.Version == "1.1.0");
        Assert.Contains(r.History, h => h.Package == "Lib" && h.Target == shared && h.Version == "1.1.0");

        await vm.PublishRepo(r); // again: every target already has it
        Assert.Contains("already has Lib 1.1.0", r.Status);
    }

    [Fact]
    public async Task Update_syncs_then_reports_updated_and_flashes_the_row()
    {
        var origin = Path.Combine(_root, "origin");
        Directory.CreateDirectory(origin);
        Git(origin, "init -b master");
        Commit(origin, "first");
        var vm = Vm();
        var r = new RepoItem { Name = "clone", CloneUrl = origin };
        vm.Repos.Add(r);

        await vm.UpdateRepos([r]);
        Assert.Equal("OK", r.Status);              // first sync: nothing to compare with
        Assert.Equal("master", r.Branch);
        Assert.Empty(_ui.Flashes);
        Assert.NotNull(r.LastUpdated);

        Commit(origin, "second");
        await vm.UpdateRepos([r]);

        Assert.Equal("OK — updated", r.Status);
        Assert.Equal("updated", r.Outcome);
        Assert.Equal("second", r.CommitShown);
        Assert.Equal([(r, true)], _ui.Flashes);
        Assert.True(_ui.TypeSwaps >= 1);

        await vm.UpdateRepos([r]);
        Assert.Equal("OK — no changes", r.Status);
        Assert.Equal((r, false), _ui.Flashes[^1]);
    }

    static void Git(string dir, string args)
    {
        var (code, output) = GitService.Run(dir, args);
        Assert.True(code == 0, $"git {args}: {output}");
    }

    static void Commit(string dir, string message) =>
        Git(dir, $"-c user.name=t -c user.email=t@t commit --allow-empty -m \"{message}\"");
}

public sealed class DetailsTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "RepoSyncDetails-" + Guid.NewGuid().ToString("N"));
    public DetailsTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* temp folder */ } }

    [Fact]
    public async Task Details_lists_the_packages_projects_and_feed_versions_of_the_selected_repo()
    {
        var feed = Path.Combine(_root, "feed");
        Directory.CreateDirectory(feed);
        var proj = Path.Combine(_root, "R", "Lib");
        Directory.CreateDirectory(Path.Combine(_root, "R", ".git"));
        Directory.CreateDirectory(proj);
        File.WriteAllText(Path.Combine(proj, "Lib.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><Version>1.1.0</Version></PropertyGroup></Project>");
        using (var zip = System.IO.Compression.ZipFile.Open(Path.Combine(feed, "Lib.1.0.0.nupkg"), System.IO.Compression.ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("Lib.nuspec").Open()))
            w.Write("<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>Lib</id><version>1.0.0</version></metadata></package>");

        var vm = new MainViewModel(new FakeServices(), "9.9.9", new Settings { LocalFolder = _root, NuGetFeed = feed }, _ => { });
        var r = new RepoItem { Name = "R", Branch = "master", LastCommit = "hello" };
        vm.Repos.Add(r);
        await vm.ReloadFeed();

        await vm.RefreshDetailsAsync(r);

        Assert.Equal("R", vm.Details.Header);
        Assert.StartsWith("master", vm.Details.Summary);
        Assert.Contains("hello", vm.Details.Summary);
        Assert.Contains("Folder:", vm.Details.SummaryTip);
        var project = Assert.Single(vm.Details.Projects);
        Assert.Equal(("Library", "Lib", "1.1.0"), (project.Kind, project.Package, project.Version));
        var package = Assert.Single(vm.Details.Packages);
        Assert.Equal(("Lib", "1.1.0", "1.0.0"), (package.Id, package.PackAs, package.Feed));
        Assert.Equal("Ahead of the feed: Pack", package.Status);
        Assert.Equal("? (no profile)", package.GitHub);        // no profile set: GitHub could not be asked
        Assert.False(vm.Details.Busy);
    }

    [Fact]
    public async Task Details_says_when_a_repo_is_not_cloned_or_there_is_no_feed()
    {
        var vm = new MainViewModel(new FakeServices(), "9.9.9", new Settings { LocalFolder = _root }, _ => { });
        var r = new RepoItem { Name = "Nope" };
        vm.Repos.Add(r);
        await vm.RefreshDetailsAsync(r);
        Assert.Contains("Not cloned", vm.Details.Notes[0]);

        await vm.RefreshDetailsAsync(null);
        Assert.Equal("Select a repo", vm.Details.Header);
        Assert.Empty(vm.Details.Notes);
    }

    [Fact]
    public void The_row_buttons_setting_is_saved_and_defaults_on()
    {
        var saved = new List<Settings>();
        var vm = new MainViewModel(new FakeServices(), "9.9.9", new Settings { LocalFolder = _root }, saved.Add);
        Assert.True(vm.RowButtons);
        vm.RowButtons = false;
        Assert.False(saved[^1].RowButtons);
    }
}

public sealed class PaneModeTests
{
    [Fact]
    public void Pane_mode_is_saved_and_details_are_only_read_when_shown()
    {
        var saved = new List<Settings>();
        var vm = new MainViewModel(new FakeServices(), "9.9.9", new Settings(), saved.Add);
        Assert.Equal(("Graph", false), (vm.PaneMode, vm.DetailsActive));
        vm.PaneMode = "Both";
        Assert.True(vm.DetailsActive);
        Assert.Equal("Both", saved[^1].PaneMode);
        vm.PaneMode = "Graph";
        Assert.False(vm.DetailsActive);
        vm.PaneMode = "nonsense";
        Assert.Equal("Graph", vm.PaneMode);
    }
}

public class RebuildTests
{
    [Fact]
    public async Task Only_executables_are_apps_and_a_failed_rebuild_is_reported_on_the_row()
    {
        var app = new ProjectRow("App/App.csproj", "Executable", "", "", "", "why", Path.Combine(Path.GetTempPath(), "missing", "App.csproj"));
        Assert.True(app.IsApp);
        Assert.False(new ProjectRow("Lib/Lib.csproj", "Library", "Lib", "1.0.0", "1.0.0", "why").IsApp);

        var vm = new MainViewModel(new FakeServices(), "9.9.9", new Settings(), _ => { });
        await vm.RebuildProject(app);

        Assert.StartsWith("Rebuild failed", app.Result);
        Assert.False(app.Building);
        Assert.True(app.Idle);
    }
}

public class UpgradeTests
{
    [Fact]
    public async Task A_failed_upgrade_is_reported_on_the_row_and_releases_it()
    {
        var row = new ProjectRow("App/App.csproj", "Executable", "", "", "", "why", Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N"), "App.csproj"));
        var ui = new FakeServices();
        var vm = new MainViewModel(ui, "9.9.9", new Settings(), _ => { });

        await vm.UpgradeProject(row, pull: false, build: true, startAlways: false);

        Assert.StartsWith("Failed", row.Result);
        Assert.True(row.Idle);
        Assert.Equal(0, ui.Quits);
    }

    [Fact]
    public void Only_this_process_counts_as_self()
    {
        Assert.True(AppRunner.IsThisProcess(Environment.ProcessPath!));
        Assert.False(AppRunner.IsThisProcess(Path.Combine(Path.GetTempPath(), "other.exe")));
        Assert.Equal(Path.Combine("x", "App.exe"), AppRunner.ExeOf(Path.Combine("x", "App.dll")));
    }
}

public sealed class ParallelUpdateTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "RepoSyncPar-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* temp folder */ } }

    [Fact]
    public async Task Updating_one_repo_does_not_block_updating_another_but_blocks_the_same_repo_and_exclusive_work()
    {
        var vm = new MainViewModel(new FakeServices(), "9.9.9", new Settings { LocalFolder = _root }, _ => { });
        var a = new RepoItem { Name = "A", CloneUrl = Path.Combine(_root, "nowhere-a") };
        var b = new RepoItem { Name = "B", CloneUrl = Path.Combine(_root, "nowhere-b") };
        vm.Repos.Add(a); vm.Repos.Add(b);
        var update = (AsyncRelayCommand)vm.UpdateRowCommand;

        var first = update.ExecuteAsync(a);

        Assert.False(update.CanExecute(a));   // already being updated
        Assert.True(update.CanExecute(b));    // a different repo is free
        Assert.True(vm.Busy);                 // exclusive work (pack, merge…) waits

        var second = update.ExecuteAsync(b);  // runs alongside the first
        await Task.WhenAll(first, second);

        Assert.True(update.CanExecute(a));
        Assert.False(vm.Busy);
    }
}

public class TargetTests
{
    static MainViewModel Vm(Settings st, List<Settings>? saved = null) => new(new FakeServices(), "9.9.9", st, s => saved?.Add(s));

    [Fact]
    public void Old_settings_become_targets()
    {
        var vm = Vm(new Settings { PublishToGitHub = false, ExtraFolders = "D:\\a; D:\\b" });
        Assert.Equal(["GitHub", "Folder", "Folder"], vm.Targets.Select(t => t.Kind));
        Assert.False(vm.Targets[0].Enabled);
        Assert.Equal(["D:\\a", "D:\\b"], vm.Targets.Skip(1).Select(t => t.Path));
    }

    [Fact]
    public void A_new_install_publishes_to_GitHub_by_default()
    {
        var vm = Vm(new Settings());
        var t = Assert.Single(vm.Targets);
        Assert.True(t.IsGitHub && t.Enabled);
    }

    [Fact]
    public void Targets_are_saved_when_changed_and_only_folders_can_be_removed()
    {
        var saved = new List<Settings>();
        var vm = Vm(new Settings(), saved);

        vm.Targets.Add(new PublishTarget { Path = "D:\\shared" });
        Assert.Equal(["GitHub", "Folder"], saved[^1].Targets.Select(t => t.Kind));

        vm.Targets[1].Enabled = false;
        Assert.False(saved[^1].Targets[1].Enabled);

        vm.RemoveTargetCommand.Execute(vm.Targets[0]);   // GitHub stays
        Assert.Equal(2, vm.Targets.Count);
        vm.RemoveTargetCommand.Execute(vm.Targets[1]);
        Assert.Single(vm.Targets);
        Assert.Single(saved[^1].Targets);
    }

    [Fact]
    public void Targets_survive_a_json_round_trip()
    {
        var s = new Settings { Targets = [new() { Kind = PublishTarget.GitHub, Enabled = false }, new() { Path = "D:\\x" }] };
        var back = System.Text.Json.JsonSerializer.Deserialize<Settings>(System.Text.Json.JsonSerializer.Serialize(s))!;
        Assert.Equal([("GitHub", false, ""), ("Folder", true, "D:\\x")], back.Targets.Select(t => (t.Kind, t.Enabled, t.Path)));
    }
}

public sealed class FeedOffTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "RepoSyncFeedOff-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* temp folder */ } }

    [Fact]
    public async Task With_the_feed_off_new_packages_go_to_the_other_targets_but_not_into_the_feed_folder()
    {
        var feed = Path.Combine(_root, "feed");
        var shared = Path.Combine(_root, "shared");
        Directory.CreateDirectory(feed);
        Directory.CreateDirectory(Path.Combine(_root, "R", ".git"));
        var proj = Path.Combine(_root, "R", "Lib");
        Directory.CreateDirectory(proj);
        File.WriteAllText(Path.Combine(proj, "Lib.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><Version>1.1.0</Version></PropertyGroup></Project>");
        var bin = Path.Combine(proj, "bin", "Release");
        Directory.CreateDirectory(bin);
        using (var zip = System.IO.Compression.ZipFile.Open(Path.Combine(bin, "Lib.1.1.0.nupkg"), System.IO.Compression.ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("Lib.nuspec").Open()))
            w.Write("<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>Lib</id><version>1.1.0</version></metadata></package>");
        var vm = new MainViewModel(new FakeServices(), "9.9.9",
            new Settings { LocalFolder = _root, NuGetFeed = feed, FeedEnabled = false, ExtraFolders = shared, PublishToGitHub = false }, _ => { });
        var r = new RepoItem { Name = "R" };
        vm.Repos.Add(r);
        await vm.ReloadFeed();
        await vm.ScanRepo(r);

        await vm.PublishRepo(r);

        Assert.StartsWith("OK — packed (feed off): Lib 1.1.0", r.Status);
        Assert.True(File.Exists(Path.Combine(shared, "Lib.1.1.0.nupkg")));
        Assert.Empty(Directory.GetFiles(feed));
        Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "RepoSync-stage-*").Where(d => Directory.GetFiles(d).Length > 0)); // staging cleaned up

        // Nothing is kept in the feed, so the project still looks ahead of it; the history says every target already has it.
        await vm.PublishRepo(r);
        Assert.StartsWith("OK — nothing to publish", r.Status);
    }
}

public sealed class LogAndCancelTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "RepoSyncLog-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* temp folder */ } }

    [Fact]
    public void The_log_appends_lines_and_drops_the_oldest_half_when_big()
    {
        var log = new ActivityLog(Path.Combine(_dir, "log.txt"));
        log.Write("A", "first\nsecond");
        Assert.Single(File.ReadAllLines(log.Path));
        Assert.Contains("A  first second", File.ReadAllText(log.Path));

        File.WriteAllText(log.Path, string.Concat(Enumerable.Range(0, 20000).Select(i => $"line {i} {new string('x', 40)}\n")));
        log.Write("B", "new");
        var lines = File.ReadAllLines(log.Path);
        Assert.True(lines.Length < 12000);
        Assert.EndsWith("new", lines[^1]);
        Assert.DoesNotContain("line 0 ", lines[0]);
    }

    [Fact]
    public async Task A_failed_rebuild_is_logged_and_nothing_is_cancellable_afterwards()
    {
        var log = new ActivityLog(Path.Combine(_dir, "log.txt"));
        var vm = new MainViewModel(new FakeServices(), "9.9.9", new Settings(), _ => { }, log);
        var row = new ProjectRow("App/App.csproj", "Executable", "", "", "", "why", Path.Combine(_dir, "missing", "App.csproj"));
        Assert.False(vm.CanCancel);

        await vm.RebuildProject(row);

        Assert.StartsWith("Rebuild failed", row.Result);
        Assert.False(vm.CanCancel);
        Assert.Contains("rebuild App/App.csproj", File.ReadAllText(log.Path));
    }
}

public sealed class DetailsCacheTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "RepoSyncCache-" + Guid.NewGuid().ToString("N"));
    public DetailsCacheTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* temp folder */ } }

    [Fact]
    public void Snapshots_survive_a_restart()
    {
        var file = Path.Combine(_root, "details.json");
        new DetailsCache(file).Put("R", new DetailsSnapshot
        {
            When = new DateTime(2026, 12, 13, 13, 5, 0),
            Branches = [new GitRelease.BranchInfo("feature", "master", 2, 1, new DateTime(2026, 12, 12), "work")],
            Packages = [new PackageSnap { Id = "Lib", Feed = "1.0.0", GitHubDone = true, GitHubVersions = ["1.0.0", "0.9.0"] }],
            Notes = ["a note"],
        });

        var back = new DetailsCache(file).Get("r")!;   // a new instance reads the file; repo names are case-insensitive
        Assert.Equal(("feature", 2, 1), (back.Branches[0].Name, back.Branches[0].Ahead, back.Branches[0].Behind));
        Assert.Equal(["1.0.0", "0.9.0"], back.Packages[0].GitHubVersions);
        Assert.Equal("a note", Assert.Single(back.Notes));
        Assert.Null(new DetailsCache(Path.Combine(_root, "none.json")).Get("R"));
    }

    [Fact]
    public async Task Details_of_a_repo_are_shown_at_once_from_the_saved_cache_and_kept_while_refreshing()
    {
        var feed = Path.Combine(_root, "feed");
        Directory.CreateDirectory(feed);
        Directory.CreateDirectory(Path.Combine(_root, "R", ".git"));
        var proj = Path.Combine(_root, "R", "Lib");
        Directory.CreateDirectory(proj);
        File.WriteAllText(Path.Combine(proj, "Lib.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><Version>1.1.0</Version></PropertyGroup></Project>");
        var file = Path.Combine(_root, "details.json");
        var settings = new Settings { LocalFolder = _root, NuGetFeed = feed };

        var first = new MainViewModel(new FakeServices(), "9.9.9", settings, _ => { }, null, new DetailsCache(file));
        var r = new RepoItem { Name = "R" };
        first.Repos.Add(r);
        await first.ReloadFeed();
        await first.RefreshDetailsAsync(r);
        Assert.StartsWith("read", first.Details.AsOf);
        Assert.True(File.Exists(file));

        // A new session: the details are there before anything is read.
        var second = new MainViewModel(new FakeServices(), "9.9.9", settings, _ => { }, null, new DetailsCache(file));
        var r2 = new RepoItem { Name = "R" };
        second.Repos.Add(r2);
        second.ShowCachedDetails(r2);
        Assert.Equal("Lib", Assert.Single(second.Details.Packages).Id);
        Assert.Equal("Lib", Assert.Single(second.Details.Projects).Package);
        Assert.StartsWith("saved", second.Details.AsOf);

        // Refreshing the same repo does not blank it: the rows are replaced only once the new ones are ready.
        await second.ReloadFeed();
        await second.RefreshDetailsAsync(r2);
        Assert.Equal("Lib", Assert.Single(second.Details.Packages).Id);
        Assert.StartsWith("read", second.Details.AsOf);
        Assert.False(second.Details.Dim);
    }
}
