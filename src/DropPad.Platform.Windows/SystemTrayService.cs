using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using DropPad.Core.Models;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace DropPad.Platform.Windows;

public static class SystemThemeDetector
{
    public static bool IsDarkMode(ThemePreference preference) => preference switch
    {
        ThemePreference.Dark => true,
        ThemePreference.Light => false,
        _ => IsSystemDarkMode()
    };

    public static bool IsSystemDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value)
            {
                return value == 0;
            }
        }
        catch
        {
            // Default to dark theme on read failure.
        }

        return true;
    }
}

public sealed class SystemTrayService : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Icon _trayIcon;
    private readonly Forms.ToolStripMenuItem _autoHideAfterDropItem;
    private readonly Forms.ToolStripMenuItem _copyModeItem;
    private readonly Forms.ToolStripMenuItem _cutModeItem;
    private readonly Forms.ToolStripMenuItem _dockRightItem;
    private readonly Forms.ToolStripMenuItem _dockLeftItem;
    private readonly Forms.ToolStripMenuItem _themeAutoItem;
    private readonly Forms.ToolStripMenuItem _themeDarkItem;
    private readonly Forms.ToolStripMenuItem _themeLightItem;

    public event EventHandler? ToggleShelfRequested;
    public event EventHandler? CaptureScreenshotRequested;
    public event EventHandler? ToggleCollapseRequested;
    public event EventHandler? AutoHideAfterDropToggled;
    public event EventHandler? ShowClipboardRequested;
    public event EventHandler? ClearShelfRequested;
    public event EventHandler<TransferMode>? TransferModeChanged;
    public event EventHandler<DockEdge>? DockEdgeChanged;
    public event EventHandler<ThemePreference>? ThemeChanged;
    public event EventHandler? PreferencesRequested;
    public event EventHandler? ExitRequested;

    public SystemTrayService()
    {
        _trayIcon = LoadAppTrayIcon();

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Toggle DropPad (Ctrl+Shift+Y)", null, (_, _) => ToggleShelfRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("Capture Screenshot (Ctrl+Alt+S)", null, (_, _) => CaptureScreenshotRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("Show Clipboard History", null, (_, _) => ShowClipboardRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("Collapse / Expand Shelf", null, (_, _) => ToggleCollapseRequested?.Invoke(this, EventArgs.Empty));
        _autoHideAfterDropItem = new Forms.ToolStripMenuItem("Auto-Hide After Drop (Edge Panel)", null, (_, _) => AutoHideAfterDropToggled?.Invoke(this, EventArgs.Empty));
        menu.Items.Add(_autoHideAfterDropItem);
        menu.Items.Add(new Forms.ToolStripSeparator());

        var modeMenu = new Forms.ToolStripMenuItem("Transfer Mode");
        _copyModeItem = new Forms.ToolStripMenuItem("Copy (Keep Originals)", null, (_, _) => TransferModeChanged?.Invoke(this, TransferMode.Copy));
        _cutModeItem = new Forms.ToolStripMenuItem("Cut (Move Files)", null, (_, _) => TransferModeChanged?.Invoke(this, TransferMode.Cut));
        modeMenu.DropDownItems.Add(_copyModeItem);
        modeMenu.DropDownItems.Add(_cutModeItem);
        menu.Items.Add(modeMenu);

        var dockMenu = new Forms.ToolStripMenuItem("Dock Edge");
        _dockRightItem = new Forms.ToolStripMenuItem("Right Edge", null, (_, _) => DockEdgeChanged?.Invoke(this, DockEdge.Right));
        _dockLeftItem = new Forms.ToolStripMenuItem("Left Edge", null, (_, _) => DockEdgeChanged?.Invoke(this, DockEdge.Left));
        dockMenu.DropDownItems.Add(_dockRightItem);
        dockMenu.DropDownItems.Add(_dockLeftItem);
        menu.Items.Add(dockMenu);

        var themeMenu = new Forms.ToolStripMenuItem("Appearance");
        _themeAutoItem = new Forms.ToolStripMenuItem("System Auto", null, (_, _) => ThemeChanged?.Invoke(this, ThemePreference.Auto));
        _themeDarkItem = new Forms.ToolStripMenuItem("Dark", null, (_, _) => ThemeChanged?.Invoke(this, ThemePreference.Dark));
        _themeLightItem = new Forms.ToolStripMenuItem("Light", null, (_, _) => ThemeChanged?.Invoke(this, ThemePreference.Light));
        themeMenu.DropDownItems.Add(_themeAutoItem);
        themeMenu.DropDownItems.Add(_themeDarkItem);
        themeMenu.DropDownItems.Add(_themeLightItem);
        menu.Items.Add(themeMenu);

        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Preferences...", null, (_, _) => PreferencesRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("Clear Shelf", null, (_, _) => ClearShelfRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("Quit DropPad", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = "DropPad (Ctrl+Shift+Y)",
            ContextMenuStrip = menu,
            Visible = true
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                ToggleShelfRequested?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    public void SyncState(AppSettings settings, int itemCount)
    {
        _autoHideAfterDropItem.Checked = settings.AutoHideAfterDrop;
        _copyModeItem.Checked = settings.TransferMode == TransferMode.Copy;
        _cutModeItem.Checked = settings.TransferMode == TransferMode.Cut;
        _dockRightItem.Checked = settings.DockEdge == DockEdge.Right;
        _dockLeftItem.Checked = settings.DockEdge == DockEdge.Left;
        _themeAutoItem.Checked = settings.Theme == ThemePreference.Auto;
        _themeDarkItem.Checked = settings.Theme == ThemePreference.Dark;
        _themeLightItem.Checked = settings.Theme == ThemePreference.Light;

        _notifyIcon.Text = itemCount > 0
            ? $"DropPad - {itemCount} item{(itemCount == 1 ? "" : "s")} staged"
            : "DropPad (Ctrl+Shift+Y)";
    }

    private static Icon LoadAppTrayIcon()
    {
        try
        {
            string icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "DropPad.ico");
            if (File.Exists(icoPath))
            {
                return new Icon(icoPath, new Size(32, 32));
            }
        }
        catch
        {
        }

        // Single-file DropPad.exe embeds DropPad.ico directly in the executable's Win32 resources.
        try
        {
            string? exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath)
                && File.Exists(exePath)
                && !Path.GetFileName(exePath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            {
                var extracted = Icon.ExtractAssociatedIcon(exePath);
                if (extracted is not null)
                {
                    return extracted;
                }
            }
        }
        catch
        {
        }

        try
        {
            string pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "DropPad.png");
            if (File.Exists(pngPath))
            {
                using var src = new Bitmap(pngPath);
                using var resized = new Bitmap(32, 32);
                using (var g = Graphics.FromImage(resized))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.DrawImage(src, 0, 0, 32, 32);
                }

                IntPtr hIcon = resized.GetHicon();
                try
                {
                    return (Icon)Icon.FromHandle(hIcon).Clone();
                }
                finally
                {
                    Native.Win32Methods.DestroyIcon(hIcon);
                }
            }
        }
        catch
        {
        }

        return CreateProgrammaticTrayIcon();
    }

    private static Icon CreateProgrammaticTrayIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgBrush = new LinearGradientBrush(
                new Rectangle(2, 2, 28, 28),
                Color.FromArgb(255, 59, 130, 246),
                Color.FromArgb(255, 37, 99, 235),
                45f);
            using var path = CreateRoundedRect(new Rectangle(2, 2, 28, 28), 8);
            g.FillPath(bgBrush, path);

            // Minimalist shelf tray glyph
            using var pen = new Pen(Color.White, 2.6f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            g.DrawLines(pen, [
                new Point(8, 17),
                new Point(8, 23),
                new Point(24, 23),
                new Point(24, 17)
            ]);
            g.DrawLine(pen, 16, 8, 16, 18);
            g.DrawLines(pen, [
                new Point(12, 14),
                new Point(16, 18),
                new Point(20, 14)
            ]);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(hIcon).Clone();
        }
        finally
        {
            Native.Win32Methods.DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _trayIcon.Dispose();
    }
}
