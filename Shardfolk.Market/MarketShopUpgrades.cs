// =====================================================================================
//  Shardfolk.Market / MarketShopUpgrades.cs
//
//  A bot with a working shop saves up for the next size of house and moves its shop there
//  (MarketShopMove). It is a saver like those of MarketShopHouses.cs (SavingFor, the two hours
//  without gain, the rest, the plot search, the walk), with these differences:
//    - it pays the difference between the two sizes, and nothing is paid back for the old house;
//    - it takes no free shop slot, and first-time savers and upgraders do not count against each
//      other: at most MaxUpgraders per facet, first come, and none takes another's place;
//    - it never settles for a smaller house: with no plot it keeps the one it has and rests;
//    - while its old house may not come down, it waits, and rests after two hours of that.
//
//  Whether another goal goes first is asked only when a bot joins, never from GoalOf: add-ons ask
//  each other for goals, and the question would come back here.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Mobiles;
using Server.Multis;

namespace Server.Shardfolk;

public static partial class MarketShopHouses
{
    internal const int MaxUpgraders = 2;

    // How long an upgrader waits before it looks at its old house again.
    internal const long PutOffMs = 10 * 60 * 1000L;

    /// <summary>Shops moved to a bigger house since start-up.</summary>
    public static int Moved { get; private set; }

    internal static int UpgraderCount => _savers.Count - SaverCount;

    /// <summary>What the next size costs a bot that has <paramref name="from"/>.</summary>
    internal static int UpgradePrice(ShopHouse from, ShopHouse to) => Math.Max(0, to.Cost - from.Cost);

    // Its vendor already holds its wages, so they are not asked for again.
    internal static int UpgradeTarget(BotProfile profile, ShopHouse from, ShopHouse to) =>
        (int)Math.Min((long)UpgradePrice(from, to) + Math.Max(0, profile.GoldReserve), int.MaxValue);

    /// <summary>
    /// Why this bot does not save for a bigger shop house, or null if it may. <paramref name="to"/> is null for a
    /// bot that never will: no working shop in a house of a size bots buy, or already the biggest.
    /// <paramref name="dev"/> skips the days and the other goals, and nothing else.
    /// </summary>
    private static string WhyNoUpgrade(BotBrain brain, PlayerMobile bot, bool dev, out ShopHouse from, out ShopHouse to)
    {
        from = to = null;

        if (!MarketConfig.ShopUpgrades || !MarketConfig.BotShops)
        {
            return "shardfolk.market.shopUpgrades or botShops is off";
        }

        if (brain.Profile.Job?.ToLowerInvariant() is not ("crafter" or "merchant") || !MarketShops.TryGetShop(bot, out var house, out var vendor))
        {
            return "it has no working shop";
        }

        from = ShopHouse.Of(house);

        if (from == null)
        {
            return "its house is not of a size bots buy";
        }

        to = from.Next;

        if (to == null)
        {
            return "its house is the biggest bots buy";
        }

        if (!brain.Profile.Online)
        {
            return "it is logged out";
        }

        if (bot.Map != house.Map || bot.Map.Name != brain.Profile.HomeMap)
        {
            return "it is not on its shop's and home's facet";
        }

        if (!FacetAllowed(MarketConfig.ShopHouseFacets, house.Map))
        {
            return $"no shop houses are bought on {house.Map}";
        }

        if (!dev && Core.Now - house.BuiltOn is var stood && stood < TimeSpan.FromDays(MarketConfig.ShopUpgradeDays))
        {
            return $"its house stands {Math.Max(0, stood.TotalDays):F1} of {MarketConfig.ShopUpgradeDays} days";
        }

        if (!HasGoods(brain, bot, vendor))
        {
            return "it has nothing to sell";
        }

        if (MarketShopMove.Holds(bot, house, vendor) is { } holds)
        {
            return holds;
        }

        if (!dev && BotAddons.GoalOf(brain, typeof(MarketAddon)) is { } goal)
        {
            return $"it works on something else first: {goal.What}";
        }

        return UpgradersOn(house.Map) >= MaxUpgraders ? $"{MaxUpgraders} others on {house.Map} are at it" : null;
    }

    // Right after a visit all its goods are with the vendor.
    private static bool HasGoods(BotBrain brain, PlayerMobile bot, PlayerVendor vendor) =>
        MarketShops.CountListings(vendor) > 0 || MarketGoods.AllOwnGoods(brain, bot).Count > 0;

    private static bool TryJoinUpgrade(BotBrain brain, PlayerMobile bot, long now, bool dev, out string why)
    {
        why = WhyNoUpgrade(brain, bot, dev, out var from, out var to);

        if (why != null)
        {
            return false;
        }

        var gold = GoldOf(bot);
        _resting.Remove(brain.Profile.Serial);
        _savers[brain.Profile.Serial] =
            new Saver { Brain = brain, Map = bot.Map, From = from, House = to, SizeChosen = true, Best = gold, LastCheck = now };
        brain.Watch?.Add($"saving for a bigger shop ({to.Name}): {gold} of {UpgradeTarget(brain.Profile, from, to)} gp");
        return true;
    }

    private static int UpgradersOn(Map map)
    {
        var count = 0;

        foreach (var s in _savers.Values)
        {
            if (s.From != null && s.Map == map)
            {
                count++;
            }
        }

        return count;
    }

    // Still an upgrader: the setting is on, and the shop it wants to move stands as it did.
    private static bool FitsUpgrade(Saver s, PlayerMobile bot) =>
        MarketConfig.ShopUpgrades && s.Brain.Profile.Job?.ToLowerInvariant() is "crafter" or "merchant" &&
        MarketShops.TryGetShop(bot, out var house, out _) && house.Map == s.Map && ShopHouse.Of(house) == s.From;

    // True while its old house may not come down: looked at again every PutOffMs, given up after StallMs of it.
    private static bool WaitsForOldHouse(Saver s, PlayerMobile bot, long ran, long now)
    {
        if (s.Wait != null)
        {
            s.Waited += ran;

            if (s.Waited >= StallMs)
            {
                s.Brain.Watch?.Add($"gives up on a bigger shop for now: {s.Wait}");
                Leave(s.Brain.Profile.Serial, now, $"a bigger shop had to wait for two hours: {s.Wait}");
                return true;
            }

            if (now - s.RetryAt < 0)
            {
                return true;
            }

            s.Wait = null;
        }

        if (!MarketShops.TryGetShop(bot, out var house, out var vendor) || MarketShopMove.Blocked(bot, house, vendor) is not { } why)
        {
            return false;
        }

        PutOff(s, why, now);
        return true;
    }

    private static void PutOff(Saver s, string why, long now)
    {
        s.OnTrip = false;
        s.Wait = why;
        s.RetryAt = now + PutOffMs;
        s.Brain.Watch?.Add($"puts off the move to a bigger shop: {why}");
    }

    // At the plot for the bigger house, with everything in Arrive checked.
    private static void ArriveUpgrade(Saver s, PlayerMobile bot, Point3D site)
    {
        if (!FitsUpgrade(s, bot) || !MarketShops.TryGetShop(bot, out var old, out var vendor))
        {
            _savers.Remove(s.Brain.Profile.Serial);
            return;
        }

        var price = UpgradePrice(s.From, s.House);
        var from = ShopHouse.NameOf(old);

        switch (MarketShopMove.TryMove(bot, old, vendor, s.House, price, site, out var made, out var why))
        {
            case ShopMoveResult.PutOff:
                {
                    PutOff(s, why, Core.TickCount);
                    return;
                }
            case ShopMoveResult.Unpaid:
                {
                    s.Brain.Watch?.Add($"could not move to a bigger shop: {why}");
                    LookAgain(s);
                    return;
                }
            case ShopMoveResult.NoPlace:
                {
                    s.Brain.Watch?.Add($"could not move to a bigger shop at {site}: {why}");
                    DropSite(s, Core.TickCount);
                    return;
                }
        }

        _savers.Remove(s.Brain.Profile.Serial);
        _houses.Remove(s.Map);
        Moved++;
        s.Brain.Profile.Remember($"Moved my shop to a bigger house, a {s.House.Name}.");
        logger.Information(
            "Shardfolk.Market: {Bot} ({Trade}) moved its shop from a {From} to a {House} for {Price} gp at {Spot} on {Map}",
            bot.Name, s.Brain.Profile.Speciality ?? s.Brain.Profile.Job, from, ShopHouse.NameOf(made), price, site, s.Map
        );
    }

    // ---- What staff see ------------------------------------------------------------------

    private static string UpgradeLine(Saver s)
    {
        var gold = s.Brain.Body is { } bot ? GoldOf(bot) : 0;
        var target = Target(s);
        var what = $"bigger shop ({s.House.Name}, {UpgradePrice(s.From, s.House)} gp more than its {s.From.Name})";

        return s.OnTrip ? $"Walking to a plot for a {what} at {s.Site}" :
            s.Wait != null ? $"Has {gold} gp for a {what}, but waits: {s.Wait}" :
            gold >= target ? $"Has the {target} gp for a {what}; looking for a plot, or waiting for goods to sell" :
            $"Saving for a {what}: {gold} of {target} gp";
    }

    /// <summary>The shop owners that could have a bigger house one day but do not save for one now, with the reason.</summary>
    private static void AddWaiting(List<string> lines)
    {
        if (!MarketConfig.ShopUpgrades)
        {
            return;
        }

        foreach (var profile in BotManager.AllBotProfiles)
        {
            if (MarketShops.HasShop(profile.Serial) && !_savers.ContainsKey(profile.Serial) && !_resting.ContainsKey(profile.Serial) &&
                World.FindMobile((Serial)profile.Serial) is PlayerMobile { Deleted: false } bot && BotManager.GetBrain(bot) is { } brain)
            {
                var why = WhyNoUpgrade(brain, bot, false, out var from, out var to);

                if (to != null)
                {
                    lines.Add(
                        $"{profile.Name} ({profile.Speciality ?? profile.Job}, {profile.HomeMap}): could have a {to.Name} for {UpgradePrice(from, to)} gp more; " +
                        $"{(why != null ? $"waits: {why}" : "starts saving when it next thinks of it")}"
                    );
                }
            }
        }
    }

    /// <summary>For the Market line in [BotStats; empty with shopUpgrades off.</summary>
    internal static string UpgradeStats()
    {
        if (!MarketConfig.ShopUpgrades)
        {
            return "";
        }

        var savers = new List<string>();

        foreach (var s in _savers.Values)
        {
            if (s.From != null)
            {
                savers.Add($"{s.House.Name} for {UpgradePrice(s.From, s.House)} gp more");
            }
        }

        return $", {Moved} moved to a bigger house, {savers.Count} saving for that{(savers.Count > 0 ? $" ({string.Join(", ", savers)})" : "")}";
    }

    /// <summary>Dev ([BotMarket upgrade): starts it now, whatever the days and its other goals.</summary>
    internal static string DevUpgrade(BotBrain brain, PlayerMobile bot)
    {
        var name = brain.Profile.Name;
        var serial = brain.Profile.Serial;
        var now = Core.TickCount;

        if (!_savers.ContainsKey(serial))
        {
            if (!TryJoinUpgrade(brain, bot, now, true, out var why))
            {
                return $"{name} cannot get a bigger shop: {why}.";
            }

            _next[serial] = now;
        }

        return $"{name}: {WatchLine(brain)}.";
    }

    // ---- Tests -----------------------------------------------------------------------------

    internal static bool JoinUpgradeForTests(BotBrain brain, PlayerMobile bot, out string why, bool dev = false) =>
        TryJoinUpgrade(brain, bot, Core.TickCount, dev, out why);

    internal static string WaitOf(BotBrain brain) => _savers.TryGetValue(brain.Profile.Serial, out var s) ? s.Wait : null;
}
