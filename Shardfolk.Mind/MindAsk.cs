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

    /// <summary>True for a bot whose nature it is to ask: friendly and talkative (never without personalities).</summary>
    internal static bool IsAsker(BotBrain brain) =>
        MindConfig.Personality && BotTraits.Of(brain.Profile) is { Warmth: >= MindTone.High, Talk: >= MindTone.High };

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
            if (BotManager.GetBrain(m) is not { } brain || !IsAsker(brain) || MindNotice.WhyNot(brain, player, false) != null || MindRequests.HoldsGrudge(brain, player) ||
                Question(brain, player) is not { } line)
            {
                continue;
            }

            seen.AskAt = now;
            Asked++;
            brain.Watch?.Add($"asks {player.Name}: {line}");
            MindNotice.Say(brain, player, line, null);
            return true;
        }

        return false;
    }

    /// <summary>One of the things this bot has to ask, or null if there is none.</summary>
    internal static string Question(BotBrain brain, PlayerMobile player)
    {
        var asks = new List<(MindSay Say, string What)>(3);

        if (brain.Profile.WantList is { Count: > 0 } wants && AssemblyHandler.FindTypeByName(wants[Utility.Random(wants.Count)]) is { } want &&
            want.IsAssignableTo(typeof(Item)) && !want.IsAbstract)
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
