// =====================================================================================
//  Shardfolk.PvP / PvpMurders.cs
//
//  Murder counts of killer bots. They are ModernUO's own (PlayerMurderSystem.ReportMurder), so
//  its rules hold: a count only for an innocent victim, one per victim in 10 minutes, red at 5.
//  A victim that is a bot cannot report, and a player is not asked about a bot, so the count is
//  given when the victim dies.
//
//  ModernUO wears counts off by a player's time online, which stands still for a bot: here they
//  go by the bot's own running clock (BotBrain.RunningMs), faster while it lies low. Only counts
//  this add-on gave are ever taken off; what staff or anything else gave stays.
// =====================================================================================

using System;
using ModernUO.CodeGeneratedEvents;
using Server.Engines.PlayerMurderSystem;
using Server.Items;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class PvpMurders
{
    // Below this many a killer that lay low comes out again.
    private const int RedAt = 5;

    // The progress to the next count is kept with the bot once per this much running.
    private const int KeepEveryMs = 60_000;

    private const long HourMs = 60 * 60 * 1000;
    private const long FastHourMs = 60 * 1000;

    /// <summary>[BotPvpTest fast: an hour lasts a minute, for the counts only, until restart.</summary>
    internal static bool Fast;

    [OnEvent(nameof(PlayerMobile.PlayerDeathEvent))]
    public static void OnPlayerDeath(PlayerMobile victim)
    {
        if (!PvpAddon.Running || !PvpFacets.AnyOn)
        {
            return;
        }

        PvpTargets.NoteDeath(victim);
        PvpScene.Current?.Died(victim);

        var own = PvpRoles.Get(victim);

        if (own is { Active: true })
        {
            PvpLoot.NoteCorpse(own, victim.Corpse as Corpse);

            if (BotDeeds.PlayerBehind(victim.LastKiller, out _) != null)
            {
                PvpStats.DeathsByPlayers++;
            }
            else if (BotManager.IsBot(victim.LastKiller))
            {
                PvpStats.DeathsByBots++;
            }
        }

        var aggressors = victim.Aggressors;
        var counted = false;

        for (var i = 0; i < aggressors.Count; i++)
        {
            var info = aggressors[i];

            if (info.CanReportMurder && info.Attacker is PlayerMobile { Deleted: false } bot && PvpRoles.Get(bot) is { Active: true } state &&
                BotManager.GetBrain(bot) is { IsControlled: false })
            {
                info.CanReportMurder = false;
                counted |= Give(state, bot, victim) && bot == victim.LastKiller;
            }
        }

        if (victim.LastKiller is PlayerMobile killer && PvpRoles.Get(killer) is { Active: true } by)
        {
            if (!counted)
            {
                PvpScene.Current?.NoCount(killer, victim);
            }

            if (BotManager.IsBot(victim))
            {
                PvpStats.KillsOfBots++;
            }
            else
            {
                PvpStats.KillsOfPlayers++;

                if (by.Role == PvpRole.Killer)
                {
                    // A bot's own death is told by the core (BotNews.BotDied).
                    BotNews.PlayerMurdered(killer, victim.Map, victim.Location);
                }
            }
        }
    }

    // Through ModernUO, and noted, so that exactly this can be taken back.
    private static bool Give(PvpState state, PlayerMobile bot, PlayerMobile victim)
    {
        var (kills, shortTerm, pingPongs) = (bot.Kills, bot.ShortTermMurders, bot.PingPongs);

        if (!PlayerMurderSystem.ReportMurder(victim, bot))
        {
            return false;
        }

        Added(state, bot, kills, shortTerm, pingPongs);
        PvpStats.Murders++;
        BotManager.GetBrain(bot)?.Watch?.Add($"pvp: a murder count, {bot.Kills} now");
        return true;
    }

    private static void Added(PvpState state, PlayerMobile bot, int kills, int shortTerm, int pingPongs)
    {
        PvpScene.Of(BotManager.GetBrain(bot))?.Note($"murder count now {bot.Kills}: {bot.Name}");
        state.Given += Math.Max(0, bot.Kills - kills);
        state.GivenShort += Math.Max(0, bot.ShortTermMurders - shortTerm);
        state.GivenPingPongs += Math.Max(0, bot.PingPongs - pingPongs);

        if (state.Role == PvpRole.Killer && bot.Kills >= PvpTargets.Limit(bot.Map))
        {
            LieLow(state, bot, "it has murdered enough");
        }

        state.Keep();
    }

    /// <summary>No attacks until it has fewer than five counts (or fewer than it stops at, if that is less).</summary>
    internal static void LieLow(PvpState state, PlayerMobile bot, string why)
    {
        if (state.LyingLow || state.Given <= 0 || bot.Kills < ComesOutBelow(bot))
        {
            return;
        }

        state.LyingLow = true;
        state.Keep();
        BotManager.GetBrain(bot)?.Watch?.Add($"pvp: lies low, {why}");
        PvpScene.Of(BotManager.GetBrain(bot))?.Note($"{bot.Name} lies low ({why})");
    }

    private static int ComesOutBelow(PlayerMobile bot) => Math.Min(RedAt, PvpTargets.Limit(bot.Map));

    private static long MsPerCount(PvpState state) =>
        Math.Max(1, (long)((state.LyingLow ? PvpConfig.LieLowDecayHours : PvpConfig.MurderDecayHours) * (Fast ? FastHourMs : HourMs)));

    /// <summary>Each think of a bot with a record: wears its counts off by the time it ran, and looks after its corpse.</summary>
    internal static void Tick(PvpState state, BotBrain brain, PlayerMobile bot)
    {
        CheckLooted(state, bot);

        var ran = brain.RunningMs;

        // A new brain's clock starts again.
        if (!state.Clocked || ran < state.LastRan)
        {
            state.Clocked = true;
            state.LastRan = state.KeptAt = ran;
            return;
        }

        var passed = ran - state.LastRan;
        state.LastRan = ran;

        if (state.Given <= 0 || passed <= 0)
        {
            return;
        }

        state.Worn += passed / (double)MsPerCount(state);

        if (state.Worn >= 1)
        {
            // One at a time: what is left over may belong to another pace.
            state.Worn = Math.Min(state.Worn - 1, 0.999);
            TakeOff(state, bot, 1);
            brain.Watch?.Add($"pvp: a murder count wore off, {bot.Kills} left");

            if (state.LyingLow && (bot.Kills < ComesOutBelow(bot) || state.Given <= 0))
            {
                state.LyingLow = false;
                brain.Watch?.Add("pvp: done lying low");
            }

            state.KeptAt = ran;
            state.Keep();
        }
        else if (ran - state.KeptAt >= KeepEveryMs)
        {
            state.KeptAt = ran;
            state.Keep();
        }
    }

    /// <summary>How long until it comes out, or until the next count is gone, in hours of running.</summary>
    internal static double HoursLeft(PvpState state, PlayerMobile bot)
    {
        var counts = state.LyingLow ? Math.Min(state.Given, bot.Kills - ComesOutBelow(bot) + 1) : 1;
        return Math.Max(0, counts - state.Worn) * MsPerCount(state) / (Fast ? FastHourMs : HourMs);
    }

    /// <summary>
    /// Takes off up to <paramref name="counts"/> of the counts the add-on gave, never one of anybody else's. The kills
    /// go first: ModernUO drops a player's record when the last of the other numbers reaches 0.
    /// </summary>
    internal static void TakeOff(PvpState state, PlayerMobile bot, int counts)
    {
        // Staff may have cleared some of them by hand.
        state.Given = Math.Min(state.Given, bot.Kills);
        state.GivenShort = Math.Min(state.GivenShort, bot.ShortTermMurders);
        state.GivenPingPongs = Math.Min(state.GivenPingPongs, bot.PingPongs);

        var kills = Math.Min(counts, state.Given);
        var shortTerm = Math.Min(counts, state.GivenShort);
        state.Given -= kills;
        state.GivenShort -= shortTerm;

        bot.Kills -= kills;
        PlayerMurderSystem.ManuallySetShortTermMurders(bot, bot.ShortTermMurders - shortTerm);

        // Five ping-pongs (T2A) make a murderer for good, whatever the counts say.
        if (state.GivenPingPongs > 0 && bot.Kills < RedAt)
        {
            PlayerMurderSystem.ManuallySetPingPong(bot, bot.PingPongs - state.GivenPingPongs);
            state.GivenPingPongs = 0;
        }

        if (state.Given <= 0)
        {
            state.Worn = 0;
        }
    }

    /// <summary>[BotPvpTest murders: as many counts as staff ask for; fewer only takes the add-on's own.</summary>
    internal static void SetForTest(PvpState state, PlayerMobile bot, int counts)
    {
        if (counts > bot.Kills)
        {
            var before = (bot.Kills, bot.ShortTermMurders, bot.PingPongs);
            var more = counts - bot.Kills;
            bot.Kills = counts;
            PlayerMurderSystem.ManuallySetShortTermMurders(bot, bot.ShortTermMurders + more);
            Added(state, bot, before.Kills, before.ShortTermMurders, before.PingPongs);
            return;
        }

        TakeOff(state, bot, bot.Kills - counts);
        state.LyingLow = state.LyingLow && state.Given > 0 && bot.Kills >= ComesOutBelow(bot);
        state.Keep();
    }

    // ModernUO notes who took something from a corpse. The bot itself, coming back for it, is no looter.
    internal static void CheckLooted(PvpState state, PlayerMobile bot)
    {
        if (state.Corpse is not { } corpse)
        {
            return;
        }

        if (corpse.Deleted)
        {
            state.Corpse = null;
            return;
        }

        if (LooterOf(corpse) is not { } looter)
        {
            // What is gone went to another bot, not to a player.
            PvpLoot.NoteCorpse(state, corpse);
            return;
        }

        if (!state.Looted)
        {
            state.Looted = true;
            PvpStats.Looted++;
            PvpScene.Of(BotManager.GetBrain(bot))?.Looted(bot, looter);

            if (state.Role == PvpRole.Killer)
            {
                LieLow(state, bot, "a player looted it");
            }
        }

        PvpLoot.CountLost(state, corpse, looter);
    }

    private static PlayerMobile LooterOf(Corpse corpse)
    {
        if (corpse.Looters != null)
        {
            foreach (var m in corpse.Looters)
            {
                if (m is PlayerMobile { AccessLevel: AccessLevel.Player } player && !BotManager.IsBot(m))
                {
                    return player;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The add-on is switched off for good: takes back every count and ping-pong it gave, and forgets the roles.
    /// Returns how many bots that changed.
    /// </summary>
    internal static int ClearAll()
    {
        var cleared = 0;

        foreach (var profile in BotManager.AllBotProfiles)
        {
            if (profile.GetAddonData(PvpAddon.DataName) == null)
            {
                continue;
            }

            if (PvpState.Read(profile) is { } state && World.FindMobile((Serial)profile.Serial) is PlayerMobile bot &&
                (state.Given > 0 || state.GivenShort > 0 || state.GivenPingPongs > 0))
            {
                TakeOff(state, bot, int.MaxValue);

                // Still at five or more by staff's own counts: the add-on's ping-pongs go all the same.
                if (state.GivenPingPongs > 0)
                {
                    PlayerMurderSystem.ManuallySetPingPong(bot, bot.PingPongs - state.GivenPingPongs);
                }

                cleared++;
            }

            if (PvpState.Read(profile) is { Bought.Count: > 0 } killer)
            {
                PvpGear.Release(killer);
            }

            profile.SetAddonData(PvpAddon.DataName, null);
            BotManager.SaveProfiles();
        }

        return cleared;
    }
}
