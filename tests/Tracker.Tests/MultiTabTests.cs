using Tracker.Models;

namespace Tracker.Tests;

/// <summary>Two tabs (or a refresh) share localStorage but each has its own in-memory copy.</summary>
public sealed class MultiTabTests
{
    private static DateTimeOffset At(int hour, int minute) => new(2026, 12, 3, hour, minute, 0, TimeSpan.Zero);

    private static UserPreferences OfficeHours() => new()
    {
        RemindersEnabled = true,
        OfficeStart = new TimeOnly(8, 0),
        OfficeEnd = new TimeOnly(17, 0),
        ReminderIntervalMinutes = 30,
    };

    [Fact]
    public async Task Logging_in_two_tabs_keeps_both_entries()
    {
        using var tabA = await TestApp.StartAsync(At(9, 0));
        using var tabB = await TestApp.StartAsync(At(9, 0), browser: tabA.Js);

        await tabA.Water.AddAsync(600, "Full bottle");
        await tabB.Water.AddAsync(250, "Glass"); // tab B never saw A's entry in memory

        using var fresh = await TestApp.StartAsync(At(9, 1), browser: tabA.Js);
        Assert.Equal(850, fresh.Water.TodayProgress.IntakeMl);
        Assert.Equal(2, fresh.Water.TodayEntries.Count);
    }

    [Fact]
    public async Task Undo_in_a_stale_tab_does_not_erase_other_tabs_entries()
    {
        using var tabA = await TestApp.StartAsync(At(9, 0));
        using var tabB = await TestApp.StartAsync(At(9, 0), browser: tabA.Js);

        await tabB.Water.AddAsync(250, "Glass");
        tabA.Clock.Advance(TimeSpan.FromMinutes(1));
        await tabA.Water.AddAsync(600, "Full bottle");

        // Tab B undoes "the last entry": that is A's 600 ml, the most recent one saved.
        tabB.Clock.Advance(TimeSpan.FromMinutes(2));
        var removed = await tabB.Water.UndoLastAsync();

        Assert.Equal(600, removed!.AmountMl);
        using var fresh = await TestApp.StartAsync(At(9, 5), browser: tabA.Js);
        Assert.Equal(250, fresh.Water.TodayProgress.IntakeMl);
    }

    [Fact]
    public async Task Settings_changed_in_two_tabs_are_both_kept()
    {
        using var tabA = await TestApp.StartAsync(At(9, 0));
        using var tabB = await TestApp.StartAsync(At(9, 0), browser: tabA.Js);

        await tabA.Preferences.UpdateAsync(p => p with { DisplayName = "Daxil" });
        await tabB.Preferences.UpdateAsync(p => p with { DailyGoalMl = 1800 });

        using var fresh = await TestApp.StartAsync(At(9, 1), browser: tabA.Js);
        Assert.Equal("Daxil", fresh.Preferences.Current.DisplayName);
        Assert.Equal(1800, fresh.Preferences.Current.DailyGoalMl);
    }

    [Fact]
    public async Task Other_tabs_see_new_water_on_their_next_check()
    {
        using var tabA = await TestApp.StartAsync(At(9, 0));
        using var tabB = await TestApp.StartAsync(At(9, 0), browser: tabA.Js);

        await tabA.Water.AddAsync(600, "Full bottle");
        Assert.Equal(0, tabB.Water.TodayProgress.IntakeMl);

        await tabB.Reminders.OnTick();
        Assert.Equal(600, tabB.Water.TodayProgress.IntakeMl);
    }

    [Fact]
    public async Task Refreshing_the_page_does_not_delay_the_next_reminder()
    {
        var first = await TestApp.StartAsync(At(7, 59), OfficeHours());
        await first.AdvanceToAsync(At(8, 31)); // reminder at 8:30
        Assert.Single(first.Js.Notifications);
        first.Dispose(); // user refreshes at 8:55

        using var reopened = await TestApp.StartAsync(At(8, 55), browser: first.Js);
        await reopened.AdvanceToAsync(At(8, 59));
        Assert.Single(reopened.Js.Notifications);

        await reopened.AdvanceToAsync(At(9, 1));
        Assert.Equal(2, reopened.Js.Notifications.Count); // still 9:00, not 9:25
    }

    [Fact]
    public async Task Overdue_reminder_waits_a_moment_after_opening_instead_of_popping_instantly()
    {
        // Opened mid-morning with nothing logged: the 8:30 reminder is long overdue.
        using var app = await TestApp.StartAsync(At(10, 0), OfficeHours());

        await app.AdvanceToAsync(At(10, 0).AddSeconds(40));
        Assert.Empty(app.Js.Notifications);

        await app.AdvanceToAsync(At(10, 2));
        Assert.Single(app.Js.Notifications);
    }
}
