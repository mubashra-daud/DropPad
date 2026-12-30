using System.Diagnostics;
using System.IO;
using DropShelf.Platform.Windows.Native;
using Microsoft.Win32;

namespace DropShelf.Platform.Windows;

/// <summary>
/// Manages per-user Windows integrations (no Administrator rights required):
/// - File Explorer "Send to DropShelf" context menu (files &amp; folders)
/// - dropshelf:// custom URL scheme
/// - Terminal CLI shim (`dropshelf`) installed to %LOCALAPPDATA%\DropShelf\bin and added to user PATH
/// </summary>
public static class WindowsIntegrationManager
{
    private const string FileShellKey = @"Software\Classes\*\shell\SendToDropPad";
    private const string DirShellKey = @"Software\Classes\Directory\shell\SendToDropPad";
    private const string LegacyFileShellKey = @"Software\Classes\*\shell\SendToDropShelf";
    private const string LegacyDirShellKey = @"Software\Classes\Directory\shell\SendToDropShelf";
    private const string UrlSchemeKey = @"Software\Classes\droppad";

    private static string CliBinDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DropPad",
        "bin");

    private static string CliShimPath => Path.Combine(CliBinDir, "droppad.cmd");

    public static string GetCurrentExecutableCommand()
    {
        var procPath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "DropPad.exe";
        if (Path.GetFileName(procPath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            var entryDll = Path.Combine(AppContext.BaseDirectory, "DropPad.dll");
            var nativeExe = Path.Combine(AppContext.BaseDirectory, "DropPad.exe");
            if (File.Exists(nativeExe))
            {
                return $"\"{nativeExe}\"";
            }

            return $"\"{procPath}\" \"{entryDll}\"";
        }

        return $"\"{procPath}\"";
    }

    public static bool IsExplorerContextMenuInstalled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(FileShellKey);
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    public static bool SetExplorerContextMenu(bool install)
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(LegacyFileShellKey, throwOnMissingSubKey: false);
            Registry.CurrentUser.DeleteSubKeyTree(LegacyDirShellKey, throwOnMissingSubKey: false);

            if (install)
            {
                string exeCmd = GetCurrentExecutableCommand();
                string icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "DropPad.ico");
                string exeIconPath = Path.Combine(AppContext.BaseDirectory, "DropPad.exe");
                string iconPath = File.Exists(icoPath) ? icoPath : exeIconPath;
                InstallShellVerb(FileShellKey, exeCmd, iconPath);
                InstallShellVerb(DirShellKey, exeCmd, iconPath);
            }
            else
            {
                Registry.CurrentUser.DeleteSubKeyTree(FileShellKey, throwOnMissingSubKey: false);
                Registry.CurrentUser.DeleteSubKeyTree(DirShellKey, throwOnMissingSubKey: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsUrlSchemeInstalled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UrlSchemeKey);
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    public static bool SetUrlScheme(bool install)
    {
        try
        {
            if (install)
            {
                using var root = Registry.CurrentUser.CreateSubKey(UrlSchemeKey);
                root.SetValue("", "URL:DropPad Protocol");
                root.SetValue("URL Protocol", "");

                using var cmd = root.CreateSubKey(@"shell\open\command");
                cmd.SetValue("", $"{GetCurrentExecutableCommand()} \"%1\"");
            }
            else
            {
                Registry.CurrentUser.DeleteSubKeyTree(UrlSchemeKey, throwOnMissingSubKey: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsCliInstalled() => File.Exists(CliShimPath);

    public static bool SetCliInstalled(bool install)
    {
        try
        {
            if (install)
            {
                Directory.CreateDirectory(CliBinDir);
                string exeCmd = GetCurrentExecutableCommand();
                string shim = $"""
                    @echo off
                    {exeCmd} %*
                    """;
                File.WriteAllText(CliShimPath, shim);
                EnsurePathEntry(CliBinDir, add: true);
            }
            else
            {
                if (File.Exists(CliShimPath))
                {
                    File.Delete(CliShimPath);
                }

                EnsurePathEntry(CliBinDir, add: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void InstallShellVerb(string keyPath, string exeCmd, string iconPath)
    {
        using var verb = Registry.CurrentUser.CreateSubKey(keyPath);
        verb.SetValue("", "Send to DropPad");
        if (File.Exists(iconPath))
        {
            verb.SetValue("Icon", iconPath);
        }

        using var command = verb.CreateSubKey("command");
        command.SetValue("", $"{exeCmd} --add \"%1\"");
    }

    private static void EnsurePathEntry(string directory, bool add)
    {
        using var envKey = Registry.CurrentUser.OpenSubKey("Environment", writable: true);
        if (envKey is null)
        {
            return;
        }

        var current = envKey.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? string.Empty;
        var parts = current.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        bool exists = parts.Any(p => p.Equals(directory, StringComparison.OrdinalIgnoreCase));
        if (add && !exists)
        {
            parts.Add(directory);
        }
        else if (!add && exists)
        {
            parts.RemoveAll(p => p.Equals(directory, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            return;
        }

        envKey.SetValue("Path", string.Join(';', parts), RegistryValueKind.ExpandString);
        Win32Methods.SendMessageTimeout(
            Win32Methods.HWND_BROADCAST,
            Win32Methods.WM_SETTINGCHANGE,
            UIntPtr.Zero,
            "Environment",
            Win32Methods.SMTO_ABORTIFHUNG,
            2000,
            out _);
    }
}
