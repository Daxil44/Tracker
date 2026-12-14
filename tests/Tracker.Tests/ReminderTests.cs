using Tracker.Models;

namespace Tracker.Tests;

public sealed class ReminderTests
{
    // Thursday 2026-12-03, clock in UTC so local time == UTC in these tests.
    private static DateTimeOffset At(int hour, int minute) => new(2026, 12, 3, hour, minute, 0, TimeSpan.Zero);

    private static UserPreferences OfficeHours(int intervalMinutes = 30) => new()
    {
        RemindersEnabled = true,
        OfficeStart = new TimeOnly(8, 0),
        OfficeEnd = new TimeOnly(17, 0),
        ReminderIntervalMinutes = intervalMinutes,
        DailyGoalMl = 2400,
        BottleCapacityMl = 600,
    };

    [Fact]
    public async Task Keeps_reminding_every_interval_while_no_water_is_logged()
    {
        using var app = await TestApp.StartAsync(At(7, 59), OfficeHours(30));

        await app.AdvanceToAsync(At(8, 31));
        Assert.Single(app.Js.Notifications); // 8:30

        await app.AdvanceToAsync(At(9, 1));
        Assert.Equal(2, app.Js.Notifications.Count); // 9:00, still nothing logged

        await app.AdvanceToAsync(At(9, 31));
        Assert.Equal(3, app.Js.Notifications.Count); // 9:30
    }

    [Fact]
    public async Task Each_reminder_gets_its_own_notification_tag()
    {
        // Regression: one shared tag let Chrome on Windows silently replace the unclicked 8:30
        // notification, so the 9:00 one never popped up.
        using var app = await TestApp.StartAsync(At(7, 59), OfficeHours(30));

        await app.AdvanceToAsync(At(9, 1));

        Assert.Equal(2, app.Js.Notifications.Count);
        var tags = app.Js.Notifications.Select(n => n.Tag).ToList();
        Assert.All(tags, t => Assert.False(string.IsNullOrEmpty(t)));
        Assert.Equal(tags.Count, tags.Distinct().Count());
        Assert.Equal("tracker-water-202612030830", tags[0]);
        Assert.Equal("tracker-water-202612030900", tags[1]);
    }

    [Fact]
    public async Task Background_heartbeat_is_started_and_never_double_fires()
    {
        // Regression: page timers are paused by Chrome in unselected tabs, so reminders only arrived
        // when the tab was clicked. The worker heartbeat calls OnTick instead.
        using var app = await TestApp.StartAsync(At(7, 59), OfficeHours(30));
        Assert.True(app.Js.TickerStarted);

        await app.AdvanceToAsync(At(8, 31));
        Assert.Single(app.Js.Notifications);

        // Extra heartbeats (worker + page timer + tab shown again) must not repeat the same reminder.
        await Task.WhenAll(app.Reminders.OnTick(), app.Reminders.OnTick(), app.Reminders.OnTick());
        Assert.Single(app.Js.Notifications);
    }

    [Fact]
    public async Task Logging_water_restarts_the_countdown()
    {
        using var app = await TestApp.StartAsync(At(7, 59), OfficeHours(30));

        await app.AdvanceToAsync(At(8, 31));
        Assert.Single(app.Js.Notifications);

        await app.AdvanceToAsync(At(8, 45));
        await app.Water.AddAsync(600, "Full bottle");

        await app.AdvanceToAsync(At(9, 14));
        Assert.Single(app.Js.Notifications); // no 9:00 reminder: drank at 8:45

        await app.AdvanceToAsync(At(9, 16));
        Assert.Equal(2, app.Js.Notifications.Count); // 8:45 + 30 min = 9:15
        Assert.Equal("tracker-water-202612030915", app.Js.Notifications[1].Tag);

        await app.AdvanceToAsync(At(9, 46));
        Assert.Equal(3, app.Js.Notifications.Count); // still nothing logged -> 9:45
    }

    [Fact]
    public async Task Snooze_delays_by_15_minutes_then_resumes_the_interval()
    {
        using var app = await TestApp.StartAsync(At(7, 59), OfficeHours(30));

        await app.AdvanceToAsync(At(8, 31));
        await app.Reminders.SnoozeAsync(); // at 8:31 -> until 8:46

        await app.AdvanceToAsync(At(8, 45));
        Assert.Single(app.Js.Notifications);

        await app.AdvanceToAsync(At(8, 47));
        Assert.Equal(2, app.Js.Notifications.Count);

        await app.AdvanceToAsync(At(9, 17));
        Assert.Equal(3, app.Js.Notifications.Count); // 8:46 + 30 min
    }

    [Fact]
    public async Task Stops_after_goal_is_reached()
    {
        using var app = await TestApp.StartAsync(At(7, 59), OfficeHours(30));

        await app.AdvanceToAsync(At(8, 10));
        await app.Water.AddAsync(2400, "Custom");

        await app.AdvanceToAsync(At(10, 0));
        Assert.Empty(app.Js.Notifications);
    }

    [Fact]
    public async Task Nothing_outside_office_hours()
    {
        using var app = await TestApp.StartAsync(At(17, 0), OfficeHours(30));

        await app.AdvanceToAsync(At(19, 0));
        Assert.Empty(app.Js.Notifications);
    }
}
