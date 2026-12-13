using System.IO;
using System.Text.Json;
using System.Xml.Linq;
using NuGet.Versioning;

namespace NuGetCollector;

/// <summary>One project file in a repo and how Pack treats it.</summary>
/// <param name="Kind">"Library" (packed), "Library (duplicate ID)", "Executable", "Not packable", "Unclear" or "Unreadable".</param>
/// <param name="Version">The version in the project; <paramref name="PackVersion"/> is what it would be packed as.</param>
public sealed record ProjectReport(string Path, string Kind, string Id, string Version, string PackVersion, string Why);

/// <summary>Everything Pack knows about a repo: its projects (and why each is or isn't packed), the packages already built into bin, the Pack candidates and the scan's warnings.</summary>
public sealed record RepoAnalysis(
    IReadOnlyList<ProjectReport> Projects, IReadOnlyList<PackageInfo> BuiltPackages,
    IReadOnlyList<PackCandidate> Candidates, IReadOnlyList<string> Warnings);

public static partial class PackageCollector
{
    /// <summary>
    /// Explains how Pack sees a repo. Read-only and quick: it uses the same XML reader as the scan and never runs MSBuild, so a
    /// project that needs MSBuild is "Unclear" (unless the scan found it to be a Pack candidate, which makes it a library).
    /// </summary>
    public static async Task<RepoAnalysis> AnalyseRepoAsync(
        string repoFolder, string feedFolder, IReadOnlyDictionary<string, NuGetVersion> feed,
        bool includeNewProjects, bool localSuffix = false)
    {
        var scan = await ScanRepoAsync(repoFolder, feedFolder, feed, includeNewProjects, librariesOnly: true, localSuffix);
        var files = FileScanner.Scan(Normalize(repoFolder), Normalize(feedFolder), [], new Progress<string>());

        var everything = new FastProjectReader(librariesOnly: false);
        var libraries = new FastProjectReader(librariesOnly: true);
        var candidatePaths = scan.Candidates.Where(c => c.PackagePath == null).Select(c => c.ProjectPath).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var reports = new List<ProjectReport>();
        foreach (var file in files.Projects.Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var any = everything.Read(file);
                var lib = libraries.Read(file);
                if (any.Outcome == FastProjectReader.Outcome.NotPackable)
                    reports.Add(new(file, "Not packable", "", "", "", ExplainNotPackable(file)));
                else if (any.Outcome == FastProjectReader.Outcome.Read && lib.Outcome == FastProjectReader.Outcome.NotPackable)
                    reports.Add(new(file, "Executable", any.Id, any.Version!.ToNormalizedString(), "",
                        "Its OutputType is Exe or WinExe, so it is an application, not a library (it would only be packed with PackAsTool)."));
                else if (lib.Outcome == FastProjectReader.Outcome.Read)
                    reports.Add(new(file, "Library", lib.Id, lib.Version!.ToNormalizedString(),
                        PackVersion(lib.Version, localSuffix).ToNormalizedString(), "A library: an SDK-style project that is packable and not an executable or test project."));
                else if (candidatePaths.Contains(file))
                {
                    var c = scan.Candidates.First(x => string.Equals(x.ProjectPath, file, StringComparison.OrdinalIgnoreCase));
                    reports.Add(new(file, "Library", c.Id, c.Version, c.Version, "A library (MSBuild confirmed it: the project uses imports or conditions)."));
                }
                else
                    reports.Add(new(file, "Unclear", "", "", "",
                        "It uses imports, conditions or an old project format that the quick reader can't evaluate. Pack asks MSBuild when the package is ahead of the feed."));
            }
            catch (Exception ex) when (ex is IOException or System.Xml.XmlException or InvalidDataException or UnauthorizedAccessException)
            {
                reports.Add(new(file, "Unreadable", "", "", "", ex.Message));
            }
        }

        // Two projects that produce the same package: Pack refuses both rather than risk the wrong one.
        var duplicates = reports.Where(r => r.Kind == "Library" && r.Id != "")
            .GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
        for (int i = 0; i < reports.Count; i++)
            if (duplicates.Contains(reports[i]))
                reports[i] = reports[i] with { Kind = "Library (duplicate ID)", Why = "Another project produces the same package ID, so Pack skips them all." };

        var built = ReadAll(files.Packages.Where(f => !IsSymbolsPackage(f)), []).OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ToList();
        return new RepoAnalysis(reports, built, scan.Candidates, scan.Warnings);
    }

    /// <summary>Cleans and rebuilds a project in Release (<c>dotnet build --no-incremental</c>); throws with the first errors if it fails.</summary>
    public static Task<string> RebuildAsync(string projectPath, string? outputDir = null, CancellationToken ct = default) =>
        outputDir == null
            ? RunDotNetAsync(projectPath, null, ["build", projectPath, "-c", "Release", "--no-incremental", "-nologo"], ct)
            : RunDotNetAsync(projectPath, null, ["build", projectPath, "-c", "Release", "--no-incremental", "-nologo", "-o", outputDir], ct);

    /// <summary>Where a Release build of the project puts its main assembly (MSBuild's TargetPath).</summary>
    public static async Task<string> TargetPathAsync(string projectPath)
    {
        var output = (await RunDotNetAsync(projectPath, "msbuild", projectPath, "-nologo", "-p:Configuration=Release", "-getProperty:TargetPath")).Trim();
        var start = output.IndexOf('{');
        if (start >= 0)
        {
            using var json = JsonDocument.Parse(output[start..]);
            return json.RootElement.GetProperty("Properties").GetProperty("TargetPath").GetString()?.Trim() ?? "";
        }
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
    }

    // Why a project is not packable, found by reading its own XML (the quick reader only says "no").
    internal static string ExplainNotPackable(string file)
    {
        try
        {
            var root = XDocument.Load(file).Root;
            if (root != null)
            {
                var packable = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "IsPackable")?.Value.Trim();
                if (string.Equals(packable, "false", StringComparison.OrdinalIgnoreCase)) return "IsPackable is false in the project.";
                if (root.Descendants().Any(e => e.Name.LocalName == "PackageReference" &&
                        string.Equals((string?)e.Attribute("Include"), "Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase)))
                    return "A test project (it references Microsoft.NET.Test.Sdk and does not set IsPackable).";
            }
        }
        catch (Exception ex) when (ex is IOException or System.Xml.XmlException) { }
        return "IsPackable is false (set in Directory.Build.props or another imported file).";
    }
}
