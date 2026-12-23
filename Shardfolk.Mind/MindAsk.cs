// =====================================================================================
//  Shardfolk.Mind / MindAsk.cs
//
//  Now and then a friendly, talkative bot asks a player near it something it really has on its
//  mind: the price of a thing on its want list, a dungeon it does not dare enter or nobody has
//  rated, or something the player wears. It never offers to buy. The player then talks with
//  that bot, and its question is in the chat history, so what they answer is ordinary chat
//  that makes sense. At most one question per player in askMinutes, whichever bot asks, and
//  none within a minute of a remark. Part of MindNotice's look at the players.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class MindAsk
{
    /// <summary>A bot asks a player within this many tiles.</summary>
    public const int Range = 5;

    // Percent per look with a bot that would ask: a question comes a little while after the two meet, not at once.
    internal const int DefaultChance = 15;
    internal static int Chance = DefaultChance;

    /// <summary>Questions asked since start-up.</summary>
    internal static long Asked { get; private set; }

    /// <summary>
    /// Warmth and Talk of a bot that asks, at least. Not MindTone.High: job templates keep most bots' Talk well under
    /// it, so hardly one bot in a hundred has both that high, and a player would never meet one.
    /// </summary>
    internal const int Friendly = 50;

    /// <summary>True for a bot whose nature it is to ask: on the friendly and talkative side (never without personalities).</summary>
    internal static bool IsAsker(BotBrain brain) =>
        MindConfig.Personality && BotTraits.Of(brain.Profile) is { Warmth: >= Friendly, Talk: >= Friendly };

    // Why this bot would not ask this player anything now, or null.
    private static string WhyNot(BotBrain brain, PlayerMobile player)
    {
        if (!IsAsker(brain))
        {
            var t = BotTraits.Of(brain.Profile);
            return $"not its nature (Warmth {t.Warmth}, Talk {t.Talk}; it takes {Friendly} of both)";
        }

        return MindNotice.WhyNot(brain, player, false) ?? (MindRequests.HoldsGrudge(brain, player) ? "it holds a grudge" : null);
    }

    /// <summary>One chance for a bot near this player to ask. True if one did.</summary>
    internal static bool Try(PlayerMobile player, MindNotice.Seen seen, long now)
    {
        var minute = MindNotice.MinuteMs;

        // Not in their first minute either: they have just arrived.
        if (now - seen.Since < minute || seen.AskAt is { } last && now - last < (long)MindConfig.AskMinutes * minute ||
            seen.RemarkAt is { } remark && now - remark < minute || Utility.Random(100) >= Chance || MindNotice.WhyBusy(player) != null)
        {
            return false;
        }

        foreach (var m in player.Map.GetMobilesInRange<PlayerMobile>(player.Location, Range))
        {
            if (BotManager.GetBrain(m) is not { } brain || !IsAsker(brain) || WhyNot(brain, player) != null || Question(brain, player) is not { } line)
            {
                continue;
            }

            Ask(brain, player, seen, line, now);
            return true;
        }

        return false;
    }

    private static void Ask(BotBrain brain, PlayerMobile player, MindNotice.Seen seen, string line, long now)
    {
        if (seen != null)
        {
            seen.AskAt = now;
        }

        Asked++;
        brain.Watch?.Add($"asks {player.Name}: {line}");
        MindNotice.Say(brain, player, line, null);
    }

    // Bots whose reason [BotMindTest ask gives.
    private const int MaxReasons = 8;

    /// <summary>
    /// [BotMindTest ask: the nearest bot that would ask this player asks now, without the chance and the time limits
    /// and staff too; else why none can. Lines for whoever gave the command.
    /// </summary>
    internal static List<string> AskNow(PlayerMobile player)
    {
        if (!MindConfig.AskPlayers || !MindConfig.Personality)
        {
            return [$"No bot asks anything: shardfolk.mind.{(MindConfig.AskPlayers ? "personality" : "askPlayers")} is off."];
        }

        if (player.NetState == null || player.Map == null || BotManager.IsBot(player))
        {
            return [$"{player.Name} is not a player who is online."];
        }

        if (MindNotice.WhyBusy(player, true) is { } busy)
        {
            return [$"No bot asks {player.Name} anything now: {busy}."];
        }

        var near = new List<(int Distance, BotBrain Brain)>();

        foreach (var m in player.Map.GetMobilesInRange<PlayerMobile>(player.Location, Range))
        {
            if (BotManager.GetBrain(m) is { } brain)
            {
                near.Add((BotEconomy.Distance(player.Location, m.Location), brain));
            }
        }

        if (near.Count == 0)
        {
            return [$"No bot is within {Range} tiles of {player.Name}."];
        }

        near.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        var reasons = new List<string>();

        foreach (var (distance, brain) in near)
        {
            var why = WhyNot(brain, player);
            var line = why == null ? Question(brain, player) : null;

            if (line != null)
            {
                Ask(brain, player, MindNotice.Of(player), line, Core.TickCount);
                return [$"{brain.Profile.Name} ({distance} tiles) asks {player.Name}: {line}"];
            }

            if (reasons.Count < MaxReasons)
            {
                reasons.Add($"{brain.Profile.Name} ({distance} tiles): {why ?? "has nothing to ask"}");
            }
        }

        reasons.Insert(0, $"None of the {near.Count} bots within {Range} tiles of {player.Name} would ask:");
        return reasons;
    }

    /// <summary>One of the things this bot has to ask, or null if there is none.</summary>
    internal static string Question(BotBrain brain, PlayerMobile player)
    {
        var asks = new List<(MindSay Say, string What)>(3);

        if (Wanted(brain) is { } want)
        {
            asks.Add((MindSay.AskPrice, BotKnowledge.Many(want)));
        }

        if (Dungeon(brain) is { } dungeon)
        {
            asks.Add((dungeon.Rated ? MindSay.AskDungeonRisky : MindSay.AskDungeonUnrated, dungeon.Place.Name));
        }

        if (Gear(player) is { } gear)
        {
            asks.Add((MindSay.AskGear, BotPrompt.Words(gear.GetType().Name)));
        }

        if (asks.Count == 0)
        {
            return null;
        }

        var (say, what) = asks[Utility.Random(asks.Count)];
        return MindNotice.LineFor(brain, player, say, what);
    }

    // Something on its want list, any of them. Many entries are kinds ("Armor", "Potion") and not things, so the next is tried.
    private static Type Wanted(BotBrain brain)
    {
        var wants = brain.Profile.WantList;

        if (wants is not { Count: > 0 })
        {
            return null;
        }

        var start = Utility.Random(wants.Count);

        for (var i = 0; i < wants.Count; i++)
        {
            if (AssemblyHandler.FindTypeByName(wants[(start + i) % wants.Count]) is { IsAbstract: false } type && type.IsAssignableTo(typeof(Item)))
            {
                return type;
            }
        }

        return null;
    }

    // A dungeon on its facet that nobody has rated or that is too much for the bot, any of them.
    private static BotDungeonView? Dungeon(BotBrain brain)
    {
        var bot = brain.Body;
        var limit = BotDungeons.HuntLimit(bot);
        var dungeons = BotKnowledge.Dungeons(bot, bot.Map);
        dungeons.RemoveAll(d => d.Rated && !d.Marked && d.Ratio < limit);
        return dungeons.Count > 0 ? dungeons[Utility.Random(dungeons.Count)] : null;
    }

    private static Item Gear(PlayerMobile player)
    {
        Item gear = null;
        var seen = 0;

        foreach (var item in player.Items)
        {
            if (MindNotice.IsGear(item) && Utility.Random(++seen) == 0)
            {
                gear = item;
            }
        }

        return gear;
    }
}
