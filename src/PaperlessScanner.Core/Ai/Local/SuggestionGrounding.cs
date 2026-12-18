using System.Text.RegularExpressions;

namespace PaperlessScanner.Core.Ai.Local;

/* Guardrails to stop hallucinations . Sometimes the compact model was throwing random BS values for the title, correspondent and tags.
This class checks that the values are actually on the page, and trims them to reasonable lengths. */

public static partial class SuggestionGrounding
{
    private const int MaxTitleLength = 60;

    public static DocumentSuggestion Apply(DocumentSuggestion suggestion, string documentText, AnalysisHints hints)
    {
        var words = Words(documentText);

        string? title = null;
        if (hints.Fields.HasFlag(Models.SuggestionFields.Title))
        {
            title = suggestion.Title is { } t && MostlyOnPage(t, words) ? t : FirstLine(documentText);
            title = title is null ? null : Shorten(title, MaxTitleLength);
        }

        var correspondent = suggestion.Correspondent is { } c && (InList(c, hints.Correspondents) || MostlyOnPage(c, words)) ? c : null;

        var tags = suggestion.Tags
            .Where(tag => InList(tag, hints.Tags) || MostlyOnPage(tag, words))
            .ToList();

        return suggestion with { Title = title, Correspondent = correspondent, Tags = tags };
    }

    // Cuts at the last word boundary before the limit, dropping a dangling separator.
    internal static string Shorten(string value, int maxLength)
    {
        value = value.Trim();
        if (value.Length <= maxLength)
        {
            return value;
        }

        var cut = value.LastIndexOf(' ', maxLength);
        var shortened = cut > maxLength / 2 ? value[..cut] : value[..maxLength];
        return shortened.TrimEnd(' ', ',', '-', ':', ';', '/', '(', '.');
    }

    // True when more than half of the value's meaningful words appear in the document.
    internal static bool MostlyOnPage(string value, HashSet<string> documentWords)
    {
        var words = Words(value);
        if (words.Count == 0)
        {
            return false;
        }

        var found = words.Count(documentWords.Contains);
        return found * 2 > words.Count;
    }

    // The first line with some letters on it, as a stand-in title. Null when the page has none.
    internal static string? FirstLine(string documentText)
    {
        foreach (var raw in documentText.Split('\n'))
        {
            var line = string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (line.Count(char.IsLetter) >= 3)
            {
                return line;
            }
        }

        return null;
    }

    private static bool InList(string value, IReadOnlyList<string> list) =>
        list.Any(item => string.Equals(item.Trim(), value.Trim(), StringComparison.OrdinalIgnoreCase));

    /* Words that carry meaning: four or more letters or digits, minus filler. Short words like
       "for", "the" or "Ltd" would otherwise make or break the majority test on their own. */
    private static readonly HashSet<string> Filler = new(StringComparer.Ordinal)
    {
        "from", "with", "this", "that", "your", "about", "into", "over", "under", "after", "before",
    };

    private static HashSet<string> Words(string text) =>
        WordPattern().Matches(text)
            .Select(m => m.Value.ToLowerInvariant())
            .Where(w => w.Length >= 4 && !Filler.Contains(w))
            .ToHashSet();

    [GeneratedRegex(@"[\p{L}\p{Nd}]+")]
    private static partial Regex WordPattern();
}
