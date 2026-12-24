// =====================================================================================
//  Shardfolk / BotTrade.cs
//
//  What the NPCs a crafter can really reach pay and ask, instead of the best price on any NPC's
//  list: near home (vendorSearchRange), and further away by road (maxWorkDistance).
//
//    - One pass over a facet's vendors every ten minutes finds who buys and sells what crafters
//      make and use; the prices of a home area are summed up from it once and shared by the
//      crafters living there. Nothing is scanned per craft or per think.
//    - A sale goes to the buyer that pays most for the load, less the walk; a far one only when
//      the load is worth it, and not again until the bot has worked far longer than it walked.
//    - Stock another bot is already on its way to buy counts as gone, so bots do not arrive at
//      an empty shelf.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Mobiles;

namespace Server.Shardfolk;

/// <summary>What NPCs in reach of one home area pay and ask. A snapshot: see <see cref="BotTrade.At"/>.</summary>
public sealed class LocalPrices
{
    // A good only a far NPC buys counts for this share of its price: the rest is the walk.
    private const int FarPricePercent = 80;

    private readonly Dictionary<Type, (int Near, int Far)> _pays = new();
    private readonly Dictionary<Type, int> _asks = new();

    internal readonly List<(BotTrade.Shop Shop, int Distance)> Shops = new();

    internal long BuiltAt = Core.TickCount;

    /// <summary>What a crafter living here gets for one <paramref name="type"/>: from the best payer near home, else the best further away by road, less the walk. 0: nobody in reach buys it.</summary>
    public int Pays(Type type) =>
        !_pays.TryGetValue(type, out var p) ? 0 : p.Near > 0 ? p.Near : p.Far * FarPricePercent / 100;

    /// <summary>Whether an NPC near home (vendorSearchRange) buys <paramref name="type"/>.</summary>
    public bool SoldNear(Type type) => _pays.TryGetValue(type, out var p) && p.Near > 0;

    /// <summary>The least an NPC in reach asks for one of <paramref name="types"/>, 0 if none sells any.</summary>
    public int Asks(Type[] types)
    {
        var best = 0;

        foreach (var t in types)
        {
            if (_asks.TryGetValue(t, out var price) && (best == 0 || price < best))
            {
                best = price;
            }
        }

        return best;
    }

    internal void Add(BotTrade.Shop shop, int distance)
    {
        Shops.Add((shop, distance));

        if (distance <= BotConfig.MaxWorkDistance)
        {
            foreach (var (type, price) in shop.Pays)
            {
                _pays.TryGetValue(type, out var known);
                _pays[type] = distance <= BotConfig.VendorSearchRange
                    ? (Math.Max(known.Near, price), known.Far)
                    : (known.Near, Math.Max(known.Far, price));
            }
        }

        foreach (var (type, price) in shop.Asks)
        {
            if (!_asks.TryGetValue(type, out var known) || price < known)
            {
                _asks[type] = price;
            }
        }
    }

    /// <summary>Does an NPC in reach other than <paramref name="visited"/> buy <paramref name="type"/>?</summary>
    internal bool AnotherBuys(Type type, BaseVendor visited)
    {
        foreach (var (shop, distance) in Shops)
        {
            if (shop.Vendor != visited && distance <= BotConfig.MaxWorkDistance && shop.PriceFor(type) > 0)
            {
                return true;
            }
        }

        return false;
    }
}

public static class BotTrade
{
    /// <summary>How long prices are kept: NPC vendors come and go with their spawners.</summary>
    internal const long KeepMs = 10 * 60 * 1000L;

    // Homes this close together share their prices.
    private const int AreaTiles = 32;

    /// <summary>Gold a trip must bring in per tile of the way there, above what a nearer one would.</summary>
    internal const double GoldPerTile = 0.05;

    /// <summary>The same for a sale beyond vendorSearchRange, on goods already made.</summary>
    internal const double FarSaleGoldPerTile = 0.25;

    // After a far sale the bot stays home this many times as long as the way there and back takes.
    private const int WorkPerWalk = 3;

    /// <summary>The fewest units worth a trip past vendorSearchRange; one more for every 40 tiles beyond that.</summary>
    private const int FewestUnits = 10;

    private const int TilesPerUnit = 40;

    /// <summary>One NPC and what it pays and asks for the things crafters make and use.</summary>
    internal sealed class Shop
    {
        public BaseVendor Vendor;
        public List<(Type Type, int Price)> Pays = new();
        public List<(Type Type, int Price)> Asks = new();

        public int PriceFor(Type type)
        {
            foreach (var (t, price) in Pays)
            {
                if (t == type)
                {
                    return price;
                }
            }

            return 0;
        }
    }

    private static readonly Dictionary<Map, (long Built, List<Shop> Shops)> _facets = new();
    private static readonly Dictionary<(Map, int, int), LocalPrices> _areas = new();
    private static HashSet<Type> _types;

    /// <summary>Forgets every price and claim (tests that place vendors).</summary>
    internal static void Reset()
    {
        _facets.Clear();
        _areas.Clear();
        _claims.Clear();
    }

    /// <summary>
    /// The prices for a bot living at <paramref name="home"/>, or null where what NPCs pay is not known
    /// (BotPrices.NpcBuyPricesKnown). Shared by the homes of an area, except for a bot that cannot get
    /// to some shopkeeper (<paramref name="blocked"/>): it gets its own, without that one.
    /// </summary>
    internal static LocalPrices At(Map map, Point3D home, List<Serial> blocked = null)
    {
        if (map == null || map == Map.Internal || !BotPrices.NpcBuyPricesKnown)
        {
            return null;
        }

        var key = (map, home.X / AreaTiles, home.Y / AreaTiles);
        var own = blocked is { Count: > 0 };

        if (!own && _areas.TryGetValue(key, out var known) && Core.TickCount - known.BuiltAt < KeepMs)
        {
            return known;
        }

        var prices = new LocalPrices();

        foreach (var shop in ShopsOn(map))
        {
            var v = shop.Vendor;

            if (v.Deleted || v.Map != map || own && blocked.Contains(v.Serial))
            {
                continue;
            }

            var distance = BotEconomy.Distance(home, v.Location);

            // Materials may come from twice as far (BotJobs), goods are sold within maxWorkDistance.
            if (distance <= BotConfig.MaxWorkDistance * 2 && BotRoads.Connected(map, home, v.Location))
            {
                prices.Add(shop, distance);
            }
        }

        if (!own)
        {
            _areas[key] = prices;
        }

        return prices;
    }

    private static List<Shop> ShopsOn(Map map)
    {
        if (_facets.TryGetValue(map, out var known) && Core.TickCount - known.Built < KeepMs)
        {
            return known.Shops;
        }

        var types = _types ??= TypesOfTrade();
        var shops = new List<Shop>();

        foreach (var v in map.GetMobilesInBounds<BaseVendor>(new Rectangle2D(0, 0, map.Width, map.Height)))
        {
            if (v.Deleted)
            {
                continue;
            }

            var shop = new Shop { Vendor = v };

            if (v.IsActiveBuyer)
            {
                foreach (var info in v.GetSellInfo())
                {
                    foreach (var (type, price) in BotPrices.ListedPrices(info))
                    {
                        // The first list that names a type prices it, as in BaseVendor.OnSellItems.
                        if (price > 0 && type != null && types.Contains(type) && shop.PriceFor(type) == 0)
                        {
                            shop.Pays.Add((type, price));
                        }
                    }
                }
            }

            if (v.IsActiveSeller)
            {
                foreach (var info in v.GetBuyInfo())
                {
                    if (info is GenericBuyInfo { Type: { } type, Price: > 0 } && types.Contains(type))
                    {
                        shop.Asks.Add((type, info.Price));
                    }
                }
            }

            if (shop.Pays.Count > 0 || shop.Asks.Count > 0)
            {
                shops.Add(shop);
            }
        }

        _facets[map] = (Core.TickCount, shops);
        return shops;
    }

    private static HashSet<Type> TypesOfTrade()
    {
        var types = new HashSet<Type>();

        foreach (var spec in BotCrafting.Specs)
        {
            foreach (var entry in BotCrafting.Catalogue(spec))
            {
                types.Add(entry.Type);
            }

            foreach (var group in spec.Materials)
            {
                types.UnionWith(group);
            }

            types.UnionWith(spec.Tools);
        }

        return types;
    }

    // ---- Selling ---------------------------------------------------------------------

    /// <summary>
    /// The NPC in reach to take the goods matching <paramref name="filter"/> to: the one that pays most
    /// for them, less the walk. One beyond vendorSearchRange only when the load is worth the way
    /// (<see cref="FarSaleGoldPerTile"/>) and the bot has not just been on such a trip, or when its pack is
    /// full (<paramref name="full"/>). Null if there is none.
    /// </summary>
    internal static BaseVendor FindBuyer(BotBrain brain, PlayerMobile bot, BotCrafterState state, Func<Item, bool> filter, bool full)
    {
        var load = new Dictionary<Type, int>();

        foreach (var item in bot.Backpack.Items)
        {
            if (filter(item))
            {
                load[item.GetType()] = load.GetValueOrDefault(item.GetType()) + item.Amount;
            }
        }

        BaseVendor best = null;
        BaseVendor far = null;
        var bestScore = double.MinValue;
        var farScore = double.MinValue;
        var bestWorth = 0;
        var farWorth = 0;
        var farDistance = 0;
        var from = BotDungeons.MeasureFrom(bot);
        var mayGoFar = full || Core.TickCount - state.FarSaleAfter >= 0;

        foreach (var (shop, distance) in state.Market.Shops)
        {
            var near = distance <= BotConfig.VendorSearchRange;

            if (!near && !mayGoFar || distance > BotConfig.MaxWorkDistance)
            {
                continue;
            }

            var worth = 0;

            foreach (var (type, count) in load)
            {
                worth += shop.PriceFor(type) * count;
            }

            var v = shop.Vendor;

            if (worth == 0 || v.Deleted || v.Map != bot.Map || !v.IsActiveBuyer || !v.CheckVendorAccess(bot) || brain.IsTargetBlocked(v))
            {
                continue;
            }

            var score = worth - BotEconomy.CrowdedDistance(bot.Map, from, v.Location) * GoldPerTile;

            if (near && score > bestScore)
            {
                (best, bestScore, bestWorth) = (v, score, worth);
            }
            else if (!near && score > farScore && BotRoads.Connected(bot.Map, brain.Home, v.Location))
            {
                (far, farScore, farWorth, farDistance) = (v, score, worth, distance);
            }
        }

        if (far == null || (!full || best != null) && farWorth - bestWorth < farDistance * FarSaleGoldPerTile)
        {
            return best;
        }

        state.FarSaleAfter = Core.TickCount + 2L * farDistance * BotConfig.FarTravelMsPerTile * (1 + WorkPerWalk);
        return far;
    }

    // ---- Buying materials --------------------------------------------------------------

    internal readonly record struct Offer(BaseVendor Vendor, Type Type, int Units, int Price, int Distance);

    /// <summary>
    /// The NPC to buy a material from: the trip that earns most, where each unit makes goods worth
    /// <paramref name="worth"/> gold (what the materials beside it cost taken off). A trip that brings too few
    /// units for the walk, or does not earn it back, is none. <paramref name="gold"/> is what the bot may spend,
    /// <paramref name="fewest"/> what it needs to make anything of it.
    /// </summary>
    internal static bool TryFindMaterial(
        BotBrain brain, PlayerMobile bot, LocalPrices market, Type[] types, double worth, int wanted, int fewest, long gold, int range,
        out Offer offer
    )
    {
        offer = default;
        var best = 0.0;
        var from = BotDungeons.MeasureFrom(bot);

        foreach (var (shop, distance) in market.Shops)
        {
            if (distance > range)
            {
                continue;
            }

            foreach (var (type, price) in shop.Asks)
            {
                if (Array.IndexOf(types, type) < 0 || price >= worth || !MayBuyAt(brain, bot, shop.Vendor))
                {
                    continue;
                }

                var units = (int)Math.Min(Math.Min(Math.Min(wanted, CarryRoom(bot, type)), FreeStock(shop.Vendor, type, bot)), gold / price);

                if (units < Math.Max(fewest, FewestFor(distance)))
                {
                    continue;
                }

                var score = units * (worth - price) - BotEconomy.CrowdedDistance(bot.Map, from, shop.Vendor.Location) * GoldPerTile;

                if (score > best && BotRoads.Connected(bot.Map, brain.Home, shop.Vendor.Location))
                {
                    best = score;
                    offer = new Offer(shop.Vendor, type, units, price, distance);
                }
            }
        }

        return offer.Vendor != null;
    }

    /// <summary>
    /// The nearest NPC within <paramref name="range"/> of home to buy a material for practice from, which
    /// brings no gold back: at most <paramref name="gold"/> gold worth.
    /// </summary>
    internal static bool TryFindPractice(
        BotBrain brain, PlayerMobile bot, LocalPrices market, Type[] types, int wanted, long gold, int range, out Offer offer
    )
    {
        offer = default;
        var best = int.MaxValue;
        var from = BotDungeons.MeasureFrom(bot);

        foreach (var (shop, distance) in market.Shops)
        {
            if (distance > range)
            {
                continue;
            }

            foreach (var (type, price) in shop.Asks)
            {
                if (Array.IndexOf(types, type) < 0 || !MayBuyAt(brain, bot, shop.Vendor))
                {
                    continue;
                }

                var units = (int)Math.Min(Math.Min(Math.Min(wanted, CarryRoom(bot, type)), FreeStock(shop.Vendor, type, bot)), gold / price);
                var walk = BotEconomy.CrowdedDistance(bot.Map, from, shop.Vendor.Location);

                if (units >= Math.Max(1, FewestFor(distance)) && walk < best && BotRoads.Connected(bot.Map, brain.Home, shop.Vendor.Location))
                {
                    best = walk;
                    offer = new Offer(shop.Vendor, type, units, price, distance);
                }
            }
        }

        return offer.Vendor != null;
    }

    // Weight of one unit of a material, from one made and deleted once.
    private static readonly Dictionary<Type, double> _weights = new();

    /// <summary>
    /// How many units of <paramref name="type"/> the bot can carry and still work: two thirds of the room left
    /// before its pack counts as full (BotJobs.PackFull). Hides weigh 5 stones each: a pack refuses 100 of them.
    /// </summary>
    internal static int CarryRoom(PlayerMobile bot, Type type)
    {
        if (bot.Backpack is not { MaxWeight: > 0 } pack)
        {
            return int.MaxValue;
        }

        if (!_weights.TryGetValue(type, out var weight))
        {
            var item = type.CreateInstance<Item>();
            _weights[type] = weight = item.Weight;
            item.Delete();
        }

        var room = Math.Max(0, pack.MaxWeight * BotConfig.PackFullPercent / 100 - pack.TotalWeight) * 2 / 3;
        return weight <= 0 ? int.MaxValue : (int)Math.Min(int.MaxValue, room / weight);
    }

    private static int FewestFor(int distance) =>
        distance <= BotConfig.VendorSearchRange ? 1 : Math.Max(FewestUnits, distance / TilesPerUnit);

    private static bool MayBuyAt(BotBrain brain, PlayerMobile bot, BaseVendor v) =>
        !v.Deleted && v.Map == bot.Map && v.IsActiveSeller && v.CheckVendorAccess(bot) && !brain.IsTargetBlocked(v);

    // ---- Stock spoken for ----------------------------------------------------------------

    // Units bots are on their way to buy; one claim per bot and type, dropped when it buys or its time is up.
    private static readonly List<(Serial Vendor, Type Type, int Units, Serial Bot, long Until)> _claims = new();

    /// <summary>What the shop has of <paramref name="type"/>, less what other bots are on their way to buy.</summary>
    internal static int FreeStock(BaseVendor vendor, Type type, PlayerMobile bot)
    {
        BotEconomy.RestockIfDue(vendor);
        var stock = 0;

        foreach (var info in vendor.GetBuyInfo())
        {
            if (info is GenericBuyInfo g && g.Type == type)
            {
                stock = g.Amount;
                break;
            }
        }

        if (stock <= 0)
        {
            return 0;
        }

        var now = Core.TickCount;

        for (var i = _claims.Count - 1; i >= 0; i--)
        {
            var c = _claims[i];

            if (now - c.Until >= 0)
            {
                _claims.RemoveAt(i);
            }
            else if (c.Vendor == vendor.Serial && c.Type == type && c.Bot != bot.Serial)
            {
                stock -= c.Units;
            }
        }

        return Math.Max(0, stock);
    }

    /// <summary>The bot sets out to buy: others leave it these units until it is there (with some time to spare).</summary>
    internal static void Claim(PlayerMobile bot, Offer offer)
    {
        Unclaim(bot, offer.Type);
        var walk = (long)BotEconomy.Distance(bot.Location, offer.Vendor.Location) * BotConfig.FarTravelMsPerTile;
        _claims.Add((offer.Vendor.Serial, offer.Type, offer.Units, bot.Serial, Core.TickCount + walk + 3 * 60 * 1000L));
    }

    internal static void Unclaim(PlayerMobile bot, Type type)
    {
        for (var i = _claims.Count - 1; i >= 0; i--)
        {
            if (_claims[i].Bot == bot.Serial && _claims[i].Type == type)
            {
                _claims.RemoveAt(i);
            }
        }
    }
}
