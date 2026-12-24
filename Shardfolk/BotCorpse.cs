// =====================================================================================
//  Shardfolk / BotCorpse.cs
//
//  Going back for its corpse. A bot that dies leaves its pack (and anything movable it wore)
//  on its corpse, as a player does. Once it is back on its feet (revived at a healer, or
//  resurrected by anyone) it walks back and takes its belongings, as a player would.
//
//  It does not go, and the corpse is left to decay, when:
//    - the corpse is gone, empty or not its own, or lies on another facet than the bot;
//    - the trip is longer than maxWorkDistance (BotDungeons.TravelTiles);
//    - the corpse lies in or by a dungeon rated at or above huntMaxDanger for the bot;
//    - the place it died at is marked dangerous for every bot (BotDanger, dangerDeaths);
//    - what killed it is still near the corpse: a player, a player's pet, or a creature
//      rated at or above huntMaxDanger for the bot.
//  The bot's own avoidance of the waypoint it died at (dangerHours) does not count here:
//  every death sets it, so honouring it would mean never going back at all.
//
//  On arrival it checks again: a corpse that decayed or was emptied meanwhile is given up.
//  It takes everything movable; what a full pack refuses goes to its bank box. Until it gets
//  there the trip is owed (BotBrain.CorpseTripPending): a logout waits, and a dropped trip is
//  planned again, at most BotBrain.CorpseTripTries times.
// =====================================================================================

using System.Collections.Generic;
using Server.Items;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class BotCorpse
{
    // What killed the bot counts as still there within this many tiles of the corpse.
    private const int KillerRange = 15;

    // A player reaches into a corpse from this far (Corpse.Open).
    private const int ReachTiles = 2;

    /// <summary>The bot's own corpse if it is still in the world with something on it to take, else null.</summary>
    internal static Corpse Find(PlayerMobile bot) =>
        bot.Corpse is Corpse { Deleted: false } corpse && corpse.Owner == bot && corpse.Map != null &&
        corpse.Map != Map.Internal && HasBelongings(corpse)
            ? corpse
            : null;

    private static bool HasBelongings(Corpse corpse)
    {
        foreach (var item in corpse.Items)
        {
            if (item.Movable)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Why the bot should leave <paramref name="corpse"/> where it is, or null if it may go back for it.</summary>
    internal static string WhyNot(PlayerMobile bot, Corpse corpse)
    {
        if (corpse == null)
        {
            return "nothing left on its corpse";
        }

        var map = corpse.Map;
        var p = corpse.Location;
        var inside = BotDungeons.SiteInside(map, p);

        // A dungeon's inside may be on another facet than its entrance: the trip starts outside.
        if ((inside?.Map ?? map) != bot.Map)
        {
            return "its corpse is on another facet";
        }

        if (BotDungeons.TravelTiles(bot.Map, bot.Location, map, p) > BotConfig.MaxWorkDistance)
        {
            return "its corpse is too far away";
        }

        var limit = BotDungeons.HuntLimit(bot);

        if ((inside ?? BotDungeons.SiteNear(map, p, BotConfig.DangerRadius)) is { } site && BotDungeons.IsRated(site) &&
            site.Threat / BotCombat.Power(bot, BotCombat.CastSkill) >= limit)
        {
            return $"{(string.IsNullOrWhiteSpace(site.Label) ? "the dungeon" : site.Label)} is too dangerous for it";
        }

        if (BotDanger.IsPlaceMarked(map, p))
        {
            return "it died at a place marked dangerous";
        }

        if (bot.LastKiller is { Deleted: false, Alive: true } killer && killer.Map == map && killer.InRange(p, KillerRange) &&
            (killer is not BaseCreature { Controlled: false } ||
             BotCombat.DangerRatio(bot, killer, BotCombat.CastSkill) >= limit))
        {
            return $"{BotCombat.Describe(killer)} that killed it is still there";
        }

        // Doors it may open count as open (BotPopulator.CanLeave): a locked room or another's house does not.
        if (BotEconomy.Distance(bot.Location, p) > ReachTiles && !BotPopulator.CanLeave(bot, bot.Map, bot.Location))
        {
            return "it cannot get out of where it stands";
        }

        return null;
    }

    /// <summary>
    /// Once the bot is back on its feet: queues the trip back to its corpse and taking its
    /// belongings, if it may go (<see cref="WhyNot"/>). True if it did.
    /// </summary>
    internal static bool TryPlan(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        var corpse = Find(bot);

        if (WhyNot(bot, corpse) is { } why)
        {
            if (corpse != null)
            {
                BotStats.Add(BotStat.CorpseLeft);
            }

            brain.Watch?.Add($"left its corpse: {why}");
            return false;
        }

        var map = corpse.Map;
        var p = corpse.Location;
        var walk = BotStep.WalkTo("going back for its corpse", map, p, 1);

        // A walk that gives up (blocked, timed out), or another plan that takes over (a fight, a
        // rescue), drops the trip: it is planned again while tries are left (BotBrain.TryCorpseTrip).
        walk.OnDropped = _ =>
        {
            BotStats.Add(BotStat.CorpseUnreached);

            if (brain.CorpseTripPending)
            {
                brain.Watch?.Add("its trip back to its corpse was dropped; it goes again later");
                return;
            }

            brain.Watch?.Add("gave up going back for its corpse");
            brain.DressBackIn(BotConfig.DeathRobeSeconds);
        };

        if (BotDungeons.SiteInside(map, p) is { } site && !BotDungeons.IsInside(site, bot.Map, bot.Location))
        {
            plan.Enqueue(BotStep.WalkToGate("going back for its corpse", site));
            plan.Enqueue(BotStep.Do("entering the dungeon", b => BotDungeons.Enter(b, site)));

            // Only once the gate took it in: a walk to another facet would otherwise just move it there.
            walk.OnlyWithin = BotDungeons.SpawnRange * 2;
        }

        plan.Enqueue(walk);
        plan.Enqueue(
            BotStep.Do(
                "taking its belongings from its corpse",
                b =>
                {
                    brain.CorpseTripDone();
                    Recover(brain, b, corpse);
                }
            )
        );

        BotStats.Add(BotStat.CorpseTrip);
        brain.Watch?.Add($"going back for its corpse at {map.Name} {p.X},{p.Y}");
        return true;
    }

    /// <summary>
    /// Takes the bot's belongings off its own corpse, as its owner may; true if it took
    /// anything. A corpse that is gone or out of reach is given up.
    /// </summary>
    internal static bool Recover(BotBrain brain, PlayerMobile bot, Corpse corpse)
    {
        // At the corpse, however the trip ended: the outfit goes back on before anything is taken,
        // so a piece the bot bought finds its layer taken and goes into the pack.
        if (bot.Alive)
        {
            BotDeathRobe.Dress(bot, brain?.Profile);
        }

        if (corpse.Deleted || corpse.Owner != bot || corpse.Map != bot.Map || !bot.Alive || bot.Backpack is not { } pack)
        {
            BotStats.Add(BotStat.CorpseGone);
            brain?.Watch?.Add("its corpse was gone");
            return false;
        }

        if (!bot.InRange(corpse.GetWorldLocation(), ReachTiles))
        {
            BotStats.Add(BotStat.CorpseGone);
            brain?.Watch?.Add("could not reach its corpse");
            return false;
        }

        BotEvents.RaiseCorpseReached(brain, corpse);
        var before = corpse.Items.Count;
        var banked = 0;

        // By hand, as a player drags things out: Corpse.Open's self-loot needs restore info that
        // ModernUO records only for owners with the Player flag, which a bot lacks when its
        // corpse is made. What it wore (Corpse.EquipItems, kept in every era) goes back on if
        // the layer is free; the rest into the pack, and what a full pack refuses into its bank
        // box, as BotEconomy.GiveItem does. Taking from one's own corpse is never criminal.
        var worn = corpse.EquipItems;
        var items = corpse.Items;

        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (i >= items.Count)
            {
                continue;
            }

            var item = items[i];

            if (!item.Movable || item.Layer is Layer.Hair or Layer.FacialHair)
            {
                continue;
            }

            if (worn?.Contains(item) == true && bot.EquipItem(item))
            {
                continue;
            }

            // Gear it buys itself never goes to the bank: what does not fit stays on the corpse.
            if (!pack.TryDropItem(bot, item, false) && !(BotOutfits.IsGear(item) && BotAddons.BuysOwnKit(bot)) &&
                bot.BankBox?.TryDropItem(bot, item, false) == true)
            {
                banked++;
                BotStats.Add(BotStat.ItemsBankedFromAfar);
            }
        }

        var taken = before - corpse.Items.Count;

        if (taken <= 0)
        {
            brain?.Watch?.Add("took nothing from its corpse (pack and bank full)");
            return false;
        }

        BotStats.Add(BotStat.CorpseRecovered);
        var bankNote = banked > 0 ? $" ({banked} went to its bank: pack full)" : "";
        brain?.Watch?.Add(
            corpse.Items.Count == 0
                ? $"took all its belongings ({taken}) from its corpse{bankNote}"
                : $"took {taken} of its belongings from its corpse{bankNote}; {corpse.Items.Count} did not fit"
        );
        return true;
    }
}
