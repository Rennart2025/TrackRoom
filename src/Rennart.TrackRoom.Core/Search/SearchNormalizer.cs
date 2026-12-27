using System.Globalization;
using System.Text;

namespace Rennart.TrackRoom.Core.Search;

public static class SearchNormalizer
{
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        return value.Normalize(NormalizationForm.FormKD).ToLowerInvariant().Trim();
    }

    public static string BuildSearchText(string relativePath, string fileName, IEnumerable<string>? keywords = null)
    {
        var original = Normalize(Path.Combine(relativePath, fileName));
        var tokenized = TokenizeSeparators(original);
        var keywordText = Normalize(string.Join(' ', keywords ?? []));
        var keywordTokens = TokenizeSeparators(keywordText);
        return string.Join('\n', new[] { original, tokenized, keywordText, keywordTokens }.Where(x => x.Length > 0));
    }

    public static IReadOnlyList<string> GetQueryTokens(string? query)
    {
        var normalized = Normalize(query);
        if (normalized.Length == 0)
            return [];

        var expanded = normalized + " " + TokenizeSeparators(normalized);
        return expanded.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    public static string EscapeLike(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);

    private static string TokenizeSeparators(string value)
    {
        var builder = new StringBuilder(value.Length + 16);
        foreach (var character in value)
            builder.Append(character is '_' or '-' or '\\' or '/' ? ' ' : character);
        return builder.ToString();
    }
}
