using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace AionLauncher;

static class LauncherPlatform
{
    public static bool IsProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception error) when (error is PlatformNotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static string? TryReadExeFileVersion(string exePath)
    {
        try
        {
            if (!File.Exists(exePath)) return null;
            var info = FileVersionInfo.GetVersionInfo(exePath);
            var parts = new[] { info.FileVersion, info.ProductVersion }.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct();
            return parts.FirstOrDefault();
        }
        catch (IOException) { return null; }
    }

    public static string DescribeElevation() =>
        IsProcessElevated() ? "elevated (administrator)" : "standard (not elevated)";

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int SHOpenFolderAndSelectItems(IntPtr pidlFolder, uint cidl, IntPtr apidl, uint dwFlags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr ILCreateFromPathW(string pszPath);

    [DllImport("shell32.dll")] static extern void ILFree(IntPtr pidl);

    public static void RevealInExplorer(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
                return;
            }
            var pidl = ILCreateFromPathW(path);
            if (pidl == IntPtr.Zero) throw new Win32Exception();
            try { SHOpenFolderAndSelectItems(pidl, 0, IntPtr.Zero, 0); }
            finally { ILFree(pidl); }
        }
        catch (Exception error) when (error is Win32Exception or IOException)
        {
            var folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            if (folder is not null)
                Process.Start(new ProcessStartInfo("explorer.exe", folder) { UseShellExecute = true });
        }
    }
}