using System.IO;
using NuGet.Versioning;

namespace NuGetCollector;

public static partial class PackageCollector
{
    /// <summary>
    /// Pushes the highest version in the feed folder of each of the given package IDs to the GitHub Packages NuGet
    /// registry of <paramref name="owner"/>. Versions GitHub already has are skipped. The token needs write:packages.
    /// </summary>
    public static async Task<IReadOnlyList<PackageResult>> PublishAsync(
        IEnumerable<string> packageIds, string feedFolder, string owner, string token)
    {
        var feed = Normalize(feedFolder);
        var ids = packageIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var source = $"https://nuget.pkg.github.com/{owner}/index.json";
        var results = new List<PackageResult>();

        var latest = ReadAll(Directory.EnumerateFiles(feed, "*.nupkg").Where(f => !IsSymbolsPackage(f)), [])
            .Where(p => ids.Contains(p.Id))
            .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(p => p.Version).First())
            .OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var id in ids.Except(latest.Select(p => p.Id), StringComparer.OrdinalIgnoreCase))
            results.Add(new PackageResult(id, "", "", "Failed: not in the feed yet (Pack it first)", ""));

        foreach (var p in latest)
        {
            string status;
            try
            {
                var output = await RunDotNetAsync(Path.Combine(feed, "x"),
                    "nuget", "push", p.Path, "--source", source, "--api-key", token, "--skip-duplicate");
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
        return results;
    }
}
