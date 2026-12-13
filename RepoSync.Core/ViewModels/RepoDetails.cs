using System.Collections.ObjectModel;
using NuGet.Versioning;

namespace RepoSync;

/// <summary>One package of the selected repo: its versions in the project, the NuGet feed, GitHub Packages and bin, and what to do about it.</summary>
public sealed class PackageRow : ObservableObject
{
    string _github = "…";
    NuGetVersion? _githubVersion;
    bool _githubKnown;

    public string Id { get; init; } = "";
    /// <summary>The version in the project file.</summary>
    public string ProjectVersion { get; init; } = "";
    /// <summary>What Pack would call it (the -local label dropped or added).</summary>
    public NuGetVersion? PackVersion { get; init; }
    public string Built { get; init; } = "";
    public NuGetVersion? FeedVersion { get; init; }
    public string Project { get; init; } = "";
    /// <summary>Where and when Publish last sent this package ("GitHub 1.1.5 (Fri 14:02); feed 1.1.5 (…)").</summary>
    public string History { get; init; } = "";
    public bool HasHistory => History != "";
    /// <summary>Whether the version still matches the code in git (see <see cref="GitRelease.CodeVsVersion"/>).</summary>
    public string Source { get; init; } = "";
    public bool HasSource => Source != "";

    public string PackAs => PackVersion?.ToNormalizedString() ?? "";
    public string Feed => FeedVersion?.ToNormalizedString() ?? "—";

    /// <summary>The newest version on GitHub Packages, "—" if none, or why it is unknown.</summary>
    public string GitHub { get => _github; private set => Set(ref _github, value); }
    public string Status => Describe(PackVersion, FeedVersion, _githubVersion, _githubKnown);

    public void SetGitHub(IReadOnlyList<NuGetVersion>? versions, string? error)
    {
        _githubKnown = error == null && versions != null;
        _githubVersion = versions?.OrderDescending().FirstOrDefault();
        GitHub = error != null ? $"? ({error})" : _githubVersion == null ? "—" : $"{_githubVersion.ToNormalizedString()}  ({versions!.Count})";
        Raise(nameof(Status));
    }

    /// <summary>What the three versions say needs doing. GitHub is only considered once it is known.</summary>
    public static string Describe(NuGetVersion? pack, NuGetVersion? feed, NuGetVersion? github, bool githubKnown)
    {
        if (feed == null) return "Not in the feed: Pack makes the first package";
        if (pack != null && pack > feed) return "Ahead of the feed: Pack";
        if (!githubKnown) return pack != null && pack < feed ? "The project is behind the feed" : "In the feed";
        if (github == null) return "Not on GitHub: Publish";
        if (feed > github) return "Feed is ahead of GitHub: Publish";
        if (github > feed) return "GitHub is ahead of the feed";
        return pack != null && pack < feed ? "The project is behind the feed" : "Up to date";
    }
}

/// <summary>A branch on GitHub and how it compares with the default branch.</summary>
public sealed class BranchRow(GitRelease.BranchInfo info)
{
    public string Name { get; } = info.Name;
    public string Target { get; } = info.Target;
    public int Ahead { get; } = info.Ahead;
    public bool CanMerge => info.Ahead > 0;
    public string MergeText => $"Merge into {info.Target}";
    /// <summary>"2 commits not in master, 1 behind" or "merged into master", then when and what the last commit was.</summary>
    public string Text =>
        (info.Ahead == 0 ? $"merged into {info.Target}" : $"{info.Ahead} commit{(info.Ahead == 1 ? "" : "s")} not in {info.Target}" + (info.Behind > 0 ? $", {info.Behind} behind" : ""))
        + (info.When == default ? "" : $" · {info.When:d MMM HH:mm}") + (info.Subject == "" ? "" : $" · {info.Subject}");
}

/// <summary>One project file of the selected repo and how Pack treats it.</summary>
public sealed class ProjectRow(string project, string kind, string package, string version, string packAs, string why, string fullPath = "", RepoItem? repo = null) : ObservableObject
{
    string _result = "";
    bool _building;

    public string Project { get; } = project;
    public string Kind { get; } = kind;
    public string Package { get; } = package;
    public string Version { get; } = version;
    public string PackAs { get; } = packAs;
    public string Why { get; } = why;
    public string FullPath { get; } = fullPath;
    /// <summary>The repo the project belongs to (what Upgrade pulls).</summary>
    public RepoItem? Repo { get; } = repo;

    /// <summary>An application (Exe / WinExe): the projects that get a Rebuild button.</summary>
    public bool IsApp => Kind == "Executable";

    public bool Building { get => _building; set { if (Set(ref _building, value)) Raise(nameof(Idle)); } }
    public bool Idle => !_building;
    /// <summary>The outcome of the last rebuild ("Building…", "Rebuilt 10:52", or the failure).</summary>
    public string Result { get => _result; set { if (Set(ref _result, value)) Raise(nameof(HasResult)); } }
    public bool HasResult => _result != "";
}

/// <summary>What the Details pane shows for the selected repo.</summary>
public sealed class RepoDetails : ObservableObject
{
    string _header = "Select a repo", _summary = "";
    bool _busy;

    public string Header { get => _header; set => Set(ref _header, value); }
    /// <summary>Branch, last commit, remote state, dates, folder… one per line.</summary>
    public string Summary { get => _summary; set => Set(ref _summary, value); }
    public bool Busy { get => _busy; set => Set(ref _busy, value); }

    public ObservableCollection<BranchRow> Branches { get; } = new();
    public ObservableCollection<PackageRow> Packages { get; } = new();
    public ObservableCollection<ProjectRow> Projects { get; } = new();
    public ObservableCollection<string> Notes { get; } = new();

    public void Clear() { Branches.Clear(); Packages.Clear(); Projects.Clear(); Notes.Clear(); }
}
