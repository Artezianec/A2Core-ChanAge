using Aion.Launcher;

namespace Aion.Launcher.Core.Tests;

public sealed class LauncherDiagnosticsTests
{
    [Fact]
    public void Session_log_lives_under_logs_beside_launcher()
    {
        var root = Directory.CreateTempSubdirectory("launcher-diag").FullName;
        try
        {
            var when = new DateTimeOffset(2026, 3, 29, 14, 30, 0, TimeSpan.Zero);
            var name = LauncherDiagnostics.SessionFileName(when);
            Assert.Matches(@"^launcher-\d{8}-\d{6}\.log$", name);
            Assert.Equal(Path.Combine(root, "logs"), LauncherDiagnostics.LogsDirectoryFor(root));
            LauncherDiagnostics.StartSession(root, "0.7.0", "abc123");
            Assert.NotNull(LauncherDiagnostics.LogFilePath);
            Assert.StartsWith(Path.Combine(root, "logs", "launcher-"), LauncherDiagnostics.LogFilePath);
            Assert.True(File.Exists(LauncherDiagnostics.LogFilePath));
            Assert.Equal(LauncherDiagnostics.LogFilePath, File.ReadAllText(LauncherDiagnostics.ActivePointerPath(root)).Trim());
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Redact_masks_tokens_and_launch_codes()
    {
        var code = new string('a', 64);
        var text = $"bootstrap http://127.0.0.1:9/c/{code} token=secret authorization=deadbeef";
        var redacted = LauncherDiagnostics.Redact(text);
        Assert.DoesNotContain("secret", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain(code, redacted, StringComparison.Ordinal);
        Assert.Contains("aaaaaaaa…", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void Redirect_summary_records_ok_and_failed()
    {
        var root = Directory.CreateTempSubdirectory("launcher-diag-sum").FullName;
        try
        {
            LauncherDiagnostics.StartSession(root, "0.7.0", "test");
            LauncherDiagnostics.SetRedirectResult(true);
            Assert.Equal("REDIRECT OK", LauncherDiagnostics.LastRedirectSummary);
            LauncherDiagnostics.SetRedirectResult(false, "hosts missing", "Fix hosts");
            Assert.StartsWith("REDIRECT FAILED", LauncherDiagnostics.LastRedirectSummary, StringComparison.Ordinal);
            Assert.Equal("Fix hosts", LauncherDiagnostics.LastUserFacingRedirectMessage);
            Assert.Contains("REDIRECT FAILED", File.ReadAllText(LauncherDiagnostics.LogFilePath!), StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }
}