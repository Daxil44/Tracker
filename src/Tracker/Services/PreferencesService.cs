using Tracker.Models;
using Tracker.Serialization;

namespace Tracker.Services;

public sealed class PreferencesService(LocalStorageService storage)
{
    public UserPreferences Current { get; private set; } = new();

    public event Action? Changed;

    public async Task InitializeAsync()
    {
        var stored = await storage.GetAsync(StorageKeys.Preferences, AppJsonContext.Default.UserPreferences);
        Current = (stored ?? new UserPreferences()).Sanitized();
    }

    /// <returns><c>false</c> if the change applied in memory but could not be saved.</returns>
    public async Task<bool> UpdateAsync(Func<UserPreferences, UserPreferences> update)
    {
        // Start from what's saved, not this tab's copy: another open tab may have changed other settings.
        // (If this tab saved again while we were reading, its own copy is the newest.)
        var writesBefore = _writes;
        var stored = await storage.GetAsync(StorageKeys.Preferences, AppJsonContext.Default.UserPreferences);
        var baseline = stored is not null && writesBefore == _writes ? stored.Sanitized() : Current;
        _writes++;
        Current = update(baseline).Sanitized();
        var saved = await storage.SetAsync(StorageKeys.Preferences, Current, AppJsonContext.Default.UserPreferences);
        Changed?.Invoke();
        return saved;
    }

    private int _writes;

    /// <summary>Picks up settings changed in another tab. Returns true if anything changed.</summary>
    public async Task<bool> RefreshAsync()
    {
        var writesBefore = _writes;
        var stored = await storage.GetAsync(StorageKeys.Preferences, AppJsonContext.Default.UserPreferences);
        if (stored is null || writesBefore != _writes)
        {
            return false; // nothing saved yet, or this tab saved while we were reading
        }

        var latest = stored.Sanitized();
        if (latest == Current || ToJson(latest) == ToJson(Current))
        {
            return false;
        }

        Current = latest;
        Changed?.Invoke();
        return true;
    }

    private static string ToJson(UserPreferences prefs) =>
        System.Text.Json.JsonSerializer.Serialize(prefs, AppJsonContext.Default.UserPreferences);

    /// <summary>Back to defaults and removed from storage.</summary>
    public async Task ResetAsync()
    {
        _writes++;
        Current = new UserPreferences();
        await storage.RemoveAsync(StorageKeys.Preferences);
        Changed?.Invoke();
    }
}
