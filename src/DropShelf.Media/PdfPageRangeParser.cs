namespace DropShelf.Media;

public sealed record PageRangeParseResult(bool IsValid, IReadOnlyList<int> ZeroBasedPageIndices, string? ErrorMessage);

/// <summary>
/// Parses ordered 1-based PDF page extraction/reordering lists such as "3, 1, 5-8" or "4-2, 1".
/// Supports repeated pages and validates strictly against the document's page count.
/// </summary>
public static class PdfPageRangeParser
{
    public static PageRangeParseResult Parse(string? expression, int totalPages)
    {
        if (totalPages <= 0)
        {
            return new PageRangeParseResult(false, Array.Empty<int>(), "Document contains no pages.");
        }

        if (string.IsNullOrWhiteSpace(expression))
        {
            return new PageRangeParseResult(false, Array.Empty<int>(), "Enter pages such as 1, 3, 5-8.");
        }

        var result = new List<int>();
        var tokens = expression.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (tokens.Length == 0)
        {
            return new PageRangeParseResult(false, Array.Empty<int>(), "Enter at least one page number.");
        }

        foreach (var token in tokens)
        {
            int dashIdx = token.IndexOf('-');
            if (dashIdx < 0)
            {
                if (!int.TryParse(token, out int page))
                {
                    return new PageRangeParseResult(false, Array.Empty<int>(), $"Invalid page number '{token}'.");
                }

                if (page < 1 || page > totalPages)
                {
                    return new PageRangeParseResult(false, Array.Empty<int>(), $"Page {page} is out of range (1-{totalPages}).");
                }

                result.Add(page - 1);
            }
            else
            {
                var parts = token.Split('-');
                if (parts.Length != 2
                    || !int.TryParse(parts[0].Trim(), out int start)
                    || !int.TryParse(parts[1].Trim(), out int end))
                {
                    return new PageRangeParseResult(false, Array.Empty<int>(), $"Invalid page range '{token}'.");
                }

                if (start < 1 || start > totalPages || end < 1 || end > totalPages)
                {
                    return new PageRangeParseResult(false, Array.Empty<int>(), $"Range '{token}' is out of bounds (1-{totalPages}).");
                }

                int step = start <= end ? 1 : -1;
                for (int p = start; ; p += step)
                {
                    result.Add(p - 1);
                    if (p == end)
                    {
                        break;
                    }
                }
            }
        }

        return new PageRangeParseResult(true, result, null);
    }
}
