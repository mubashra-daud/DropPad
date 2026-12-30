using DropShelf.Core.Models;

namespace DropShelf.Core.Services;

public sealed record ShelfCommandRequest(
    IReadOnlyList<string> AddPaths,
    string? AddText = null,
    bool Toggle = false,
    bool Collapse = false,
    bool Uncollapse = false,
    bool Clear = false,
    bool ToggleHistory = false,
    bool ToggleClipboard = false,
    bool ToggleGrid = false,
    bool Stack = false,
    bool Unstack = false,
    ThemePreference? SetTheme = null,
    TransferMode? SetMode = null);

/// <summary>
/// Parses CLI arguments and dropshelf:// custom URL commands into structured ShelfCommandRequests.
/// </summary>
public static class CommandParser
{
    public static ShelfCommandRequest? ParseArguments(IReadOnlyList<string> args, string? pipedStdin = null)
    {
        if (args.Count == 1
            && (args[0].StartsWith("droppad://", StringComparison.OrdinalIgnoreCase)
                || args[0].StartsWith("dropshelf://", StringComparison.OrdinalIgnoreCase)))
        {
            return ParseUri(args[0]);
        }

        var paths = new List<string>();
        string? addText = null;
        bool toggle = false, collapse = false, uncollapse = false, clear = false;
        bool history = false, clipboard = false, grid = false, stack = false, unstack = false;
        ThemePreference? theme = null;
        TransferMode? mode = null;

        for (int i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (string.IsNullOrWhiteSpace(arg) || arg.Equals("--minimized", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            switch (arg.ToLowerInvariant())
            {
                case "--add" or "-a":
                    if (i + 1 < args.Count) paths.Add(args[++i]);
                    break;
                case "--text" or "-t":
                    if (i + 1 < args.Count) addText = args[++i];
                    break;
                case "--toggle": toggle = true; break;
                case "--collapse": collapse = true; break;
                case "--uncollapse": uncollapse = true; break;
                case "--clear": clear = true; break;
                case "--history": history = true; break;
                case "--clipboard": clipboard = true; break;
                case "--grid": grid = true; break;
                case "--stack": stack = true; break;
                case "--unstack": unstack = true; break;
                case "--theme":
                    if (i + 1 < args.Count && Enum.TryParse<ThemePreference>(args[++i], true, out var t)) theme = t;
                    break;
                case "--mode":
                    if (i + 1 < args.Count && Enum.TryParse<TransferMode>(args[++i], true, out var m)) mode = m;
                    break;
                default:
                    if (!arg.StartsWith('-'))
                    {
                        paths.Add(arg);
                    }
                    break;
            }
        }

        if (string.IsNullOrEmpty(addText) && !string.IsNullOrWhiteSpace(pipedStdin))
        {
            addText = pipedStdin;
        }

        bool hasAny = paths.Count > 0 || addText is not null || toggle || collapse || uncollapse
                      || clear || history || clipboard || grid || stack || unstack
                      || theme.HasValue || mode.HasValue;

        return hasAny
            ? new ShelfCommandRequest(paths, addText, toggle, collapse, uncollapse, clear, history, clipboard, grid, stack, unstack, theme, mode)
            : null;
    }

    public static ShelfCommandRequest? ParseUri(string rawUri)
    {
        if (!Uri.TryCreate(rawUri, UriKind.Absolute, out var uri)
            || (!uri.Scheme.Equals("droppad", StringComparison.OrdinalIgnoreCase)
                && !uri.Scheme.Equals("dropshelf", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var action = uri.Host.ToLowerInvariant();
        var query = ParseQueryString(uri.Query);

        return action switch
        {
            "toggle" => new ShelfCommandRequest([], Toggle: true),
            "collapse" => new ShelfCommandRequest([], Collapse: true),
            "uncollapse" => new ShelfCommandRequest([], Uncollapse: true),
            "clear" => new ShelfCommandRequest([], Clear: true),
            "history" => new ShelfCommandRequest([], ToggleHistory: true),
            "clipboard" => new ShelfCommandRequest([], ToggleClipboard: true),
            "grid" => new ShelfCommandRequest([], ToggleGrid: true),
            "stack" => new ShelfCommandRequest([], Stack: true),
            "unstack" => new ShelfCommandRequest([], Unstack: true),
            "add" when query.TryGetValue("path", out var p) => new ShelfCommandRequest([p]),
            "text" when query.TryGetValue("value", out var v) => new ShelfCommandRequest([], AddText: v),
            "theme" when query.TryGetValue("value", out var tv) && Enum.TryParse<ThemePreference>(tv, true, out var th)
                => new ShelfCommandRequest([], SetTheme: th),
            "mode" when query.TryGetValue("value", out var mv) && Enum.TryParse<TransferMode>(mv, true, out var md)
                => new ShelfCommandRequest([], SetMode: md),
            _ => null
        };
    }

    private static Dictionary<string, string> ParseQueryString(string query)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(query))
        {
            return map;
        }

        var trimmed = query.TrimStart('?');
        foreach (var pair in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq > 0)
            {
                string key = Uri.UnescapeDataString(pair[..eq]);
                string val = Uri.UnescapeDataString(pair[(eq + 1)..]);
                map[key] = val;
            }
        }

        return map;
    }
}
