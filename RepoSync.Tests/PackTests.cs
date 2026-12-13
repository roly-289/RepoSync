using System.IO.Compression;
using NuGet.Versioning;
using NuGetCollector;
using Xunit;

namespace RepoSync.Tests;

/// <summary>Feed loading, the scan (built packages in bin and projects), collecting and publish planning, on fake .nupkg files.</summary>
public sealed class PackTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "RepoSyncPackTests-" + Guid.NewGuid().ToString("N"));
    string Feed => Path.Combine(_root, "feed");
    string Repo => Path.Combine(_root, "repo");

    public PackTests()
    {
        Directory.CreateDirectory(Feed);
        Directory.CreateDirectory(Path.Combine(Repo, "Lib", "bin", "Release"));
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* temp folder */ } }

    static string Nupkg(string folder, string id, string version)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{id}.{version}.nupkg");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = zip.CreateEntry($"{id}.nuspec");
        using var w = new StreamWriter(entry.Open());
        w.Write($"<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>{id}</id><version>{version}</version></metadata></package>");
        return path;
    }

    string Bin(string id, string version) => Nupkg(Path.Combine(Repo, "Lib", "bin", "Release"), id, version);

    [Fact]
    public async Task LoadFeed_keeps_the_highest_version_of_each_package()
    {
        Nupkg(Feed, "A", "1.0.0"); Nupkg(Feed, "A", "1.2.0"); Nupkg(Feed, "A", "1.10.0"); Nupkg(Feed, "B", "2.0.0");
        var feed = await PackageCollector.LoadFeedAsync(Feed);
        Assert.Equal(NuGetVersion.Parse("1.10.0"), feed["A"]);
        Assert.Equal(NuGetVersion.Parse("2.0.0"), feed["b"]); // ids are case-insensitive
    }

    [Fact]
    public async Task Scan_finds_a_built_package_newer_than_the_feed()
    {
        Nupkg(Feed, "A", "1.0.0");
        var path = Bin("A", "1.0.1");
        var feed = await PackageCollector.LoadFeedAsync(Feed);

        var scan = await PackageCollector.ScanRepoAsync(Repo, Feed, feed, includeNewProjects: false);

        var c = Assert.Single(scan.Candidates);
        Assert.Equal(("A", "1.0.1", "1.0.0"), (c.Id, c.Version, c.ExistingVersion));
        Assert.Equal(path, c.PackagePath);
    }

    [Fact]
    public async Task Scan_ignores_a_built_package_the_feed_already_has()
    {
        Nupkg(Feed, "A", "1.0.1");
        Bin("A", "1.0.1");
        var scan = await PackageCollector.ScanRepoAsync(Repo, Feed, await PackageCollector.LoadFeedAsync(Feed), false);
        Assert.Empty(scan.Candidates);
    }

    [Fact]
    public async Task A_package_not_in_the_feed_needs_include_new()
    {
        Nupkg(Feed, "Other", "1.0.0");
        Bin("Fresh", "1.0.0");
        var feed = await PackageCollector.LoadFeedAsync(Feed);

        Assert.Empty((await PackageCollector.ScanRepoAsync(Repo, Feed, feed, includeNewProjects: false)).Candidates);
        var c = Assert.Single((await PackageCollector.ScanRepoAsync(Repo, Feed, feed, includeNewProjects: true)).Candidates);
        Assert.Equal("(none)", c.ExistingVersion);
    }

    [Theory]
    [InlineData("2.0.0-local", "2.0.0")]
    [InlineData("1.2.0-LOCAL", "1.2.0")]
    [InlineData("1.2.3", "1.2.3")]
    [InlineData("1.2.0-beta.1", "1.2.0-beta.1")]   // intentional labels are kept
    [InlineData("1.2.0-local.5", "1.2.0-local.5")]
    public void Only_the_local_label_is_dropped_when_packing(string version, string expected) =>
        Assert.Equal(NuGetVersion.Parse(expected), PackageCollector.PackVersion(NuGetVersion.Parse(version), local: false));

    [Theory]
    [InlineData("2.0.0", "2.0.0-local")]
    [InlineData("2.0.0-local", "2.0.0-local")]
    [InlineData("1.2.0-beta.1", "1.2.0-beta.1")]   // already labelled: kept
    public void With_local_builds_on_a_release_version_gets_the_local_label(string version, string expected) =>
        Assert.Equal(NuGetVersion.Parse(expected), PackageCollector.PackVersion(NuGetVersion.Parse(version), local: true));

    [Fact]
    public async Task A_local_build_in_bin_is_not_collected()
    {
        Nupkg(Feed, "A", "1.0.0");
        Bin("A", "2.0.0-local");
        var scan = await PackageCollector.ScanRepoAsync(Repo, Feed, await PackageCollector.LoadFeedAsync(Feed), includeNewProjects: true);
        Assert.Empty(scan.Candidates);
    }

    [Fact]
    public async Task A_local_build_in_bin_is_collected_when_local_builds_are_wanted()
    {
        Nupkg(Feed, "A", "1.0.0");
        Bin("A", "2.0.0-local");
        var scan = await PackageCollector.ScanRepoAsync(Repo, Feed, await PackageCollector.LoadFeedAsync(Feed), includeNewProjects: false, localSuffix: true);
        Assert.Equal("2.0.0-local", Assert.Single(scan.Candidates).Version);
    }

    [Fact]
    public async Task Pack_collects_a_built_package_into_the_feed()
    {
        Nupkg(Feed, "A", "1.0.0");
        var built = Bin("A", "1.0.1");
        var feed = await PackageCollector.LoadFeedAsync(Feed);
        var scan = await PackageCollector.ScanRepoAsync(Repo, Feed, feed, false);

        var results = await PackageCollector.PackAsync(scan.Candidates, Feed);

        Assert.Equal("Collected", Assert.Single(results).Status);
        Assert.True(File.Exists(Path.Combine(Feed, "A.1.0.1.nupkg")));
        Assert.False(File.Exists(built));
        Assert.Equal(NuGetVersion.Parse("1.0.1"), (await PackageCollector.LoadFeedAsync(Feed))["A"]);
    }

    [Fact]
    public async Task Collecting_a_package_that_is_already_in_the_feed_fails_without_overwriting()
    {
        Nupkg(Feed, "A", "1.0.1");
        var built = Bin("A", "1.0.1");
        var results = await PackageCollector.PackAsync([new PackCandidate("A", "1.0.1", "1.0.0", built, built)], Feed);
        Assert.StartsWith("Failed", Assert.Single(results).Status);
    }

    [Fact]
    public void Publish_config_reads_the_token_from_an_environment_variable()
    {
        var config = PackageCollector.NuGetConfig("me", "TOKEN_VAR");
        Assert.Contains("https://nuget.pkg.github.com/me/index.json", config);
        Assert.Contains("%TOKEN_VAR%", config);
    }

    [Fact]
    public async Task Publish_dry_run_lists_the_latest_version_without_pushing()
    {
        Nupkg(Feed, "A", "1.0.0"); Nupkg(Feed, "A", "1.1.0"); Nupkg(Feed, "Skip", "9.0.0");
        var results = await PackageCollector.PublishAsync(["A"], Feed, "owner", "t", dryRun: true);
        var r = Assert.Single(results);
        Assert.Equal(("A", "1.1.0", "Would publish"), (r.Id, r.Version, r.Status));
    }

    [Fact]
    public async Task Publish_reports_ids_that_are_not_in_the_feed()
    {
        Nupkg(Feed, "Other", "1.0.0");
        var results = await PackageCollector.PublishAsync(["Missing"], Feed, "owner", "token-123");
        var r = Assert.Single(results);
        Assert.StartsWith("Failed: not in the feed", r.Status);
        Assert.DoesNotContain("token-123", r.Status);
    }
}

public sealed class AnalysisTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "RepoSyncAnalysis-" + Guid.NewGuid().ToString("N"));
    string Repo => Path.Combine(_root, "repo");
    string Feed => Path.Combine(_root, "feed");

    public AnalysisTests() { Directory.CreateDirectory(Repo); Directory.CreateDirectory(Feed); }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* temp folder */ } }

    string Project(string name, string properties, string items = "")
    {
        var dir = Path.Combine(Repo, name);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name + ".csproj");
        File.WriteAllText(path, $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework>{properties}</PropertyGroup>{items}</Project>");
        return path;
    }

    static readonly IReadOnlyDictionary<string, NuGetVersion> NoFeed = new Dictionary<string, NuGetVersion>();

    [Fact]
    public async Task Explains_why_each_project_is_or_is_not_a_library()
    {
        Project("Lib", "<Version>1.2.0</Version>");
        Project("App", "<OutputType>Exe</OutputType>");
        Project("Off", "<IsPackable>false</IsPackable>");
        Project("Tests", "", "<ItemGroup><PackageReference Include=\"Microsoft.NET.Test.Sdk\" Version=\"17.0.0\" /></ItemGroup>");

        var a = await PackageCollector.AnalyseRepoAsync(Repo, Feed, NoFeed, includeNewProjects: true);

        string Kind(string n) => a.Projects.Single(p => Path.GetFileNameWithoutExtension(p.Path) == n).Kind;
        Assert.Equal("Library", Kind("Lib"));
        Assert.Equal("Executable", Kind("App"));
        Assert.Equal("Not packable", Kind("Off"));
        Assert.Equal("Not packable", Kind("Tests"));
        var lib = a.Projects.Single(p => p.Kind == "Library");
        Assert.Equal(("Lib", "1.2.0", "1.2.0"), (lib.Id, lib.Version, lib.PackVersion));
        Assert.Contains("IsPackable is false", a.Projects.Single(p => p.Path.EndsWith("Off.csproj")).Why);
        Assert.Contains("test project", a.Projects.Single(p => p.Path.EndsWith("Tests.csproj")).Why);
        Assert.Contains("Exe or WinExe", a.Projects.Single(p => p.Path.EndsWith("App.csproj")).Why);
    }

    [Fact]
    public async Task Pack_version_follows_the_local_label_setting()
    {
        Project("Lib", "<Version>2.0.0-local</Version>");
        Assert.Equal("2.0.0", (await PackageCollector.AnalyseRepoAsync(Repo, Feed, NoFeed, true)).Projects.Single().PackVersion);
        Assert.Equal("2.0.0-local", (await PackageCollector.AnalyseRepoAsync(Repo, Feed, NoFeed, true, localSuffix: true)).Projects.Single().PackVersion);
    }

    [Fact]
    public async Task Two_projects_with_one_package_id_are_flagged()
    {
        Project("A", "<PackageId>Same</PackageId>");
        Project("B", "<PackageId>Same</PackageId>");
        var a = await PackageCollector.AnalyseRepoAsync(Repo, Feed, NoFeed, true);
        Assert.All(a.Projects, p => Assert.Equal("Library (duplicate ID)", p.Kind));
    }

    [Fact]
    public async Task Lists_packages_built_into_bin_and_the_pack_candidates()
    {
        Project("Lib", "<Version>1.2.0</Version>");
        var bin = Path.Combine(Repo, "Lib", "bin", "Release");
        Directory.CreateDirectory(bin);
        using (var zip = ZipFile.Open(Path.Combine(bin, "Lib.1.1.0.nupkg"), ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("Lib.nuspec").Open()))
            w.Write("<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>Lib</id><version>1.1.0</version></metadata></package>");

        var a = await PackageCollector.AnalyseRepoAsync(Repo, Feed, NoFeed, true);

        Assert.Equal("1.1.0", Assert.Single(a.BuiltPackages).Version.ToNormalizedString());
        Assert.Contains(a.Candidates, c => c.Id == "Lib" && c.Version == "1.2.0");
    }
}

public class PackageRowTests
{
    static NuGetVersion? V(string? s) => s == null ? null : NuGetVersion.Parse(s);

    [Theory]
    [InlineData("1.0.0", null, null, false, "Not in the feed: Pack makes the first package")]
    [InlineData("1.1.0", "1.0.0", null, false, "Ahead of the feed: Pack")]
    [InlineData("1.0.0", "1.0.0", null, false, "In the feed")]
    [InlineData("0.9.0", "1.0.0", null, false, "The project is behind the feed")]
    [InlineData("1.0.0", "1.0.0", null, true, "Not on GitHub: Publish")]
    [InlineData("1.0.0", "1.0.0", "0.9.0", true, "Feed is ahead of GitHub: Publish")]
    [InlineData("1.0.0", "1.0.0", "1.0.0", true, "Up to date")]
    [InlineData("1.0.0", "1.0.0", "1.1.0", true, "GitHub is ahead of the feed")]
    public void Status_says_what_needs_doing(string pack, string? feed, string? github, bool known, string expected) =>
        Assert.Equal(expected, PackageRow.Describe(V(pack), V(feed), V(github), known));

    [Fact]
    public void GitHub_column_shows_the_newest_version_and_count_or_why_it_is_unknown()
    {
        var row = new PackageRow { Id = "A", PackVersion = V("1.0.0"), FeedVersion = V("1.0.0") };
        Assert.Equal("…", row.GitHub);                                 // not looked up yet
        row.SetGitHub([V("1.0.0")!, V("1.2.0")!], null);
        Assert.Equal("1.2.0  (2)", row.GitHub);
        row.SetGitHub([], null);
        Assert.Equal("—", row.GitHub);
        Assert.Equal("Not on GitHub: Publish", row.Status);
        row.SetGitHub(null, "no token");
        Assert.Equal("? (no token)", row.GitHub);
        Assert.Equal("In the feed", row.Status);
    }
}

public class PackageStateTests
{
    static NuGetVersion V(string s) => NuGetVersion.Parse(s);
    static PackageRow Row(string pack, string? feed, string source = "Matches the code: …") =>
        new() { Id = "A", ProjectVersion = pack, PackVersion = V(pack), FeedVersion = feed == null ? null : V(feed), Source = source };

    [Fact]
    public void One_glance_state_follows_the_feed_GitHub_and_code()
    {
        var row = Row("1.0.0", "1.0.0");
        Assert.Equal("…", row.State.Glyph);                          // GitHub not looked up yet
        row.SetGitHub([V("1.0.0")], null);
        Assert.Equal(("✔", StateChip.Green), (row.State.Glyph, row.State.Color));

        row.SetGitHub([], null);                                      // not on GitHub: needs publishing
        Assert.Equal(("○", "⇪"), (row.GitHubChip.Glyph, row.State.Glyph));

        row.SetGitHub([V("1.1.0")], null);                            // GitHub ahead of the project: look at it
        Assert.Equal(("⚠", "⚠"), (row.GitHubChip.Glyph, row.State.Glyph));

        row.SetGitHub(null, "no token");
        Assert.Equal("?", row.GitHubChip.Glyph);
    }

    [Fact]
    public void Changed_code_outranks_publishing_and_a_missing_feed_package_needs_publishing()
    {
        var changed = Row("1.0.0", "1.0.0", "Code has changed: 2 commits …");
        changed.SetGitHub([V("1.0.0")], null);
        Assert.Equal(("✎", StateChip.Amber), (changed.State.Glyph, changed.State.Color));

        var first = Row("1.0.0", null);
        first.SetGitHub([], null);
        Assert.Equal(("○", "⇪"), (first.FeedChip.Glyph, first.State.Glyph));

        var behind = Row("1.0.0", "0.9.0");
        behind.SetGitHub([V("0.9.0")], null);
        Assert.Equal(("⇪", "⇪"), (behind.FeedChip.Glyph, behind.State.Glyph));
    }

    [Fact]
    public void The_tooltip_carries_the_detail_the_card_leaves_out()
    {
        var row = Row("1.0.0", "1.0.0", "Matches the code: 1.0.0 (tagged v1.0.0 abc1234) and nothing in Lib/ has changed since.");
        row.SetGitHub([V("1.0.0"), V("0.9.0")], null);
        Assert.Contains("GitHub Packages: 1.0.0 (2 versions)", row.Tip);
        Assert.Contains("tagged v1.0.0", row.Tip);
    }

    [Theory]
    [InlineData("Library", "▤")]
    [InlineData("Executable", "▶")]
    [InlineData("Not packable", "⊘")]
    [InlineData("Library (duplicate ID)", "⚠")]
    public void Projects_get_a_symbol_for_their_kind(string kind, string glyph)
    {
        var p = new ProjectRow("src\\Lib\\Lib.csproj", kind, "Lib", "1.0.0", "1.0.0", "why");
        Assert.Equal(glyph, p.Glyph);
        Assert.Equal("Lib", p.Name);
        Assert.Contains("src\\Lib\\Lib.csproj", p.Tip);
    }
}
