using PaperlessScanner.Core.Ai;
using PaperlessScanner.Core.Models;
using PaperlessScanner.Core.Paperless;
using PaperlessScanner.Core.ViewModels;

namespace PaperlessScanner.Tests;

public class SettingsViewModelTests
{
    private readonly FakePaperless _paperless = new();
    private readonly FakePlatform _platform = new();

    // An empty models folder, so tests don't depend on what this machine has downloaded.
    private readonly PaperlessScanner.Core.Ai.Local.LocalModelStore _models =
        new(Path.Combine(Path.GetTempPath(), "paperless-tests-models-" + Guid.NewGuid().ToString("N")));

    private (SettingsViewModel Vm, InMemorySettings Settings) Create(AppSettings? settings = null, IDocumentAnalyzer? analyzer = null)
    {
        var service = new InMemorySettings(settings);
        var vm = new SettingsViewModel(service, _paperless, new FakeAnalyzerFactory(analyzer ?? new FakeAnalyzer()), _platform,
            Path.Combine("config", "settings.json"), _models);
        return (vm, service);
    }

    private static Option<AiProvider> Provider(SettingsViewModel vm, AiProvider provider) =>
        vm.Providers.Single(p => p.Value == provider);

    [Fact]
    public void Loads_the_stored_settings_and_starts_clean()
    {
        var (vm, _) = Create(new AppSettings
        {
            PaperlessUrl = "https://p.example.com",
            PaperlessToken = "tok",
            AiProvider = AiProvider.Gemini,
            GeminiApiKey = "gem",
            Theme = AppTheme.Dark,
        });

        Assert.Equal("https://p.example.com", vm.PaperlessUrl);
        Assert.True(vm.IsGemini);
        Assert.Equal(AppTheme.Dark, vm.SelectedTheme.Value);
        Assert.False(vm.IsDirty);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.False(vm.HasPaperlessUrlError);
    }

    [Fact]
    public void Local_llm_provider_saves_the_chosen_model_and_loads_it_back()
    {
        var (vm, settings) = Create(new AppSettings { PaperlessUrl = "https://p.example.com", PaperlessToken = "tok" });

        vm.SelectedProvider = Provider(vm, AiProvider.Local);
        Assert.True(vm.IsLocal);
        Assert.Null(vm.AiError); // No key or endpoint to fill in.
        Assert.Equal(AppSettings.DefaultLocalModel, vm.SelectedLocalModel.Value);
        Assert.Contains("Hugging Face", vm.LocalModelStatus);

        vm.SelectedLocalModel = vm.LocalModelOptions.Single(m => m.Value == "medium");
        vm.SaveCommand.Execute(null);

        Assert.Null(vm.SaveError);
        Assert.Equal(AiProvider.Local, settings.Current.AiProvider);
        Assert.Equal("medium", settings.Current.LocalModel);

        var (reloaded, _) = Create(settings.Current);
        Assert.True(reloaded.IsLocal);
        Assert.Equal("medium", reloaded.SelectedLocalModel.Value);
        Assert.False(reloaded.IsDirty);
    }

    [Fact]
    public void Unknown_local_model_in_settings_falls_back_to_the_default()
    {
        var (vm, _) = Create(new AppSettings { AiProvider = AiProvider.Local, LocalModel = "gigantic" });

        Assert.Equal(AppSettings.DefaultLocalModel, vm.SelectedLocalModel.Value);
    }

    [Fact]
    public void Editing_marks_the_page_dirty_and_discard_restores_it()
    {
        var (vm, settings) = Create(new AppSettings { PaperlessUrl = "https://p.example.com", PaperlessToken = "tok" });

        vm.PaperlessToken = "new-token";
        Assert.True(vm.IsDirty);
        Assert.True(vm.SaveCommand.CanExecute(null));

        vm.DiscardCommand.Execute(null);

        Assert.Equal("tok", vm.PaperlessToken);
        Assert.False(vm.IsDirty);
        Assert.Equal(0, settings.Saves);
    }

    [Fact]
    public void Save_stores_a_tidied_address_and_confirms()
    {
        var (vm, settings) = Create();

        vm.PaperlessUrl = " https://p.example.com/api/ ";
        vm.PaperlessToken = " tok ";
        vm.SaveCommand.Execute(null);

        Assert.Equal("https://p.example.com", settings.Current.PaperlessUrl);
        Assert.Equal("tok", settings.Current.PaperlessToken);
        Assert.Equal("https://p.example.com", vm.PaperlessUrl);
        Assert.True(vm.JustSaved);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public void Save_is_blocked_by_an_address_without_a_scheme()
    {
        var (vm, settings) = Create();

        vm.PaperlessUrl = "paperless.local";
        vm.PaperlessToken = "tok";
        vm.SaveCommand.Execute(null);

        Assert.Equal("Start the address with http:// or https://", vm.PaperlessUrlError);
        Assert.Equal("Start the address with http:// or https://", vm.SaveError);
        Assert.Equal(0, settings.Saves);
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public void Save_is_blocked_when_the_token_is_missing()
    {
        var (vm, settings) = Create();

        vm.PaperlessUrl = "https://p.example.com";
        Assert.False(vm.HasPaperlessTokenError); // not nagged while still typing

        vm.SaveCommand.Execute(null);

        Assert.Equal("Paste your API token.", vm.PaperlessTokenError);
        Assert.Equal(0, settings.Saves);
    }

    [Fact]
    public void Ai_settings_can_be_saved_before_paperless_is_set_up()
    {
        var (vm, settings) = Create();

        vm.SelectedProvider = Provider(vm, AiProvider.OpenAi);
        vm.OpenAiApiKey = "sk-test";
        vm.SaveCommand.Execute(null);

        Assert.Equal(AiProvider.OpenAi, settings.Current.AiProvider);
        Assert.Equal("sk-test", settings.Current.OpenAiApiKey);
        Assert.Equal(AppSettings.DefaultOpenAiModel, settings.Current.OpenAiModel);
    }

    [Fact]
    public void Self_hosted_needs_an_endpoint_and_a_model()
    {
        var (vm, settings) = Create();
        vm.SelectedProvider = Provider(vm, AiProvider.Custom);

        vm.SaveCommand.Execute(null);
        Assert.Equal("Enter the endpoint URL of your server.", vm.AiError);
        Assert.True(vm.ShowAiError);

        vm.CustomEndpoint = "localhost:11434";
        Assert.Equal("The endpoint URL should start with http:// or https://", vm.AiError);

        vm.CustomEndpoint = "http://localhost:11434/v1";
        Assert.Equal("Enter the name of a vision-capable model.", vm.AiError);
        Assert.Equal(0, settings.Saves);

        vm.CustomModel = "llava";
        vm.SaveCommand.Execute(null);

        Assert.Null(vm.AiError);
        Assert.Equal(AiProvider.Custom, settings.Current.AiProvider);
        Assert.Equal("llava", settings.Current.CustomModel);
    }

    [Fact]
    public void Only_the_selected_providers_credentials_are_written_to_disk()
    {
        var (vm, settings) = Create(new AppSettings { AiProvider = AiProvider.OpenAi, OpenAiApiKey = "sk-old" });

        vm.SelectedProvider = Provider(vm, AiProvider.Gemini);
        vm.GeminiApiKey = "gem-new";
        vm.SaveCommand.Execute(null);

        Assert.Equal(AiProvider.Gemini, settings.Current.AiProvider);
        Assert.Equal("gem-new", settings.Current.GeminiApiKey);
        Assert.Equal("", settings.Current.OpenAiApiKey);
    }

    [Fact]
    public void Saved_is_raised_only_when_the_settings_were_written()
    {
        var (vm, _) = Create();
        var saved = 0;
        vm.Saved += (_, _) => saved++;

        vm.PaperlessUrl = "https://p.example.com";
        vm.SaveCommand.Execute(null);
        Assert.Equal(0, saved); // token missing

        vm.PaperlessToken = "tok";
        vm.SaveCommand.Execute(null);
        Assert.Equal(1, saved);
    }

    [Fact]
    public void Suggestion_fields_start_on_and_can_be_turned_off()
    {
        var (vm, settings) = Create(new AppSettings { AiProvider = AiProvider.Claude, ClaudeApiKey = "sk-ant" });
        Assert.True(vm.SuggestTitle && vm.SuggestDate && vm.SuggestCorrespondent && vm.SuggestDocumentType && vm.SuggestTags);
        Assert.False(vm.NoSuggestFields);

        vm.SuggestTitle = false;
        vm.SuggestTags = false;
        Assert.True(vm.IsDirty);
        vm.SaveCommand.Execute(null);

        Assert.Equal(SuggestionFields.Date | SuggestionFields.Correspondent | SuggestionFields.DocumentType,
            settings.Current.SuggestionFields);

        vm.SuggestDate = false;
        vm.SuggestCorrespondent = false;
        vm.SuggestDocumentType = false;
        Assert.True(vm.NoSuggestFields);
    }

    [Fact]
    public void Claude_needs_a_key_and_saves_with_the_default_model()
    {
        var (vm, settings) = Create(new AppSettings { AiProvider = AiProvider.OpenAi, OpenAiApiKey = "sk-old" });

        vm.SelectedProvider = Provider(vm, AiProvider.Claude);
        Assert.True(vm.IsClaude);
        vm.SaveCommand.Execute(null);
        Assert.Equal("Enter your Claude API key.", vm.SaveError);

        vm.ClaudeApiKey = " sk-ant-new ";
        vm.ClaudeModel = "";
        vm.SaveCommand.Execute(null);

        Assert.Equal(AiProvider.Claude, settings.Current.AiProvider);
        Assert.Equal("sk-ant-new", settings.Current.ClaudeApiKey);
        Assert.Equal(AppSettings.DefaultClaudeModel, settings.Current.ClaudeModel);
        Assert.Equal("", settings.Current.OpenAiApiKey);
    }

    [Fact]
    public void Switching_provider_back_and_forth_keeps_what_was_typed_until_saved()
    {
        var (vm, _) = Create(new AppSettings { AiProvider = AiProvider.OpenAi, OpenAiApiKey = "sk-old" });

        vm.SelectedProvider = Provider(vm, AiProvider.None);
        vm.SelectedProvider = Provider(vm, AiProvider.OpenAi);

        Assert.Equal("sk-old", vm.OpenAiApiKey);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public void Settings_saved_from_the_scan_page_are_not_overwritten()
    {
        var (vm, settings) = Create();
        settings.Update(settings.Current with { Dpi = 600, LastScannerId = "Wia:1" });

        Assert.False(vm.IsDirty);
        vm.SelectedTheme = vm.Themes.Single(t => t.Value == AppTheme.Dark);
        vm.SaveCommand.Execute(null);

        Assert.Equal(600, settings.Current.Dpi);
        Assert.Equal("Wia:1", settings.Current.LastScannerId);
        Assert.Equal(AppTheme.Dark, settings.Current.Theme);
    }

    [Fact]
    public async Task Test_connection_uses_the_unsaved_values_and_reports_success()
    {
        var (vm, settings) = Create();
        vm.PaperlessUrl = "https://p.example.com";
        vm.PaperlessToken = "tok";

        await vm.TestPaperlessCommand.ExecuteAsync(null);

        Assert.True(vm.IsPaperlessTestPassed);
        Assert.Equal("Connected to Paperless-ngx 2.14.7.", vm.PaperlessTestMessage);
        Assert.Equal(0, settings.Saves);

        vm.PaperlessToken = "changed";
        Assert.Equal(TestState.Idle, vm.PaperlessTestState); // a stale result would be misleading
    }

    [Fact]
    public async Task Test_connection_shows_why_it_failed()
    {
        _paperless.Error = new PaperlessException("Paperless-ngx rejected the API token.");
        var (vm, _) = Create();
        vm.PaperlessUrl = "https://p.example.com";
        vm.PaperlessToken = "bad";

        await vm.TestPaperlessCommand.ExecuteAsync(null);

        Assert.True(vm.IsPaperlessTestFailed);
        Assert.Equal("Paperless-ngx rejected the API token.", vm.PaperlessTestMessage);
    }

    [Fact]
    public async Task Test_connection_points_at_missing_fields_instead_of_calling_the_server()
    {
        var (vm, _) = Create();

        await vm.TestPaperlessCommand.ExecuteAsync(null);

        Assert.True(vm.HasPaperlessUrlError);
        Assert.True(vm.HasPaperlessTokenError);
        Assert.Equal(TestState.Idle, vm.PaperlessTestState);
    }

    [Fact]
    public async Task Ai_test_reports_the_providers_answer()
    {
        var (ok, _) = Create(analyzer: new FakeAnalyzer());
        ok.SelectedProvider = Provider(ok, AiProvider.OpenAi);
        ok.OpenAiApiKey = "sk-test";
        await ok.TestAiCommand.ExecuteAsync(null);
        Assert.True(ok.IsAiTestPassed);
        Assert.Equal("OpenAI is ready to use.", ok.AiTestMessage);

        var (bad, _) = Create(analyzer: new FakeAnalyzer(error: new AiException("OpenAI rejected the API key.")));
        bad.SelectedProvider = Provider(bad, AiProvider.OpenAi);
        bad.OpenAiApiKey = "sk-bad";
        await bad.TestAiCommand.ExecuteAsync(null);
        Assert.True(bad.IsAiTestFailed);
        Assert.Equal("OpenAI rejected the API key.", bad.AiTestMessage);
    }

    [Fact]
    public void Open_folder_reveals_where_the_settings_file_lives()
    {
        var (vm, _) = Create();

        vm.OpenSettingsFolderCommand.Execute(null);

        Assert.Equal("config", _platform.OpenedFolder);
    }
}
