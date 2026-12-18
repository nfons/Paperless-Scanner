using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PaperlessScanner.Core.Ai;
using PaperlessScanner.Core.Ai.Local;
using PaperlessScanner.Core.Models;
using PaperlessScanner.Core.Paperless;
using PaperlessScanner.Core.Services;

namespace PaperlessScanner.Core.ViewModels;

/* The settings page. Edits are held here until saved; each section can be
   tested against the real service first. */
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly IPaperlessClient _paperless;
    private readonly IDocumentAnalyzerFactory _analyzers;
    private readonly IPlatformService _platform;
    private readonly LocalModelStore _localStore;

    private bool _loading;
    private bool _showAllErrors;
    private CancellationTokenSource? _paperlessTest;
    private CancellationTokenSource? _aiTest;

    public SettingsViewModel(
        ISettingsService settings,
        IPaperlessClient paperless,
        IDocumentAnalyzerFactory analyzers,
        IPlatformService platform,
        string settingsFilePath,
        LocalModelStore? localStore = null)
    {
        _settings = settings;
        _paperless = paperless;
        _analyzers = analyzers;
        _platform = platform;
        _localStore = localStore ?? new LocalModelStore();
        SettingsFilePath = settingsFilePath;

        Load(settings.Current);
        settings.Changed += (_, _) => OnStoredSettingsChanged();
    }

    public string SettingsFilePath { get; }

    // Paperless-ngx

    [ObservableProperty]
    private string _paperlessUrl = "";

    [ObservableProperty]
    private string _paperlessToken = "";

    public string? PaperlessUrlError
    {
        get
        {
            var urlBlank = string.IsNullOrWhiteSpace(PaperlessUrl);
            if (urlBlank)
            {
                /* An empty address is only an error once a token is entered or the user
                   tried to test or save. */
                return !string.IsNullOrWhiteSpace(PaperlessToken) || PaperlessTestRequested
                    ? "Enter the address of your Paperless-ngx server."
                    : null;
            }

            return PaperlessClient.ValidateBaseUrl(PaperlessUrl);
        }
    }

    public string? PaperlessTokenError =>
        string.IsNullOrWhiteSpace(PaperlessToken) &&
        (_showAllErrors && !string.IsNullOrWhiteSpace(PaperlessUrl) || PaperlessTestRequested)
            ? "Paste your API token."
            : null;

    public bool HasPaperlessUrlError => PaperlessUrlError is not null;
    public bool HasPaperlessTokenError => PaperlessTokenError is not null;

    private bool PaperlessTestRequested { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPaperlessTestRunning), nameof(IsPaperlessTestPassed), nameof(IsPaperlessTestFailed))]
    private TestState _paperlessTestState;

    [ObservableProperty]
    private string _paperlessTestMessage = "";

    public bool IsPaperlessTestRunning => PaperlessTestState == TestState.Running;
    public bool IsPaperlessTestPassed => PaperlessTestState == TestState.Passed;
    public bool IsPaperlessTestFailed => PaperlessTestState == TestState.Failed;

    // AI assistant

    public IReadOnlyList<Option<AiProvider>> Providers { get; } =
    [
        new(AiProvider.None, "Off", "Type document details yourself"),
        new(AiProvider.Claude, "Claude", "Anthropic's Claude models, needs an API key"),
        new(AiProvider.OpenAi, "OpenAI", "GPT models, needs an API key"),
        new(AiProvider.Gemini, "Google Gemini", "Gemini models, needs an API key"),
        new(AiProvider.Custom, "Self-hosted", "Ollama, LM Studio or any OpenAI-compatible server"),
        new(AiProvider.Local, "Local LLM", "will download a small llm from huggingface"),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAiOff), nameof(IsAiOn), nameof(IsClaude), nameof(IsOpenAi), nameof(IsGemini), nameof(IsCustom), nameof(IsLocal))]
    private Option<AiProvider> _selectedProvider = null!;

    public bool IsAiOff => SelectedProvider.Value == AiProvider.None;
    public bool IsAiOn => !IsAiOff;
    public bool IsClaude => SelectedProvider.Value == AiProvider.Claude;
    public bool IsOpenAi => SelectedProvider.Value == AiProvider.OpenAi;
    public bool IsGemini => SelectedProvider.Value == AiProvider.Gemini;
    public bool IsCustom => SelectedProvider.Value == AiProvider.Custom;
    public bool IsLocal => SelectedProvider.Value == AiProvider.Local;

    // Local LLM: which model to run, and whether its two pieces are on this computer yet.

    public IReadOnlyList<Option<string>> LocalModelOptions { get; } = Ai.Local.LocalModels.Catalog
        .Select(m => new Option<string>(m.Key, $"{m.Label} ({m.SizeText})", m.Description))
        .ToList();

    [ObservableProperty]
    private Option<string> _selectedLocalModel = null!;

    [ObservableProperty]
    private string _localModelStatus = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTesseractMissing))]
    private bool _isTesseractReady;

    public bool IsTesseractMissing => !IsTesseractReady;

    [ObservableProperty]
    private string _tesseractStatus = "";

    private void RefreshLocalStatus()
    {
        var model = Ai.Local.LocalModels.Resolve(SelectedLocalModel?.Value);
        LocalModelStatus = _localStore.IsDownloaded(model)
            ? $"The {model.Label} model is downloaded and ready in {_localStore.Directory}."
            : $"The {model.Label} model ({model.SizeText}) is downloaded from Hugging Face the first time you press Test or suggest details. It is kept in {_localStore.Directory}.";

        // Tesseract ships with the app; this only fails if the build left the native files out.
        IsTesseractReady = TesseractOcr.IsAvailable();
        TesseractStatus = TesseractOcr.Describe();
    }

    [ObservableProperty]
    private bool _autoSuggest = true;

    // Which details the AI fills in.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoSuggestFields))]
    private bool _suggestTitle = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoSuggestFields))]
    private bool _suggestDate = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoSuggestFields))]
    private bool _suggestCorrespondent = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoSuggestFields))]
    private bool _suggestDocumentType = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoSuggestFields))]
    private bool _suggestTags = true;

    public bool NoSuggestFields =>
        !SuggestTitle && !SuggestDate && !SuggestCorrespondent && !SuggestDocumentType && !SuggestTags;

    [ObservableProperty]
    private string _claudeApiKey = "";

    [ObservableProperty]
    private string _claudeModel = AppSettings.DefaultClaudeModel;

    [ObservableProperty]
    private string _openAiApiKey = "";

    [ObservableProperty]
    private string _openAiModel = AppSettings.DefaultOpenAiModel;

    [ObservableProperty]
    private string _geminiApiKey = "";

    [ObservableProperty]
    private string _geminiModel = AppSettings.DefaultGeminiModel;

    [ObservableProperty]
    private string _customEndpoint = "";

    [ObservableProperty]
    private string _customModel = "";

    [ObservableProperty]
    private string _customApiKey = "";

    // What is still missing for the chosen provider, or null when it is complete.
    public string? AiError => SelectedProvider.Value switch
    {
        AiProvider.Claude when string.IsNullOrWhiteSpace(ClaudeApiKey) => "Enter your Claude API key.",
        AiProvider.OpenAi when string.IsNullOrWhiteSpace(OpenAiApiKey) => "Enter your OpenAI API key.",
        AiProvider.Gemini when string.IsNullOrWhiteSpace(GeminiApiKey) => "Enter your Gemini API key.",
        AiProvider.Custom when string.IsNullOrWhiteSpace(CustomEndpoint) => "Enter the endpoint URL of your server.",
        AiProvider.Custom when !IsHttpUrl(CustomEndpoint) => "The endpoint URL should start with http:// or https://",
        AiProvider.Custom when string.IsNullOrWhiteSpace(CustomModel) => "Enter the name of a vision-capable model.",
        _ => null,
    };

    public bool ShowAiError => AiError is not null && (_showAllErrors || AiTestRequested);

    private bool AiTestRequested { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAiTestRunning), nameof(IsAiTestPassed), nameof(IsAiTestFailed))]
    private TestState _aiTestState;

    [ObservableProperty]
    private string _aiTestMessage = "";

    public bool IsAiTestRunning => AiTestState == TestState.Running;
    public bool IsAiTestPassed => AiTestState == TestState.Passed;
    public bool IsAiTestFailed => AiTestState == TestState.Failed;

    // Appearance

    public IReadOnlyList<Option<AppTheme>> Themes { get; } =
    [
        new(AppTheme.System, "Match system"),
        new(AppTheme.Light, "Light"),
        new(AppTheme.Dark, "Dark"),
    ];

    [ObservableProperty]
    private Option<AppTheme> _selectedTheme = null!;

    // Save state

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DiscardCommand))]
    private bool _isDirty;

    // Briefly true after a successful save, for the "Saved" confirmation.
    [ObservableProperty]
    private bool _justSaved;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaveError))]
    private string? _saveError;

    public bool HasSaveError => SaveError is not null;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_loading)
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(PaperlessUrl) or nameof(PaperlessToken):
                ResetPaperlessTest();
                RaiseValidation();
                Refresh();
                break;
            case nameof(SelectedProvider) or nameof(ClaudeApiKey) or nameof(ClaudeModel) or nameof(OpenAiApiKey) or nameof(OpenAiModel) or nameof(GeminiApiKey)
                or nameof(GeminiModel) or nameof(CustomEndpoint) or nameof(CustomModel) or nameof(CustomApiKey) or nameof(SelectedLocalModel):
                ResetAiTest();
                RaiseValidation();
                if (e.PropertyName is nameof(SelectedProvider) or nameof(SelectedLocalModel))
                {
                    RefreshLocalStatus();
                }

                Refresh();
                break;
            case nameof(AutoSuggest) or nameof(SelectedTheme) or nameof(SuggestTitle) or nameof(SuggestDate)
                or nameof(SuggestCorrespondent) or nameof(SuggestDocumentType) or nameof(SuggestTags):
                Refresh();
                break;
        }

        void Refresh()
        {
            IsDirty = Build() != _settings.Current;
            JustSaved = false;
            SaveError = null;
        }
    }

    // Commands

    [RelayCommand]
    private async Task TestPaperlessAsync()
    {
        PaperlessTestRequested = true;
        RaiseValidation();
        if (PaperlessUrlError is not null || PaperlessTokenError is not null)
        {
            return;
        }

        _paperlessTest?.Cancel();
        var test = _paperlessTest = new CancellationTokenSource();
        PaperlessTestState = TestState.Running;
        PaperlessTestMessage = "Connecting…";
        try
        {
            var info = await _paperless.TestConnectionAsync(PaperlessUrl, PaperlessToken, test.Token);
            if (test.IsCancellationRequested)
            {
                return;
            }

            PaperlessTestState = TestState.Passed;
            PaperlessTestMessage = string.IsNullOrWhiteSpace(info.ServerVersion)
                ? "Connected. The address and token work."
                : $"Connected to Paperless-ngx {info.ServerVersion}.";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!test.IsCancellationRequested)
            {
                PaperlessTestState = TestState.Failed;
                PaperlessTestMessage = ex.Message;
            }
        }
    }

    [RelayCommand]
    private async Task TestAiAsync()
    {
        AiTestRequested = true;
        RaiseValidation();
        if (AiError is not null)
        {
            return;
        }

        var analyzer = _analyzers.Create(Build(keepInactiveProviders: true));
        if (analyzer is null)
        {
            return;
        }

        _aiTest?.Cancel();
        var test = _aiTest = new CancellationTokenSource();
        AiTestState = TestState.Running;
        AiTestMessage = "Checking…";

        /* The local provider may have to fetch its model first, which takes a while; show the
           download progress instead of a bare "Checking…". */
        if (analyzer is LocalLlmAnalyzer local)
        {
            var downloading = $"Downloading the {local.Model.Label} model ({local.Model.SizeText})…";
            AiTestMessage = _localStore.IsDownloaded(local.Model) ? "Loading the model…" : downloading;
            local.DownloadProgress = new Progress<double>(fraction =>
            {
                if (!test.IsCancellationRequested)
                {
                    AiTestMessage = fraction < 1 ? $"{downloading} {fraction:P0}" : "Loading the model…";
                }
            });
        }

        try
        {
            await analyzer.TestAsync(test.Token);
            if (test.IsCancellationRequested)
            {
                return;
            }

            AiTestState = TestState.Passed;
            AiTestMessage = $"{SelectedProvider.Label} is ready to use.";
            if (IsLocal)
            {
                RefreshLocalStatus();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!test.IsCancellationRequested)
            {
                AiTestState = TestState.Failed;
                AiTestMessage = ex.Message;
            }
        }
    }

    // Raised after the settings were written, so the window can return to scanning.
    public event EventHandler? Saved;

    private bool CanSave() => IsDirty;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        _showAllErrors = true;
        RaiseValidation();
        if (PaperlessUrlError is not null || PaperlessTokenError is not null || AiError is not null)
        {
            // Name the problem here too: the field itself may be scrolled out of view.
            SaveError = PaperlessUrlError ?? PaperlessTokenError ?? AiError;
            return;
        }

        try
        {
            var settings = Build();
            _settings.Update(settings);
            Load(settings);
            JustSaved = true;
            Saved?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveError = $"Couldn't write the settings file: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Discard() => Load(_settings.Current);

    [RelayCommand]
    private void OpenSettingsFolder()
    {
        var folder = Path.GetDirectoryName(SettingsFilePath);
        if (!string.IsNullOrEmpty(folder))
        {
            _platform.OpenFolder(folder);
        }
    }

    // Helpers

    /* Builds the settings to store. Only the selected provider's credentials
       are kept, so an unused key doesn't stay in the settings file. */
    private AppSettings Build(bool keepInactiveProviders = false)
    {
        var provider = SelectedProvider.Value;
        bool Keep(AiProvider p) => keepInactiveProviders || provider == p;

        return _settings.Current with
        {
            PaperlessUrl = PaperlessClient.NormalizeBaseUrl(PaperlessUrl),
            PaperlessToken = PaperlessToken.Trim(),
            AiProvider = provider,
            AutoSuggest = AutoSuggest,
            SuggestTitle = SuggestTitle,
            SuggestDate = SuggestDate,
            SuggestCorrespondent = SuggestCorrespondent,
            SuggestDocumentType = SuggestDocumentType,
            SuggestTags = SuggestTags,
            ClaudeApiKey = Keep(AiProvider.Claude) ? ClaudeApiKey.Trim() : "",
            ClaudeModel = OrDefault(ClaudeModel, AppSettings.DefaultClaudeModel),
            OpenAiApiKey = Keep(AiProvider.OpenAi) ? OpenAiApiKey.Trim() : "",
            OpenAiModel = OrDefault(OpenAiModel, AppSettings.DefaultOpenAiModel),
            GeminiApiKey = Keep(AiProvider.Gemini) ? GeminiApiKey.Trim() : "",
            GeminiModel = OrDefault(GeminiModel, AppSettings.DefaultGeminiModel),
            CustomEndpoint = Keep(AiProvider.Custom) ? CustomEndpoint.Trim() : "",
            CustomModel = Keep(AiProvider.Custom) ? CustomModel.Trim() : "",
            CustomApiKey = Keep(AiProvider.Custom) ? CustomApiKey.Trim() : "",
            LocalModel = SelectedLocalModel.Value,
            Theme = SelectedTheme.Value,
        };
    }

    private void Load(AppSettings settings)
    {
        _loading = true;
        try
        {
            PaperlessUrl = settings.PaperlessUrl;
            PaperlessToken = settings.PaperlessToken;
            SelectedProvider = Providers.First(p => p.Value == settings.AiProvider);
            AutoSuggest = settings.AutoSuggest;
            SuggestTitle = settings.SuggestTitle;
            SuggestDate = settings.SuggestDate;
            SuggestCorrespondent = settings.SuggestCorrespondent;
            SuggestDocumentType = settings.SuggestDocumentType;
            SuggestTags = settings.SuggestTags;
            ClaudeApiKey = settings.ClaudeApiKey;
            ClaudeModel = OrDefault(settings.ClaudeModel, AppSettings.DefaultClaudeModel);
            OpenAiApiKey = settings.OpenAiApiKey;
            OpenAiModel = OrDefault(settings.OpenAiModel, AppSettings.DefaultOpenAiModel);
            GeminiApiKey = settings.GeminiApiKey;
            GeminiModel = OrDefault(settings.GeminiModel, AppSettings.DefaultGeminiModel);
            CustomEndpoint = settings.CustomEndpoint;
            CustomModel = settings.CustomModel;
            CustomApiKey = settings.CustomApiKey;
            var localModel = Ai.Local.LocalModels.Resolve(settings.LocalModel);
            SelectedLocalModel = LocalModelOptions.First(m => m.Value == localModel.Key);
            SelectedTheme = Themes.First(t => t.Value == settings.Theme);
        }
        finally
        {
            _loading = false;
        }

        RefreshLocalStatus();

        _showAllErrors = false;
        PaperlessTestRequested = false;
        AiTestRequested = false;
        ResetPaperlessTest();
        ResetAiTest();
        RaiseValidation();
        SaveError = null;
        JustSaved = false;
        IsDirty = Build() != _settings.Current;
    }

    private void OnStoredSettingsChanged()
    {
        /* The scan page saves through the same service; just re-check whether
           this page still differs from what's stored. */
        if (!_loading)
        {
            IsDirty = Build() != _settings.Current;
        }
    }

    private void ResetPaperlessTest()
    {
        _paperlessTest?.Cancel();
        PaperlessTestState = TestState.Idle;
        PaperlessTestMessage = "";
    }

    private void ResetAiTest()
    {
        _aiTest?.Cancel();
        AiTestState = TestState.Idle;
        AiTestMessage = "";
    }

    private void RaiseValidation()
    {
        base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(PaperlessUrlError)));
        base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(HasPaperlessUrlError)));
        base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(PaperlessTokenError)));
        base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(HasPaperlessTokenError)));
        base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(AiError)));
        base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowAiError)));
    }

    private static bool IsHttpUrl(string value) =>
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static string OrDefault(string value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}
