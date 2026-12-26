// =====================================================================================
//  Shardfolk / BotRumourCommands.cs
//
//  [BotRumours: which news is going round and how far, or what one bot knows of it.
//  [BotRumourTest (only with devCommands): plants, passes on and clears made-up news.
// =====================================================================================

using System;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class BotRumourCommands
{
    // The newest items listed: a day of rumours on a full shard is hundreds.
    private const int MaxListed = 25;

    // Of an item's text in the list, so that a line fits the journal.
    private const int ShownText = 70;

    private const string Off = "Rumours are off (shardfolk.rumours): every bot knows all the news.";

    public static void Configure()
    {
        CommandSystem.Register("BotRumours", AccessLevel.GameMaster, BotRumours_OnCommand);

        if (BotConfig.DevCommands)
        {
            CommandSystem.Register("BotRumourTest", AccessLevel.GameMaster, BotRumourTest_OnCommand);
        }
    }

    [Usage("BotRumours [bot name]")]
    [Description("Lists the news going round among the bots: age, facet, how many bots know it, the most tellings, and how far from the event it is known. With a bot's name: what that bot knows, from whom, and what it would say.")]
    private static void BotRumours_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;

        if (!BotConfig.Rumours)
        {
            BotReply.Send(from, Off);
        }
        else if (e.Length == 0)
        {
            List(from);
        }
        else if (Find(from, string.Join(" ", e.Arguments)) is { } brain)
        {
            Show(from, brain);
        }
    }

    // Oldest first: the [Bots panel shows the last lines of a reply.
    private static void List(Mobile from)
    {
        var all = BotRumours.Report();
        BotReply.Send(from, $"{all.Count} news items, {BotRumours.HoldingCount()} bots know some{(all.Count > MaxListed ? $"; the newest {MaxListed}:" : ":")}");

        for (var i = Math.Max(0, all.Count - MaxListed); i < all.Count; i++)
        {
            var s = all[i];
            var text = s.Item.Text.Length > ShownText ? $"{s.Item.Text.AsSpan(0, ShownText)}..." : s.Item.Text;

            BotReply.Send(
                from,
                s.Bots == 0
                    ? $"#{s.Item.Id} {Age(BotRumours.AgeMs(s.Item))}, {s.Item.Map.Name}: no bot knows it: {text}"
                    : $"#{s.Item.Id} {Age(BotRumours.AgeMs(s.Item))}, {s.Item.Map.Name}: {s.Bots} bots, tellings {s.Tellings}, up to {s.Farthest} tiles: {text}"
            );
        }
    }

    /// <summary>What this bot knows, for the command and the [Bots panel.</summary>
    internal static void Show(Mobile from, BotBrain brain)
    {
        if (!BotConfig.Rumours)
        {
            BotReply.Send(from, Off);
            return;
        }

        var held = BotRumours.HeldBy(brain);

        if (held.Count == 0)
        {
            BotReply.Send(from, $"{brain.Profile.Name} knows no news.");
            return;
        }

        BotReply.Send(from, $"{brain.Profile.Name} knows {held.Count} (at most {BotRumours.MaxHeld}), and would say:");

        foreach (var r in held)
        {
            var how = r.Tellings == 0 ? "saw it" : $"from {BotRumours.TellerName(r) ?? "somebody"}, telling {r.Tellings}";
            BotReply.Send(from, $"#{r.Item.Id} {Age(BotRumours.AgeMs(r.Item))}, {how}: {BotRumours.TextFor(r, from)}");
        }
    }

    private static string Age(long ms) => ms < 60_000 ? "now" : ms < 100 * 60_000 ? $"{ms / 60_000} min" : $"{ms / 3_600_000.0:F1} h";

    private static BotBrain Find(Mobile from, string name)
    {
        if (BotManager.FindBrainByName(name) is { } brain)
        {
            return brain;
        }

        BotReply.Send(from, $"No bot called \"{name}\".");
        return null;
    }

    [Usage("BotRumourTest plant <bot> | tell <bot> <bot> | clear")]
    [Description("Testing rumours: 'plant' makes the bot the only one that saw a made-up death where it stands, 'tell' makes the first bot tell the second now (names with a space in quotes) or says which rule stops it, 'clear' drops the made-up news everywhere. Only with devCommands.")]
    private static void BotRumourTest_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;
        var what = e.Length > 0 ? e.GetString(0).ToLowerInvariant() : "";

        if (!BotConfig.Rumours)
        {
            BotReply.Send(from, Off);
        }
        else if (what == "plant" && e.Length > 1)
        {
            if (Find(from, string.Join(" ", e.Arguments, 1, e.Length - 1)) is not { } brain)
            {
                return;
            }

            if (brain.Body is not { Deleted: false } bot || bot.Map == null || bot.Map == Map.Internal)
            {
                BotReply.Send(from, $"{brain.Profile.Name} is offline.");
                return;
            }

            BotReply.Send(from, $"Only {brain.Profile.Name} saw it: {BotRumours.Plant(brain, bot).Item.Text}");
        }
        else if (what == "tell" && TryTwo(e, out var first, out var second))
        {
            if (Find(from, first) is not { } a || Find(from, second) is not { } b)
            {
                return;
            }

            if (BotRumours.TellNow(a, b, out var told) is { } why)
            {
                BotReply.Send(from, 33, $"Not told: {why}.");
                return;
            }

            BotReply.Send(from, $"{a.Profile.Name} told {b.Profile.Name} (telling {told.Tellings}), who would say: {BotRumours.TextFor(told, from)}");
        }
        else if (what == "clear" && e.Length == 1)
        {
            BotReply.Send(from, $"Test news dropped from {BotRumours.ClearTests()} bots.");
        }
        else
        {
            BotReply.Send(from, "Usage: [BotRumourTest plant <bot> | tell <bot> <bot> | clear");
        }
    }

    // "Bob Hale" "Ann Moor", or without the quotes where both have two names.
    private static bool TryTwo(CommandEventArgs e, out string first, out string second)
    {
        first = second = null;

        if (e.Length == 3)
        {
            first = e.GetString(1);
            second = e.GetString(2);
        }
        else if (e.Length == 5)
        {
            first = $"{e.GetString(1)} {e.GetString(2)}";
            second = $"{e.GetString(3)} {e.GetString(4)}";
        }

        return first != null;
    }
}
