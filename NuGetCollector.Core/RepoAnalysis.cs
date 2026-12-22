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
    /// Explains how Pack sees a repo. Read-only: it uses the quick XML reader, and asks MSBuild (read-only, four at a time) about
    /// the projects it can't evaluate; one MSBuild can't read stays "Unclear".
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

        // Projects the quick reader can't evaluate (imports, conditions) are asked of MSBuild, four at a time.
        var gate = new SemaphoreSlim(4);
        var unclear = Enumerable.Range(0, reports.Count).Where(i => reports[i].Kind == "Unclear").ToList();
        await Task.WhenAll(unclear.Select(async i =>
        {
            await gate.WaitAsync();
            try { reports[i] = await MsBuildReportAsync(reports[i], localSuffix); }
            finally { gate.Release(); }
        }));

        // Two projects that produce the same package: Pack refuses both rather than risk the wrong one.
        var duplicates = reports.Where(r => r.Kind == "Library" && r.Id != "")
            .GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
        for (int i = 0; i < reports.Count; i++)
            if (duplicates.Contains(reports[i]))
                reports[i] = reports[i] with { Kind = "Library (duplicate ID)", Why = "Another project produces the same package ID, so Pack skips them all." };

        var built = ReadAll(files.Packages.Where(f => !IsSymbolsPackage(f)), []).OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ToList();
        return new RepoAnalysis(reports, built, scan.Candidates, scan.Warnings);
    }

    // Asks MSBuild what the project is (it applies imports, conditions and Directory.Build.props). Falls back to the "Unclear" report on failure.
    private static async Task<ProjectReport> MsBuildReportAsync(ProjectReport unclear, bool localSuffix)
    {
        try
        {
            var output = await RunDotNetAsync(unclear.Path, "msbuild", unclear.Path, "-nologo", "-p:Configuration=Release",
                "-getProperty:PackageId", "-getProperty:PackageVersion", "-getProperty:IsPackable", "-getProperty:OutputType", "-getProperty:PackAsTool");
            var start = output.IndexOf('{');
            if (start < 0) return unclear with { Why = "MSBuild did not return the project's properties." };
            using var json = JsonDocument.Parse(output[start..]);
            var props = json.RootElement.GetProperty("Properties");
            string V(string n) => props.TryGetProperty(n, out var e) ? e.GetString()?.Trim() ?? "" : "";

            if (V("IsPackable").Equals("false", StringComparison.OrdinalIgnoreCase))
                return unclear with { Kind = "Not packable", Why = ExplainNotPackable(unclear.Path) };
            if (FastProjectReader.IsExecutable(V("OutputType")) && !V("PackAsTool").Equals("true", StringComparison.OrdinalIgnoreCase))
                return unclear with { Kind = "Executable", Why = "Its OutputType is Exe or WinExe, so it is an application, not a library (MSBuild confirmed it)." };
            if (V("PackageId").Length == 0 || !NuGetVersion.TryParse(V("PackageVersion"), out var version))
                return unclear with { Why = "MSBuild gave no package ID or a version it could not read." };
            return new(unclear.Path, "Library", V("PackageId"), version.ToNormalizedString(), PackVersion(version, localSuffix).ToNormalizedString(),
                "A library (MSBuild confirmed it: the project uses imports or conditions).");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return unclear with { Why = "MSBuild could not read it: " + ex.Message.Split('\n')[0] };
        }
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
