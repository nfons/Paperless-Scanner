using PaperlessScanner.Core.Models;
using PaperlessScanner.Core.Services;

namespace PaperlessScanner.Tests;

public class SettingsStoreTests
{
    [Fact]
    public void Save_then_Load_round_trips_every_setting()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(dir.File("settings.json"), []);
        var settings = new AppSettings
        {
            PaperlessUrl = "https://paperless.example.com",
            PaperlessToken = "token-123",
            AiProvider = AiProvider.Custom,
            AutoSuggest = false,
            SuggestDate = false,
            SuggestTags = false,
            CustomEndpoint = "http://localhost:11434/v1",
            CustomModel = "llava",
            LastScannerId = "Wia:abc",
            Source = ScanSource.Duplex,
            Dpi = 600,
            ColorMode = ScanColorMode.Grayscale,
            PaperSize = ScanPaperSize.A4,
            Theme = AppTheme.Dark,
        };

        store.Save(settings);

        Assert.Equal(settings, new SettingsStore(dir.File("settings.json"), []).Load());
    }

    [Fact]
    public void Load_returns_defaults_when_nothing_is_stored()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(dir.File("settings.json"), []);

        Assert.Equal(new AppSettings(), store.Load());
        Assert.False(store.ImportedLegacyConfig);
    }

    [Fact]
    public void A_settings_file_from_before_field_toggles_suggests_every_detail()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("settings.json"), """{ "aiProvider": "claude", "claudeApiKey": "sk-ant" }""");

        var loaded = new SettingsStore(dir.File("settings.json"), []).Load();

        Assert.Equal(AiProvider.Claude, loaded.AiProvider);
        Assert.Equal(SuggestionFields.All, loaded.SuggestionFields);
    }

    [Fact]
    public void Load_survives_a_corrupt_file()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("settings.json"), "{ not json");

        Assert.Equal(new AppSettings(), new SettingsStore(dir.File("settings.json"), []).Load());
    }

    [Fact]
    public void Load_imports_config_yaml_from_the_python_version_once()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("config.yaml"),
            "api_url: \"http://nas:8010/\"\napi_token: 'abc123'\n## OR\ngemini_api_key: gem-key\n");
        var store = new SettingsStore(dir.File("settings.json"), [dir.File("config.yaml")]);

        var settings = store.Load();

        Assert.True(store.ImportedLegacyConfig);
        Assert.Equal("http://nas:8010", settings.PaperlessUrl);
        Assert.Equal("abc123", settings.PaperlessToken);
        Assert.Equal(AiProvider.Gemini, settings.AiProvider);
        Assert.Equal("gem-key", settings.GeminiApiKey);
        Assert.True(File.Exists(dir.File("settings.json")));

        // Second run reads settings.json and no longer reports an import.
        var second = new SettingsStore(dir.File("settings.json"), [dir.File("config.yaml")]);
        Assert.Equal(settings, second.Load());
        Assert.False(second.ImportedLegacyConfig);
    }

    [Fact]
    public void Legacy_sample_placeholders_are_not_treated_as_credentials()
    {
        var settings = LegacyConfig.Parse(
            "api_url: \"PAPERLESS_API_URL\"\napi_token: \"PAPERLESS_API_TOKEN\"\nopenai_api_key: \"OPENAI_API_KEY\"\n## OR\ngemini_api_key: \"GEMINI_API_KEY\"");

        Assert.Equal(new AppSettings(), settings);
    }

    [Fact]
    public void Legacy_custom_endpoint_wins_over_other_providers()
    {
        var settings = LegacyConfig.Parse(
            "api_url: http://x\napi_token: t\nopenai_api_key: sk-1\ncustom_endpoint: http://localhost:11434/v1\ncustom_model: llava\n");

        Assert.Equal(AiProvider.Custom, settings.AiProvider);
        Assert.Equal("llava", settings.CustomModel);
    }

    [Fact]
    public void SettingsService_saves_and_notifies_only_on_real_changes()
    {
        using var dir = new TempDir();
        var service = new SettingsService(new SettingsStore(dir.File("settings.json"), []));
        var notifications = 0;
        service.Changed += (_, _) => notifications++;

        service.Update(service.Current);
        service.Update(service.Current with { Dpi = 150 });

        Assert.Equal(1, notifications);
        Assert.Equal(150, new SettingsStore(dir.File("settings.json"), []).Load().Dpi);
    }
}
