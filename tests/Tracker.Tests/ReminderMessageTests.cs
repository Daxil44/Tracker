using Tracker.Models;
using Tracker.Services;

namespace Tracker.Tests;

public sealed class ReminderMessageTests
{
    private static DateTimeOffset At(int hour, int minute) => new(2026, 12, 3, hour, minute, 0, TimeSpan.Zero);

    private static IEnumerable<string> AllTemplates =>
        ReminderMessages.Friendly.Concat(ReminderMessages.Cheeky).Concat(ReminderMessages.Dramatic)
            .Concat(ReminderMessages.AlmostThere).Append(ReminderMessages.Test);

    public static TheoryData<string> Templates => new(AllTemplates);

    [Theory]
    [MemberData(nameof(Templates))]
    public void Every_line_reads_cleanly_with_and_without_a_name(string template)
    {
        var named = ReminderMessages.Personalize(template, "Daxil");
        Assert.Contains("Daxil", named);
        Assert.DoesNotContain("{name}", named);

        var anonymous = ReminderMessages.Personalize(template, null);
        Assert.DoesNotContain("{name}", anonymous);
        Assert.DoesNotContain("  ", anonymous);       // no double spaces left behind
        Assert.DoesNotContain(" ,", anonymous);
        Assert.DoesNotContain(" .", anonymous);
        Assert.DoesNotContain(" ?", anonymous);
        Assert.DoesNotContain(",,", anonymous);
        Assert.DoesNotContain("??", anonymous);
        Assert.False(anonymous.StartsWith(','));
        Assert.True(char.IsUpper(anonymous[0]) || !char.IsLetter(anonymous[0]));
    }

    [Theory]
    [InlineData("Hey {name}, your bottle misses you.", "Hey, your bottle misses you.")]
    [InlineData("{name}, quick sip? It takes 5 seconds. I timed it.", "Quick sip? It takes 5 seconds. I timed it.")]
    [InlineData("Water break, {name}! Your future self says thanks.", "Water break! Your future self says thanks.")]
    [InlineData("Hello? {name}? It's me, your hydration. Remember me?", "Hello? It's me, your hydration. Remember me?")]
    [InlineData("Plot twist, {name}: the water was within arm's reach the whole time.", "Plot twist: the water was within arm's reach the whole time.")]
    public void Lines_without_a_name(string template, string expected) =>
        Assert.Equal(expected, ReminderMessages.Personalize(template, " "));

    [Fact]
    public void The_removed_line_is_not_in_the_list() =>
        Assert.DoesNotContain(AllTemplates, t => t.Contains("I'm not mad"));

    [Fact]
    public void Never_the_same_line_twice_in_a_row()
    {
        string? previous = null;
        for (var i = 0; i < 200; i++)
        {
            var next = ReminderMessages.Pick("Daxil", ignoredInARow: 0, almostThere: false, previous);
            Assert.NotEqual(previous, next);
            previous = next;
        }
    }

    [Fact]
    public async Task Reminders_get_more_dramatic_when_ignored_and_reset_after_a_drink()
    {
        var prefs = new UserPreferences
        {
            DisplayName = "Daxil",
            RemindersEnabled = true,
            OfficeStart = new TimeOnly(8, 0),
            OfficeEnd = new TimeOnly(17, 0),
            ReminderIntervalMinutes = 30,
        };
        using var app = await TestApp.StartAsync(At(7, 59), prefs);

        await app.AdvanceToAsync(At(9, 31)); // 8:30, 9:00, 9:30 with nothing logged
        var titles = app.Js.Notifications.Select(n => n.Title).ToList();
        Assert.Equal(3, titles.Count);
        Assert.StartsWith("💧", titles[0]);  // friendly
        Assert.StartsWith("👀", titles[1]);  // cheeky
        Assert.StartsWith("🥺", titles[2]);  // dramatic
        Assert.All(titles, t => Assert.Contains("Daxil", t));
        Assert.Equal(titles[2], app.Reminders.ActiveMessage); // in-app banner shows the same line

        await app.Water.AddAsync(250, "Glass"); // drank at 9:31 -> next at 10:01, friendly again
        await app.AdvanceToAsync(At(10, 2));
        Assert.StartsWith("💧", app.Js.Notifications[^1].Title);
    }

    [Fact]
    public async Task Funny_wording_stays_on_even_if_it_was_switched_off_before()
    {
        // The on/off switch was removed; a saved "funnyReminders": false from then must be ignored.
        using var first = await TestApp.StartAsync(At(7, 0));
        first.Js.Storage["tracker.preferences.v1"] =
            """{"displayName":"Daxil","remindersEnabled":true,"funnyReminders":false,"officeStart":"08:00:00","officeEnd":"17:00:00","reminderIntervalMinutes":30}""";

        using var app = await TestApp.StartAsync(At(7, 59), browser: first.Js);
        await app.AdvanceToAsync(At(8, 31));

        var title = Assert.Single(app.Js.Notifications).Title;
        Assert.StartsWith("💧", title);
        Assert.Contains("Daxil", title);
    }
}
