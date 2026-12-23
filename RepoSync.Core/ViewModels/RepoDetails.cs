using System.Collections.ObjectModel;
using NuGet.Versioning;

namespace RepoSync;

/// <summary>A symbol, its colour (hex) and the sentence that explains it (shown as a tooltip).</summary>
public sealed record StateChip(string Glyph, string Color, string Tip)
{
    public const string Green = "#3FB950", Blue = "#58A6FF", Amber = "#D29922", Gray = "#8B949E", Red = "#F85149", Purple = "#BC8CFF";
}

/// <summary>One package of the selected repo: its versions in the project, the NuGet feed, GitHub Packages and bin, and what to do about it.</summary>
public sealed class PackageRow : ObservableObject
{
    string _github = "…";
    NuGetVersion? _githubVersion;
    bool _githubKnown, _githubDone;
    string? _githubError;
    int _githubCount;

    public string Id { get; init; } = "";
    /// <summary>What GitHub Packages last said: all versions, whether it has been asked, and why not if it failed.</summary>
    public IReadOnlyList<NuGetVersion> GitHubVersions { get; private set; } = [];
    public bool GitHubDone => _githubDone;
    public string? GitHubError => _githubError;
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
        _githubDone = true;
        GitHubVersions = versions?.ToList() ?? [];
        _githubError = error;
        _githubCount = versions?.Count ?? 0;
        _githubVersion = versions?.OrderDescending().FirstOrDefault();
        GitHub = error != null ? $"? ({error})" : _githubVersion == null ? "—" : $"{_githubVersion.ToNormalizedString()}  ({versions!.Count})";
        Raise(nameof(Status)); Raise(nameof(GitHubChip)); Raise(nameof(State)); Raise(nameof(Tip));
    }

    // ---- At-a-glance state: symbols with the explanation in a tooltip --------------------------------------------------------------

    // One place (the feed or GitHub) compared with the version the project would pack.
    StateChip Place(NuGetVersion? there, string place, bool lookedUp, string? error, string extra = "")
    {
        if (!lookedUp) return new("…", StateChip.Gray, $"{place}: checking…");
        if (error != null) return new("?", StateChip.Amber, $"{place}: could not be read ({error})");
        if (there == null) return new("○", StateChip.Gray, $"{place}: no package yet");
        var v = there.ToNormalizedString() + extra;
        if (PackVersion == null || there == PackVersion) return new("✔", StateChip.Green, $"{place}: {v}, same as the project");
        return there < PackVersion
            ? new("⇪", StateChip.Blue, $"{place}: {v}, behind the project's {PackAs}")
            : new("⚠", StateChip.Amber, $"{place}: {v}, ahead of the project's {PackAs}");
    }

    public StateChip FeedChip => Place(FeedVersion, "NuGet feed", true, null);
    public StateChip GitHubChip => Place(_githubVersion, "GitHub Packages", _githubDone, _githubError, _githubCount > 1 ? $" ({_githubCount} versions)" : "");

    /// <summary>Whether the version still matches the code in git.</summary>
    /// <summary>The code changed since this version was set: a version bump is the fix.</summary>
    public bool CanBump => CodeChip.Glyph == "✎" && Project != "";

    public StateChip CodeChip => Source switch
    {
        "" => new("·", StateChip.Gray, "Code: not compared"),
        var s when s.StartsWith("Matches") => new("✔", StateChip.Green, s),
        var s when s.StartsWith("Code has changed") => new("✎", StateChip.Amber, s),
        var s => new("?", StateChip.Gray, s),
    };

    /// <summary>The one-symbol summary: ⚠ look at it, ✎ code changed (bump the version), ⇪ needs publishing, ✔ all in step.</summary>
    public StateChip State
    {
        get
        {
            var places = new[] { FeedChip, GitHubChip };
            if (ProjectVersion == "—") return new("∅", StateChip.Gray, "No library project in this repo produces this package: only an old build in bin is left (see Notes). Nothing to publish from here.");
            if (places.Any(c => c.Glyph == "⚠") || (PackVersion != null && FeedVersion != null && PackVersion < FeedVersion))
                return new("⚠", StateChip.Amber, Status);
            if (CodeChip.Glyph == "✎") return new("✎", StateChip.Amber, CodeChip.Tip);
            if (places.Any(c => c.Glyph is "⇪" or "○")) return new("⇪", StateChip.Blue, Status);
            if (places.Any(c => c.Glyph == "…")) return new("…", StateChip.Gray, "Checking GitHub Packages…");
            if (places.All(c => c.Glyph == "✔") && CodeChip.Glyph is "✔" or "·") return new("✔", StateChip.Green, "Up to date");
            return new("?", StateChip.Gray, Status);
        }
    }

    /// <summary>Everything about the package, for the card's tooltip.</summary>
    public string Tip => string.Join("\n", new[]
    {
        Id, $"Project {ProjectVersion}" + (PackAs != "" && PackAs != ProjectVersion ? $", packs as {PackAs}" : ""),
        Built != "" ? $"Built in bin: {Built}" : "", FeedChip.Tip, GitHubChip.Tip, Source, History != "" ? "Published: " + History : "", "", Status,
    }.Where(x => x != ""));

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
    public GitRelease.BranchInfo Info => info;
    public string Name { get; } = info.Name;
    public string Target { get; } = info.Target;
    public int Ahead { get; } = info.Ahead;
    public bool CanMerge => info.Ahead > 0;
    public string MergeText => $"Merge into {info.Target}";
    public string Glyph => info.Ahead == 0 ? "✔" : "●";
    public string Color => info.Ahead == 0 ? StateChip.Green : StateChip.Blue;
    /// <summary>"↑3 ↓1": commits it has that the default lacks, and the other way round.</summary>
    public string Counts => (info.Ahead > 0 ? $"↑{info.Ahead}" : "") + (info.Behind > 0 ? $" ↓{info.Behind}" : "");
    public string DateText => info.When == default ? "" : info.When.ToString("d MMM");
    public string Tip => $"{info.Name}\n{Text}";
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

    public string Name => Path.GetFileNameWithoutExtension(Project);
    public string Glyph => Kind switch { "Library" => "▤", "Executable" => "▶", "Not packable" => "⊘", "Unreadable" => "✖", "Unclear" => "?", _ => "⚠" };
    public string Color => Kind switch
    {
        "Library" => StateChip.Blue, "Executable" => StateChip.Purple, "Not packable" => StateChip.Gray, "Unreadable" => StateChip.Red, _ => StateChip.Amber,
    };
    /// <summary>Everything about the project, for the card's tooltip.</summary>
    public string Tip => $"{Project}\n{Kind}" + (Package != "" ? $": {Package} {Version}" : "") + (PackAs != "" && PackAs != Version ? $" (packs as {PackAs})" : "") + $"\n{Why}";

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
    /// <summary>What Publish sent where and when, newest first (one line each).</summary>
    public ObservableCollection<string> Published { get; } = [];
    /// <summary>Branch, last commit, remote state, dates, folder… one per line.</summary>
    public string Summary { get => _summary; set => Set(ref _summary, value); }
    /// <summary>The less important facts (folder, solutions, last publish), shown as a tooltip.</summary>
    public string SummaryTip { get => _summaryTip; set => Set(ref _summaryTip, value); }
    string _summaryTip = "";
    /// <summary>A refresh is running: a thin progress bar shows.</summary>
    public bool Busy { get => _busy; set => Set(ref _busy, value); }
    bool _dim;
    /// <summary>The repo is being read again: what is shown is the last known state, slightly faded, until the new state replaces it.</summary>
    public bool Dim { get => _dim; set { if (Set(ref _dim, value)) Raise(nameof(ContentOpacity)); } }
    public double ContentOpacity => _dim ? 0.6 : 1.0;
    /// <summary>Which repo the lists belong to (so selecting another repo clears them, but refreshing the same one does not).</summary>
    public string ShownRepo { get; set; } = "";
    string _asOf = "";
    /// <summary>When the lists were last read, e.g. "read 13:05".</summary>
    public string AsOf { get => _asOf; set => Set(ref _asOf, value); }

    public ObservableCollection<BranchRow> Branches { get; } = new();
    public ObservableCollection<PackageRow> Packages { get; } = new();
    public ObservableCollection<ProjectRow> Projects { get; } = new();
    public ObservableCollection<string> Notes { get; } = new();

    public void Clear() { Branches.Clear(); Packages.Clear(); Projects.Clear(); Notes.Clear(); Published.Clear(); }
}
