using System.Text.Json;
using System.Text.Json.Serialization;
using PaperlessScanner.Core.Models;

namespace PaperlessScanner.Core.Services;

/*  Reads and writes settings.json in the per-user application data folder
 (%APPDATA%\PaperlessScanner on Windows, ~/Library/Application Support/PaperlessScanner on macOS).
 On first run it imports a config.yaml left behind by the old Python app, if one is found. */
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly IReadOnlyList<string> _legacyConfigPaths;

    public SettingsStore(string? filePath = null, IEnumerable<string>? legacyConfigPaths = null)
    {
        FilePath = filePath ?? Path.Combine(DefaultDirectory, "settings.json");
        _legacyConfigPaths = (legacyConfigPaths ?? DefaultLegacyPaths()).ToList();
    }

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PaperlessScanner");

    public string FilePath { get; }

    public bool ImportedLegacyConfig { get; private set; }

    public AppSettings Load()
    {
        ImportedLegacyConfig = false;

        if (File.Exists(FilePath))
        {
            try
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions);
                if (settings is not null)
                {
                    return settings;
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                // A corrupt or unreadable file shouldn't stop the app from starting;
                // fall through to defaults and let the user re-enter settings.
            }

            return new AppSettings();
        }

        foreach (var legacyPath in _legacyConfigPaths)
        {
            try
            {
                if (!File.Exists(legacyPath))
                {
                    continue;
                }

                var imported = LegacyConfig.Parse(File.ReadAllText(legacyPath));
                if (imported != new AppSettings())
                {
                    ImportedLegacyConfig = true;
                    Save(imported);
                    return imported;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return new AppSettings();
    }

    public void Save(AppSettings settings)
    {
        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Write-then-rename so a crash mid-save can't leave a truncated file.
        var tempPath = FilePath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(settings, JsonOptions));
        if (!OperatingSystem.IsWindows())
        {
            // The file holds API tokens: keep it readable by the owner only.
            File.SetUnixFileMode(tempPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.Move(tempPath, FilePath, overwrite: true);
    }

    private static IEnumerable<string> DefaultLegacyPaths()
    {
        yield return Path.Combine(AppContext.BaseDirectory, "config.yaml");
        yield return Path.Combine(Environment.CurrentDirectory, "config.yaml");
    }
}
