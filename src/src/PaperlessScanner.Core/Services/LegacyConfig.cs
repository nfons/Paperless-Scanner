using PaperlessScanner.Core.Models;

namespace PaperlessScanner.Core.Services;

/* Reads the flat "key: value" config.yaml from mpython and converts it to the new AppSettings model. This is only used for migration from the old config.yaml to the new config.json.
   ill probbaly run this once and then delete it, but I want to keep it around for now in case I need to re-run it. */
public static class LegacyConfig
{
    // Values shipped in the sample config.yaml; they are not real credentials.
    private static readonly HashSet<string> Placeholders = new(StringComparer.OrdinalIgnoreCase)
    {
        "PAPERLESS_API_URL", "PAPERLESS_API_TOKEN", "OPENAI_API_KEY", "GEMINI_API_KEY",
    };

    public static AppSettings Parse(string yaml)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in yaml.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var separator = line.IndexOf(':');
            if (separator <= 0)
            {
                continue;
            }

            var key = line[..separator].Trim();
            var value = Unquote(line[(separator + 1)..].Trim());
            if (value.Length > 0 && !Placeholders.Contains(value))
            {
                values[key] = value;
            }
        }

        string Get(string key) => values.GetValueOrDefault(key, "");

        var settings = new AppSettings
        {
            PaperlessUrl = Get("api_url").TrimEnd('/'),
            PaperlessToken = Get("api_token"),
            OpenAiApiKey = Get("openai_api_key"),
            GeminiApiKey = Get("gemini_api_key"),
            CustomEndpoint = Get("custom_endpoint"),
            CustomModel = Get("custom_model"),
            CustomApiKey = Get("custom_api_key"),
        };

        // Same precedence the Python app used when more than one provider was filled in.
        var provider =
            settings.CustomEndpoint.Length > 0 && settings.CustomModel.Length > 0 ? AiProvider.Custom
            : settings.OpenAiApiKey.Length > 0 ? AiProvider.OpenAi
            : settings.GeminiApiKey.Length > 0 ? AiProvider.Gemini
            : AiProvider.None;

        return settings with { AiProvider = provider };
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 &&
            ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1];
        }

        // Unquoted scalars may carry a trailing comment.
        var comment = value.IndexOf(" #", StringComparison.Ordinal);
        return comment >= 0 ? value[..comment].TrimEnd() : value;
    }
}
