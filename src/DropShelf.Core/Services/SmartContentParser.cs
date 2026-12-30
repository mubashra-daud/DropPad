using System.Globalization;
using System.Text.RegularExpressions;
using DropShelf.Core.Models;

namespace DropShelf.Core.Services;

/// <summary>
/// Parses dragged, pasted, or CLI-piped non-file text into smart interactive cards:
/// Color Swatches (#RGB / #RRGGBB / rgb(r,g,b)), Web Links (http/https), or exact Text Snippets.
/// </summary>
public static partial class SmartContentParser
{
    public const int MaxSmartTextBytes = 256 * 1024;

    [GeneratedRegex(@"^#?(?:([0-9a-fA-F]{3})|([0-9a-fA-F]{6}))$")]
    private static partial Regex HexColorRegex();

    [GeneratedRegex(@"^rgba?\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})(?:\s*,\s*[\d\.]+)?\s*\)$", RegexOptions.IgnoreCase)]
    private static partial Regex RgbColorRegex();

    public static ShelfItem? ParseText(string? rawText)
    {
        if (string.IsNullOrEmpty(rawText))
        {
            return null;
        }

        if (System.Text.Encoding.UTF8.GetByteCount(rawText) > MaxSmartTextBytes)
        {
            return null;
        }

        var trimmed = rawText.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        if (TryParseColor(trimmed, out var color))
        {
            return ShelfItem.CreateColorSwatch(color);
        }

        if (TryParseWebUrl(trimmed, out var normalizedUrl, out var host))
        {
            return ShelfItem.CreateWebLink(normalizedUrl, host);
        }

        return ShelfItem.CreateTextSnippet(rawText);
    }

    public static bool TryParseColor(string input, out ColorSwatchInfo color)
    {
        color = default!;
        var trimmed = input.Trim();

        // Only treat bare hex without '#' as color if it has explicit '#' prefix to avoid false positives on 6-digit numbers/IDs.
        if (trimmed.StartsWith('#'))
        {
            var hexMatch = HexColorRegex().Match(trimmed);
            if (hexMatch.Success)
            {
                if (hexMatch.Groups[1].Success)
                {
                    var s = hexMatch.Groups[1].Value;
                    string expanded = $"{s[0]}{s[0]}{s[1]}{s[1]}{s[2]}{s[2]}";
                    return FromSixHex(expanded, out color);
                }

                if (hexMatch.Groups[2].Success)
                {
                    return FromSixHex(hexMatch.Groups[2].Value, out color);
                }
            }
        }

        var rgbMatch = RgbColorRegex().Match(trimmed);
        if (rgbMatch.Success
            && int.TryParse(rgbMatch.Groups[1].Value, out int r) && r is >= 0 and <= 255
            && int.TryParse(rgbMatch.Groups[2].Value, out int g) && g is >= 0 and <= 255
            && int.TryParse(rgbMatch.Groups[3].Value, out int b) && b is >= 0 and <= 255)
        {
            string hex = $"#{r:X2}{g:X2}{b:X2}";
            color = new ColorSwatchInfo(hex, (byte)r, (byte)g, (byte)b);
            return true;
        }

        return false;
    }

    public static bool TryParseWebUrl(string input, out string normalizedUrl, out string host)
    {
        normalizedUrl = string.Empty;
        host = string.Empty;

        var trimmed = input.Trim();
        if (trimmed.Contains('\n') || trimmed.Contains('\r') || trimmed.Contains(' '))
        {
            return false;
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && !string.IsNullOrWhiteSpace(uri.Host))
        {
            normalizedUrl = trimmed;
            host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                ? uri.Host[4..]
                : uri.Host;
            return true;
        }

        return false;
    }

    private static bool FromSixHex(string hex6, out ColorSwatchInfo color)
    {
        byte r = byte.Parse(hex6[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        byte g = byte.Parse(hex6[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        byte b = byte.Parse(hex6[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        color = new ColorSwatchInfo($"#{hex6.ToUpperInvariant()}", r, g, b);
        return true;
    }
}
