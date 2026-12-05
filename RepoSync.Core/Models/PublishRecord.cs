namespace RepoSync;

/// <summary>That Publish sent one version of a package to a target ("feed", "GitHub", or a folder), and when.</summary>
public sealed record PublishRecord(string Package, string Version, string Target, DateTime When);
