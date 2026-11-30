using System.Text.Json;
using Xunit;

namespace RepoSync.Tests;

public class SettingsTests
{
    [Fact]
    public void Tokens_are_stored_encrypted_and_never_as_plain_text_in_json()
    {
        var s = new Settings { Profile = "me", Token = "ghp_read", PublishToken = "ghp_write" };
        var json = JsonSerializer.Serialize(s);

        Assert.DoesNotContain("ghp_read", json);
        Assert.DoesNotContain("ghp_write", json);
        Assert.Contains("ProtectedToken", json);

        var back = JsonSerializer.Deserialize<Settings>(json)!;
        Assert.Equal("ghp_read", back.Token);
        Assert.Equal("ghp_write", back.PublishToken);
    }

    [Fact]
    public void Computed_columns_are_not_saved()
    {
        var json = JsonSerializer.Serialize(new RepoItem { Name = "r", Status = "OK", RemoteState = "Up to date" });
        Assert.DoesNotContain("StatusIcon", json);
        Assert.DoesNotContain("\"Message\"", json);
        Assert.Contains("\"Status\"", json);
    }
}
