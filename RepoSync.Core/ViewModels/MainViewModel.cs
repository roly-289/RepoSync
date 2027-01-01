using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using BranchKit;
using NuGet.Versioning;
using NuGetCollector;

namespace RepoSync;

/// <summary>
/// Everything the main window shows and does, with no WPF in it: the settings, the repo list, the commands behind the
/// buttons and menus, and the operations (load, check, update, pack, publish, open). The window binds to it and supplies
/// <see cref="IViewServices"/> for dialogs, the clipboard and animations, so it can be tested with a fake.
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    readonly IViewServices _ui;
    readonly Action<Settings> _save;
    readonly string _version;

    public ObservableCollection<RepoItem> Repos { get; } = new();

    // ---- Settings ------------------------------------------------------------------------------------------

    string _profile = "", _token = "", _folder = "", _feedFolder = "", _theme = "Dark";
    bool _includeNew, _showGraph = true, _graphBottom, _dryRun, _autoTag, _localSuffix, _rowButtons = true, _feedEnabled = true; string _paneMode = "Graph";

    public string Profile { get => _profile; set => Set(ref _profile, value); }
    /// <summary>Read token: lists repos.</summary>
    public string Token { get => _token; set => Set(ref _token, value); }
    /// <summary>Optional separate token with write:packages, used only by Publish.</summary>
    public string Folder { get => _folder; set => Set(ref _folder, value); }
    public string FeedFolder { get => _feedFolder; set => Set(ref _feedFolder, value); }
    public string Theme { get => _theme; set { if (Set(ref _theme, AppThemeName(value))) Save(); } }
    public bool IncludeNew { get => _includeNew; set { if (Set(ref _includeNew, value)) { Save(); ScanAll(); } } }
    public bool ShowGraph { get => _showGraph; set { if (Set(ref _showGraph, value)) Save(); } }
    /// <summary>After an update or a merge, tag any commit where the project version changed (see <see cref="GitRelease.AutoTag"/>).</summary>
    public bool AutoTag { get => _autoTag; set { if (Set(ref _autoTag, value)) Save(); } }
    /// <summary>Pack as local builds (x.y.z-local). Off: a -local label is dropped, so the package is the release x.y.z.</summary>
    string _updBranch = "Latest", _updLocal = "Stash", _updPull = "FastForward";
    /// <summary>Update, for repos without a contract file: "Latest" (newest commit by date), "Unmerged" (newest branch not merged into the trunk), "Current" or "Trunk". A contract file decides for its own repo.</summary>
    public string UpdateBranchMode { get => _updBranch; set { if (Set(ref _updBranch, value)) { WorkflowContract.DefaultFollow = FollowOf(value); Save(); } } }
    static string FollowOf(string mode) => mode switch { "Unmerged" => "latest-feature", "Current" => "current", "Trunk" => "trunk", _ => "latest" };
    /// <summary>Update, with uncommitted changes: "Stash" (set aside and put back), "Skip" (leave the repo alone) or "Try" (just attempt it).</summary>
    public string UpdateLocalMode { get => _updLocal; set { if (Set(ref _updLocal, value)) Save(); } }
    /// <summary>Update, bringing in new commits: "FastForward", "Rebase" or "Merge".</summary>
    public string UpdatePullMode { get => _updPull; set { if (Set(ref _updPull, value)) Save(); } }
    string _updClash = "Keep";
    /// <summary>When stashed changes clash with the new work: "Keep" them in the stash, or "Apply" them and leave the conflicts to resolve.</summary>
    public string UpdateClashMode { get => _updClash; set { if (Set(ref _updClash, value)) Save(); } }
    UpdateOptions UpdateSettings => new(Enum.Parse<UpdateBranch>(_updBranch), Enum.Parse<UpdateLocal>(_updLocal), Enum.Parse<UpdatePull>(_updPull)) { KeepConflicts = _updClash == "Apply" };

    // "Remember this choice": turns what the user picked in the Update dialog into the matching setting.
    void RememberChoice(SyncProblem problem, int pick)
    {
        switch (problem, pick)
        {
            case (SyncProblem.LocalChanges, 0): UpdateLocalMode = "Stash"; UpdateClashMode = "Keep"; break;
            case (SyncProblem.LocalChanges, 1): UpdateLocalMode = "Stash"; UpdateClashMode = "Apply"; break;
            case (SyncProblem.LocalChanges, 2): UpdateLocalMode = "Skip"; break;
            case (SyncProblem.StashClash, 0): UpdateClashMode = "Keep"; break;
            case (SyncProblem.StashClash, 1): UpdateClashMode = "Apply"; break;
            case (SyncProblem.Diverged, 0): UpdatePullMode = "Rebase"; break;
            case (SyncProblem.Diverged, 1): UpdatePullMode = "Merge"; break;
            case (SyncProblem.Diverged, 2): UpdatePullMode = "FastForward"; break;
        }
        Log("Update", $"setting changed from the dialog: local changes {UpdateLocalMode}, on clash {UpdateClashMode}, new commits {UpdatePullMode}");
    }

    public bool LocalSuffix { get => _localSuffix; set { if (Set(ref _localSuffix, value)) { Save(); ScanAll(); } } }
    /// <summary>Show the Update / Pack / Open / Publish buttons on every row (the Details pane has them too).</summary>
    /// <summary>Where Publish brings packages up to date (the feed folder is always one): GitHub Packages and any number of folders.</summary>
    public ObservableCollection<PublishTarget> Targets { get; } = new();
    bool PublishToGitHub => Targets.Any(t => t.IsGitHub && t.Enabled);
    static string Norm(string v) => NuGetVersion.TryParse(v, out var x) ? x.ToNormalizedString() : v;

    // Remembers that this version of a package went to a target ("feed", "GitHub" or a folder): the newest per package and target.
    // (commit: the commit it was packed from, if known; otherwise one remembered for the same version.)
    static void Note(RepoItem r, string id, string version, string target, string commit = "")
    {
        var v = Norm(version);
        if (commit == "") commit = r.History.FirstOrDefault(h => string.Equals(h.Package, id, StringComparison.OrdinalIgnoreCase) && h.Version == v && h.Commit != "")?.Commit ?? "";
        r.History.RemoveAll(h => string.Equals(h.Package, id, StringComparison.OrdinalIgnoreCase) && h.Target == target);
        r.History.Add(new PublishRecord(id, v, target, DateTime.Now, commit));
        if (r.History.Count > 300) r.History.RemoveRange(0, r.History.Count - 300);
    }

    static bool Sent(RepoItem r, string id, string version, string target) =>
        r.History.Any(h => string.Equals(h.Package, id, StringComparison.OrdinalIgnoreCase) && h.Target == target && h.Version == Norm(version));

    IEnumerable<string> ExtraFolderList() =>
        Targets.Where(t => t.IsFolder && t.Enabled && t.Path.Trim() != "").Select(t => t.Path.Trim()).Distinct(StringComparer.OrdinalIgnoreCase);

    void LoadTargets(Settings st)
    {
        var list = st.Targets.ToList();
        if (list.Count == 0) // settings from before targets: GitHub on/off, and folders in one ";"-separated string
        {
            list.Add(new PublishTarget { Kind = PublishTarget.GitHub, Enabled = st.PublishToGitHub });
            list.AddRange(st.ExtraFolders.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(f => new PublishTarget { Kind = PublishTarget.Folder, Path = f }));
        }
        if (!list.Any(t => t.IsGitHub)) list.Insert(0, new PublishTarget { Kind = PublishTarget.GitHub, Enabled = false });
        foreach (var t in list) { t.PropertyChanged += (_, _) => Save(); Targets.Add(t); }
        Targets.CollectionChanged += (_, e) =>
        {
            if (e.NewItems != null) foreach (PublishTarget t in e.NewItems) t.PropertyChanged += (_, _) => Save();
            Save();
        };
    }

    /// <summary>Whether Publish keeps packages in the NuGet feed folder. Off: it stages them in a temporary folder instead, and the
    /// feed folder is only read to see which versions are new.</summary>
    public bool FeedEnabled { get => _feedEnabled; set { if (Set(ref _feedEnabled, value)) Save(); } }
    public bool RowButtons { get => _rowButtons; set { if (Set(ref _rowButtons, value)) Save(); } }
    public bool GraphBottom { get => _graphBottom; set { if (Set(ref _graphBottom, value)) Save(); } }
    /// <summary>When set, Update only checks and Pack / Publish only say what they would do.</summary>
    public bool DryRun { get => _dryRun; set => Set(ref _dryRun, value); }

    static string AppThemeName(string? t) => t is "System" or "Light" ? t : "Dark";

    // ---- Shown state ---------------------------------------------------------------------------------------

    string _title, _checkText = "", _savedText = "", _graphInfo = "Select a repo to see its branches";
    bool _busy, _loading;
    BranchTree? _graphTree;
    RepoItem? _selected;

    public string Title { get => _title; private set => Set(ref _title, value); }
    public string CheckText { get => _checkText; private set => Set(ref _checkText, value); }
    public string SavedText { get => _savedText; private set => Set(ref _savedText, value); }
    public string GraphInfo { get => _graphInfo; private set => Set(ref _graphInfo, value); }
    public BranchTree? GraphTree { get => _graphTree; private set => Set(ref _graphTree, value); }

    // Updates and checks run per repo and may overlap (one claim per repo); pack, publish, merge, tag and the like take the whole
    // app (_exclusive) and neither start while updates run nor allow updates to start.
    readonly HashSet<RepoItem> _active = [];
    int _updates;

    /// <summary>True while anything runs; the commands that start an exclusive operation are disabled.</summary>
    public bool Busy
    {
        get => _busy || _updates > 0;
        private set { _busy = value; Raise(nameof(Busy)); RaiseAllCanExecute(); }
    }

    // Claims the repos not already being updated or checked; the caller must call Release with the result.
    List<RepoItem> Claim(List<RepoItem> list)
    {
        if (_busy) return [];
        var mine = list.Where(r => _active.Add(r)).ToList();
        if (mine.Count > 0) { _updates++; Raise(nameof(Busy)); RaiseAllCanExecute(); }
        return mine;
    }

    void Release(List<RepoItem> mine)
    {
        foreach (var r in mine) _active.Remove(r);
        _updates--;
        Raise(nameof(Busy));
        RaiseAllCanExecute();
    }

    bool CanStartUpdate(object? p) => !_busy && !(p is RepoItem r && _active.Contains(r));
    public bool Loading { get => _loading; private set { if (Set(ref _loading, value)) RaiseAllCanExecute(); } }

    /// <summary>The row whose commit graph is shown. Set by the view when the selection changes.</summary>
    public RepoItem? SelectedRepo
    {
        get => _selected;
        set { if (Set(ref _selected, value)) { _graphMax = 300; Raise(nameof(GraphMax)); _ = ShowGraphAsync(value); if (DetailsActive) _ = RefreshDetailsAsync(value); } }
    }

    /// <summary>What the Details pane shows for <see cref="SelectedRepo"/>.</summary>
    public RepoDetails Details { get; } = new();

    /// <summary>What the side pane shows: "Graph", "Details" or "Both".</summary>
    public string PaneMode
    {
        get => _paneMode;
        set { if (value is "Graph" or "Details" or "Both" && Set(ref _paneMode, value)) { DetailsActive = value != "Graph"; Save(); } }
    }

    bool _detailsActive;
    /// <summary>True while the Details tab is showing (set by the view): the repo is only analysed when someone is looking.</summary>
    public bool DetailsActive { get => _detailsActive; set { if (Set(ref _detailsActive, value) && value) _ = RefreshDetailsAsync(SelectedRepo); } }

    /// <summary>All selected rows (what the right-click menu acts on). Set by the view.</summary>
    public IReadOnlyList<RepoItem> SelectedRows { get; set; } = [];

    // ---- Commands ------------------------------------------------------------------------------------------

    public ICommand LoadCommand { get; }
    public ICommand BrowseFolderCommand { get; }
    public ICommand BrowseFeedCommand { get; }
    public ICommand SelectAllCommand { get; }
    public ICommand SelectNoneCommand { get; }
    public ICommand CheckCommand { get; }
    public ICommand UpdateCommand { get; }
    public ICommand UpdateRowCommand { get; }
    public ICommand PublishRowCommand { get; }
    public ICommand OpenRowCommand { get; }
    public ICommand CheckSelectedCommand { get; }
    public ICommand RescanSelectedCommand { get; }
    public ICommand CopyDetailsCommand { get; }
    public ICommand MergeSelectedCommand { get; }
    public ICommand TagSelectedCommand { get; }
    public ICommand AutoTagSelectedCommand { get; }
    public ICommand RefreshDetailsCommand { get; }
    public ICommand MergeBranchCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand OpenLogCommand { get; }
    public ICommand AddFolderTargetCommand { get; }
    public ICommand BrowseTargetCommand { get; }
    public ICommand RemoveTargetCommand { get; }
    public ICommand RebuildProjectCommand { get; }
    public ICommand BumpCommand { get; }
    public ICommand CreateContractCommand { get; }
    public ICommand RestartProjectCommand { get; }
    public ICommand UpgradeProjectCommand { get; }

    readonly List<Action> _canExecuteRaisers = [];

    void RaiseAllCanExecute() { foreach (var raise in _canExecuteRaisers) raise(); }

    AsyncRelayCommand Async(Func<object?, Task> run, Func<object?, bool>? can = null)
    {
        var c = new AsyncRelayCommand(run, can, ex => _ui.ShowMessage(ex.Message));
        _canExecuteRaisers.Add(c.RaiseCanExecuteChanged);
        return c;
    }

    RelayCommand Sync(Action<object?> run, Func<object?, bool>? can = null)
    {
        var c = new RelayCommand(run, can);
        _canExecuteRaisers.Add(c.RaiseCanExecuteChanged);
        return c;
    }

    // ---- Construction --------------------------------------------------------------------------------------

    /// <param name="settings">What to start from (default: the saved settings).</param>
    /// <param name="save">How settings are saved (default: to %APPDATA%\RepoSync\settings.json).</param>
    public MainViewModel(IViewServices ui, string version, Settings? settings = null, Action<Settings>? save = null, ActivityLog? log = null, DetailsCache? details = null, ContractStore? contracts = null)
    {
        _log = log;
        _details = details;
        WorkflowContract.Store = contracts;
        _ui = ui;
        _version = version;
        _title = $"Repo Sync v{version}";
        _save = save ?? (s => s.Save());
        var st = settings ?? Settings.Load();

        _profile = st.Profile;
        _token = st.Token;
        _folder = st.LocalFolder != "" ? st.LocalFolder
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "source", "repos");
        _feedFolder = st.NuGetFeed;
        WindowBounds = st.WindowBounds; LastRepo = st.LastRepo;
        _theme = AppThemeName(st.Theme);
        _includeNew = st.IncludeNewLibraries;
        _showGraph = st.ShowGraph;
        _autoTag = st.AutoTag;
        _localSuffix = st.LocalSuffix;
        _updBranch = Enum.TryParse<UpdateBranch>(st.UpdateBranch, out var ub) ? ub.ToString() : "Latest";
        WorkflowContract.DefaultFollow = FollowOf(_updBranch);
        _updLocal = Enum.TryParse<UpdateLocal>(st.UpdateLocal, out var ul) ? ul.ToString() : "Stash";
        _updPull = Enum.TryParse<UpdatePull>(st.UpdatePull, out var up) ? up.ToString() : "FastForward";
        _updClash = st.UpdateClash == "Apply" ? "Apply" : "Keep";
        _rowButtons = st.RowButtons;
        _feedEnabled = st.FeedEnabled;
        LoadTargets(st);
        _paneMode = st.PaneMode is "Details" or "Both" ? st.PaneMode : "Graph";
        _detailsActive = _paneMode != "Graph";
        _graphBottom = st.GraphBottomWhenVertical;
        _scanRoot = _folder;
        ShowSaved(st.LastSaved);

        Repos.CollectionChanged += (_, e) =>
        {
            if (e.NewItems == null) return;
            foreach (RepoItem i in e.NewItems)
            {
                if (_feed != null) _ = ScanRepo(i); // a repo added after startup
                else _ = RefreshSolutions(i);
                i.PropertyChanged += (_, a) => { if (a.PropertyName == nameof(RepoItem.IsSelected)) Save(); };
            }
        };
        foreach (var r in st.Repos)
        {
            if (r.Status == "Working…") r.Status = "Interrupted";
            Repos.Add(r);
        }

        LoadCommand = Async(_ => LoadReposAsync(), _ => !Loading);
        MoreGraphCommand = Sync(_ => { GraphMax += 300; _ = ShowGraphAsync(SelectedRepo); });
        BrowseFolderCommand = Sync(_ => BrowseFolder());
        BrowseFeedCommand = Sync(_ => BrowseFeed());
        SelectAllCommand = Sync(_ => { foreach (var r in Repos) r.IsSelected = true; });
        SelectNoneCommand = Sync(_ => { foreach (var r in Repos) r.IsSelected = false; });
        CheckCommand = Async(_ => CheckRepos(Repos.ToList()), CanStartUpdate);
        UpdateCommand = Async(_ => UpdateOrCheck(Repos.Where(r => r.IsSelected).ToList()), CanStartUpdate);
        UpdateRowCommand = Async(p => p is RepoItem r ? UpdateOrCheck([r]) : Task.CompletedTask, CanStartUpdate);
        PublishRowCommand = Async(p => p is RepoItem r ? PublishRepo(r) : Task.CompletedTask, _ => !Busy);
        OpenRowCommand = Sync(p => { if (p is RepoItem r && r.DefaultSolution() is { } path) OpenSolution(path, r); });
        CheckSelectedCommand = Async(_ => CheckRepos(SelectedRows.ToList()), CanStartUpdate);
        RescanSelectedCommand = Sync(_ => { foreach (var r in SelectedRows) _ = ScanRepo(r); });
        MergeSelectedCommand = Async(_ => SelectedRows.Count == 1 ? MergeRepo(SelectedRows[0]) : Task.CompletedTask, _ => !Busy);
        TagSelectedCommand = Async(_ => SelectedRows.Count == 1 ? TagRepo(SelectedRows[0]) : Task.CompletedTask, _ => !Busy);
        MergeBranchCommand = Async(p => p is BranchRow b && SelectedRepo is { } repo ? MergeRepo(repo, b.Name) : Task.CompletedTask, _ => !Busy);
        CancelCommand = Sync(_ => { foreach (var c in _cancellable.ToList()) c.Cancel(); }, _ => CanCancel);
        OpenLogCommand = Sync(_ => { if (_log != null && File.Exists(_log.Path)) _ui.OpenPath(_log.Path); else _ui.ShowMessage("Nothing has been logged yet."); });
        AddFolderTargetCommand = Sync(_ => { if (_ui.PickFolder(null) is { } d) Targets.Add(new PublishTarget { Kind = PublishTarget.Folder, Path = d }); });
        BrowseTargetCommand = Sync(p => { if (p is PublishTarget { IsFolder: true } t && _ui.PickFolder(t.Path) is { } d) t.Path = d; });
        RemoveTargetCommand = Sync(p => { if (p is PublishTarget { IsFolder: true } t) Targets.Remove(t); });
        CreateContractCommand = Sync(_ =>
        {
            var lines = new List<string>();
            foreach (var r in SelectedRows)
            {
                var dir = RepoFolder(r);
                if (!Directory.Exists(Path.Combine(dir, ".git"))) { lines.Add($"{r.Name}: not cloned"); continue; }
                var written = WorkflowContract.Create(dir);
                Log(r.Name, "workflow contract: " + (written.Count == 0 ? "already there" : string.Join(", ", written)));
                lines.Add($"{r.Name}: " + (written.Count == 0 ? "already has a contract" : "wrote " + string.Join(", ", written) + " (commit them)"));
            }
            if (lines.Count > 0) _ui.ShowMessage(string.Join("\n", lines), "Workflow contract");
            if (SelectedRepo is { } shown) RefreshDetailsIfShown(shown);
        });
        BumpCommand = Sync(p =>
        {
            if (p is not PackageRow row || SelectedRepo is not { } repo || row.Project == "") return;
            var dir = RepoFolder(repo);
            string result;
            try { result = VersionBump.Bump(Path.Combine(dir, row.Project), dir); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { result = "Could not change it: " + ex.Message; }
            Log(repo.Name, $"bump {row.Id}: {result}");
            _ui.ShowMessage(result, "Bump version");
            RefreshDetailsIfShown(repo);
        });
        RebuildProjectCommand = Async(p => p is ProjectRow row ? RebuildProject(row) : Task.CompletedTask);
        RestartProjectCommand = Async(p => p is ProjectRow row ? UpgradeProject(row, pull: false, build: false, startAlways: true) : Task.CompletedTask);
        UpgradeProjectCommand = Async(p => p is ProjectRow row ? UpgradeProject(row, pull: true, build: true, startAlways: false) : Task.CompletedTask);
        RefreshDetailsCommand = Async(_ => RefreshDetailsAsync(SelectedRepo));
        AutoTagSelectedCommand = Async(_ => AutoTagRows(SelectedRows.ToList()), _ => !Busy);
        CopyDetailsCommand = Sync(_ =>
        {
            var text = string.Join("\n\n", SelectedRows.Select(r => $"{r.Name}\n{r.Detail}"));
            if (text != "") _ui.CopyText(text);
        });
    }

    /// <summary>Called when the window has loaded: reads the NuGet feed and scans the repos.</summary>
    public Task StartAsync() => ReloadFeed();

    /// <summary>Called when the window closes.</summary>
    /// <summary>Set by the view on closing and read at the next start (see Settings).</summary>
    public string WindowBounds { get; set; } = "";
    public string LastRepo { get; set; } = "";

    public void Shutdown() => Save();

    // ---- Settings ------------------------------------------------------------------------------------------

    void ShowSaved(DateTime? t) => SavedText = t == null ? "Not saved yet" : $"Last saved: {t:dd MMM yyyy HH:mm:ss}";

    /// <summary>The profile name; accepts a full profile URL.</summary>
    public string ProfileName()
    {
        var u = Profile.Trim().TrimEnd('/');
        return u[(u.LastIndexOf('/') + 1)..];
    }

    public void Save()
    {
        try
        {
            var st = new Settings
            {
                Profile = Profile.Trim(), LocalFolder = Folder.Trim(), NuGetFeed = FeedFolder.Trim(), Theme = Theme,
                IncludeNewLibraries = IncludeNew, ShowGraph = ShowGraph, AutoTag = AutoTag, LocalSuffix = LocalSuffix, UpdateBranch = _updBranch, UpdateLocal = _updLocal, UpdatePull = _updPull, UpdateClash = _updClash, RowButtons = RowButtons, FeedEnabled = FeedEnabled, Targets = Targets.Select(t => new PublishTarget { Kind = t.Kind, Path = t.Path.Trim(), Enabled = t.Enabled }).ToList(), PublishToGitHub = PublishToGitHub, ExtraFolders = "", PaneMode = PaneMode, GraphBottomWhenVertical = GraphBottom,
                Token = Token, Repos = Repos.ToList(), WindowBounds = WindowBounds, LastRepo = LastRepo,
            };
            _save(st);
            ShowSaved(st.LastSaved ?? DateTime.Now);
        }
        catch { /* non-fatal */ }
    }

    void BrowseFolder()
    {
        if (_ui.PickFolder(Folder) is { } d) { Folder = d; FolderCommitted(); }
    }

    void BrowseFeed()
    {
        if (_ui.PickFolder(FeedFolder) is { } d) { FeedFolder = d; _ = ReloadFeed(); }
    }

    /// <summary>The local folder box lost focus: the Pack and Open buttons depend on where the repos are.</summary>
    public void FolderCommitted() => RescanIfFolderChanged();

    /// <summary>The feed box lost focus.</summary>
    public void FeedCommitted()
    {
        if (FeedFolder.Trim() != _feedPath) _ = ReloadFeed();
    }

    // ---- Loading the repo list -----------------------------------------------------------------------------

    async Task LoadReposAsync()
    {
        var user = ProfileName();
        var token = Token;
        if (user == "" && token == "") { _ui.ShowMessage("Enter a profile name or token."); return; }
        Save();
        Loading = true;
        try
        {
            var fetched = await GitHubClient.ListReposAsync(user, token);
            MergeRepos(fetched);

            var who = token == "" ? "no token" : await GitHubClient.DescribeTokenAsync(token);
            Title = $"Repo Sync v{_version} - {Repos.Count} repos ({Repos.Count(r => r.Private)} private), {who}";
            if (fetched.Count == 0)
                _ui.ShowMessage(token != ""
                    ? "GitHub returned no repos for this token. For a fine-grained token, set Repository access to 'All repositories' (or select repos) and the right Resource owner."
                    : $"No public repos found for '{user}'. Private repos need a token.");
        }
        catch (Exception ex) { _ui.ShowMessage(ex.Message, "Load failed"); }
        finally
        {
            Loading = false;
            Save();
        }
    }

    /// <summary>
    /// Merges into the existing list so nothing already known (branch, commit, status, dates…) is lost. Only repos GitHub
    /// no longer returns are removed; nothing changes at all if GitHub returned nothing.
    /// </summary>
    public void MergeRepos(List<GitHubRepo> fetched)
    {
        if (fetched.Count == 0) return;
        var names = fetched.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in Repos.Where(r => !names.Contains(r.Name)).ToList()) Repos.Remove(gone);
        for (int i = 0; i < fetched.Count; i++)
        {
            var f = fetched[i];
            var idx = Repos.ToList().FindIndex(r => string.Equals(r.Name, f.Name, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) { Repos.Insert(Math.Min(i, Repos.Count), new RepoItem { Name = f.Name, CloneUrl = f.CloneUrl, Private = f.Private }); continue; }
            Repos[idx].CloneUrl = f.CloneUrl;
            Repos[idx].Private = f.Private;
            if (idx != i) Repos.Move(idx, i); // keep GitHub's order
        }
    }

    // ---- Check and update ----------------------------------------------------------------------------------

    // A dry run never changes anything: "update" just checks the remote.
    Task UpdateOrCheck(List<RepoItem> list) => DryRun ? CheckRepos(list) : UpdateRepos(list);

    public async Task CheckRepos(List<RepoItem> list)
    {
        var root = Folder.Trim();
        if (list.Count == 0 || root == "") return;
        list = Claim(list);
        if (list.Count == 0) return;
        try
        {
            GitService.User = ProfileName();
            foreach (var r in list) r.RemoteState = "Checking…";
            var gate = new SemaphoreSlim(4); // a few fetches at a time
            await Task.WhenAll(list.Select(async r =>
            {
                await gate.WaitAsync();
                try { r.RemoteState = await Task.Run(() => GitService.CheckRemote(root, r)); }
                catch (Exception ex) { r.RemoteState = "Error: " + ex.Message; }
                finally { gate.Release(); }
            }));
            var behind = Repos.Count(r => r.RemoteState.Contains("ehind") || r.RemoteState.Contains("newer branch"));
            CheckText = $"{behind} of {Repos.Count} need updating (checked {DateTime.Now:HH:mm:ss})";
        }
        finally
        {
            Release(list);
            Save();
        }
    }

    public async Task UpdateRepos(List<RepoItem> sel)
    {
        var root = Folder.Trim();
        if (sel.Count == 0 || root == "") return;
        sel = Claim(sel);
        if (sel.Count == 0) return;
        GitService.User = ProfileName();
        try
        {
            Directory.CreateDirectory(root);
            foreach (var r in sel)
            {
                var (oldBranch, oldCommit) = (r.Branch, r.LastCommit);
                r.Hold = true; // keep showing the old text until we animate the swap
                r.Outcome = "";
                r.Status = "Working…";
                var opts = UpdateSettings;
                try
                {
                    var res = await Task.Run(() => GitService.SyncDetailed(root, r, opts));
                    // When Update can't finish by itself, the user chooses what to do (until it is settled or they leave it).
                    while (res.Problem != SyncProblem.None)
                    {
                        var choices = GitService.Choices(res.Problem);
                        var pick = _ui.Choose(r.Name + ": Update needs a decision", res.Status + "\n\nWhat should Update do?", choices, out var remember);
                        if (remember && pick >= 0) { RememberChoice(res.Problem, pick); opts = UpdateSettings; }
                        if (pick < 0 || pick >= choices.Length - 1 && res.Problem != SyncProblem.StashClash) break;
                        if (res.Problem == SyncProblem.StashClash && pick == 0) break;
                        var (problem, p) = (res.Problem, pick);
                        res = await Task.Run(() => GitService.Resolve(root, r, problem, p, opts));
                    }
                    r.Status = res.Status;
                }
                catch (Exception ex) { r.Status = "Error: " + ex.Message; }
                if (r.Status.StartsWith("OK")) r.LastUpdated = DateTime.Now; // only successful syncs
                try { r.RemoteState = await Task.Run(() => GitService.CheckRemote(root, r)); } // refresh Remote column
                catch (Exception ex) { r.RemoteState = "Error: " + ex.Message; }
                var branchChanged = oldBranch != "" && r.Branch != oldBranch;
                var commitChanged = oldCommit != "" && r.LastCommit != oldCommit;
                try
                {
                    await Task.WhenAll(
                        branchChanged ? _ui.TypeSwap(oldBranch, r.Branch, v => r.BranchShown = v) : Task.CompletedTask,
                        commitChanged ? _ui.TypeSwap(oldCommit, r.LastCommit, v => r.CommitShown = v) : Task.CompletedTask);
                }
                finally { r.Hold = false; r.BranchShown = r.Branch; r.CommitShown = r.LastCommit; }

                if (r.Status == "OK" && oldCommit != "") // we know what it was before, so we can say what happened
                {
                    var changed = branchChanged || commitChanged;
                    r.Status = changed ? "OK — updated" : "OK — no changes";
                    r.Outcome = changed ? "updated" : "unchanged";
                    _ui.FlashOutcome(r, changed);
                }
                if (AutoTag && r.Status.StartsWith("OK")) await AutoTagOne(r, root, dry: false);
                Log(r.Name, "update: " + r.Status);
            }
        }
        finally
        {
            Release(sel);
            Save();
        }
        _ = ShowGraphAsync(SelectedRepo);
        foreach (var r in sel) { _ = ScanRepo(r); RefreshDetailsIfShown(r); } // the checked-out code changed
    }

    // ---- Commit graph --------------------------------------------------------------------------------------

    int _graphSeq;
    int _graphMax = 300;
    /// <summary>Commits the graph reads (newest first). "More" adds another 300.</summary>
    public int GraphMax { get => _graphMax; private set { if (Set(ref _graphMax, value)) Raise(nameof(GraphMax)); } }
    public ICommand? MoreGraphCommand { get; private set; }

    async Task ShowGraphAsync(RepoItem? r)
    {
        var seq = ++_graphSeq;
        if (r == null) return;
        var dir = Path.Combine(Folder.Trim(), r.Name);
        if (!Directory.Exists(Path.Combine(dir, ".git")))
        {
            GraphTree = null;
            GraphInfo = $"{r.Name}: not cloned yet";
            return;
        }
        GraphInfo = $"{r.Name}: loading…";
        var markers = r.History.Where(h => h.Commit != "").GroupBy(h => (h.Commit, h.Package, h.Version))
            .Select(g => (g.Key.Commit, $"{g.Key.Package} {g.Key.Version} → {string.Join(", ", g.Select(h => h.Target))}")).ToList();
        var max = _graphMax;
        var (tree, info) = await Task.Run(() => CommitGraph.Build(dir, markers, max));
        if (seq != _graphSeq) return; // selection changed meanwhile
        GraphTree = tree;
        GraphInfo = $"{r.Name}: {info}";
    }

    /// <summary>Checks out a branch or tag shown as a badge in the graph ("local:x", "remote:x" or "tag:x"); a tag leaves HEAD detached.</summary>
    public async Task CheckoutRefAsync(RepoItem r, string badgeTag)
    {
        var colon = badgeTag.IndexOf(':');
        var name = badgeTag[(colon + 1)..];
        if (colon < 0 || !GitRelease.IsSafeName(name)) return;
        var mine = Claim([r]);
        if (mine.Count == 0) return;
        try
        {
            var dir = RepoFolder(r);
            var (code, output) = await Task.Run(() => GitService.Run(dir, $"checkout {name}"));
            if (code != 0) { r.Status = "Checkout failed: " + output.Trim().Split('\n')[0]; return; }
            var branch = (await Task.Run(() => GitService.Run(dir, "rev-parse --abbrev-ref HEAD"))).output.Trim();
            r.Branch = branch == "HEAD" ? "(detached) " + name : branch;
            r.Status = "OK — checked out " + name;
            Log(r.Name, "checkout " + name);
            Save();
        }
        finally { Release(mine); _ = ShowGraphAsync(r); _ = ScanRepo(r); RefreshDetailsIfShown(r); }
    }

    // ---- Log and cancel ---------------------------------------------------------------------------------------

    readonly ActivityLog? _log;
    readonly DetailsCache? _details;
    readonly List<CancellationTokenSource> _cancellable = [];

    void Log(string source, string text) => _log?.Write(source, text);

    /// <summary>True while a publish, pack or rebuild runs that Cancel can stop.</summary>
    public bool CanCancel => _cancellable.Count > 0;

    CancellationTokenSource BeginCancellable()
    {
        var cts = new CancellationTokenSource();
        _cancellable.Add(cts);
        Raise(nameof(CanCancel));
        RaiseAllCanExecute();
        return cts;
    }

    void EndCancellable(CancellationTokenSource cts)
    {
        _cancellable.Remove(cts);
        cts.Dispose();
        Raise(nameof(CanCancel));
        RaiseAllCanExecute();
    }

    // ---- Details: what is known about the selected repo ---------------------------------------------------------

    int _detailsSeq;

    // Publish history as lines, newest first: "22 Dec 14:03  Lib 1.2.0 → GitHub, feed".
    static void FillPublished(RepoDetails d, RepoItem r) => Replace(d.Published,
        r.History.GroupBy(h => (h.Package, h.Version, h.When.Date, Minute: h.When.ToString("HH:mm")))
            .OrderByDescending(g => g.Max(h => h.When)).Take(12)
            .Select(g => $"{g.Key.Item3:d MMM} {g.Key.Minute}  {g.Key.Package} {g.Key.Version} → {string.Join(", ", g.Select(h => h.Target).Distinct())}").ToList());

    void RefreshDetailsIfShown(RepoItem r)
    {
        if (DetailsActive && ReferenceEquals(r, SelectedRepo)) _ = RefreshDetailsAsync(r);
    }

    /// <summary>Reads the repo (its projects and bin packages), the NuGet feed and GitHub Packages, and fills <see cref="Details"/>.</summary>
    public async Task RefreshDetailsAsync(RepoItem? r)
    {
        var seq = ++_detailsSeq;
        var d = Details;
        if (r == null)
        {
            d.Clear(); d.ShownRepo = ""; d.AsOf = ""; d.Header = "Select a repo"; d.Summary = ""; d.SummaryTip = ""; d.Busy = false; d.Dim = false;
            return;
        }

        var dir = RepoFolder(r);
        d.Header = r.Name;
        FillPublished(d, r);
        d.Summary = $"{(r.Branch == "" ? "—" : r.Branch)} · {(r.RemoteState == "" ? "not checked" : r.RemoteState)} · {(r.LastUpdatedText == "" ? "never updated" : "updated " + r.LastUpdatedText)} · {(r.Private ? "private" : "public")}"
                    + (r.LastCommit == "" ? "" : "\n" + r.LastCommit);
        d.SummaryTip = string.Join("\n", new[]
        {
            $"Folder: {dir}",
            $"Solutions: {(r.Solutions.Count == 0 ? "none found" : string.Join(", ", r.Solutions.Select(Path.GetFileName)))}",
            r.LastPublished is { } lp ? $"Last publish: {lp:ddd HH:mm} — {r.PublishNote}" : "Last publish: never from here",
        });
        ShowCachedDetails(r); // another repo: what was last known about it, at once (also from the previous run), not a blank pane

        if (!Directory.Exists(Path.Combine(dir, ".git")))
        {
            d.Clear(); d.AsOf = ""; d.Notes.Add("Not cloned yet: Update clones it."); d.Busy = false; d.Dim = false;
            return;
        }

        d.Busy = true;
        d.Dim = d.Packages.Count + d.Projects.Count + d.Branches.Count > 0; // only fade something that is actually shown
        var notes = new List<string>();
        try
        {
            try
            {
                var branches = await Task.Run(() => GitRelease.Branches(dir));
                if (seq != _detailsSeq) return;
                Replace(d.Branches, branches.Select(b => new BranchRow(b)));
            }
            catch (Exception ex) { notes.Add("Could not read the branches: " + ex.Message); }
            if (_feed == null || _feedPath == "")
            {
                notes.Add("Set the NuGet feed folder to see the packages.");
                Replace(d.Notes, notes);
                return;
            }

            var feed = _feed; var feedPath = _feedPath; var includeNew = IncludeNew; var local = LocalSuffix;
            var analysis = await Task.Run(() => PackageCollector.AnalyseRepoAsync(dir, feedPath, feed, includeNew, local));
            if (seq != _detailsSeq) return; // another repo was selected meanwhile

            var projects = analysis.Projects
                .Select(p => new ProjectRow(Path.GetRelativePath(dir, p.Path), p.Kind, p.Id, p.Version, p.PackVersion, p.Why, p.Path, r)).ToList();
            var wfNotes = await Task.Run(() =>
            {
                var (contract, origin) = WorkflowContract.Resolve(dir);
                var list = new List<string>
                {
                    origin == WorkflowContract.Origin.File
                        ? $"Workflow contract in the repo: trunk {contract.Trunk}, a branch per feature, Update follows {(contract.Follow == "trunk" ? "the trunk" : contract.Follow == "current" ? "the current branch" : contract.Follow == "latest" ? "the newest branch by date" : "the newest unmerged branch")}."
                        : $"Workflow contract kept by RepoSync (the repo has no file): trunk {contract.Trunk}; Update follows {(contract.Follow == "trunk" ? "the trunk" : contract.Follow == "current" ? "the current branch" : contract.Follow == "latest" ? "the newest branch by date" : "the newest unmerged branch")} (Settings, Update, Branch). Right-click the repo, Create workflow contract, to write it into the repo for everyone.",
                };
                list.AddRange(contract.Check(dir).Select(i => "⚠ " + i));
                return list;
            });
            notes.AddRange(wfNotes);
            notes.AddRange(analysis.Warnings.Select(w => w.Replace(dir + Path.DirectorySeparatorChar, "")));

            // One row per library package, plus any package built into bin that no library project explains.
            var rows = new List<PackageRow>();
            foreach (var p in analysis.Projects.Where(x => x.Kind == "Library"))
            {
                var built = analysis.BuiltPackages.Where(b => string.Equals(b.Id, p.Id, StringComparison.OrdinalIgnoreCase)).Select(b => b.Version).DefaultIfEmpty().Max();
                feed.TryGetValue(p.Id, out var inFeed);
                rows.Add(new PackageRow
                {
                    Id = p.Id, ProjectVersion = p.Version, PackVersion = NuGetVersion.TryParse(p.PackVersion, out var pv) ? pv : null,
                    Built = built?.ToNormalizedString() ?? "", FeedVersion = inFeed, Project = Path.GetRelativePath(dir, p.Path),
                    Source = await Task.Run(() => GitRelease.CodeVsVersion(dir, p.Path, p.Version,
                        r.History.Where(h => string.Equals(h.Package, p.Id, StringComparison.OrdinalIgnoreCase) && h.Version == Norm(p.Version) && h.Commit != "").Select(h => h.Commit).FirstOrDefault() ?? "", p.Id)),
                    History = HistoryText(r, p.Id),
                });
            }
            foreach (var b in analysis.BuiltPackages.GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
                         .Where(g => !rows.Any(x => string.Equals(x.Id, g.Key, StringComparison.OrdinalIgnoreCase))))
            {
                feed.TryGetValue(b.Key, out var inFeed);
                var top = b.Max(x => x.Version);
                rows.Add(new PackageRow { Id = b.Key, ProjectVersion = "—", PackVersion = top, Built = top.ToNormalizedString(), FeedVersion = inFeed });
                notes.Add($"{b.Key} {top.ToNormalizedString()} is built in a bin folder but no library project here produces it.");
            }
            if (rows.Count == 0) notes.Add("No library packages in this repo.");
            rows = rows.OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase).ToList();

            // What GitHub Packages said last time stays on the new rows until the new answer arrives.
            foreach (var row in rows)
                if (d.Packages.FirstOrDefault(o => string.Equals(o.Id, row.Id, StringComparison.OrdinalIgnoreCase)) is { GitHubDone: true } old)
                    row.SetGitHub(old.GitHubVersions, old.GitHubError);

            Replace(d.Projects, projects);
            Replace(d.Packages, rows);
            Replace(d.Notes, notes);
            d.Dim = false;

            // GitHub Packages last: it needs the network, so the rest is already on screen.
            var owner = ProfileName();
            var tokens = new[] { Token.Trim() };
            var gate = new SemaphoreSlim(4);
            await Task.WhenAll(rows.Select(async row =>
            {
                await gate.WaitAsync();
                try
                {
                    if (owner == "") { if (seq == _detailsSeq) row.SetGitHub(null, "no profile"); return; }
                    var (versions, error) = await GitHubClient.ListPackageVersionsAsync(owner, tokens, row.Id);
                    if (seq == _detailsSeq) row.SetGitHub(versions, error);
                }
                catch (Exception ex) { if (seq == _detailsSeq) row.SetGitHub(null, ex.Message); }
                finally { gate.Release(); }
            }));

            if (seq == _detailsSeq) { d.AsOf = "read " + DateTime.Now.ToString("HH:mm"); SaveDetails(r); }
        }
        catch (Exception ex) { if (seq == _detailsSeq) d.Notes.Add("Could not read the repo: " + ex.Message); }
        finally { if (seq == _detailsSeq) { d.Busy = false; d.Dim = false; } }
    }

    static void Replace<T>(ObservableCollection<T> list, IEnumerable<T> items)
    {
        var fresh = items.ToList();
        list.Clear();
        foreach (var i in fresh) list.Add(i);
    }

    string HistoryText(RepoItem r, string id) =>
        string.Join("; ", r.History.Where(h => string.Equals(h.Package, id, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(h => h.When).Select(h => $"{h.Target} {h.Version} ({h.When:ddd HH:mm})"));

    /// <summary>Shows the last known details of another repo straight away (from memory, or the saved cache); the same repo is left as it is.</summary>
    public void ShowCachedDetails(RepoItem r)
    {
        var d = Details;
        if (d.ShownRepo == r.Name) return;
        d.Clear();
        d.AsOf = "";
        d.ShownRepo = r.Name;
        if (_details?.Get(r.Name) is not { } snap) return;

        Replace(d.Branches, snap.Branches.Select(b => new BranchRow(b)));
        Replace(d.Projects, snap.Projects.Select(p => new ProjectRow(p.Project, p.Kind, p.Package, p.Version, p.PackAs, p.Why, p.FullPath, r)));
        Replace(d.Packages, snap.Packages.Select(p =>
        {
            var row = new PackageRow
            {
                Id = p.Id, ProjectVersion = p.ProjectVersion, PackVersion = NuGetVersion.TryParse(p.PackVersion, out var pv) ? pv : null,
                Built = p.Built, FeedVersion = NuGetVersion.TryParse(p.Feed, out var fv) ? fv : null, Project = p.Project, Source = p.Source,
                History = HistoryText(r, p.Id),
            };
            if (p.GitHubDone) row.SetGitHub(p.GitHubVersions.Select(v => NuGetVersion.TryParse(v, out var x) ? x : null).OfType<NuGetVersion>().ToList(), p.GitHubError);
            return row;
        }));
        Replace(d.Notes, snap.Notes);
        d.AsOf = "saved " + snap.When.ToString("ddd HH:mm");
    }

    void SaveDetails(RepoItem r)
    {
        if (_details == null) return;
        var d = Details;
        _details.Put(r.Name, new DetailsSnapshot
        {
            When = DateTime.Now,
            Branches = d.Branches.Select(b => b.Info).ToList(),
            Projects = d.Projects.Select(p => new ProjectSnap(p.Project, p.Kind, p.Package, p.Version, p.PackAs, p.Why, p.FullPath)).ToList(),
            Packages = d.Packages.Select(p => new PackageSnap
            {
                Id = p.Id, ProjectVersion = p.ProjectVersion, PackVersion = p.PackAs, Built = p.Built, Feed = p.FeedVersion?.ToNormalizedString() ?? "",
                Project = p.Project, Source = p.Source, GitHubDone = p.GitHubDone, GitHubError = p.GitHubError,
                GitHubVersions = p.GitHubVersions.Select(v => v.ToNormalizedString()).ToList(),
            }).ToList(),
            Notes = d.Notes.ToList(),
        });
    }

    /// <summary>Cleans and rebuilds one project of the selected repo (an app) in Release, showing the outcome on its row.</summary>
    public async Task RebuildProject(ProjectRow row)
    {
        if (row.Building || row.FullPath == "") return;
        row.Building = true;
        row.Result = "Building…";
        var cts = BeginCancellable();
        try
        {
            await Task.Run(() => PackageCollector.RebuildAsync(row.FullPath, null, cts.Token));
            row.Result = "Rebuilt " + DateTime.Now.ToString("HH:mm");
        }
        catch (OperationCanceledException) { row.Result = "Rebuild cancelled"; }
        catch (Exception ex) { row.Result = "Rebuild failed: " + ex.Message; }
        finally { EndCancellable(cts); row.Building = false; Log(row.Repo?.Name ?? row.Project, $"rebuild {row.Project}: {row.Result}"); }
    }

    /// <summary>
    /// Pull, stop, rebuild and start an app of the selected repo. Restart is just stop + start; Upgrade is pull + stop + rebuild + start
    /// (only restarting the app if it was running). RepoSync's own exe can't be replaced while it runs, so it builds elsewhere and a
    /// helper copies the build over it and relaunches after RepoSync quits.
    /// </summary>
    public async Task UpgradeProject(ProjectRow row, bool pull, bool build, bool startAlways)
    {
        if (row.Building || row.FullPath == "") return;
        if (pull && (_busy || (row.Repo != null && _active.Contains(row.Repo)))) { row.Result = "Wait: this repo is being updated or another operation is running"; return; } // UpdateRepos would silently skip the pull
        row.Building = true;
        var cts = BeginCancellable();
        try
        {
            row.Result = "Finding the app…";
            var exe = AppRunner.ExeOf(await Task.Run(() => PackageCollector.TargetPathAsync(row.FullPath)));
            var self = AppRunner.IsThisProcess(exe);
            if (self && !_ui.Confirm(pull ? "Upgrade RepoSync itself? It will pull, rebuild, then close and start again."
                                          : "Restart RepoSync? It will close and start again.", "RepoSync"))
            { row.Result = "Cancelled"; return; }

            if (pull && row.Repo is { } repo)
            {
                row.Result = "Pulling…";
                await UpdateRepos([repo]);
                if (repo.Status.StartsWith("Error")) { row.Result = "Stopped: " + repo.Status; return; }
            }

            if (self)
            {
                string? staging = build ? Path.Combine(Path.GetTempPath(), "RepoSync-upgrade-" + Guid.NewGuid().ToString("N")) : null;
                if (staging != null)
                {
                    row.Result = "Building…";
                    await Task.Run(() => PackageCollector.RebuildAsync(row.FullPath, staging, cts.Token));
                }
                Save();
                AppRunner.RelaunchAfterExit(Environment.ProcessId, exe, staging);
                _ui.Quit();
                return;
            }

            var running = AppRunner.Running(exe);
            var wasRunning = running.Count > 0;
            if (wasRunning)
            {
                row.Result = "Closing…";
                if (!await AppRunner.StopAsync(running, name => _ui.Confirm($"{name} did not close. Force it to quit? Unsaved work is lost.", "Stop app")))
                { row.Result = "Not changed: the app is still running"; return; }
            }
            if (build)
            {
                row.Result = "Building…";
                await Task.Run(() => PackageCollector.RebuildAsync(row.FullPath, null, cts.Token));
            }
            var start = wasRunning || startAlways;
            if (start)
            {
                if (!File.Exists(exe)) throw new FileNotFoundException("The built exe was not found: " + exe);
                AppRunner.Start(exe);
            }
            var stamp = DateTime.Now.ToString("HH:mm");
            row.Result = (pull, start) switch
            {
                (true, true) => "Upgraded and restarted " + stamp,
                (true, false) => "Upgraded " + stamp + " (it was not running)",
                _ => "Restarted " + stamp,
            };
        }
        catch (OperationCanceledException) { row.Result = "Cancelled"; }
        catch (Exception ex) { row.Result = "Failed: " + ex.Message; }
        finally { EndCancellable(cts); row.Building = false; Log(row.Repo?.Name ?? row.Project, $"{(pull ? "upgrade" : "restart")} {row.Project}: {row.Result}"); }
    }

    // ---- Open: the repo's solution file --------------------------------------------------------------------

    async Task RefreshSolutions(RepoItem r)
    {
        var dir = Path.Combine(Folder.Trim(), r.Name);
        r.SetSolutions(await Task.Run(() => SolutionFinder.Find(dir)));
        r.Icon = await Task.Run(() => RepoIcon.Find(dir));
    }

    public void OpenSolution(string path, RepoItem r)
    {
        try { _ui.OpenPath(path); }
        catch (Exception ex) { r.Status = "Could not open solution: " + ex.Message; }
    }

    /// <summary>The folder a repo is cloned into.</summary>
    public string RepoFolder(RepoItem r) => Path.Combine(Folder.Trim(), r.Name);

    // ---- Merge and tag: release a repo from the app ---------------------------------------------------------------

    /// <summary>Merges a branch (asked for) into the default branch with a merge commit and pushes it.</summary>
    public async Task MergeRepo(RepoItem r, string? chosenBranch = null)
    {
        var root = Folder.Trim();
        var dir = RepoFolder(r);
        if (Busy || root == "") return;
        if (!Directory.Exists(Path.Combine(dir, ".git"))) { r.Status = "Merge failed: not cloned"; return; }
        GitService.User = ProfileName();

        var target = await Task.Run(() => GitRelease.DefaultBranch(dir));
        var branch = chosenBranch ?? _ui.Prompt($"Merge which branch into {target}? It is merged from GitHub (origin/<branch>) and {target} is then pushed.",
            r.Branch == target ? "" : r.Branch)?.Trim();
        if (string.IsNullOrEmpty(branch)) return;
        if (DryRun) { r.Status = $"OK — dry run, would merge origin/{branch} into {target} and push {target}"; return; }
        if (!_ui.Confirm($"Merge origin/{branch} into {target} and push {target} to GitHub?", "Merge " + r.Name)) return;

        Busy = true;
        r.Status = "Working…";
        try
        {
            var result = await Task.Run(() => GitRelease.Merge(root, r, branch));
            r.Status = result == "OK" ? $"OK — merged {branch} into {target}" : "Merge failed: " + result;
            if (AutoTag && result == "OK") await AutoTagOne(r, root, dry: false);
            r.RemoteState = await Task.Run(() => GitService.CheckRemote(root, r));
        }
        catch (Exception ex) { r.Status = "Merge failed: " + ex.Message; }
        finally { Busy = false; Save(); }
        _ = ShowGraphAsync(SelectedRepo);
        _ = ScanRepo(r);
        RefreshDetailsIfShown(r);
    }

    // Runs auto-tag for one row and adds what it did to the row's status (an error replaces it).
    async Task AutoTagOne(RepoItem r, string root, bool dry, bool report = false)
    {
        var (tags, error) = await Task.Run(() => GitRelease.AutoTag(root, r, dry));
        if (error != null && tags.Count == 0 && !error.Contains("failed")) { if (dry || report) r.Status = $"Auto-tag skipped: {error}"; return; } // e.g. not on the default branch
        if (error != null) { r.Status = "Auto-tag failed: " + error; return; }
        if (tags.Count == 0) { if (dry || report) r.Status = dry ? "OK — dry run, no version change to tag" : "OK — no version change to tag"; return; }
        var list = string.Join(", ", tags);
        r.Status = dry ? $"OK — dry run, would tag {list}" : $"{r.Status} · tagged {list}";
    }

    /// <summary>Runs auto-tag now for the given rows (the right-click menu), even if the checkbox is off.</summary>
    public async Task AutoTagRows(List<RepoItem> rows)
    {
        var root = Folder.Trim();
        if (Busy || rows.Count == 0 || root == "") return;
        Busy = true;
        GitService.User = ProfileName();
        try { foreach (var r in rows) { r.Status = "Working…"; r.Status = "OK"; await AutoTagOne(r, root, DryRun, report: true); } }
        finally { Busy = false; Save(); }
        foreach (var r in rows) RefreshAfterTagging(r);
    }

    /// <summary>Creates a tag (asked for, with a suggestion) on the checked-out commit and pushes it.</summary>
    public async Task TagRepo(RepoItem r)
    {
        var root = Folder.Trim();
        var dir = RepoFolder(r);
        if (Busy || root == "") return;
        if (!Directory.Exists(Path.Combine(dir, ".git"))) { r.Status = "Tag failed: not cloned"; return; }
        GitService.User = ProfileName();

        var (target, current, latest, suggestion, sha) = await Task.Run(() =>
            (GitRelease.DefaultBranch(dir), GitRelease.CurrentBranch(dir), GitRelease.LatestTag(dir), GitRelease.SuggestTag(dir), GitRelease.ShortCommit(dir)));
        var name = _ui.Prompt($"New tag name for {r.Name} (latest tag: {(latest == "" ? "none" : latest)}):", suggestion)?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        if (current != target && !_ui.Confirm($"'{current}' is checked out, not {target}. Tag it anyway?", "Tag " + r.Name)) return;
        if (DryRun) { r.Status = $"OK — dry run, would tag {sha} ({current}) as {name} and push it"; return; }
        if (!_ui.Confirm($"Create the tag {name} on {sha} ({current}) and push it to GitHub?", "Tag " + r.Name)) return;

        Busy = true;
        r.Status = "Working…";
        try
        {
            var result = await Task.Run(() => GitRelease.Tag(root, r, name, $"Release {name}"));
            r.Status = result == "OK" ? $"OK — tagged {name} and pushed" : "Tag failed: " + result;
        }
        catch (Exception ex) { r.Status = "Tag failed: " + ex.Message; }
        finally { Busy = false; Save(); }
        RefreshAfterTagging(r); // the new tag shows in the graph and Details
    }

    void RefreshAfterTagging(RepoItem r)
    {
        if (ReferenceEquals(r, SelectedRepo)) _ = ShowGraphAsync(r);
        RefreshDetailsIfShown(r);
    }

    // ---- Pack: packages built in bin folders, and library projects, that are ahead of the NuGet feed -------

    IReadOnlyDictionary<string, NuGetVersion>? _feed; // highest version of each package in the feed
    string _feedPath = "";
    string _scanRoot = "";
    readonly SemaphoreSlim _scanGate = new(2); // a few repos scanned at once

    public async Task ReloadFeed()
    {
        var path = FeedFolder.Trim();
        Save();
        _feedPath = path;
        if (path == "" || !Directory.Exists(path))
        {
            _feed = null;
            foreach (var r in Repos) { r.ScanGen++; r.SetPack(PackPhase.Unknown, null, "Set the NuGet feed folder to enable Pack"); _ = RefreshSolutions(r); }
            return;
        }
        foreach (var r in Repos) r.SetPack(PackPhase.Scanning);
        var feed = await PackageCollector.LoadFeedAsync(path);
        if (path != _feedPath) return; // changed again while loading
        _feed = feed;
        ScanAll();
    }

    void RescanIfFolderChanged()
    {
        if (Folder.Trim() == _scanRoot) return;
        _scanRoot = Folder.Trim();
        if (_feed != null) ScanAll();
        else foreach (var r in Repos.ToList()) _ = RefreshSolutions(r);
    }

    void ScanAll()
    {
        _scanRoot = Folder.Trim();
        foreach (var r in Repos.ToList()) _ = ScanRepo(r);
    }

    public async Task ScanRepo(RepoItem r)
    {
        _ = RefreshSolutions(r);
        var gen = ++r.ScanGen;
        var feed = _feed;
        var feedPath = _feedPath;
        var dir = RepoFolder(r);
        if (feed == null) { r.SetPack(PackPhase.Unknown, null, "Set the NuGet feed folder to enable Pack"); return; }
        if (!Directory.Exists(Path.Combine(dir, ".git"))) { r.SetPack(PackPhase.Unknown, null, "Not cloned"); return; }

        r.SetPack(PackPhase.Scanning);
        _ = Task.Run(() => GitService.Run(dir, "status --porcelain")).ContinueWith(t => r.Dirty = t.Result.code == 0 && t.Result.output.Trim() != "");
        var includeNew = IncludeNew;
        var local = LocalSuffix;
        await _scanGate.WaitAsync();
        try
        {
            if (gen != r.ScanGen) return;
            var scan = await Task.Run(() => PackageCollector.ScanRepoAsync(dir, feedPath, feed, includeNew, localSuffix: local));
            if (gen != r.ScanGen) return; // the repo changed while we were scanning; a newer scan is on its way
            r.SetPack(scan.Candidates.Count > 0 ? PackPhase.Ready : PackPhase.None, scan.Candidates);
        }
        catch (Exception ex)
        {
            if (gen == r.ScanGen) r.SetPack(PackPhase.Unknown, null, "Scan failed: " + ex.Message);
        }
        finally { _scanGate.Release(); }
    }

    /// <summary>
    /// One button, several targets. Everything in the repo's bin folders, and anything that could be there (libraries ahead of the feed
    /// or never packed), is moved or packed into the NuGet feed folder; then the newest version of each library is brought up to date in
    /// every other target: the extra folders, and GitHub Packages.
    /// </summary>
    public async Task PublishRepo(RepoItem r)
    {
        if (Busy || !r.PublishEnabled) return;
        if (_feedPath == "" || _feed == null) { r.Status = "Publish failed: set the NuGet feed folder first"; return; }
        var token = Token.Trim();
        var owner = ProfileName();
        var dry = DryRun;
        if (!dry && PublishToGitHub && (token == "" || owner == ""))
        { r.Status = "Publish failed: GitHub Packages is a target, so enter the GitHub profile and a token (write:packages), or untick it"; return; }

        Busy = true;
        r.PublishBusy = true;
        var stagingDirs = new List<string>();
        var cts = BeginCancellable();
        var ct = cts.Token;
        r.ScanGen++; // ignore any scan still running for this repo
        r.Status = "Working…";
        try
        {
            var dir = RepoFolder(r);
            var feedPath = _feedPath;
            var local = LocalSuffix;
            var feedNow = _feed;
            var none = new Dictionary<string, NuGetVersion>();
            // With the feed off, packages are staged in a temporary folder and only go to the other targets.
            var stagingDir = FeedEnabled ? null : Directory.CreateTempSubdirectory("RepoSync-stage-").FullName;
            if (stagingDir != null) stagingDirs.Add(stagingDir);
            var staging = stagingDir ?? feedPath;
            var ahead = (await Task.Run(() => PackageCollector.ScanRepoAsync(dir, feedPath, feedNow, includeNewProjects: true, localSuffix: local))).Candidates.ToList();
            var ids = (await Task.Run(() => PackageCollector.ScanRepoAsync(dir, feedPath, none, includeNewProjects: true, localSuffix: local)))
                .Candidates.Select(c => c.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (ids.Count == 0) { r.Status = "OK — no library projects to publish"; return; }
            if (!FeedEnabled) // nothing is kept in the feed, so the history says what has already gone where
            {
                var labels = ExtraFolderList().Where(f => !SameFolder(f, feedPath)).Prepend(PublishToGitHub ? "GitHub" : "").Where(l => l != "").ToList();
                if (labels.Count > 0) ahead = ahead.Where(c => !labels.All(l => Sent(r, c.Id, c.Version, l))).ToList();
            }

            var done = new List<string>();
            var failures = new List<string>();
            // The commit packages packed in this run come from (only known if there are no uncommitted changes).
            var head = await Task.Run(() => GitRelease.IsClean(dir) ? GitRelease.ShortCommit(dir) : "");
            var packedAt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // 1. The feed folder: built packages are moved in from bin, the rest are packed.
            if (ahead.Count > 0)
            {
                var list = string.Join(", ", ahead.Select(c => $"{c.Id} {c.Version}"));
                if (dry) done.Add((FeedEnabled ? "feed: would add " : "would pack ") + list + (PublishToGitHub || ExtraFolderList().Any() ? ", then bring every target up to date" : ""));
                else
                {
                    r.SetPack(PackPhase.Packing, ahead);
                    var results = await Task.Run(() => PackageCollector.PackAsync(ahead, staging, null, ct));
                    var ok = results.Where(x => x.Status is "Collected" || x.Status.StartsWith("Packed")).ToList();
                    if (ok.Count > 0)
                    {
                        if (FeedEnabled)
                        {
                            var index = new Dictionary<string, NuGetVersion>(feedNow, StringComparer.OrdinalIgnoreCase);
                            foreach (var x in ok) index[x.Id] = NuGetVersion.Parse(x.Version);
                            _feed = index;
                        }
                        foreach (var x in ok.Where(x => x.Status.StartsWith("Packed"))) packedAt[x.Id] = head;
                        if (FeedEnabled) foreach (var x in ok) Note(r, x.Id, x.Version, "feed", packedAt.GetValueOrDefault(x.Id, ""));
                        done.Add((FeedEnabled ? "feed: added " : "packed (feed off): ") + string.Join(", ", ok.Select(x => $"{x.Id} {x.Version}")));
                    }
                    if (results.Except(ok).FirstOrDefault() is { } bad)
                    { r.Status = $"Publish failed: feed: {bad.Id} {bad.Version}: {bad.Status}" + (done.Count > 0 ? $" ({string.Join("; ", done)})" : ""); return; }
                }
            }

            // 2. The other targets, each brought up to date with the newest feed version of every library.
            // (A dry run has not added the new packages to the feed, so only the ones already there can be listed.)
            // Feed on: every library's newest feed version. Feed off: only what was just packed (nothing is kept to look up).
            bool IsAhead(string id) => ahead.Any(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
            var targetIds = FeedEnabled ? (dry ? ids.Where(id => !IsAhead(id)).ToList() : ids) : (dry ? [] : ids.Where(IsAhead).ToList());
            if (targetIds.Count > 0)
            {
                foreach (var folder in ExtraFolderList().Where(f => !SameFolder(f, feedPath)))
                    Record($"copy to {folder}", folder, await Task.Run(() => PackageCollector.CopyToFolderAsync(targetIds, staging, folder, dry)));
                if (PublishToGitHub)
                    Record("GitHub Packages", "GitHub", await Task.Run(() => PackageCollector.PublishAsync(targetIds, staging, owner, token, dry, ct)));
            }

            void Record(string target, string label, IReadOnlyList<PackageResult> results)
            {
                foreach (var p in results.Where(p => p.Status is "Published" or "Copied" or "Already published" or "Already there"))
                    if (p.Status is "Published" or "Copied" || !Sent(r, p.Id, p.Version, label)) Note(r, p.Id, p.Version, label, packedAt.GetValueOrDefault(p.Id, ""));
                static string Names(IEnumerable<PackageResult> x) => string.Join(", ", x.Select(p => $"{p.Id} {p.Version}"));
                var parts = new List<string>();
                foreach (var (status, verb) in new[] { ("Published", "published"), ("Copied", "copied"), ("Would publish", "would publish"), ("Would copy", "would copy"),
                                                       ("Already published", "already has"), ("Already there", "already has") })
                    if (results.Where(p => p.Status == status).ToList() is { Count: > 0 } set) parts.Add($"{verb} {Names(set)}");
                if (parts.Count > 0) done.Add($"{target}: {string.Join(", ", parts)}");
                foreach (var f in results.Where(p => p.Status.StartsWith("Failed")))
                    failures.Add($"{target}: {f.Id} {f.Version}: {f.Status}".Replace("  ", " "));
            }

            var summary = string.Join("; ", done);
            if (failures.Count == 0 && !dry && done.Count > 0 && done.Any(d => !d.Contains("already has")))
            { r.LastPublished = DateTime.Now; r.PublishNote = string.Join("; ", done); }
            r.Status = failures.Count > 0 ? $"Publish failed: {string.Join("; ", failures)}" + (done.Count > 0 ? $" (done: {summary})" : "")
                : done.Count == 0 ? "OK — nothing to publish: every target already has the newest versions"
                : (dry ? "OK — dry run, " : "OK — ") + summary;
        }
        catch (OperationCanceledException) { r.Status = "Publish cancelled (anything already moved into the feed stays there)"; }
        catch (Exception ex) { r.Status = "Publish failed: " + (token == "" ? ex.Message : ex.Message.Replace(token, "***")); }
        finally
        {
            EndCancellable(cts);
            Log(r.Name, "publish: " + r.Status);
            foreach (var d in stagingDirs) try { Directory.Delete(d, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            r.PublishBusy = false;
            Busy = false;
            Save();
            _ = ScanRepo(r); // what is still ahead (after a failure) stays visible on the button
            RefreshDetailsIfShown(r);
        }
    }

    static bool SameFolder(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }
    }
}
