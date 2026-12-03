using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace Aion.Launcher;

/// <summary>Always-on session log beside the launcher exe (<c>logs/launcher-YYYYMMDD-HHMMSS.log</c>).</summary>
public static class LauncherDiagnostics
{
    static readonly object Gate = new();
    static string? logPath;
    static string? logsFolder;
    static string? redirectSummary;
    static string? redirectFailureReason;

    public static string? LogFilePath
    {
        get { lock (Gate) return logPath; }
    }

    public static string? LogsFolder
    {
        get { lock (Gate) return logsFolder; }
    }

    public static string? LastRedirectSummary
    {
        get { lock (Gate) return redirectSummary; }
    }

    public static string? LastUserFacingRedirectMessage
    {
        get { lock (Gate) return redirectFailureReason; }
    }

    public static string SessionFileName(DateTimeOffset when) =>
        $"launcher-{when:yyyyMMdd-HHmmss}.log";

    public static string LogsDirectoryFor(string launcherDirectory) =>
        Path.Combine(Path.GetFullPath(launcherDirectory), "logs");

    public static string ActivePointerPath(string launcherDirectory) =>
        Path.Combine(LogsDirectoryFor(launcherDirectory), ".active");

    /// <summary>Opens a new log file and records launcher identity.</summary>
    public static void StartSession(string launcherDirectory, string launcherVersion, string? sourceCommit = null)
    {
        var when = DateTimeOffset.Now;
        var folder = LogsDirectoryFor(launcherDirectory);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, SessionFileName(when));
        lock (Gate)
        {
            logPath = path;
            logsFolder = folder;
            redirectSummary = null;
            redirectFailureReason = null;
            File.WriteAllText(ActivePointerPath(launcherDirectory), path + Environment.NewLine, Encoding.UTF8);
        }
        WriteHeader(launcherVersion, sourceCommit ?? ResolveSourceCommit());
        Write("session", $"log_file={path}");
    }

    /// <summary>Attach to the log file named in <c>logs/.active</c> (elevated helper, same play session).</summary>
    public static bool TryAttachSession(string launcherDirectory)
    {
        try
        {
            var pointer = ActivePointerPath(launcherDirectory);
            if (!File.Exists(pointer)) return false;
            var path = File.ReadAllText(pointer).Split('\n', '\r')[0].Trim();
            if (path.Length == 0 || !File.Exists(path)) return false;
            lock (Gate)
            {
                logPath = path;
                logsFolder = LogsDirectoryFor(launcherDirectory);
            }
            Write("session", "attached elevated/helper");
            return true;
        }
        catch (IOException) { return false; }
    }

    public static string ResolveSourceCommit(Assembly? assembly = null)
    {
        assembly ??= Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (informational?.Contains('+', StringComparison.Ordinal) == true)
            return informational.Split('+', 2)[1];
        return "unknown";
    }

    public static void Write(string category, string message)
    {
        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} [{category}] {Redact(message)}";
        lock (Gate)
        {
            if (logPath is null) return;
            try { File.AppendAllText(logPath, line + Environment.NewLine, Encoding.UTF8); }
            catch (IOException) { }
        }
    }

    public static void LogHostRedirectPlan(string channel, IPAddress server, bool includeConfigHosts)
    {
        foreach (var host in HostsFile.RedirectHostnames(includeConfigHosts))
            Write(channel, $"plan {host} -> {server}");
    }

    public static void LogHostRedirectVerify(string channel, string hostsFileText, IPAddress server, bool includeConfigHosts)
    {
        foreach (var host in HostsFile.RedirectHostnames(includeConfigHosts))
        {
            var ok = hostsFileText.Contains(server + " " + host, StringComparison.Ordinal)
                || hostsFileText.Contains(server.ToString() + " " + host, StringComparison.Ordinal);
            Write(channel, ok ? $"verify {host} -> {server} ok" : $"verify {host} -> {server} MISSING");
        }
    }

    public static void SetRedirectResult(bool ok, string? failureReason = null, string? userMessage = null)
    {
        var summary = ok ? "REDIRECT OK" : $"REDIRECT FAILED: {failureReason ?? "unknown"}";
        lock (Gate)
        {
            redirectSummary = summary;
            redirectFailureReason = ok ? null : userMessage ?? failureReason;
        }
        Write("summary", summary);
    }

    public static string BuildClipboardReport(string launcherVersion, string? sourceCommit, IEnumerable<string> extraLines)
    {
        var builder = new StringBuilder();
        builder.AppendLine("A2Core Launcher diagnostics");
        builder.AppendLine($"launcher_version={launcherVersion}");
        builder.AppendLine($"source_commit={sourceCommit ?? ResolveSourceCommit()}");
        if (LogFilePath is { } path) builder.AppendLine($"log_file={path}");
        foreach (var line in extraLines) builder.AppendLine(Redact(line));
        if (LastRedirectSummary is { } sum) builder.AppendLine(sum);
        return builder.ToString().TrimEnd();
    }

    static void WriteHeader(string version, string commit)
    {
        Write("launcher", $"version={version} commit={commit}");
    }

    /// <summary>Mask launch codes, bearer tokens, and password-like fields in log text.</summary>
    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        text = Regex.Replace(text, @"(authorization|bearer|token|password|refreshToken|accessToken)(\s*[=:]\s*)\S+",
            "$1$2***", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"(/c/)([0-9a-fA-F]{8})[0-9a-fA-F]{56}", "$1$2…", RegexOptions.CultureInvariant);
        return text;
    }
}