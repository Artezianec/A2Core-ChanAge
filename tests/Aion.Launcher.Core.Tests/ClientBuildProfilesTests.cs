using Aion.Core;
using Aion.Launcher;

namespace Aion.Launcher.Core.Tests;

public sealed class ClientBuildProfilesTests
{
    [Fact]
    public void Profile_table_includes_2_0_12_without_aes_key()
    {
        var v212 = ClientBuildProfiles.Get("2.0.12.0");
        Assert.Equal("26728906", v212.SteamBuildId);
        Assert.Null(v212.AesPakKeyHex);
        Assert.True(v212.ProtocolVerified);
    }

    [Fact]
    public void Profile_table_pins_2_0_13_and_keeps_2_0_9_legacy()
    {
        Assert.Equal("2.0.13", ClientBuildProfiles.DefaultVersionId);
        Assert.Equal("2.0.13", ClientVersion.DefaultId);
        Assert.True(ClientBuildProfiles.Default.PinnedDefault);
        Assert.Equal(
            "06038ef544b6007614f8574f1b7c2a3f0d565f74cdcc1b366b4ea1a17b97cbff",
            ClientBuildProfiles.Default.AesPakKeyHex);

        var legacy = ClientBuildProfiles.Get("2.0.9.0");
        Assert.Equal("26262663", legacy.SteamBuildId);
        Assert.False(legacy.PinnedDefault);
        Assert.Null(legacy.AesPakKeyHex);
    }

    [Fact]
    public void Default_launcher_selection_stays_on_default_profile()
    {
        var config = SampleConfig() with { SelectedClientVersion = null };
        var selected = ClientVersions.Selected(config);
        Assert.Equal(ClientBuildProfiles.DefaultVersionId, selected.Id);
        Assert.True(selected.IsSteam);
        Assert.Equal(ClientBuildProfiles.DefaultVersionId, ClientVersions.Selected(config, "nope").Id);
    }

    [Fact]
    public void Legacy_private_client_is_selectable_without_changing_default()
    {
        var config = SampleConfig();
        var versions = ClientVersions.All(config);
        Assert.Equal(ClientBuildProfiles.DefaultVersionId, versions[0].Id);
        Assert.Contains(versions, v => v.Id == ClientBuildProfiles.LegacyVersionId && !v.IsSteam);
        var picked = ClientVersions.Selected(config, ClientBuildProfiles.LegacyVersionId);
        Assert.Equal(ClientBuildProfiles.LegacyVersionId, picked.Id);
        Assert.False(picked.IsSteam);
        Assert.Equal(ClientBuildProfiles.DefaultVersionId, ClientVersions.Selected(config).Id);
    }

    [Fact]
    public void Unknown_client_version_falls_back_to_pinned_profile()
    {
        Assert.Equal(ClientBuildProfiles.DefaultVersionId, ClientBuildProfiles.NormalizeId("steam-latest"));
        Assert.Equal(ClientBuildProfiles.DefaultVersionId, ClientBuildProfiles.NormalizeId("2.0.99"));
        Assert.Equal("2.0.13", ClientBuildProfiles.NormalizeId("2.0.13"));
    }

    static LauncherConfig SampleConfig() =>
        new("Test", "https://example", "127.0.0.1", 8087, "test");
}