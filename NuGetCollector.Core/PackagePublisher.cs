using System.IO;
using System.Xml.Linq;
using NuGet.Versioning;

namespace NuGetCollector;

public static partial class PackageCollector
{
    /// <summary>
    /// Pushes the highest version in the feed folder of each of the given package IDs to the GitHub Packages NuGet
    /// registry of <paramref name="owner"/>. Versions GitHub already has are skipped. The token needs write:packages.
    /// With <paramref name="dryRun"/> nothing is pushed: each package is reported as "Would publish".
    /// The token never appears on a command line: a temporary NuGet.config in a temporary folder (where dotnet runs) reads it
    /// from an environment variable of the dotnet process, and the folder is deleted afterwards.
    /// </summary>
    public static async Task<IReadOnlyList<PackageResult>> PublishAsync(
        IEnumerable<string> packageIds, string feedFolder, string owner, string token, bool dryRun = false, CancellationToken ct = default)
    {
        const string TokenVariable = "REPOSYNC_PUBLISH_TOKEN";
        var feed = Normalize(feedFolder);
        var ids = packageIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var results = new List<PackageResult>();

        var latest = ReadAll(Directory.EnumerateFiles(feed, "*.nupkg").Where(f => !IsSymbolsPackage(f)), [])
            .Where(p => ids.Contains(p.Id))
            .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(p => p.Version).First())
            .OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var id in ids.Except(latest.Select(p => p.Id), StringComparer.OrdinalIgnoreCase))
            results.Add(new PackageResult(id, "", "", "Failed: no package for it in the feed folder", ""));

        if (dryRun)
        {
            results.AddRange(latest.Select(p => new PackageResult(p.Id, p.Version.ToNormalizedString(), "", "Would publish", p.Path)));
            return results;
        }
        if (latest.Count == 0) return results;

        var work = Directory.CreateTempSubdirectory("RepoSync-publish-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(work, "nuget.config"), NuGetConfig(owner, TokenVariable));
            var environment = new Dictionary<string, string> { [TokenVariable] = token };

            foreach (var p in latest)
            {
                ct.ThrowIfCancellationRequested();
                string status;
                try
                {
                    var output = await RunDotNetAsync(Path.Combine(work, "x"), environment,
                        ["nuget", "push", p.Path, "--source", "github", "--skip-duplicate"], ct);
                    status = output.Contains("Conflict", StringComparison.OrdinalIgnoreCase)
                             || output.Contains("already exists", StringComparison.OrdinalIgnoreCase)
                        ? "Already published" : "Published";
                }
                catch (Exception ex) when (IsExpectedError(ex))
                {
                    status = "Failed: " + ex.Message.Replace(token, "***");
                }
                results.Add(new PackageResult(p.Id, p.Version.ToNormalizedString(), "", status, p.Path));
            }
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return results;
    }

    /// <summary>
    /// Copies the highest version in the feed folder of each of the given package IDs into another folder (another feed).
    /// Packages already there are left alone. With <paramref name="dryRun"/> nothing is copied ("Would copy").
    /// </summary>
    public static async Task<IReadOnlyList<PackageResult>> CopyToFolderAsync(
        IEnumerable<string> packageIds, string feedFolder, string targetFolder, bool dryRun = false)
    {
        var feed = Normalize(feedFolder);
        var ids = packageIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var latest = ReadAll(Directory.EnumerateFiles(feed, "*.nupkg").Where(f => !IsSymbolsPackage(f)), [])
            .Where(p => ids.Contains(p.Id))
            .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(p => p.Version).First())
            .OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var results = ids.Except(latest.Select(p => p.Id), StringComparer.OrdinalIgnoreCase)
            .Select(id => new PackageResult(id, "", "", "Failed: no package for it in the feed folder", "")).ToList();
        foreach (var p in latest)
        {
            var version = p.Version.ToNormalizedString();
            var destination = Path.Combine(targetFolder, Path.GetFileName(p.Path));
            string status;
            if (File.Exists(destination)) status = "Already there";
            else if (dryRun) status = "Would copy";
            else
            {
                try
                {
                    Directory.CreateDirectory(targetFolder);
                    await Task.Run(() => File.Copy(p.Path, destination));
                    status = "Copied";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    status = "Failed: " + ex.Message;
                }
            }
            results.Add(new PackageResult(p.Id, version, "", status, p.Path));
        }
        return results;
    }

    // Only the GitHub source: the user's own NuGet.config files are not read for a push.
    internal static string NuGetConfig(string owner, string tokenVariable) =>
        new XDocument(new XElement("configuration",
            new XElement("packageSources",
                new XElement("clear"),
                new XElement("add", new XAttribute("key", "github"), new XAttribute("value", $"https://nuget.pkg.github.com/{owner}/index.json"))),
            new XElement("packageSourceCredentials",
                new XElement("github",
                    new XElement("add", new XAttribute("key", "Username"), new XAttribute("value", owner)),
                    new XElement("add", new XAttribute("key", "ClearTextPassword"), new XAttribute("value", $"%{tokenVariable}%")))))).ToString();
}
