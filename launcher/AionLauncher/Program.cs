using Aion.Launcher;

namespace AionLauncher;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        var launcherDir = AppContext.BaseDirectory;
        // Elevated helper modes (firewall setup, hosts session, cleanup) run without a window.
        if (args is [{ } mode, ..] && mode.StartsWith("--", StringComparison.Ordinal))
            _ = LauncherDiagnostics.TryAttachSession(launcherDir);
        if (Elevated.Run(args) is { } exit) return exit;
        LauncherDiagnostics.StartSession(launcherDir, Install.Version, LauncherDiagnostics.ResolveSourceCommit());
        LauncherDiagnostics.Write("process", $"elevation={LauncherPlatform.DescribeElevation()} cwd={Environment.CurrentDirectory}");
        // After a self-update: the previous exe (still closing) and any unfinished download.
        if (Environment.ProcessPath is { } exe) _ = LauncherUpdate.RemoveLeftoversAsync(exe);
        ApplicationConfiguration.Initialize();
        var sidecar = Path.Combine(AppContext.BaseDirectory, "launcher.json");
        var configArgs = LauncherConfig.ConfigArguments(args);
        LauncherConfig? defaultServer = null;
        // launcher.json next to the exe (or --config) over the embedded one, then command-line values on top.
        try { defaultServer = LauncherConfig.Load(LauncherConfig.ConfigPath(configArgs, sidecar)).WithArguments(configArgs); }
        catch (Exception error) when (error is InvalidDataException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            LauncherLoc.Apply(null);
            MessageBox.Show(LauncherLoc.InvalidLauncherJson(error.Message), LauncherLoc.DialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        var settings = LauncherSettings.Load();
        LauncherLoc.Apply(settings.UiLanguage);
        if (settings.Migrate(defaultServer, SupportedBuild.Embedded.Fingerprint))
        {
            try { settings.Save(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        if (Install.Running) Install.RegisterLinks();
        var link = args.FirstOrDefault(a => a.StartsWith(ServerSetup.LinkScheme + ":", StringComparison.OrdinalIgnoreCase));
        Application.Run(new MainForm(settings, uninstall: args is ["--uninstall"], link));
        return 0;
    }
}
