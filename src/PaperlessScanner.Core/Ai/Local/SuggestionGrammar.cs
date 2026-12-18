using System.Text;
using PaperlessScanner.Core.Models;

namespace PaperlessScanner.Core.Ai.Local;

// protecting against a model that drifts off format, we constrain its output with a grammar. The grammar is
// generated from the fields the user wants to see in the suggestion.
public static class SuggestionGrammar
{
    /* The prompt asks for titles of at most 60 characters; the grammar allows a little more so a
       wordy model finishes its sentence instead of being cut mid-word. */
    public const int MaxTitleChars = 90;
    public const int MaxValueChars = 80;
    public const int MaxTags = 3;

    public static string Build(SuggestionFields fields)
    {
        var members = new List<string>();
        if (fields.HasFlag(SuggestionFields.Title)) members.Add("title");
        if (fields.HasFlag(SuggestionFields.Date)) members.Add("date");
        if (fields.HasFlag(SuggestionFields.Correspondent)) members.Add("correspondent");
        if (fields.HasFlag(SuggestionFields.DocumentType)) members.Add("document-type");
        if (fields.HasFlag(SuggestionFields.Tags)) members.Add("tags");

        var sb = new StringBuilder();
        sb.Append("root ::= \"{\" ws ");
        if (members.Count > 0)
        {
            sb.Append(string.Join(" \",\" ws ", members)).Append(" ws ");
        }

        sb.AppendLine("\"}\"");

        sb.AppendLine($"title ::= \"\\\"title\\\":\" ws (short-string | null)");
        sb.AppendLine($"date ::= \"\\\"date\\\":\" ws (iso-date | null)");
        sb.AppendLine($"correspondent ::= \"\\\"correspondent\\\":\" ws (string | null)");
        sb.AppendLine($"document-type ::= \"\\\"document_type\\\":\" ws (string | null)");
        sb.AppendLine($"tags ::= \"\\\"tags\\\":\" ws \"[\" ws (string (ws \",\" ws string){{0,{MaxTags - 1}}})? ws \"]\"");
        sb.AppendLine("iso-date ::= \"\\\"\" [0-9] [0-9] [0-9] [0-9] \"-\" [0-1] [0-9] \"-\" [0-3] [0-9] \"\\\"\"");
        sb.AppendLine($"short-string ::= \"\\\"\" char{{1,{MaxTitleChars}}} \"\\\"\"");
        sb.AppendLine($"string ::= \"\\\"\" char{{1,{MaxValueChars}}} \"\\\"\"");
        // Any character except a bare quote, backslash or control character, or a JSON escape.
        sb.AppendLine("char ::= [^\"\\\\\\x00-\\x1F] | \"\\\\\" [\"\\\\/bfnrt]");
        sb.AppendLine("null ::= \"null\"");
        // Bounded, so the model can't idle on whitespace.
        sb.AppendLine("ws ::= [ \\n]{0,2}");
        // AppendLine emits \r\n on Windows; keep the grammar's line endings identical on every platform.
        return sb.ToString().ReplaceLineEndings("\n");
    }
}
