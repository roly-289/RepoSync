using System.Text.Json;

namespace RepoSync;

/// <summary>What the Details pane last knew about one project file.</summary>
public sealed record ProjectSnap(string Project, string Kind, string Package, string Version, string PackAs, string Why, string FullPath);

/// <summary>What the Details pane last knew about one package, including the GitHub Packages versions.</summary>
public sealed class PackageSnap
{
    public string Id { get; set; } = "";
    public string ProjectVersion { get; set; } = "";
    public string PackVersion { get; set; } = "";
    public string Built { get; set; } = "";
    public string Feed { get; set; } = "";
    public string Project { get; set; } = "";
    public string Source { get; set; } = "";
    public bool GitHubDone { get; set; }
    public string? GitHubError { get; set; }
    public List<string> GitHubVersions { get; set; } = [];
}

/// <summary>Everything the Details pane showed for a repo, so it can be shown again at once (even after a restart) while it is refreshed.</summary>
public sealed class DetailsSnapshot
{
    public DateTime When { get; set; }
    public List<GitRelease.BranchInfo> Branches { get; set; } = [];
    public List<ProjectSnap> Projects { get; set; } = [];
    public List<PackageSnap> Packages { get; set; } = [];
    public List<string> Notes { get; set; } = [];
}

/// <summary>The saved snapshots, one per repo, in a small JSON file (<c>%APPDATA%\RepoSync\details.json</c>).</summary>
public sealed class DetailsCache(string path)
{
    readonly object _gate = new();
    Dictionary<string, DetailsSnapshot>? _all;

    public string Path { get; } = path;

    public static DetailsCache Default() =>
        new(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RepoSync", "details.json"));

    Dictionary<string, DetailsSnapshot> All()
    {
        if (_all != null) return _all;
        try { _all = File.Exists(Path) ? JsonSerializer.Deserialize<Dictionary<string, DetailsSnapshot>>(File.ReadAllText(Path)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { _all = null; }
        return _all ??= new Dictionary<string, DetailsSnapshot>(StringComparer.OrdinalIgnoreCase);
    }

    public DetailsSnapshot? Get(string repo) { lock (_gate) return All().GetValueOrDefault(repo); }

    public void Put(string repo, DetailsSnapshot snapshot)
    {
        lock (_gate)
        {
            All()[repo] = snapshot;
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                File.WriteAllText(Path, JsonSerializer.Serialize(All()));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the cache is a convenience */ }
        }
    }
}
