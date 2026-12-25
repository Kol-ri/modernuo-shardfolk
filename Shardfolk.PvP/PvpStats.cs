// =====================================================================================
//  Shardfolk.PvP / PvpStats.cs
//
//  Counters since start-up and the lines for [BotStats, [BotWatch and [BotPvp. No real player
//  is named in any of them.
// =====================================================================================

using System.Collections.Generic;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class PvpStats
{
    public static int Searches;
    public static int Fights;
    public static int GaveUp;
    public static int Dives;
    public static int KillsOfPlayers;
    public static int KillsOfBots;
    public static int DeathsByPlayers;
    public static int DeathsByBots;
    public static int Murders;
    public static int Looted;

    // Gold and bought gear players took off bodies, and gold killers took off bodies.
    public static long GoldLost;
    public static int GearLost;
    public static long GoldFromPlayers;
    public static long GoldFromBots;

    // What killers paid for gear.
    public static int PiecesFromBots;
    public static long GoldAtBots;
    public static int PiecesFromNpcs;
    public static long GoldAtNpcs;

    internal static void Bought(bool atBot, int price)
    {
        if (atBot)
        {
            PiecesFromBots++;
            GoldAtBots += price;
        }
        else
        {
            PiecesFromNpcs++;
            GoldAtNpcs += price;
        }
    }

    internal static void Clear()
    {
        Searches = Fights = GaveUp = Dives = KillsOfPlayers = KillsOfBots = DeathsByPlayers = DeathsByBots = Murders = Looted = 0;
        GearLost = PiecesFromBots = PiecesFromNpcs = 0;
        GoldLost = GoldFromPlayers = GoldFromBots = GoldAtBots = GoldAtNpcs = 0;
    }

    /// <summary>For [BotStats; nothing while no facet is on.</summary>
    internal static void AddLines(List<string> lines)
    {
        if (!PvpFacets.AnyOn)
        {
            return;
        }

        int killers = 0, hunters = 0, red = 0, low = 0;

        foreach (var state in PvpRoles.All)
        {
            if (!state.Active)
            {
                continue;
            }

            killers += state.Role == PvpRole.Killer ? 1 : 0;
            hunters += state.Role == PvpRole.Hunter ? 1 : 0;
            low += state.LyingLow ? 1 : 0;
            red += World.FindMobile((Serial)state.Profile.Serial)?.Murderer == true ? 1 : 0;
        }

        lines.Add($"PvP: {killers} killers, {hunters} hunters; {red} red, {low} lying low; {PvpFight.All.Count} fights now");
        lines.Add($"PvP fights: {Fights} since start-up, {GaveUp} given up when losing, {Searches} looks for a target, {Dives} past the guard line");
        lines.Add($"PvP kills: {KillsOfPlayers} players, {KillsOfBots} bots; murder counts given: {Murders}");
        lines.Add($"PvP deaths: {DeathsByPlayers} by players, {DeathsByBots} by bots; {Looted} looted by a player");
        lines.Add($"PvP loot: {GoldLost} gold and {GearLost} pieces of gear lost to players; {GoldFromPlayers} gold taken from players, {GoldFromBots} from bots");
        lines.Add($"PvP gear bought: {PiecesFromBots} pieces for {GoldAtBots} gold at bots' shops, {PiecesFromNpcs} for {GoldAtNpcs} gold at NPCs");
        lines.Add(PvpGear.Overview());
    }

    /// <summary>For [BotWatch.</summary>
    internal static void AddWatchLines(BotBrain brain, List<string> lines)
    {
        if (PvpRoles.Get(brain) is not { } state || brain.Body is not { } bot)
        {
            return;
        }

        var role = state.Role switch
        {
            PvpRole.Killer => "killer",
            PvpRole.Hunter => "hunter",
            _              => "no role"
        };

        lines.Add($"PvP: {role}{(state.Forced ? " (set by staff)" : "")}{(state.Role != PvpRole.None && !state.Active ? ", but its facet is off" : "")}; {Counts(state, bot)}");

        if (!state.Active)
        {
            return;
        }

        if (state.Fight is { } fight)
        {
            lines.Add($"PvP: {fight.Mood} with {BotCombat.Describe(fight.Foe)}{(fight.Defending ? ", who struck first" : "")}");
        }
        else
        {
            lines.Add($"PvP: attacks nobody now: {PvpTargets.WhyNotSelf(state, brain, bot) ?? state.Why ?? "it has not looked yet"}");
        }

        if (state.Role == PvpRole.Killer)
        {
            var missing = PvpGear.Missing(state, bot);
            var owned = PvpGear.Needs(state, bot).FindAll(need => PvpGear.Find(state, bot, need) != null).Count;
            var why = missing.Count == 0 ? "" : $"; lacks {PvpGear.NamesOf(missing)}{(state.Gear.Why == null ? "" : $": {state.Gear.Why}")}";
            lines.Add(
                $"PvP: {owned} of the {owned + missing.Count} pieces of its set are its own{why}; " +
                $"it carries {BotEconomy.PackGold(bot)} of its {PvpGear.Gold(bot)} gold (its share: {PvpLoot.Carried(bot)})"
            );

            if (missing.Count == 0 && PvpGear.Upgrades(state, bot) is { Count: > 0 } upgrades)
            {
                lines.Add(
                    $"PvP: its set is whole; upgrades it wants at its level: {PvpGear.DescribeUpgrades(state, bot, upgrades)}" +
                    (state.Upgrade.Why == null ? "" : $" ({state.Upgrade.Why})")
                );
            }
        }

        if (brain.MustStay)
        {
            lines.Add("PvP: stays in the world on foot, as it was in a fight in the last 5 minutes");
        }
    }

    /// <summary>"6 murder counts (red), lying low for 3.5 h of running".</summary>
    internal static string Counts(PvpState state, PlayerMobile bot)
    {
        var counts = $"{bot.Kills} murder counts{(bot.Murderer ? " (red)" : bot.Criminal ? " (criminal)" : "")}";

        if (state.Given <= 0)
        {
            return counts;
        }

        var hours = PvpMurders.HoursLeft(state, bot);

        return state.LyingLow
            ? $"{counts}, lying low for {hours:F1} h of running"
            : $"{counts}, the next wears off in {hours:F1} h of running";
    }
}
