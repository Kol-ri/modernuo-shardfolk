// =====================================================================================
//  Shardfolk.Market / MarketShops.cs
//
//  Bot shops: a crafter or merchant bot that owns a house keeps one player vendor inside
//  it (at most shopsPerFacet bot shops per facet). Every so often the bot walks home and
//  tends it: it pays the vendor's wages from its own bank, collects the takings above the
//  wages into its bank, notes what sold, reprices the stock to the market price and puts
//  out more of its own goods (made by it, or bought, for a merchant). Stock is priced at
//  the bots' asking price for that lot, so it is always strictly between what NPCs pay and
//  what NPCs charge.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Logging;
using Server.Mobiles;
using Server.Multis;

namespace Server.Shardfolk;

public static class MarketShops
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(MarketShops));

    // How often a bot with a house goes to tend its shop.
    private const int TendEveryMs = 20 * 60 * 1000;

    // The most listings a bot shop holds.
    private const int MaxListings = 12;

    // Wages kept on the vendor, in days of its current charge.
    private const int WageDays = 3;

    // Bot serial -> its vendor's serial.
    private static readonly Dictionary<uint, uint> _shops = new();

    // Vendor serial -> what was listed at the last visit (item serial -> type, amount, price).
    private static readonly Dictionary<uint, Dictionary<uint, (Type Type, int Amount, int Price)>> _listed = new();

    private static readonly Dictionary<Serial, long> _nextTend = new();

    public static int ShopCount => _shops.Count;

    public static int ShopsOn(Map map)
    {
        var count = 0;

        foreach (var vendorSerial in _shops.Values)
        {
            if (World.FindMobile((Serial)vendorSerial) is PlayerVendor { Deleted: false } v && v.Map == map)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>On a bot's think: crafters and merchants with a house go home now and then to tend their shop.</summary>
    public static void MaybeTend(BotBrain brain, PlayerMobile bot)
    {
        if (!MarketConfig.BotShops)
        {
            return;
        }

        var now = Core.TickCount;

        if (_nextTend.TryGetValue(bot.Serial, out var next) && now - next < 0)
        {
            return;
        }

        var job = brain.Profile.Job?.ToLowerInvariant();

        if (job is not ("crafter" or "merchant") || MarketTrade.IsBusy(bot))
        {
            _nextTend[bot.Serial] = now + TendEveryMs;
            return;
        }

        var house = HouseOf(bot);

        if (house == null)
        {
            _nextTend[bot.Serial] = now + TendEveryMs;
            return;
        }

        // Only an existing shop is tended without goods to put out; a new one waits for goods.
        if (FindShop(bot, house) == null && (ShopsOn(house.Map) >= MarketConfig.ShopsPerFacet || MarketGoods.AllOwnGoods(brain, bot).Count == 0))
        {
            _nextTend[bot.Serial] = now + TendEveryMs;
            return;
        }

        var sign = house.Sign;
        var target = sign is { Deleted: false } ? sign.Location : house.BanLocation;

        // A busy bot tries again on a later think; a planned errand waits a full round.
        if (brain.StartErrand("tending its shop", house.Map, target, 2, b => Tend(brain, b)))
        {
            _nextTend[bot.Serial] = now + TendEveryMs + Utility.Random(TendEveryMs / 2);
        }
    }

    private static BaseHouse HouseOf(PlayerMobile bot)
    {
        foreach (var house in BaseHouse.GetHouses(bot))
        {
            if (house is { Deleted: false } && house.Map == bot.Map && house.IsOwner(bot))
            {
                return house;
            }
        }

        return null;
    }

    private static PlayerVendor FindShop(PlayerMobile bot, BaseHouse house)
    {
        foreach (var v in house.PlayerVendors)
        {
            if (v is { Deleted: false } && v.Owner == bot)
            {
                return v;
            }
        }

        return null;
    }

    /// <summary>At home: place the vendor if there is none, pay wages, collect, note sales, restock.</summary>
    public static void Tend(BotBrain brain, PlayerMobile bot)
    {
        if (!MarketConfig.BotShops || bot.Deleted || !bot.Alive || MarketTrade.IsBusy(bot))
        {
            return;
        }

        var house = HouseOf(bot);

        if (house == null || !house.Region.Contains(bot.Location) && bot.GetDistanceToSqrt(house.Sign?.Location ?? house.BanLocation) > 4)
        {
            return;
        }

        var vendor = FindShop(bot, house) ?? PlaceShop(brain, bot, house);

        if (vendor == null)
        {
            return;
        }

        _shops[bot.Serial.Value] = vendor.Serial.Value;
        MarketPrices.Dirty = true;

        NoteSales(bot, vendor);
        PayAndCollect(bot, vendor);
        Restock(brain, bot, vendor);
        Remember(vendor);
    }

    private static PlayerVendor PlaceShop(BotBrain brain, PlayerMobile bot, BaseHouse house)
    {
        if (ShopsOn(house.Map) >= MarketConfig.ShopsPerFacet || MarketGoods.AllOwnGoods(brain, bot).Count == 0 ||
            !house.CanPlaceNewVendor() || !TryFindSpot(house, out var spot))
        {
            return null;
        }

        // Players can only reach a vendor in a public house.
        if (!house.Public)
        {
            house.Public = true;
        }

        var vendor = new PlayerVendor(bot, house) { ShopName = $"{bot.Name}'s wares" };
        vendor.Direction = vendor.GetDirectionTo(house.Sign?.Location ?? house.BanLocation);
        vendor.MoveToWorld(spot, house.Map);

        brain.Profile.Remember("Set up a shop in my house.");
        logger.Information("Shardfolk.Market: {Bot} placed a shop at {Spot} on {Map}", bot.Name, spot, house.Map);
        return vendor;
    }

    private static bool TryFindSpot(BaseHouse house, out Point3D spot)
    {
        var map = house.Map;
        var center = house.Location;

        for (var r = 0; r <= 12; r++)
        {
            for (var dx = -r; dx <= r; dx++)
            {
                for (var dy = -r; dy <= r; dy++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                    {
                        continue;
                    }

                    for (var dz = 0; dz <= 20; dz++)
                    {
                        var p = new Point3D(center.X + dx, center.Y + dy, center.Z + dz);

                        if (house.IsInside(p, 16) && map.CanFit(p.X, p.Y, p.Z, 16, false, true, true))
                        {
                            spot = p;
                            return true;
                        }
                    }
                }
            }
        }

        spot = Point3D.Zero;
        return false;
    }

    private static void NoteSales(PlayerMobile bot, PlayerVendor vendor)
    {
        if (!_listed.TryGetValue(vendor.Serial.Value, out var listed))
        {
            return;
        }

        foreach (var (serial, (type, amount, price)) in listed)
        {
            if (World.FindItem((Serial)serial) is { Deleted: false } item && item.IsChildOf(vendor.Backpack))
            {
                continue;
            }

            // Gone from the vendor: bought by a player (a bot never buys from its own shop).
            MarketPrices.Record(type, amount, false, price);
        }
    }

    private static void PayAndCollect(PlayerMobile bot, PlayerVendor vendor)
    {
        var newSystem = BaseHouse.NewVendorSystem;
        var wages = (long)(newSystem ? vendor.ChargePerRealWorldDay : vendor.ChargePerDay) * WageDays;
        var held = newSystem ? vendor.HoldGold : (long)vendor.BankAccount + vendor.HoldGold;

        if (held < wages)
        {
            var need = (int)Math.Min(wages - held, int.MaxValue);

            if (Banker.Withdraw(bot, need))
            {
                if (newSystem)
                {
                    vendor.HoldGold += need;
                }
                else
                {
                    vendor.BankAccount += need;
                }
            }

            return;
        }

        // Takings: everything on the vendor above the wages it keeps.
        var takings = (int)Math.Min(newSystem ? vendor.HoldGold - wages : vendor.HoldGold, int.MaxValue);

        if (takings > 0 && Banker.Deposit(bot, takings))
        {
            vendor.HoldGold -= takings;
        }
    }

    private static void Restock(BotBrain brain, PlayerMobile bot, PlayerVendor vendor)
    {
        var pack = vendor.Backpack;

        if (pack == null)
        {
            return;
        }

        var listings = 0;

        // Reprice what is there; take back what can no longer be priced.
        for (var i = pack.Items.Count - 1; i >= 0; i--)
        {
            if (i >= pack.Items.Count)
            {
                continue;
            }

            var item = pack.Items[i];
            var vi = vendor.GetVendorItem(item);

            if (vi == null)
            {
                continue;
            }

            if (TryAsk(item, out var ask))
            {
                vi.Price = ask;
                listings++;
            }
            else
            {
                bot.AddToBackpack(item);
            }
        }

        if (listings >= MaxListings)
        {
            return;
        }

        foreach (var item in MarketGoods.AllOwnGoods(brain, bot))
        {
            if (listings >= MaxListings)
            {
                break;
            }

            var type = item.GetType();

            // A merchant puts out no more of a stacking type than it bought.
            if (brain.Profile.Job?.ToLowerInvariant() == "merchant" && item.Stackable && MarketGoods.BoughtUnits(bot, type) < item.Amount)
            {
                continue;
            }

            if (!TryAsk(item, out var ask))
            {
                continue;
            }

            pack.DropItem(item);

            // Dropping it in lists it at a placeholder price; the real price is set in the same call.
            if (vendor.GetVendorItem(item) is not { } vi)
            {
                bot.AddToBackpack(item);
                continue;
            }

            vi.Price = ask;
            MarketGoods.NoteGone(bot, item, item.Amount);
            listings++;
        }
    }

    // The bots' asking price for this listing as it is (quality included).
    private static bool TryAsk(Item item, out int ask)
    {
        ask = 0;

        if (!MarketGoods.IsTradeable(item) ||
            !MarketPrices.TryQuote(item.GetType(), item.Amount, MarketPrices.ItemFloor(item, item.Amount), out var quote) ||
            quote.Ask > 100000000)
        {
            return false;
        }

        ask = (int)quote.Ask;
        return true;
    }

    private static void Remember(PlayerVendor vendor)
    {
        var listed = new Dictionary<uint, (Type, int, int)>();

        foreach (var item in vendor.Backpack?.Items ?? [])
        {
            if (vendor.GetVendorItem(item) is { IsForSale: true } vi)
            {
                listed[item.Serial.Value] = (item.GetType(), item.Amount, vi.Price);
            }
        }

        _listed[vendor.Serial.Value] = listed;
    }

    /// <summary>The bot is gone for good (deleted): its shop closes. Stock and takings go with it.</summary>
    public static void OnBotGone(uint bot)
    {
        _nextTend.Remove((Serial)bot);

        if (!_shops.Remove(bot, out var vendorSerial))
        {
            return;
        }

        MarketPrices.Dirty = true;
        _listed.Remove(vendorSerial);

        if (World.FindMobile((Serial)vendorSerial) is PlayerVendor { Deleted: false } vendor)
        {
            vendor.Delete();
        }
    }

    internal static Dictionary<uint, uint> CopyShops() => new(_shops);

    internal static void LoadShops(Dictionary<uint, uint> shops)
    {
        _shops.Clear();

        if (shops != null)
        {
            foreach (var (bot, vendor) in shops)
            {
                _shops[bot] = vendor;
            }
        }
    }

    internal static void ClearForTests()
    {
        _shops.Clear();
        _listed.Clear();
        _nextTend.Clear();
    }
}
