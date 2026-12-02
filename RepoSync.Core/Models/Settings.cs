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
    public bool AutoTag { get; set; }
    public bool RowButtons { get; set; } = true; // Update / Pack / Open / Publish on every row
    public bool LocalSuffix { get; set; } // pack as x.y.z-local
    public bool GraphBottomWhenVertical { get; set; }
    public DateTime? LastSaved { get; set; }
    public List<RepoItem> Repos { get; set; } = new();
    public string ProtectedToken { get; set; } = ""; // DPAPI-encrypted (current Windows user)
    public string ProtectedPublishToken { get; set; } = ""; // optional separate write token (write:packages), DPAPI-encrypted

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

    [System.Text.Json.Serialization.JsonIgnore]
    public string PublishToken { get => Secrets.Unprotect(ProtectedPublishToken); set => ProtectedPublishToken = Secrets.Protect(value); }
}
