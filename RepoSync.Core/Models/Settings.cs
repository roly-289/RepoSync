using System.IO;
using System.Text.Json;
using UIKit.Core;

namespace RepoSync;

/// <summary>Everything saved between sessions in %APPDATA%\RepoSync\settings.json.</summary>
public class Settings
{
    public string Profile { get; set; } = "";
    public string LocalFolder { get; set; } = "";
    public string NuGetFeed { get; set; } = "";
    public string Theme { get; set; } = "Dark"; // System | Light | Dark
    public bool IncludeNewLibraries { get; set; }
    public bool ShowGraph { get; set; } = true;
    public string PaneMode { get; set; } = "Graph"; // side pane: Graph, Details or Both
    public bool AutoTag { get; set; }
    public bool FeedEnabled { get; set; } = true;            // false: Publish does not keep packages in the NuGet feed folder
    public List<PublishTarget> Targets { get; set; } = [];   // where Publish brings packages up to date
    public bool PublishToGitHub { get; set; } = true;        // before Targets existed: read only to migrate
    public string ExtraFolders { get; set; } = "";           // before Targets existed: ";"-separated folders, read only to migrate
    public bool RowButtons { get; set; } = true; // Update / Pack / Open / Publish on every row
    public string UpdateBranch { get; set; } = "Latest";   // Latest | Current
    public string UpdateLocal { get; set; } = "Stash";     // Stash | Skip | Try
    public string UpdatePull { get; set; } = "FastForward"; // FastForward | Rebase | Merge
    public string UpdateClash { get; set; } = "Keep";       // Keep | Apply
    public bool LocalSuffix { get; set; } // pack as x.y.z-local
    public bool GraphBottomWhenVertical { get; set; }
    public DateTime? LastSaved { get; set; }
    public string WindowBounds { get; set; } = ""; // "left,top,width,height,maximised(0/1)"
    public string LastRepo { get; set; } = "";
    public List<RepoItem> Repos { get; set; } = new();
    public string ProtectedToken { get; set; } = ""; // DPAPI-encrypted (current Windows user)

    static readonly string PathFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RepoSync", "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(PathFile)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        LastSaved = DateTime.Now;
        Directory.CreateDirectory(Path.GetDirectoryName(PathFile)!);
        File.WriteAllText(PathFile, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string Token { get => Secrets.Unprotect(ProtectedToken); set => ProtectedToken = Secrets.Protect(value); }
}
