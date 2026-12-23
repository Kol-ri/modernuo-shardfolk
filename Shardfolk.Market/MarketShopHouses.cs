// =====================================================================================
//  Shardfolk.Market / MarketShopHouses.cs
//
//  How a crafter or merchant gets the house its shop goes in. One with goods to sell and no
//  house saves up shopHouseCost; it keeps that gold back from everything it can do without
//  (IBotAddon.SavingFor). With enough, it looks for a plot near its home (ShopPlotSearch), walks
//  there, pays, places the house by the normal placement rules and opens its shop.
//
//  Size: once it has enough for a small house, the bot settles on that or holds out for a bigger
//  one (ShopHouse.Choose: the richer, the likelier). With no plot for the bigger one, or no gain
//  in two hours, it takes a small one after all.
//
//  Savers: at most as many per facet as there are free shop slots (shopsPerFacet less the shop
//  houses that stand), the richest first. One that gains nothing in two hours of running gives
//  its place up, so a bot that cannot earn does not block one that can. Kept in memory: after a
//  restart they are picked again.
//
//  A bot that has its shop may save on for a bigger house: MarketShopUpgrades.cs.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Items;
using Server.Logging;
using Server.Mobiles;
using Server.Multis;

namespace Server.Shardfolk;

public static partial class MarketShopHouses
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(MarketShopHouses));

    // How often a bot that is not saving asks whether it should, and how often a saver is looked at.
    private const int AskEveryMs = 5 * 60 * 1000;
    private const int SaverEveryMs = 60 * 1000;

    // Running time (pauses not counted) without a new high in its gold before a saver gives up.
    internal const long StallMs = 2 * 60 * 60 * 1000L;

    // Running time for one walk to a plot.
    private const long TripMs = 10 * 60 * 1000L;

    // Plots it could not reach or build on before it gives up for now.
    private const int MaxTrips = 3;

    // How long a bot that gave up waits before it may save again.
    private const long RestMs = 6 * 60 * 60 * 1000L;

    // Placement checks per think: about 0.1 ms on average.
    private const int ChecksPerThink = 50;

    // A bot takes a poorer saver's place only with this much more gold, or two equals would keep swapping.
    private const int SwapMargin = 500;

    // Two savers' plots are at least this far apart: the widest shop house (14 tiles) and its yard.
    private const int PlotGap = 20;

    private const long HouseCountMs = 30 * 1000;
    private const long NoPlotLogMs = 60 * 60 * 1000L;

    private sealed class Saver
    {
        public BotBrain Brain;
        public Map Map;
        public ShopHouse House = ShopHouse.Small;
        public bool SizeChosen;
        public long Best;
        public long Stalled;
        public long LastCheck;
        public ShopPlotSearch Search;
        public Point3D? Site;
        public bool OnTrip;
        public long TripTime;
        public int Trips;

        // Upgraders only: the size it has, and why its old house may not come down now.
        public ShopHouse From;
        public string Wait;
        public long RetryAt;
        public long Waited;
    }

    private static readonly Dictionary<uint, Saver> _savers = new();
    private static readonly Dictionary<uint, long> _next = new();

    // Why a bot gave up for RestMs, for the lines staff see.
    private static readonly Dictionary<uint, string> _resting = new();
    private static readonly Dictionary<Map, (long At, int Count)> _houses = new();
    private static readonly Dictionary<Map, (long At, int Unlogged)> _noPlot = new();

    /// <summary>Bots saving for their first shop house.</summary>
    public static int SaverCount
    {
        get
        {
            var count = 0;

            foreach (var s in _savers.Values)
            {
                if (s.From == null)
                {
                    count++;
                }
            }

            return count;
        }
    }

    /// <summary>Shop houses bought since start-up.</summary>
    public static int Bought { get; private set; }

    /// <summary>Gold a bot needs before it goes for a plot for a <paramref name="house"/>: the price, a new shop's wages, and its own reserve.</summary>
    internal static int Target(BotProfile profile, ShopHouse house) => house.Cost + MarketShops.NewShopBankGold + Math.Max(0, profile.GoldReserve);

    private static int Target(Saver s) =>
        s.From != null ? UpgradeTarget(s.Brain.Profile, s.From, s.House) : Target(s.Brain.Profile, s.House);

    /// <summary>What a saver keeps back from purchases it can do without; 0 for any other bot.</summary>
    public static int SavingFor(BotBrain brain) =>
        brain != null && _savers.TryGetValue(brain.Profile.Serial, out var s) ? Target(s) : 0;

    /// <summary>May bots buy shop houses on this facet? An empty <paramref name="facets"/> allows all; Ilshenar never has houses.</summary>
    internal static bool FacetAllowed(string[] facets, Map map) =>
        map != null && map != Map.Internal && map != Map.Ilshenar &&
        (facets.Length == 0 || Array.Exists(facets, f => f.Equals(map.Name, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Start-up: a name in shopHouseFacets that is no facet would silently keep shops off the one that was meant.</summary>
    internal static void ReportUnknownFacets()
    {
        foreach (var name in MarketConfig.ShopHouseFacets)
        {
            if (!name.Equals("none", StringComparison.OrdinalIgnoreCase) &&
                (!Map.TryParse(name, null, out var map) || map == null || map == Map.Internal))
            {
                logger.Warning("Shardfolk.Market: shardfolk.market.shopHouseFacets names '{Name}', which is not a facet; ignored", name);
            }
        }
    }

    /// <summary>On a bot's think: joins the savers, or takes a saver one step on. Nothing happens while bots are paused.</summary>
    public static void OnThink(BotBrain brain, PlayerMobile bot)
    {
        if (!MarketConfig.BotShops || BotConfig.PauseWhenEmpty && BotManager.PlayersOnline == 0)
        {
            return;
        }

        var serial = brain.Profile.Serial;
        var now = Core.TickCount;

        if (_next.TryGetValue(serial, out var next) && now - next < 0)
        {
            return;
        }

        if (_savers.TryGetValue(serial, out var saver))
        {
            _next[serial] = now + SaverEveryMs;
            Tick(saver, bot, now);
            return;
        }

        _resting.Remove(serial);
        _next[serial] = now + AskEveryMs + Utility.Random(AskEveryMs / 2);

        if (IsCandidate(brain, bot) && TryJoin(brain, bot, now) || MarketConfig.ShopUpgrades && TryJoinUpgrade(brain, bot, now, false, out _))
        {
            _next[serial] = now + SaverEveryMs;
        }
    }

    // ---- Who saves -------------------------------------------------------------------

    private static bool Fits(BotBrain brain, PlayerMobile bot) =>
        brain.Profile.Job?.ToLowerInvariant() is "crafter" or "merchant" && !BaseHouse.HasHouse(bot);

    // Goods to sell are asked for too: a merchant only gets any from players, and an empty shop is no use.
    private static bool IsCandidate(BotBrain brain, PlayerMobile bot) =>
        Fits(brain, bot) && bot.Map?.Name == brain.Profile.HomeMap && FacetAllowed(MarketConfig.ShopHouseFacets, bot.Map) &&
        MarketGoods.AllOwnGoods(brain, bot).Count > 0;

    private static long GoldOf(PlayerMobile bot) => (long)BotEconomy.PackGold(bot) + Banker.GetBalance(bot);

    private static bool TryJoin(BotBrain brain, PlayerMobile bot, long now)
    {
        var map = bot.Map;
        var gold = GoldOf(bot);
        var free = FreeSlots(map);

        if (free <= 0)
        {
            return false;
        }

        var count = 0;
        Saver poorest = null;
        var least = long.MaxValue;
        List<uint> away = null;

        foreach (var (serial, s) in _savers)
        {
            if (s.Map != map || s.From != null)
            {
                continue;
            }

            // Logged out by the daily rhythm: its gold brings it back in when it returns.
            if (!s.Brain.Profile.Online || s.Brain.Body is not { Deleted: false } body)
            {
                (away ??= []).Add(serial);
                continue;
            }

            count++;

            if (s.Site == null && GoldOf(body) is var g && g < least)
            {
                least = g;
                poorest = s;
            }
        }

        foreach (var serial in away ?? [])
        {
            _savers.Remove(serial);
        }

        if (count >= free)
        {
            if (poorest == null || gold < least + SwapMargin)
            {
                return false;
            }

            _savers.Remove(poorest.Brain.Profile.Serial);
            poorest.Brain.Watch?.Add("a richer bot took its place saving for a shop house");
        }

        _savers[brain.Profile.Serial] = new Saver { Brain = brain, Map = map, Best = gold, LastCheck = now };
        brain.Watch?.Add($"saving for a shop house: {gold} of {Target(brain.Profile, ShopHouse.Small)} gp");
        return true;
    }

    /// <summary>Shop slots left on a facet: shopsPerFacet less the crafters and merchants with a house there.</summary>
    internal static int FreeSlots(Map map) => MarketConfig.ShopsPerFacet - HousesOn(map);

    private static int HousesOn(Map map)
    {
        var now = Core.TickCount;

        if (_houses.TryGetValue(map, out var known) && now - known.At < HouseCountMs)
        {
            return known.Count;
        }

        var count = 0;

        foreach (var profile in BotManager.AllBotProfiles)
        {
            if (ShopHouseOf(profile)?.Map == map)
            {
                count++;
            }
        }

        _houses[map] = (now, count);
        return count;
    }

    // The house of a bot whose job keeps shops, or null.
    private static BaseHouse ShopHouseOf(BotProfile profile)
    {
        if (profile.Job?.ToLowerInvariant() is not ("crafter" or "merchant") ||
            World.FindMobile((Serial)profile.Serial) is not PlayerMobile { Deleted: false } bot || !BaseHouse.HasHouse(bot))
        {
            return null;
        }

        foreach (var house in BaseHouse.GetHouses(bot))
        {
            if (house is { Deleted: false } && house.IsOwner(bot))
            {
                return house;
            }
        }

        return null;
    }

    // ---- One saver ---------------------------------------------------------------------

    private static void Tick(Saver s, PlayerMobile bot, long now)
    {
        var serial = s.Brain.Profile.Serial;

        // A pause or a log-out in between is not running time.
        var ran = Math.Min(now - s.LastCheck, 2L * SaverEveryMs);
        s.LastCheck = now;

        if (s.From != null ? !FitsUpgrade(s, bot) : !Fits(s.Brain, bot) || SaversOn(s.Map) > FreeSlots(s.Map))
        {
            _savers.Remove(serial);
            return;
        }

        if (bot.Map != s.Map || MarketTrade.IsBusy(bot))
        {
            return;
        }

        if (s.OnTrip)
        {
            s.TripTime += ran;

            if (s.TripTime >= TripMs)
            {
                s.Brain.Watch?.Add($"could not get to the plot at {s.Site}");
                DropSite(s, now);
            }

            return;
        }

        var gold = GoldOf(bot);

        if (!s.SizeChosen && gold >= Target(s))
        {
            s.SizeChosen = true;
            s.House = ShopHouse.Choose(serial, gold);

            if (s.House != ShopHouse.Small)
            {
                s.Brain.Watch?.Add($"goes for a {s.House.Name} for its shop: {gold} of {Target(s)} gp");
            }
        }

        if (s.Site == null && gold < Target(s))
        {
            if (gold > s.Best)
            {
                s.Best = gold;
                s.Stalled = 0;
            }
            else if (s.Stalled + ran < StallMs || !SettleForSmall(s, "no gain in two hours"))
            {
                Stall(s, ran, now);
            }

            return;
        }

        // Sold since: it waits for new goods rather than own an empty shop.
        if (MarketGoods.AllOwnGoods(s.Brain, bot).Count == 0 &&
            (s.From == null || !MarketShops.TryGetShop(bot, out _, out var vendor) || MarketShops.CountListings(vendor) == 0))
        {
            Stall(s, ran, now);
            return;
        }

        s.Stalled = 0;

        if (s.From != null && WaitsForOldHouse(s, bot, ran, now))
        {
            return;
        }

        // From here on at every think, until it is on its way.
        _next[serial] = now;

        if (s.Site == null)
        {
            Look(s, bot, now);
            return;
        }

        var site = s.Site.Value;

        if (s.Brain.StartErrand("going to look at a plot for its shop", s.Map, site, 2, b => Arrive(s, b, site)))
        {
            s.OnTrip = true;
            s.TripTime = 0;
            _next[serial] = now + SaverEveryMs;
        }
    }

    // Two hours of running with nothing gained (or, with the gold, nothing to sell): another bot's turn.
    private static void Stall(Saver s, long ran, long now)
    {
        s.Stalled += ran;

        if (s.Stalled >= StallMs)
        {
            s.Brain.Watch?.Add($"gives up saving for a {(s.From != null ? "bigger " : "")}shop house: no gain, or nothing to sell, for two hours");
            Leave(s.Brain.Profile.Serial, now, "no gain, or nothing to sell, for two hours");
        }
    }

    // A bot that held out for a bigger house takes a small one after all. False if it was after a small one
    // anyway, and for one that has its shop: it keeps the house it has.
    private static bool SettleForSmall(Saver s, string why)
    {
        if (s.House == ShopHouse.Small || s.From != null)
        {
            return false;
        }

        s.Brain.Watch?.Add($"settles for a small house for its shop, not a {s.House.Name}: {why}");
        s.House = ShopHouse.Small;
        s.Stalled = 0;
        s.Trips = 0;
        s.Search = null;
        s.Site = null;
        s.OnTrip = false;
        return true;
    }

    private static int SaversOn(Map map)
    {
        var count = 0;

        foreach (var s in _savers.Values)
        {
            if (s.Map == map && s.From == null)
            {
                count++;
            }
        }

        return count;
    }

    private static void Look(Saver s, PlayerMobile bot, long now)
    {
        s.Search ??= new ShopPlotSearch(s.Map, s.Brain.Home, s.House);

        if (s.Search.Next(bot, ChecksPerThink, out var site) && !TakenBySaver(s, site))
        {
            s.Site = site;
            s.Brain.Watch?.Add($"found a plot for a shop house at {site}");
        }
        else if (s.Search.Done)
        {
            NoPlot(s, now);
        }
    }

    private static bool TakenBySaver(Saver self, Point3D site)
    {
        foreach (var s in _savers.Values)
        {
            if (s != self && s.Map == self.Map && s.Site is { } other && BotEconomy.Distance(other, site) < PlotGap)
            {
                return true;
            }
        }

        return false;
    }

    // At the plot. The errand may be an old one: its saver gave up, or was given another plot.
    private static void Arrive(Saver s, PlayerMobile bot, Point3D site)
    {
        var serial = s.Brain.Profile.Serial;

        if (!_savers.TryGetValue(serial, out var current) || current != s || s.Site != site || bot.Map != s.Map)
        {
            return;
        }

        if (s.From != null)
        {
            ArriveUpgrade(s, bot, site);
            return;
        }

        var cost = s.House.Cost;

        if (GoldOf(bot) < cost + MarketShops.NewShopBankGold)
        {
            LookAgain(s);
            return;
        }

        if (!BotEconomy.TryBuyAndPlaceHouse(bot, s.House.NewDeed(serial), site, cost))
        {
            s.Brain.Watch?.Add($"could not place a shop house at {site}");
            DropSite(s, Core.TickCount);
            return;
        }

        _savers.Remove(serial);
        _houses.Remove(s.Map);
        Bought++;
        s.Brain.Profile.Remember("Bought a house for my shop.");
        logger.Information(
            "Shardfolk.Market: {Bot} ({Trade}) bought a shop house ({House}) for {Cost} gp at {Spot} on {Map}",
            bot.Name, s.Brain.Profile.Speciality ?? s.Brain.Profile.Job,
            ShopHouseOf(s.Brain.Profile) is { } house ? ShopHouse.NameOf(house) : s.House.Name, cost, site, s.Map
        );

        // The vendor's wages come out of the bank.
        var wages = MarketShops.NewShopBankGold - Banker.GetBalance(bot);

        if (wages > 0)
        {
            BotEconomy.DepositExtraGold(bot, Math.Max(0, BotEconomy.PackGold(bot) - wages));
        }

        MarketShops.OpenNow(s.Brain, bot);
    }

    // It spent some gold on the way (materials, a revive): save on, and look again from the start.
    private static void LookAgain(Saver s)
    {
        s.Site = null;
        s.OnTrip = false;
        s.Search = null;
    }

    private static void DropSite(Saver s, long now)
    {
        s.Site = null;
        s.OnTrip = false;

        if (++s.Trips >= MaxTrips)
        {
            NoPlot(s, now);
        }
    }

    private static void NoPlot(Saver s, long now)
    {
        if (SettleForSmall(s, "no plot for it near home"))
        {
            return;
        }

        s.Brain.Watch?.Add("found no plot for a shop house near home");
        Leave(s.Brain.Profile.Serial, now, $"no plot within {ShopPlotSearch.Range} tiles of its home");

        var seen = _noPlot.TryGetValue(s.Map, out var last);

        if (seen && now - last.At < NoPlotLogMs)
        {
            _noPlot[s.Map] = (last.At, last.Unlogged + 1);
            return;
        }

        _noPlot[s.Map] = (now, 0);
        logger.Information(
            "Shardfolk.Market: no plot for a shop house within {Range} tiles of {Home} on {Map} for {Bot}, who tries again in {Hours} hours ({More} more on this facet since the last such line)",
            ShopPlotSearch.Range, s.Brain.Home, s.Map, s.Brain.Profile.Name, RestMs / 3600000, last.Unlogged
        );
    }

    private static void Leave(uint serial, long now, string why)
    {
        _savers.Remove(serial);
        _resting[serial] = why;
        _next[serial] = now + RestMs;
    }

    /// <summary>The bot stopped (deleted, retired).</summary>
    internal static void Forget(uint serial)
    {
        _savers.Remove(serial);
        _next.Remove(serial);
        _resting.Remove(serial);
    }

    // ---- What it works towards --------------------------------------------------------------

    /// <summary>A saver's goal, its shop house; null for any other bot, also for one that gave up for now.</summary>
    internal static BotGoal? GoalOf(BotBrain brain)
    {
        if (!_savers.TryGetValue(brain.Profile.Serial, out var s))
        {
            return null;
        }

        var gold = brain.Body is { Deleted: false } bot ? GoldOf(bot) : 0;

        if (s.From != null)
        {
            return new BotGoal(
                BotGoalKind.Shop, "a bigger shop", $"a bigger shop ({s.House.Name}, {UpgradePrice(s.From, s.House)} gp more), {gold} of {Target(s)} gp"
            );
        }

        return new BotGoal(BotGoalKind.Shop, "a shop of my own", $"a shop of its own, {gold} of {Target(s)} gp");
    }

    // ---- What staff see ------------------------------------------------------------------

    internal static string WatchLine(BotBrain brain)
    {
        if (!_savers.TryGetValue(brain.Profile.Serial, out var s))
        {
            return _resting.TryGetValue(brain.Profile.Serial, out var why) && _next.TryGetValue(brain.Profile.Serial, out var next)
                ? $"Not looking for a shop house: {why}. Tries again in about {Math.Max(1, (next - Core.TickCount) / 60000)} min"
                : null;
        }

        if (s.From != null)
        {
            return UpgradeLine(s);
        }

        var gold = brain.Body is { } bot ? GoldOf(bot) : 0;

        // Until it has enough for a small one it has not settled on a size.
        var what = s.SizeChosen ? $"shop house ({s.House.Name})" : "shop house";

        return s.OnTrip ? $"Walking to a plot for its {what} at {s.Site}" :
            gold >= Target(s) ? $"Has the {Target(s)} gp for a {what}; looking for a plot, or waiting for goods to sell" :
            $"Saving for a {what}: {gold} of {Target(s)} gp";
    }

    /// <summary>For [BotMarket shops: slots per facet, houses with no shop in them, and the savers.</summary>
    internal static List<string> Describe()
    {
        var lines = new List<string>();
        var maps = new Dictionary<Map, int>();

        foreach (var profile in BotManager.AllBotProfiles)
        {
            if (ShopHouseOf(profile) is not { } house)
            {
                continue;
            }

            maps[house.Map] = maps.GetValueOrDefault(house.Map) + 1;

            if (!MarketShops.HasShop(profile.Serial))
            {
                lines.Add($"{profile.Name} ({profile.Speciality ?? profile.Job}): a house at {house.Location} on {house.Map}, no shop in it yet");
            }
        }

        foreach (var (map, count) in maps)
        {
            lines.Insert(0, $"Shop houses on {map}: {count} of {MarketConfig.ShopsPerFacet}");
        }

        lines.Add(
            $"A shop house costs {MarketConfig.ShopHouseCost} gp (small) to {ShopHouse.Sizes[^1].Cost} gp ({ShopHouse.Sizes[^1].Name}); bots buy them on " +
            $"{(MarketConfig.ShopHouseFacets.Length == 0 ? "every facet they live on" : string.Join(", ", MarketConfig.ShopHouseFacets))}. " +
            $"Saving for one: {SaverCount}{(MarketConfig.ShopUpgrades ? $"; for a bigger one: {UpgraderCount}, at most {MaxUpgraders} a facet" : "")}"
        );

        foreach (var s in _savers.Values)
        {
            lines.Add($"{s.Brain.Profile.Name} ({s.Brain.Profile.Speciality ?? s.Brain.Profile.Job}, {s.Map}): {WatchLine(s.Brain)}");
        }

        foreach (var profile in BotManager.AllBotProfiles)
        {
            if (_resting.TryGetValue(profile.Serial, out var why))
            {
                lines.Add($"{profile.Name} ({profile.Speciality ?? profile.Job}, {profile.HomeMap}): gave up for {RestMs / 3600000} hours: {why}");
            }
        }

        AddWaiting(lines);
        return lines;
    }

    // ---- Tests -----------------------------------------------------------------------------

    internal static bool JoinForTests(BotBrain brain, PlayerMobile bot) => IsCandidate(brain, bot) && TryJoin(brain, bot, Core.TickCount);

    /// <summary>One look at a saver, as if <paramref name="ran"/> ms of running had passed (counted up to the pause limit).</summary>
    internal static void TickForTests(BotBrain brain, PlayerMobile bot, long ran)
    {
        if (_savers.TryGetValue(brain.Profile.Serial, out var s))
        {
            s.LastCheck = Core.TickCount - ran;
            Tick(s, bot, Core.TickCount);
        }
    }

    internal static void ArriveForTests(BotBrain brain, PlayerMobile bot, Point3D site)
    {
        if (_savers.TryGetValue(brain.Profile.Serial, out var s))
        {
            s.Site = site;
            s.OnTrip = true;
            Arrive(s, bot, site);
        }
    }

    internal static void ClearForTests()
    {
        _savers.Clear();
        _next.Clear();
        _resting.Clear();
        _houses.Clear();
        _noPlot.Clear();
        Bought = 0;
        Moved = 0;
    }
}
