using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.JSInterop;
using Tracker.Models;
using Tracker.Services;

namespace Tracker.Tests;

/// <summary>Stands in for wwwroot/js/tracker.js: an in-memory localStorage plus recorded notifications.</summary>
public sealed class FakeJsRuntime : IJSRuntime
{
    public Dictionary<string, string> Storage { get; } = [];
    public List<(string Title, string Body, string? Tag)> Notifications { get; } = [];
    public string Permission { get; set; } = "granted";

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
        InvokeAsync<TValue>(identifier, CancellationToken.None, args);

    public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
    {
        object? result = identifier switch
        {
            "tracker.storage.get" => Storage.GetValueOrDefault((string)args![0]!),
            "tracker.storage.set" => Set((string)args![0]!, (string)args[1]!),
            "tracker.storage.remove" => Storage.Remove((string)args![0]!),
            "tracker.notify.permission" => Permission,
            "tracker.notify.show" => Show((string)args![0]!, (string)args[1]!, args.Length > 2 ? (string?)args[2] : null),
            "tracker.theme.apply" => null,
            "tracker.ticker.start" => StartTicker(),
            "tracker.ticker.stop" => null,
            _ => throw new InvalidOperationException($"Unexpected JS call {identifier}"),
        };

        return ValueTask.FromResult(result is null ? default! : (TValue)result);
    }

    /// <summary>True once the app asked for the background (worker) heartbeat.</summary>
    public bool TickerStarted { get; private set; }

    private bool StartTicker()
    {
        TickerStarted = true;
        return true;
    }

    private bool Set(string key, string value)
    {
        Storage[key] = value;
        return true;
    }

    private bool Show(string title, string body, string? tag)
    {
        Notifications.Add((title, body, tag));
        return true;
    }
}

/// <summary>The app's services wired together with a fake clock and fake browser.</summary>
public sealed class TestApp : IDisposable
{
    public FakeTimeProvider Clock { get; }
    public FakeJsRuntime Js { get; }
    public PreferencesService Preferences { get; }
    public WaterTrackingService Water { get; }
    public ReminderService Reminders { get; }

    private TestApp(DateTimeOffset start, FakeJsRuntime? browser)
    {
        Js = browser ?? new FakeJsRuntime();
        Clock = new FakeTimeProvider(start) { AutoAdvanceAmount = TimeSpan.Zero };
        Clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        var storage = new LocalStorageService(Js, NullLogger<LocalStorageService>.Instance);
        Preferences = new PreferencesService(storage);
        Water = new WaterTrackingService(storage, Preferences, Clock);
        Reminders = new ReminderService(Js, storage, Preferences, Water, Clock, NullLogger<ReminderService>.Instance);
    }

    /// <param name="browser">Pass another app's <see cref="Js"/> to act as a second tab (or a page
    /// refresh) sharing the same saved data.</param>
    public static async Task<TestApp> StartAsync(
        DateTimeOffset start,
        UserPreferences? prefs = null,
        FakeJsRuntime? browser = null)
    {
        var app = new TestApp(start, browser);
        if (prefs is not null)
        {
            app.Js.Storage["tracker.preferences.v1"] =
                JsonSerializer.Serialize(prefs, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }

        await app.Preferences.InitializeAsync();
        await app.Water.InitializeAsync();
        await app.Reminders.InitializeAsync();
        return app;
    }

    /// <summary>Moves the clock forward in the app's 20-second reminder ticks, letting each tick run.</summary>
    public async Task AdvanceToAsync(DateTimeOffset target)
    {
        while (Clock.GetUtcNow() < target)
        {
            var step = TimeSpan.FromSeconds(20);
            var remaining = target - Clock.GetUtcNow();
            Clock.Advance(remaining < step ? remaining : step);
            await Task.Delay(5);
        }
    }

    public void Dispose() => Reminders.Dispose();
}
