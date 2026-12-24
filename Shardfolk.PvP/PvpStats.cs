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

    internal static void Clear() =>
        Searches = Fights = GaveUp = Dives = KillsOfPlayers = KillsOfBots = DeathsByPlayers = DeathsByBots = Murders = Looted = 0;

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
