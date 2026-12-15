namespace Tracker.Services;

/// <summary>
/// Playful reminder lines. They get more dramatic the more reminders in a row go unanswered.
/// "{name}" is the user's display name; every line also reads naturally with no name set.
/// </summary>
public static class ReminderMessages
{
    public const string Plain = "Time for some water";

    /// <summary>First reminder since the last drink: friendly.</summary>
    public static readonly string[] Friendly =
    [
        "Hey {name}, your bottle misses you.",
        "{name}, quick sip? It takes 5 seconds. I timed it.",
        "Water break, {name}! Your future self says thanks.",
        "Psst, {name}. Your bottle is just sitting there. Awkward.",
        "{name}, you're 60% water. Time for a top-up.",
        "Sip sip hooray! Your turn, {name}.",
        "Your plants get watered more than you do, {name}.",
    ];

    /// <summary>One reminder ignored: cheeky.</summary>
    public static readonly string[] Cheeky =
    [
        "Still no water, {name}? Your bottle is starting to take it personally.",
        "Reminder #2, {name}. The bottle and I have been talking.",
        "{name}, even your coffee thinks you should drink some water.",
        "One sip, {name}. That's all I'm asking. For now.",
        "Hello? {name}? It's me, your hydration. Remember me?",
        "{name}, I saw you ignore that last reminder. The bottle saw it too.",
        "Your bottle just sighed loudly, {name}. Do something.",
        "{name}, hydration called. You sent it to voicemail.",
        "Not to be dramatic, {name}, but your water is getting lonely.",
        "{name}, you've opened 12 tabs today and zero water bottles.",
        "Quick reminder, {name}: water doesn't drink itself. I checked.",
        "{name}, even your laptop fan is working harder than your kidneys right now.",
        "Your bottle is still full, {name}. Suspicious.",
        "{name}, one sip now or a strongly worded notification later. Your choice.",
        "Achievement unlocked, {name}: Ignored a Reminder. Next one: Drink Water.",
        "{name}, your water is right there. Like, RIGHT there.",
        "Bold strategy, {name}. Let's see if your headache likes it.",
        "{name}, I'll keep this short: sip.",
        "Your future self just texted, {name}. It says 'drink water, idiot.'",
        "{name}, the bottle cap is not going to unscrew itself.",
    ];

    /// <summary>Two or more ignored: dramatic.</summary>
    public static readonly string[] Dramatic =
    [
        "{name}, your bottle has filed a missing person report.",
        "Fine, {name}. I'll just sit here. Being water. Alone.",
        "{name}, a raisin was once a grape. Just saying.",
        "This is your bottle's final offer, {name}. (It isn't. I'll be back.)",
        "{name}, I've seen cactuses drink more than this.",
        "Plot twist, {name}: the water was within arm's reach the whole time.",
    ];

    /// <summary>One bottle or less left to reach the goal: encouraging.</summary>
    public static readonly string[] AlmostThere =
    [
        "So close, {name}! One more bottle and you win today.",
        "{name}, you're almost there. Don't let the bottle down now.",
    ];

    public const string Test = "It works, {name}! This is how I'll bug you about water.";

    /// <summary>
    /// Picks a line for this reminder.
    /// </summary>
    /// <param name="ignoredInARow">Reminders already sent since the last drink (0 for the first).</param>
    /// <param name="almostThere">True when one bottle or less remains.</param>
    /// <param name="previous">The last line shown, so the same one isn't used twice in a row.</param>
    public static string Pick(string? name, int ignoredInARow, bool almostThere, string? previous, Random? random = null)
    {
        var (emoji, pool) = (almostThere && ignoredInARow == 0, ignoredInARow) switch
        {
            (true, _) => ("🏁", AlmostThere),
            (_, <= 0) => ("💧", Friendly),
            (_, 1) => ("👀", Cheeky),
            _ => ("🥺", Dramatic),
        };

        var options = pool.Select(template => $"{emoji} {Personalize(template, name)}").Where(line => line != previous).ToArray();
        if (options.Length == 0)
        {
            options = [$"{emoji} {Personalize(pool[0], name)}"];
        }

        return options[(random ?? Random.Shared).Next(options.Length)];
    }

    public static string TestMessage(string? name) => $"✅ {Personalize(Test, name)}";

    /// <summary>Fills in the name, or removes it cleanly when none is set.</summary>
    public static string Personalize(string template, string? name)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            return template.Replace("{name}", name.Trim());
        }

        var text = template
            .Replace("? {name}?", "?")  // "Hello? {name}? It's"  -> "Hello? It's"
            .Replace(", {name},", ",")  // "dramatic, {name}, but" -> "dramatic, but"
            .Replace(" {name},", ",")   // "Hey {name}, your…"   -> "Hey, your…"
            .Replace(", {name}", "")    // "Water break, {name}!" -> "Water break!"
            .Replace("{name}, ", "")    // "{name}, quick sip?"   -> "quick sip?"
            .Replace(" {name}", "")
            .Replace("{name}", "")
            .Trim();

        return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
    }
}
