using Tracker.Models;
using Tracker.Serialization;
using Microsoft.JSInterop;

namespace Tracker.Services;

/// <summary>
/// Decides when to remind the user to drink, and shows a browser notification plus an in-app banner.
/// A reminder is due <c>interval</c> minutes after the latest of: office hours starting, the app being
/// opened, the last reminder, or the last drink. Logging water therefore pushes the next reminder back.
/// Runs only while the page is open (browsers give pages no way to wake up when closed).
/// </summary>
public sealed class ReminderService(
    IJSRuntime js,
    LocalStorageService storage,
    PreferencesService preferences,
    WaterTrackingService tracking,
    TimeProvider clock,
    ILogger<ReminderService> logger) : IDisposable
{
    public const int SnoozeMinutes = 15;

    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan ActiveReminderLifetime = TimeSpan.FromHours(2);

    private static readonly TimeSpan OpenGrace = TimeSpan.FromMinutes(1);

    private ReminderState _state = new();

    /// <summary>When this tab loaded the app.</summary>
    private DateTimeOffset _openedAt;

    /// <summary>Set when reminders are switched on or resumed: the interval counts from then.</summary>
    private DateTimeOffset? _countFrom;
    private CancellationTokenSource? _loop;
    private DotNetObjectReference<ReminderService>? _self;
    private bool _ticking;
    private string _signature = "";

    public event Action? Changed;

    /// <summary>"default", "granted", "denied" or "unsupported".</summary>
    public string Permission { get; private set; } = "default";

    public bool NotificationsAllowed => Permission == "granted";

    public async Task InitializeAsync()
    {
        _state = await storage.GetAsync(StorageKeys.Reminders, AppJsonContext.Default.ReminderState) ?? new();
        Permission = await js.InvokeAsync<string>("tracker.notify.permission");

        _openedAt = clock.GetLocalNow();
        tracking.Changed += OnTrackingChanged;

        _loop = new CancellationTokenSource();
        _ = RunAsync(_loop.Token);

        // Main heartbeat: a Web Worker in tracker.js calls OnTick. Page timers (the loop above) are
        // throttled or paused by Chrome when the tab isn't selected, so they are only the backup.
        try
        {
            _self = DotNetObjectReference.Create(this);
            await js.InvokeAsync<bool>("tracker.ticker.start", _self, (int)TickInterval.TotalSeconds);
        }
        catch (JSException ex)
        {
            logger.LogWarning(ex, "Background reminder heartbeat could not start; using the page timer only.");
        }
    }

    /// <summary>Called from tracker.js: by the worker heartbeat and when the tab becomes visible again.</summary>
    [JSInvokable]
    public Task OnTick() => TickAsync();

    public ReminderStatus GetStatus(DateTimeOffset now)
    {
        var prefs = preferences.Current;
        if (!prefs.RemindersEnabled)
        {
            return new(ReminderStatusKind.Off);
        }

        var today = DateOnly.FromDateTime(now.DateTime);
        if (_state.PausedOn == today)
        {
            return new(ReminderStatusKind.Paused);
        }

        if (prefs.ReminderStopAtGoal && tracking.TodayProgress.GoalReached)
        {
            return new(ReminderStatusKind.GoalReached);
        }

        if (CurrentWindow(now, prefs) is not { } window)
        {
            return new(ReminderStatusKind.OutsideHours, NextWindowStart(now, prefs));
        }

        var lastDrink = LastDrink();

        // A snooze applies to this office-hours window, unless the user drank since snoozing.
        if (_state.SnoozedUntil is { } until && until >= window.Start && !(lastDrink >= _state.SnoozedAt))
        {
            return now < until
                ? new(ReminderStatusKind.Snoozed, until)
                : new(ReminderStatusKind.Scheduled, until);
        }

        var anchor = Latest(window.Start, _countFrom, _state.LastRemindedAt, lastDrink);
        var due = anchor.AddMinutes(prefs.ReminderIntervalMinutes);

        // Opening or refreshing the page must not delay the schedule (a 9:00 reminder stays at 9:00).
        // Only if a reminder is already overdue when the app opens, wait a moment instead of popping
        // up instantly.
        var graceEnd = _openedAt + OpenGrace;
        if (due < graceEnd)
        {
            due = graceEnd;
        }
        return due < window.End
            ? new(ReminderStatusKind.Scheduled, due)
            : new(ReminderStatusKind.OutsideHours, NextWindowStart(window.End, prefs));
    }

    /// <summary>True while a reminder has fired and the user hasn't drunk, snoozed or dismissed since.</summary>
    public bool IsReminderActive(DateTimeOffset now) =>
        _state.ActiveSince is { } since
        && preferences.Current.RemindersEnabled
        && now - since < ActiveReminderLifetime
        && DateOnly.FromDateTime(since.DateTime) == DateOnly.FromDateTime(now.DateTime)
        && !(LastDrink() >= since);

    public async Task SetEnabledAsync(bool enabled)
    {
        if (enabled)
        {
            _countFrom = clock.GetLocalNow();
        }
        else
        {
            _state.ActiveSince = null;
            _state.SnoozedAt = _state.SnoozedUntil = null;
            await SaveAsync();
        }

        await preferences.UpdateAsync(p => p with { RemindersEnabled = enabled });
        RaiseChanged();
    }

    public async Task<string> RequestPermissionAsync()
    {
        Permission = await js.InvokeAsync<string>("tracker.notify.request");
        RaiseChanged();
        return Permission;
    }

    public async Task SnoozeAsync()
    {
        var now = clock.GetLocalNow();
        _state.SnoozedAt = now;
        _state.SnoozedUntil = now.AddMinutes(SnoozeMinutes);
        _state.ActiveSince = null;
        await SaveAsync();
        RaiseChanged();
    }

    public async Task PauseForTodayAsync()
    {
        _state.PausedOn = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        _state.SnoozedAt = _state.SnoozedUntil = null;
        _state.ActiveSince = null;
        await SaveAsync();
        RaiseChanged();
    }

    public async Task ResumeAsync()
    {
        _state.PausedOn = null;
        _state.SnoozedAt = _state.SnoozedUntil = null;
        _countFrom = clock.GetLocalNow();
        await SaveAsync();
        RaiseChanged();
    }

    /// <summary>Forgets snooze/pause/last-reminder state (used by "Delete all data").</summary>
    public async Task ResetAsync()
    {
        _state = new ReminderState();
        _countFrom = clock.GetLocalNow();
        await storage.RemoveAsync(StorageKeys.Reminders);
        RaiseChanged();
    }

    public async Task DismissAsync()
    {
        _state.ActiveSince = null;
        await SaveAsync();
        RaiseChanged();
    }

    /// <returns><c>false</c> if the browser refused to show it (blocked, unsupported, or mobile Chrome).</returns>
    public async Task<bool> SendTestAsync() =>
        await js.InvokeAsync<bool>("tracker.notify.show",
            ReminderMessages.TestMessage(preferences.Current.DisplayName),
            ProgressMessage(),
            $"tracker-test-{clock.GetUtcNow().ToUnixTimeMilliseconds()}");

    /// <summary>Headline of the reminder now showing in the app.</summary>
    public string ActiveMessage => _state.LastMessage ?? ReminderMessages.Plain;

    /// <summary>
    /// A unique notification tag per reminder, so each one pops up instead of silently replacing the last.
    /// Built from the due time so multiple open tabs firing the same reminder share one notification.
    /// </summary>
    public static string ReminderTag(DateTimeOffset due) =>
        $"tracker-water-{due.ToUniversalTime():yyyyMMddHHmm}";

    /// <summary>When the reminder now showing in the app fired (null if none).</summary>
    public DateTimeOffset? ActiveSince => _state.ActiveSince;

    public string ProgressMessage()
    {
        var p = tracking.TodayProgress;
        var unit = preferences.Current.Unit;
        if (p.GoalReached)
        {
            return $"Goal reached: {VolumeFormat.Format(p.IntakeMl, unit)} today.";
        }

        var bottles = VolumeFormat.Bottles(p.BottlesRemaining);
        var noun = p.BottlesRemaining == 1 ? "bottle" : "bottles";
        return p.IntakeMl == 0
            ? $"Nothing logged yet. Your goal today is {VolumeFormat.Format(p.GoalMl, unit)}."
            : $"{VolumeFormat.Format(p.IntakeMl, unit)} of {VolumeFormat.Format(p.GoalMl, unit)} so far, {bottles} {noun} to go.";
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        // Uses the injected clock so tests can fast-forward time; in the app it's the system clock.
        using var timer = new PeriodicTimer(TickInterval, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                await TickAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task TickAsync()
    {
        // Two heartbeats (worker + page timer) can overlap; never run two checks at once.
        if (_ticking)
        {
            return;
        }

        _ticking = true;
        try
        {
            // Pick up changes another open tab may have made (e.g. it already fired this reminder).
            _state = await storage.GetAsync(StorageKeys.Reminders, AppJsonContext.Default.ReminderState) ?? _state;
            Permission = await js.InvokeAsync<string>("tracker.notify.permission");

            // Water logged or settings changed in another tab count too (and show up here within ~20 s).
            await preferences.RefreshAsync();
            await tracking.RefreshAsync();
            tracking.CheckForNewDay();

            var now = clock.GetLocalNow();
            if (GetStatus(now) is { Kind: ReminderStatusKind.Scheduled, At: { } due } && due <= now)
            {
                await FireAsync(now, due);
            }

            RaiseChangedIfDifferent(now);
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Reminder check failed.");
        }
        finally
        {
            _ticking = false;
        }
    }

    private async Task FireAsync(DateTimeOffset now, DateTimeOffset due)
    {
        // Unanswered reminders in a row (today, with no drink in between) make the wording more dramatic.
        var previous = _state.LastRemindedAt;
        var answered = previous is null
                       || DateOnly.FromDateTime(previous.Value.DateTime) != DateOnly.FromDateTime(now.DateTime)
                       || LastDrink() >= previous;
        _state.IgnoredInARow = answered ? 0 : _state.IgnoredInARow + 1;

        var prefs = preferences.Current;
        var progress = tracking.TodayProgress;
        var almostThere = progress.IntakeMl > 0 && progress.RemainingMl <= progress.BottleCapacityMl;
        _state.LastMessage = ReminderMessages.Pick(prefs.DisplayName, _state.IgnoredInARow, almostThere, _state.LastMessage);

        _state.LastRemindedAt = now;
        _state.SnoozedAt = _state.SnoozedUntil = null;
        _state.ActiveSince = now;
        await SaveAsync();

        if (NotificationsAllowed)
        {
            await js.InvokeAsync<bool>("tracker.notify.show", _state.LastMessage, ProgressMessage(), ReminderTag(due));
        }

        RaiseChanged();
    }

    private async void OnTrackingChanged()
    {
        // Drinking answers the current reminder and restarts the countdown.
        if (_state.ActiveSince is { } since && LastDrink() >= since)
        {
            _state.ActiveSince = null;
            await SaveAsync();
        }

        RaiseChanged();
    }

    private DateTimeOffset? LastDrink() => tracking.TodayEntries.MaxBy(e => e.LoggedAt)?.LoggedAt;

    private async Task SaveAsync() =>
        await storage.SetAsync(StorageKeys.Reminders, _state, AppJsonContext.Default.ReminderState);

    private void RaiseChanged()
    {
        _signature = Signature(clock.GetLocalNow());
        Changed?.Invoke();
    }

    private void RaiseChangedIfDifferent(DateTimeOffset now)
    {
        if (Signature(now) != _signature)
        {
            RaiseChanged();
        }
    }

    private string Signature(DateTimeOffset now)
    {
        var status = GetStatus(now);
        return $"{status.Kind}|{status.At:O}|{IsReminderActive(now)}|{Permission}";
    }

    /// <summary>The office-hours window containing <paramref name="now"/>. Supports overnight hours (end before start).</summary>
    private static (DateTimeOffset Start, DateTimeOffset End)? CurrentWindow(DateTimeOffset now, UserPreferences prefs)
    {
        if (prefs.OfficeStart == prefs.OfficeEnd)
        {
            return null;
        }

        var today = DateOnly.FromDateTime(now.DateTime);
        foreach (var day in new[] { today.AddDays(-1), today })
        {
            var start = At(day, prefs.OfficeStart, now.Offset);
            var end = prefs.OfficeEnd > prefs.OfficeStart
                ? At(day, prefs.OfficeEnd, now.Offset)
                : At(day.AddDays(1), prefs.OfficeEnd, now.Offset);
            if (start <= now && now < end)
            {
                return (start, end);
            }
        }

        return null;
    }

    private static DateTimeOffset? NextWindowStart(DateTimeOffset after, UserPreferences prefs)
    {
        if (prefs.OfficeStart == prefs.OfficeEnd)
        {
            return null;
        }

        var day = DateOnly.FromDateTime(after.DateTime);
        for (var i = 0; i < 2; i++)
        {
            var start = At(day.AddDays(i), prefs.OfficeStart, after.Offset);
            if (start >= after)
            {
                return start;
            }
        }

        return null;
    }

    private static DateTimeOffset At(DateOnly day, TimeOnly time, TimeSpan offset) =>
        new(day.ToDateTime(time), offset);

    private static DateTimeOffset Latest(DateTimeOffset first, params DateTimeOffset?[] others)
    {
        var latest = first;
        foreach (var value in others)
        {
            if (value is { } v && v > latest)
            {
                latest = v;
            }
        }

        return latest;
    }

    public void Dispose()
    {
        tracking.Changed -= OnTrackingChanged;
        _loop?.Cancel();
        _loop?.Dispose();
        if (_self is not null)
        {
            _ = js.InvokeVoidAsync("tracker.ticker.stop");
            _self.Dispose();
        }
    }
}
