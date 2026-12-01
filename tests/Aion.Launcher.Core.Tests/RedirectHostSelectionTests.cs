using Aion.Launcher;

namespace Aion.Launcher.Core.Tests;

public sealed class RedirectHostSelectionTests
{
    static LauncherConfig SampleConfig() =>
        new("Test", "https://example", "127.0.0.1", 8087, "test");

    [Fact]
    public void Private_client_keeps_six_host_default()
    {
        var config = SampleConfig();
        var version = ClientVersions.Selected(config, ClientVersion.Legacy209Id);
        Assert.False(version.IsSteam);
        Assert.False(RedirectHostSelection.IncludeConfigHosts(version, config));
        Assert.False(RedirectHostSelection.IncludeConfigHosts(version, config with { RedirectConfigHosts = null }));
    }

    [Fact]
    public void Steam_clients_auto_include_config_hosts()
    {
        var config = SampleConfig();
        foreach (var id in new[] { ClientVersion.SteamLatestId, ClientVersion.DefaultId })
        {
            var version = ClientVersions.Selected(config, id);
            Assert.True(version.IsSteam);
            Assert.True(RedirectHostSelection.IncludeConfigHosts(version, config));
        }
    }

    [Fact]
    public void Explicit_json_overrides_auto()
    {
        var config = SampleConfig() with { RedirectConfigHosts = true };
        var version = ClientVersions.Selected(config);
        Assert.True(RedirectHostSelection.IncludeConfigHosts(version, config));
        Assert.True(RedirectHostSelection.IncludeConfigHosts(version, config with { RedirectConfigHosts = true }));

        var steam = ClientVersions.Selected(config, ClientVersion.SteamLatestId);
        Assert.False(RedirectHostSelection.IncludeConfigHosts(steam, SampleConfig() with { RedirectConfigHosts = false }));
    }
}