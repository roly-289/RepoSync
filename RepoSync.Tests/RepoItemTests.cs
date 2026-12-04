using NuGetCollector;
using Xunit;

namespace RepoSync.Tests;

public class RepoItemTests
{
    static RepoItem Item(string status = "", string remote = "") => new() { Name = "r", Status = status, RemoteState = remote };

    [Theory]
    [InlineData("", "", "")]
    [InlineData("Working…", "", "…")]
    [InlineData("", "Checking…", "…")]
    [InlineData("OK", "", "✔")]
    [InlineData("OK — updated", "Up to date", "✔")]
    [InlineData("", "Up to date", "✔")]
    [InlineData("", "Not cloned", "–")]
    [InlineData("", "Behind 2", "↻")]
    [InlineData("", "Ahead 1", "↻")]
    [InlineData("", "Fetch failed: boom", "✘")]
    [InlineData("Pull failed on dev: x", "Up to date", "✘")]
    [InlineData("Publish failed: x", "", "✘")]
    public void StatusIcon(string status, string remote, string icon) => Assert.Equal(icon, Item(status, remote).StatusIcon);

    [Theory]
    [InlineData("", "", "")]
    [InlineData("Working…", "Behind 1", "Working…")]
    [InlineData("", "Checking…", "Checking…")]
    [InlineData("Pull failed on dev: x", "Up to date", "Pull failed on dev: x")]
    [InlineData("OK", "Behind 2 · newer branch: dev", "Behind 2 · newer branch: dev")]
    [InlineData("OK", "", "Synced")]
    [InlineData("OK — no changes", "Up to date", "No changes")]
    [InlineData("OK — updated", "", "Updated")]
    [InlineData("", "Up to date", "Up to date")]
    public void Message(string status, string remote, string message) => Assert.Equal(message, Item(status, remote).Message);

    [Fact]
    public void Detail_joins_status_and_remote() => Assert.Equal("OK\nUp to date", Item("OK", "Up to date").Detail);

    [Fact]
    public void LastUpdatedText_is_relative()
    {
        var today = DateTime.Today;
        Assert.Equal("", new RepoItem().LastUpdatedText);
        Assert.Equal(today.AddHours(9).AddMinutes(5).ToString("HH:mm"), new RepoItem { LastUpdated = today.AddHours(9).AddMinutes(5) }.LastUpdatedText);
        Assert.Equal("Yesterday", new RepoItem { LastUpdated = today.AddDays(-1).AddHours(8) }.LastUpdatedText);
        Assert.Equal(today.AddDays(-3).ToString("dddd"), new RepoItem { LastUpdated = today.AddDays(-3) }.LastUpdatedText);
        Assert.Equal(today.AddDays(-30).ToString("dd MMM yyyy"), new RepoItem { LastUpdated = today.AddDays(-30) }.LastUpdatedText);
    }

    [Fact]
    public void Hold_keeps_the_displayed_text_while_the_value_changes()
    {
        var r = new RepoItem { Branch = "a" };
        Assert.Equal("a", r.BranchShown);
        r.Hold = true;
        r.Branch = "b";
        Assert.Equal("a", r.BranchShown);
        r.Hold = false;
        r.Branch = "c";
        Assert.Equal("c", r.BranchShown);
    }

    [Fact]
    public void Property_changes_are_raised_for_computed_columns()
    {
        var r = new RepoItem();
        var raised = new List<string?>();
        r.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        r.Status = "OK";
        Assert.Contains("StatusIcon", raised);
        Assert.Contains("Message", raised);
    }

    // ---- Pack / Publish / Open button state ----

    [Theory]
    [InlineData(PackPhase.Unknown, false, false)]
    [InlineData(PackPhase.Scanning, false, true)]
    [InlineData(PackPhase.None, true, true)]      // enabled so a first package can be made
    [InlineData(PackPhase.Ready, true, true)]
    [InlineData(PackPhase.Packing, false, false)]
    public void Button_state_follows_the_pack_phase(PackPhase phase, bool packEnabled, bool publishEnabled)
    {
        var r = new RepoItem();
        r.SetPack(phase);
        Assert.Equal(packEnabled, r.PackEnabled);
        Assert.Equal(publishEnabled, r.PublishEnabled);
        Assert.Equal(phase is PackPhase.Scanning or PackPhase.Packing, r.PackBusy);
    }

    [Fact]
    public void Publish_is_disabled_while_publishing()
    {
        var r = new RepoItem();
        r.SetPack(PackPhase.None);
        r.PublishBusy = true;
        Assert.False(r.PublishEnabled);
        r.PublishBusy = false;
        Assert.True(r.PublishEnabled);
    }

    [Fact]
    public void PackText_and_tip()
    {
        var candidates = new[]
        {
            new PackCandidate("A", "1.0.1", "1.0.0", "a.csproj"),
            new PackCandidate("B", "2.0.0", "(none)", "b.nupkg", "b.nupkg"),
        };
        var r = new RepoItem();
        r.SetPack(PackPhase.Ready, candidates);
        Assert.Equal("Publish (2)", r.PackText);
        Assert.Contains("A: 1.0.0 → 1.0.1", r.PackTip);
        Assert.Contains("B: (none) → 2.0.0 (built, in bin)", r.PackTip);
        r.SetPack(PackPhase.Packing, candidates);
        Assert.Equal("Publishing…", r.PackText);
    }

    [Fact]
    public void Vertical_mode_shows_symbols_for_pack()
    {
        try
        {
            RepoItem.Compact = true;
            var r = new RepoItem();
            r.SetPack(PackPhase.Ready, [new PackCandidate("A", "1.0.1", "1.0.0", "a.csproj")]);
            Assert.Equal("⇪1", r.PackText);
            r.SetPack(PackPhase.Packing);
            Assert.Equal("…", r.PackText);
        }
        finally { RepoItem.Compact = false; }
    }

    [Fact]
    public void DefaultSolution_prefers_the_one_named_after_the_repo()
    {
        var r = new RepoItem { Name = "Foo" };
        r.SetSolutions([@"c:\x\Other.sln", @"c:\x\Foo.slnx"]);
        Assert.Equal(@"c:\x\Foo.slnx", r.DefaultSolution());
        Assert.True(r.HasManySolutions);
        r.SetSolutions([@"c:\x\Only.sln"]);
        Assert.Equal(@"c:\x\Only.sln", r.DefaultSolution());
        Assert.False(r.HasManySolutions);
        r.SetSolutions([]);
        Assert.Null(r.DefaultSolution());
        Assert.False(r.OpenEnabled);
    }
}
