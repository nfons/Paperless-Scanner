using PaperlessScanner.Core.Models;

namespace PaperlessScanner.Core.Services;

public interface ISettingsService
{
    AppSettings Current { get; }

    // Raised after Update stores a different value.
    event EventHandler? Changed;

    void Update(AppSettings settings);
}

public sealed class SettingsService : ISettingsService
{
    private readonly SettingsStore _store;

    public SettingsService(SettingsStore store)
    {
        _store = store;
        Current = store.Load();
    }

    public AppSettings Current { get; private set; }

    public event EventHandler? Changed;

    public void Update(AppSettings settings)
    {
        if (settings == Current)
        {
            return;
        }

        _store.Save(settings);
        Current = settings;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
