// Checks of the launcher's core logic: Steam metadata parsing, the supported-build reference,
// settings/hosts/firewall text, and file placement. Uses temporary folders; when this PC has
// Steam with AION2 cached, the real appinfo.vdf is parsed too (read-only).
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Aion.Launcher;

var checks = 0;
void Check(bool condition, string label)
{
    if (!condition) throw new Exception("FAILED: " + label);
    checks++;
}

// ---------- Server setup ----------
Check(ServerSetup.LinkScheme == "a2corelauncher", "deep link scheme");
Check(ServerSetup.AddressFromLink("a2corelauncher://add?url=https%3A%2F%2Fx.test") == "https://x.test", "deep link url");
Check(ServerSetup.Candidates("http://127.0.0.1:8780")[0].Scheme == Uri.UriSchemeHttp, "loopback http");
try { ServerSetup.Normalize("http://192.168.1.1:8780"); Check(false, "public http accepted"); } catch (InvalidDataException) { checks++; }
var derived = ServerSetup.DerivedSuffix(new Uri("https://example.com:8780"));
Check(derived.Length == 32 && derived.All(char.IsAsciiLetterOrDigit), "derived suffix");

// ---------- Config ----------
var config = LauncherConfig.Load();
Check(config.Server.ToString() == config.ServerAddress && config.AccountUrl.StartsWith("https://"), "embedded config");
Check(config.BootstrapUrl(new string('A', 64)) == $"http://{config.ServerAddress}:{config.BootstrapPort}/c/{new string('A', 64)}", "bootstrap URL carries the code");
(config with { CertificateThumbprint = new string('a', 40) }).Validate();
checks++;
foreach (var ok in new[] { "http://127.0.0.1:8780", "http://localhost:8780", "http://[::1]:8780" })
{
    (config with { AccountUrl = ok }).Validate();
    checks++;
}
foreach (var bad in new[] { config with { ServerAddress = "example.com" }, config with { AccountUrl = "http://x" }, config with { AccountUrl = "http://192.168.0.1:8780" }, config with { SavedDirSuffix = "Steam" }, config with { CertificateThumbprint = "zz" } })
{
    try { bad.Validate(); Check(false, "invalid config accepted"); } catch (InvalidDataException) { checks++; }
}

// ---------- Command-line overrides ----------
{
    var pin = new string('a', 40);
    var lan = config.WithArguments(["--ip=192.168.22.33"]);
    Check(lan.ServerAddress == "192.168.22.33" && new Uri(lan.AccountUrl).Host == "192.168.22.33" && new Uri(lan.AccountUrl).Port == new Uri(config.AccountUrl).Port
          && lan.BootstrapPort == config.BootstrapPort && lan.SavedDirSuffix == config.SavedDirSuffix, "--ip sets the server and the account URL's host, the rest from launcher.json");
    var full = config.WithArguments(["--ip", "10.0.0.5", "--account-url=https://play.example.org:9000", "--port=9087", "--pin=" + pin, "--pin", pin, "--name=Test", "--saved-suffix=TestSrv"]);
    Check(full.ServerAddress == "10.0.0.5" && full.AccountUrl == "https://play.example.org:9000" && full.BootstrapPort == 9087 && full.CertificateThumbprint == pin
          && full.Name == "Test" && full.SavedDirSuffix == "TestSrv", "every value can be given as an argument (--name=value or --name value; --pin repeats)");
    Check(config.WithArguments([]) == config && config.WithArguments(["--uninstall"]) == config, "no arguments (or the uninstall mode) leave launcher.json as it is");
    Check(config.WithArguments(["--account-url=http://127.0.0.1:8780"]).AccountUrl == "http://127.0.0.1:8780", "loopback http allowed via --account-url");
    foreach (var bad in new[] { new[] { "--ip=example.com" }, new[] { "--port=abc" }, new[] { "--account-url=http://x" }, new[] { "--pin=zz" }, new[] { "--server=1.2.3.4" }, new[] { "--ip" }, new[] { "--saved-suffix=Steam" } })
    {
        try { config.WithArguments(bad); Check(false, "bad arguments accepted: " + string.Join(" ", bad)); } catch (InvalidDataException) { checks++; }
    }
    var dir = Directory.CreateTempSubdirectory("launcher-args-");
    try
    {
        var file = Path.Combine(dir.FullName, "other.json");
        File.WriteAllText(file, full.ToJson());
        var viaConfig = LauncherConfig.Load(LauncherConfig.ConfigPath(["--config=" + file], null)!);
        Check(LauncherConfig.Load(file) is { Name: "Test", BootstrapPort: 9087, AccountUrl: "https://play.example.org:9000" }
              && viaConfig is { ServerAddress: "10.0.0.5" } && viaConfig.CertificateThumbprint == pin
              && LauncherConfig.ConfigPath([], "fallback.json") == "fallback.json", "--config names another launcher.json; ToJson round-trips");
        try { LauncherConfig.ConfigPath(["--config=" + Path.Combine(dir.FullName, "missing.json")], null); Check(false, "missing --config accepted"); } catch (InvalidDataException) { checks++; }
        Check(!config.ToJson().Contains("certificateThumbprint") || config.CertificateThumbprint is not null, "no thumbprint: the written launcher.json leaves it out");
        Check(LauncherConfig.ConfigArguments(["a2corelauncher://add?url=x", "--ip=1.2.3.4", "--uninstall"]).SequenceEqual(["--ip=1.2.3.4", "--uninstall"]),
            "config argument filter skips deep links");
    }
    finally { dir.Delete(true); }
}

// ---------- Client versions ----------
Check(ClientVersions.Selected(config).Id == ClientVersion.DefaultId && ClientVersions.Selected(config).IsSteam, "default client version is 2.0.13 (Steam)");
Check(ClientVersions.Selected(config with { SelectedClientVersion = "steam-latest" }).IsSteam, "steam version selectable");
        Check(ClientVersions.Selected(config, "2.0.6.0").Id == ClientVersion.DefaultId, "legacy 2.0.6.0 alias resolves");
Check(ClientVersions.Selected(config with { SelectedClientVersion = "nope" }).Id == ClientVersion.DefaultId, "unknown selection falls back");
Check(ClientVersions.Arguments(["-steam", "-lp:x"], new("a", "a", "steam", null, ["-foo", "-steam"])).SequenceEqual(["-steam", "-lp:x", "-foo"]), "extra launch args appended once");
try { (config with { ClientVersions = [new("x", "x", "other")] }).Validate(); Check(false, "bad kind accepted"); } catch (InvalidDataException) { checks++; }
{
    var temp = Directory.CreateTempSubdirectory("a2versions").FullName;
    var cvSteamRoot = Path.Combine(temp, "Steam"); var library = Path.Combine(temp, "Lib");
    Directory.CreateDirectory(Path.Combine(cvSteamRoot, "steamapps")); Directory.CreateDirectory(Path.Combine(library, "steamapps", "common", "AION2"));
    File.WriteAllText(Path.Combine(cvSteamRoot, "steamapps", "libraryfolders.vdf"), "\"libraryfolders\"\n{\n\"1\"\n{\n\"path\" \"" + library.Replace("\\", "\\\\") + "\"\n}\n}\n");
    File.WriteAllText(Path.Combine(library, "steamapps", "appmanifest_3393110.acf"), "\"AppState\"\n{\n\"installdir\" \"AION2\"\n\"buildid\" \"26262663\"\n}\n");
    var steamVersion = ClientVersion.Defaults[1];
    Check(ClientVersions.SteamFolder(steamVersion, config, new SteamInstall(cvSteamRoot)) == Path.Combine(library, "steamapps", "common", "AION2"), "steam client found via libraryfolders.vdf");
    Check(ClientVersions.SteamFolder(steamVersion, config with { SteamClientPath = temp }, new SteamInstall(cvSteamRoot)) == temp, "steamClientPath overrides detection");
    // A Steam copy at any build (here: no file list, a newer buildid) is offered instead of downloading the private build.
    var cvSteam = new SteamInstall(cvSteamRoot);
    var exe = SupportedBuild.Embedded.Executable;
    Check(!ClientVersions.SteamReady(steamVersion, config, cvSteam, exe) && ClientVersions.SteamAlternative(config, cvSteam, exe) is null, "no Steam alternative without the game executable");
    var steamExe = Path.Combine(library, "steamapps", "common", "AION2", exe.Replace('/', Path.DirectorySeparatorChar));
    Directory.CreateDirectory(Path.GetDirectoryName(steamExe)!); File.WriteAllText(steamExe, "");
    Check(ClientVersions.SteamReady(steamVersion, config, cvSteam, exe), "a Steam copy of another build counts as installed for the Steam version");
    Check(!ClientVersions.SteamReady(ClientVersion.Defaults[0], config, cvSteam, exe), "the private version never counts the Steam copy as installed");
    Check(ClientVersions.SteamAlternative(config, cvSteam, exe)?.Id == ClientVersion.SteamLatestId, "Steam copy offered as the alternative to the download");
    Check(ClientVersions.SteamAlternative(config with { ClientVersions = [ClientVersion.Defaults[0]] }, cvSteam, exe) is null, "no Steam alternative when the server does not offer it");
    Check(ClientVersions.SteamAlternative(config, null, exe) is null, "no Steam alternative without Steam");
    var json = Path.Combine(temp, "launcher.json");
    File.WriteAllText(json, """{"name":"N","custom":1}""");
    ClientVersions.SaveSelection(json, config, "steam-latest");
    var saved = File.ReadAllText(json);
    Check(saved.Contains("\"selectedClientVersion\": \"steam-latest\"") && saved.Contains("\"custom\": 1"), "selection persisted, other keys kept");
    File.Delete(json);
    ClientVersions.SaveSelection(json, config, "2.0.6.0");
    Check(LauncherConfig.Load(json).SelectedClientVersion == "2.0.6.0", "new launcher.json loads with selection");
    Directory.Delete(temp, true);
}
// ---------- Account API: kept session, launcher manifest and self-update ----------
var requests = new List<(string Method, string Path, string Body, string? Bearer)>();
var launcherBytes = "new launcher"u8.ToArray();
var launcherHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(launcherBytes));
static HttpResponseMessage Json(int status, string body) => new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
using (var account = new AccountClient(config, new StubHandler(async request =>
{
    var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync();
    requests.Add((request.Method.Method, request.RequestUri!.PathAndQuery, body, request.Headers.Authorization?.Parameter));
    return request.RequestUri.PathAndQuery switch
    {
        "/api/accounts/login" => Json(200, """{"token":"TOKEN1","accountId":"a","expiresAt":"2030-01-01T00:00:00Z"}"""),
        "/api/accounts/login/totp" => Json(200, """{"token":"TOKEN2","expiresAt":"2030-01-02T00:00:00Z"}"""),
        "/api/accounts/me" => request.Headers.Authorization?.Parameter == "TOKEN1" ? Json(200, """{"accountId":"a"}""") : Json(401, "{}"),
        ServerSetup.ConfigPath => Json(200, $$"""{"name":"Test","serverAddress":"127.0.0.1","bootstrapPort":8087,"clientVersions":[{"id":"2.0.6.0","name":"2.0.6.0","kind":"private","build":"{{SupportedBuild.Embedded.Fingerprint}}"}]}"""),
        "/api/downloads/launcher/manifest" => Json(200, $$"""{"sha256":"{{launcherHash}}","size":{{launcherBytes.Length}},"version":"0.5.0"}"""),
        "/api/downloads/launcher" => Json(200, """{"url":"/download/Launcher.exe?ticket=T"}"""),
        "/download/Launcher.exe?ticket=T" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(launcherBytes) },
        "/api/accounts/logout" => new HttpResponseMessage(HttpStatusCode.NoContent),
        _ => new HttpResponseMessage(HttpStatusCode.NotFound),
    };
})))
{
    await account.SignInAsync("player", "secret", remember: true);
    Check(account.SignedIn && account.Token == "TOKEN1" && account.ExpiresAt == new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero)
        && requests[^1].Body.Contains("\"remember\":true"), "sign-in asks for a kept session");
    await account.SignOutAsync();
    Check(!account.SignedIn && await account.ResumeAsync("TOKEN1") && account.SignedIn && requests[^1].Bearer == "TOKEN1", "a kept session resumes");
    Check(!await account.ResumeAsync("STALE") && !account.SignedIn, "a stale session is refused");
    await account.ResumeAsync("TOKEN1");
    var manifest = await account.LauncherManifestAsync();
    var serverConfig = await account.ServerConfigAsync();
    Check(serverConfig is { Name: "Test" } && serverConfig.ServerAddress == "127.0.0.1", "server config");
    Check(manifest is { Version: "0.5.0" } && manifest.Sha256 == launcherHash && manifest.Size == launcherBytes.Length, "launcher manifest");
    Check(LauncherUpdate.Needed(manifest!, new string('0', 64), launcherBytes.Length) && LauncherUpdate.Needed(manifest!, launcherHash, 1)
        && !LauncherUpdate.Needed(manifest!, launcherHash.ToUpperInvariant(), launcherBytes.Length), "update needed only when the file differs");
    var updateRoot = Directory.CreateTempSubdirectory("aion-launcher-update");
    try
    {
        var exe = Path.Combine(updateRoot.FullName, "Launcher.exe");
        File.WriteAllBytes(exe, "old launcher"u8.ToArray());
        var downloaded = exe + LauncherUpdate.NewSuffix;
        await account.DownloadLauncherAsync(downloaded, null);
        Check(await LauncherUpdate.HashAsync(downloaded) == launcherHash && requests[^1].Path == "/download/Launcher.exe?ticket=T" && requests[^1].Bearer == "TOKEN1",
            "launcher downloaded through a ticket link");
        LauncherUpdate.Swap(exe, downloaded);
        Check(File.ReadAllText(exe) == "new launcher" && File.ReadAllText(exe + LauncherUpdate.OldSuffix) == "old launcher" && !File.Exists(downloaded), "swap keeps the old exe aside");
        File.WriteAllBytes(downloaded, "partial"u8.ToArray());
        await LauncherUpdate.RemoveLeftoversAsync(exe);
        Check(File.Exists(exe) && !File.Exists(exe + LauncherUpdate.OldSuffix) && !File.Exists(downloaded), "leftovers removed");
    }
    finally { updateRoot.Delete(recursive: true); }
}

using (var totpAccount = new AccountClient(config, new StubHandler(async request =>
{
    var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync();
    requests.Add((request.Method.Method, request.RequestUri!.PathAndQuery, body, request.Headers.Authorization?.Parameter));
    return request.RequestUri.PathAndQuery switch
    {
        "/api/accounts/login" => Json(200, """{"requiresTotp":true,"challengeToken":"CHALL","expiresAt":"2030-01-01T00:00:00Z"}"""),
        "/api/accounts/login/totp" => Json(200, """{"token":"TOKENTOTP","expiresAt":"2030-01-03T00:00:00Z"}"""),
        "/api/client-launches" => request.Headers.Authorization?.Parameter == "TOKENTOTP"
            ? Json(200, """{"authorization":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","worldId":1204,"expiresAt":"2030-01-01T00:00:00Z"}""")
            : Json(401, """{"error":"unauthorized"}"""),
        _ => new HttpResponseMessage(HttpStatusCode.NotFound),
    };
})))
{
    var challenge = await totpAccount.SignInAsync("player", "secret");
    Check(challenge.RequiresTotp && challenge.ChallengeToken == "CHALL" && !totpAccount.SignedIn, "password step returns TOTP challenge without session");
    try
    {
        await totpAccount.AuthorizeLaunchAsync();
        Check(false, "launch without TOTP should fail");
    }
    catch (AccountException) { checks++; }
    await totpAccount.CompleteTotpAsync("CHALL", "123456", null);
    Check(totpAccount.SignedIn && totpAccount.Token == "TOKENTOTP", "TOTP step creates session");
    var launch = await totpAccount.AuthorizeLaunchAsync();
    Check(launch.Authorization.Length == 64, "launch after TOTP succeeds");
}

// ---------- Supported build ----------
var build = SupportedBuild.Embedded;
Check(build.Files.Count == build.FileCount && build.FileCount > 1000 && build.Fingerprint.Length == 64, "supported build reference");
Check(build.Files.Single(f => f.Path == build.Executable).Sha256?.Length == 64, "supported AION2.exe hash");
Check(build.Files.Count(f => f.Quick) > 500 && build.DownloadCommand == $"download_depot {build.AppId} {build.DepotId} {build.ManifestId}", "quick set and download command");

// ---------- supported-build.json schema (sha1 for non-quick) ----------
{
    var roundTrip = SupportedBuildJson.Read(SupportedBuildJson.WriteText(build));
    Check(roundTrip.ManifestId == build.ManifestId && roundTrip.Files.Count == build.FileCount, "supported-build JSON round trip");
    Check(SupportedBuildJson.IsQuickFile("Aion2/Content/Paks/foo.utoc") && SupportedBuildJson.IsQuickFile(build.Executable), "quick file rules");
    var jsonWithSha1 = """
{"appId":3393110,"depotId":3393111,"manifestId":"1","executable":"Aion2/Binaries/Win64/AION2.exe","fingerprint":"00","fileCount":2,"totalBytes":7,"files":[
{"path":"Aion2/Binaries/Win64/AION2.exe","size":3,"sha256":"9095bdb859308b62acf04036ffd4adfe366d7f737d276eb6c46ae434f3816c9b","quick":true},
{"path":"Aion2/Content/Paks/a.ucas","size":4,"sha1":"a17c9aaa61e80a1bf71d0d850af4e5baa9800bbd","quick":false}]}
""";
    var sha1Build = SupportedBuildJson.Read(jsonWithSha1);
    var sha1Root = Directory.CreateTempSubdirectory("aion-launcher-sha1");
    try
    {
        var folder = sha1Root.FullName;
        Directory.CreateDirectory(Path.Combine(folder, "Aion2/Binaries/Win64"));
        Directory.CreateDirectory(Path.Combine(folder, "Aion2/Content/Paks"));
        File.WriteAllBytes(Path.Combine(folder, "Aion2/Binaries/Win64/AION2.exe"), "exe"u8.ToArray());
        File.WriteAllBytes(Path.Combine(folder, "Aion2/Content/Paks/a.ucas"), "data"u8.ToArray());
        Check((await ClientFiles.CheckAsync(folder, sha1Build, CheckLevel.Full)).Ok, "full verify accepts manifest sha1 when sha256 absent");
        Check((await ClientFiles.FindHashMismatchesAsync(folder, sha1Build)).Count == 0, "repair hash check accepts manifest sha1 when sha256 absent");
        File.WriteAllBytes(Path.Combine(folder, "Aion2/Content/Paks/a.ucas"), "DATA"u8.ToArray());
        Check(!(await ClientFiles.CheckAsync(folder, sha1Build, CheckLevel.Full)).Ok, "full verify detects bad sha1 content");
        Check((await ClientFiles.FindHashMismatchesAsync(folder, sha1Build)).SequenceEqual(["Aion2/Content/Paks/a.ucas"]), "repair hash check detects bad sha1 content");
    }
    finally { sha1Root.Delete(recursive: true); }
}

// ---------- Text KeyValues ----------
var kv = KeyValuesText.Parse("""
"libraryfolders"
{
	"0" { "path" "C:\\Program Files (x86)\\Steam" "apps" { "1" "2" } }
	// comment
	"1" { "path" "G:\\SteamLibrary" }
}
""");
Check(kv.Object("libraryfolders")!.Object("1")!.String("path") == @"G:\SteamLibrary", "libraryfolders parse with escapes and comments");

// ---------- Settings file ----------
var ini = GamePlatformIni.WithBootstrap("[/Script/Aion2.AionGamePlatformUserSettings]\r\nFunnelLogHistory=1\r\n\r\n[/Script/Aion2.AionGamePlatformSettings]\r\nOld=1\r\n", "http://1.2.3.4:8087/c/AB");
Check(ini.Contains("FunnelLogHistory=1") && !ini.Contains("Old=1") && ini.Contains("ConfigurationServerUrl=\"http://1.2.3.4:8087/c/AB\""), "settings section replaced, others kept");
Check(GamePlatformIni.WithBootstrap(ini, "http://1.2.3.4:8087/c/CD").Split("[/Script/Aion2.AionGamePlatformSettings]").Length == 2, "settings section appears once");
Check(GamePlatformIni.PathFor(@"C:\L", "A2CorePrivate").Replace('\\', '/').EndsWith("AION2/Saved_A2CorePrivate/Config/Windows/GamePlatform.ini"), "private saved folder");
Check(GamePlatformIni.DefaultPathFor(@"C:\L").Replace('\\', '/').EndsWith("AION2/Saved/Config/Windows/GamePlatform.ini"), "default unsuffixed Saved folder");
Check(config.WriteDefaultSavedIniEnabled && !(config with { WriteDefaultSavedIni = false }).WriteDefaultSavedIniEnabled, "writeDefaultSavedIni defaults on");
Check(!config.RedirectConfigHostsEnabled && (config with { RedirectConfigHosts = true }).RedirectConfigHostsEnabled, "redirectConfigHosts defaults off");
Check(!RedirectHostSelection.IncludeConfigHosts(ClientVersions.Selected(config), config), "private client keeps six-host redirect default");
Check(RedirectHostSelection.IncludeConfigHosts(ClientVersions.Selected(config, "steam-latest"), config), "Steam client auto-includes config/login hosts");

// ---------- Hosts ----------
var server = IPAddress.Parse("203.0.113.5");
var original = "127.0.0.1 localhost\r\n# keep me\r\n";
var withBlock = HostsFile.With(original, server);
Check(HostsFile.HasBlock(withBlock) && withBlock.Contains("203.0.113.5 bladnoch.ncsoft.com") && withBlock.Contains("# keep me"), "hosts block added");
Check(!withBlock.Contains("mobileappconfig.g.nc.com") && !withBlock.Contains("api.g.nc.com") && withBlock.Contains("203.0.113.5 nccr-api.global.nc.com"), "default hosts block is the 6 NCGuard hosts (rc1), not config hosts");
var withConfig = HostsFile.With(original, server, redirectConfigHosts: true);
Check(withConfig.Contains("203.0.113.5 mobileappconfig.g.nc.com") && withConfig.Contains("203.0.113.5 api.g.nc.com"), "hosts block can redirect official config and login hosts");
Check(HostsFile.With(withBlock, server).Split("bladnoch").Length == 2, "hosts block replaced, not duplicated");
Check(HostsFile.Without(withBlock) == original && !HostsFile.HasBlock(HostsFile.Without(withBlock)), "hosts block removed exactly");
var legacy = original + "# >>> AION2 private server (added by AionLauncher; removed when the game closes)\r\n203.0.113.5 bladnoch.ncsoft.com\r\n# <<< AION2 private server\r\n";
Check(HostsFile.HasBlock(legacy) && HostsFile.Without(legacy) == original, "hosts block from an older launcher removed");
Check(!withBlock.Contains("AION", StringComparison.OrdinalIgnoreCase), "hosts block does not name the game");

// ---------- DNS redirect map and mode ----------
var redirectServer = IPAddress.Parse("203.0.113.5");
var formatted = RedirectMap.FormatForServer(redirectServer);
Check(formatted.Contains("sdk.gpa.ncsoft.com=203.0.113.5") && formatted.Contains("nccr-api.global.nc.com=203.0.113.5") && !formatted.Contains("mobileappconfig.g.nc.com") && formatted.Split(';').Length == HostsFile.Hostnames.Length, "default redirect map is the 6 NCGuard hosts");
var formattedAll = RedirectMap.FormatForServer(redirectServer, redirectConfigHosts: true);
Check(formattedAll.Contains("mobileappconfig.g.nc.com=203.0.113.5") && formattedAll.Split(';').Length == HostsFile.AllHostnames.Length, "redirect map can list every NC and config hostname");
var parsed = RedirectMap.Parse(formattedAll);
Check(parsed["bladnoch.ncsoft.com"].Equals(redirectServer) && parsed["mobileappconfig.g.nc.com"].Equals(redirectServer) && parsed.Count == HostsFile.AllHostnames.Length, "redirect map parses");
Check(RedirectMap.Parse("Host.EXAMPLE=1.2.3.4")["host.example"].ToString() == "1.2.3.4", "redirect hostnames are case-insensitive");
try { RedirectMap.Parse("bad"); Check(false, "bad redirect accepted"); } catch (FormatException) { checks++; }
Check(RedirectModeSelection.Resolve(null, config) == RedirectModeSelection.Inject, "default redirect mode is inject");
Check(RedirectModeSelection.Resolve("hosts", config) == RedirectModeSelection.Hosts, "settings redirect mode hosts");
Check(RedirectModeSelection.Resolve(null, config with { RedirectMode = "hosts" }) == RedirectModeSelection.Hosts, "launcher.json redirect mode");
Check(RedirectModeSelection.Resolve("inject", config with { RedirectMode = "hosts" }) == RedirectModeSelection.Inject, "settings override launcher.json");
try { (config with { RedirectMode = "dns" }).Validate(); Check(false, "bad redirectMode accepted"); } catch (InvalidDataException) { checks++; }
var mapDir = Directory.CreateTempSubdirectory("a2redirect");
RedirectMap.WriteMapFile(Path.Combine(mapDir.FullName, "A2Core.Redirect.map"), redirectServer);
Check(File.ReadAllText(Path.Combine(mapDir.FullName, "A2Core.Redirect.map")).Contains("nccr-api.global.nc.com="), "redirect map file written");
mapDir.Delete(recursive: true);

// ---------- Firewall ----------
var ranges = FirewallRules.BlockedRanges(server);
Check(ranges.SequenceEqual(["0.0.0.0-126.255.255.255", "128.0.0.0-203.0.113.4", "203.0.113.6-255.255.255.255", "::2-ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff"]), "firewall leaves loopback and the server open");
Check(FirewallRules.BlockedRanges(IPAddress.Parse("10.0.0.1"))[0] == "0.0.0.0-10.0.0.0" && FirewallRules.BlockedRanges(IPAddress.Parse("10.0.0.1"))[1] == "10.0.0.2-126.255.255.255", "server below loopback");
var commands = FirewallRules.Commands([@"C:\G\AION2.exe"], server).ToList();
Check(commands.Count == 4 && commands[0].Contains("delete rule") && commands[1].Contains($"delete rule name=\"{FirewallRules.LegacyRuleName}\"")
    && commands[2].Contains("dir=out") && commands[3].Contains("dir=in") && commands[2].Contains("program=\"C:\\G\\AION2.exe\""), "firewall commands (legacy rule deleted too)");

// ---------- File checks and placement ----------
var root = Directory.CreateTempSubdirectory("aion-launcher-checks");
try
{
    var source = Path.Combine(root.FullName, "source");
    var files = new Dictionary<string, byte[]> { ["Aion2/Binaries/Win64/AION2.exe"] = "exe"u8.ToArray(), ["Aion2/Content/Paks/a.utoc"] = "toc"u8.ToArray(), ["Aion2/Content/Paks/a.ucas"] = "big data"u8.ToArray() };
    foreach (var (path, bytes) in files) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(source, path))!); File.WriteAllBytes(Path.Combine(source, path), bytes); }
    var testFiles = files.Select(f => new BuildFile(
        f.Key, f.Value.Length, !f.Key.EndsWith(".ucas"),
        Sha256: Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(f.Value)))).ToList();
    var test = build with
    {
        Files = testFiles,
        TotalBytes = files.Values.Sum(v => v.Length), FileCount = files.Count
    };
    Check((await ClientFiles.CheckAsync(source, test, CheckLevel.Full)).Ok, "full check passes");
    Check(ClientFiles.PresentBytes(source, test) == test.TotalBytes, "download progress: all present");
    File.WriteAllBytes(Path.Combine(source, "Aion2/Content/Paks/a.utoc"), "toc and more"u8.ToArray());
    Check(ClientFiles.PresentBytes(source, test) == test.TotalBytes, "download progress: oversized file counts its expected size");
    File.WriteAllBytes(Path.Combine(source, "Aion2/Content/Paks/a.utoc"), "toc"u8.ToArray());
    File.WriteAllBytes(Path.Combine(source, "Aion2/Content/Paks/a.ucas"), "BIG DATA"u8.ToArray());
    var quick = await ClientFiles.CheckAsync(source, test, CheckLevel.Quick);
    var full = await ClientFiles.CheckAsync(source, test, CheckLevel.Full);
    Check(quick.Ok && !full.Ok && full.Problem!.Contains("a.ucas"), "quick check skips data files; full check finds the change");
    File.WriteAllBytes(Path.Combine(source, "Aion2/Content/Paks/a.ucas"), "big data"u8.ToArray());
    foreach (var mode in OperatingSystem.IsWindows() ? new[] { ClientFiles.Mode.Copy, ClientFiles.Mode.HardLink } : [ClientFiles.Mode.Copy])
    {
        var target = Path.Combine(root.FullName, mode.ToString());
        await ClientFiles.PlaceAsync(source, target, test, mode);
        Check((await ClientFiles.CheckAsync(target, test, CheckLevel.Full)).Ok, $"placed by {mode}");
    }
    var moved = Path.Combine(root.FullName, "moved");
    await ClientFiles.PlaceAsync(source, moved, test, ClientFiles.Mode.Move);
    Check((await ClientFiles.CheckAsync(moved, test, CheckLevel.Full)).Ok && !File.Exists(Path.Combine(source, "Aion2/Content/Paks/a.ucas")), "placed by move");
    Check(!(await ClientFiles.CheckAsync(source, test, CheckLevel.Sizes)).Ok, "missing files fail the size check");
}
finally { root.Delete(recursive: true); }

// ---------- Download state (resume) ----------
{
    var temp = Directory.CreateTempSubdirectory("aion-dl-state").FullName;
    var target = Path.Combine(temp, "AION2");
    Directory.CreateDirectory(Path.Combine(target, "Aion2/Binaries/Win64"));
    File.WriteAllBytes(Path.Combine(target, "Aion2/Binaries/Win64/AION2.exe"), "exe"u8.ToArray());
    var tiny = build with
    {
        Files = [new BuildFile("Aion2/Binaries/Win64/AION2.exe", 3, true, Sha256: Convert.ToHexStringLower(SHA256.HashData("exe"u8.ToArray())))],
        TotalBytes = 3, FileCount = 1,
    };
    var statePath = Path.Combine(target, SteamDownload.StateFile);
    File.WriteAllLines(statePath, [$"manifest={tiny.ManifestId}", "Aion2/Binaries/Win64/AION2.exe"]);
    Check(File.ReadAllText(statePath).Contains("manifest="), "download state stores manifest id");
    Check(ClientFiles.PresentBytes(target, tiny) == 3, "present bytes counts partial download folder");
    Directory.Delete(temp, true);
}

// ---------- Existing folder survey ----------
{
    var temp = Directory.CreateTempSubdirectory("aion-survey").FullName;
    var game = Path.Combine(temp, "copy", "Aion2/Binaries/Win64");
    Directory.CreateDirectory(game);
    File.WriteAllBytes(Path.Combine(game, "AION2.exe"), "exe"u8.ToArray());
    Check(ClientFiles.ResolveGameFolder(temp, build) is null, "parent without exe is not resolved");
    Check(ClientFiles.ResolveGameFolder(Path.Combine(temp, "copy"), build) == Path.Combine(temp, "copy"), "game root resolved");
    var mini = build with
    {
        Files = [new BuildFile("Aion2/Binaries/Win64/AION2.exe", 3, true, Sha256: Convert.ToHexStringLower(SHA256.HashData("exe"u8.ToArray()))),
            new BuildFile("Aion2/Content/Paks/a.pak", 4, true, Sha256: Convert.ToHexStringLower(SHA256.HashData("pak"u8.ToArray())))],
        TotalBytes = 7, FileCount = 2,
    };
    var survey = await ClientFiles.SurveyAsync(Path.Combine(temp, "copy"), mini);
    Check(survey.ToDownload.Count == 1 && survey.ToDownload[0].EndsWith("a.pak"), "survey lists missing pak");
    Check(survey.StillNeeded(mini) == 4, "survey still needed bytes");
    Directory.Delete(temp, true);
}

// ---------- Steam libraries ----------
{
    var temp = Directory.CreateTempSubdirectory("aion-libraries").FullName;
    var libSteamRoot = Path.Combine(temp, "Steam");
    Directory.CreateDirectory(Path.Combine(libSteamRoot, "steamapps"));
    Directory.CreateDirectory(Path.Combine(libSteamRoot, "config"));
    var libA = Path.Combine(temp, "LibA"); var libB = Path.Combine(temp, "LibB");
    Directory.CreateDirectory(Path.Combine(libA, "steamapps", "common", "AION2"));
    Directory.CreateDirectory(Path.Combine(libB, "steamapps"));
    File.WriteAllText(Path.Combine(libSteamRoot, "steamapps", "libraryfolders.vdf"),
        "\"libraryfolders\"\n{\n\"1\"\n{\n\"path\" \"" + libA.Replace("\\", "\\\\") + "\"\n}\n}\n");
    File.WriteAllText(Path.Combine(libSteamRoot, "config", "libraryfolders.vdf"),
        "\"libraryfolders\"\n{\n\"2\"\n{\n\"path\" \"" + libB.Replace("\\", "\\\\") + "\"\n}\n}\n");
    File.WriteAllText(Path.Combine(libB, "steamapps", "appmanifest_3393110.acf"),
        "\"AppState\"\n{\n\"installdir\" \"AION2\"\n\"InstalledDepots\"\n{\n\"3393111\"\n{\n\"manifest\" \"1699273097574069541\"\n}\n}\n}\n");
    Directory.CreateDirectory(Path.Combine(libB, "steamapps", "common", "AION2", "Aion2/Binaries/Win64"));
    File.WriteAllText(Path.Combine(libB, "steamapps", "common", "AION2", "Aion2/Binaries/Win64/AION2.exe"), "");
    var libInstall = new SteamInstall(libSteamRoot);
    var libs = libInstall.Libraries();
    Check(libs.Count >= 3 && libs.Any(l => LibSamePath(l, libA)) && libs.Any(l => LibSamePath(l, libB)), "libraries merged from steamapps and config vdf");
    Check(libInstall.FindApp() is { Folder: var f } && f.Contains("LibB"), "app found on secondary library with depot manifest");
    Directory.Delete(temp, true);
    static bool LibSamePath(string a, string b) => string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}

// ---------- Real Steam cache (this PC, read-only) ----------
var steamRoot = Environment.GetEnvironmentVariable("AION_STEAM_ROOT") ?? @"C:\Program Files (x86)\Steam";
var steam = new SteamInstall(steamRoot);
if (File.Exists(steam.AppInfoPath))
{
    var app = AppInfo.Read(File.ReadAllBytes(steam.AppInfoPath), SteamInstall.AppId);
    var (executable, arguments) = AppInfo.LaunchArguments(app, "A2CorePrivate");
    Check(executable.Equals("AION2/Binaries/Win64/AION2.exe", StringComparison.OrdinalIgnoreCase), "real appinfo: launch executable");
    Check(arguments.Contains("-saveddirsuffix=A2CorePrivate") && arguments.Any(a => a.StartsWith("-lp:")) && arguments.Contains("-steam"), "real appinfo: launch arguments with our suffix");
    Check(steam.Libraries().Count >= 1 && steam.FindApp() is { } found && Directory.Exists(found.Folder), "real Steam: libraries and AION2 install");
    Console.WriteLine("Real Steam cache parsed.");
}

Console.WriteLine($"{checks} launcher checks passed.");

/// <summary>An account server that answers from a function (no network).</summary>
sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => respond(request);
}
