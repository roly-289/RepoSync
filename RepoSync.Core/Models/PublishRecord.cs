namespace RepoSync;

/// <summary>
/// That Publish sent one version of a package to a target ("feed", "GitHub", or a folder), and when. <paramref name="Commit"/> is the commit
/// the package was packed from (empty if unknown: it was built elsewhere, or the working tree had uncommitted changes).
/// </summary>
public sealed record PublishRecord(string Package, string Version, string Target, DateTime When, string Commit = "");
