using System.Text.Json.Serialization;

namespace RepoSync;

/// <summary>Somewhere Publish brings up to date: the profile's GitHub Packages registry, or a folder (another NuGet feed).</summary>
public sealed class PublishTarget : ObservableObject
{
    public const string GitHub = "GitHub", Folder = "Folder";

    string _kind = Folder, _path = "";
    bool _enabled = true;

    public string Kind { get => _kind; set { if (Set(ref _kind, value)) { Raise(nameof(IsGitHub)); Raise(nameof(IsFolder)); Raise(nameof(Label)); } } }
    /// <summary>The folder (unused for GitHub).</summary>
    public string Path { get => _path; set => Set(ref _path, value); }
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }

    [JsonIgnore] public bool IsGitHub => _kind == GitHub;
    [JsonIgnore] public bool IsFolder => _kind == Folder;
    [JsonIgnore] public string Label => IsGitHub ? "GitHub Packages" : "Folder";
}
