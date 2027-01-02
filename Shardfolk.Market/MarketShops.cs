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
using System.Reflection;
using Server.Items;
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
    internal const int WageDays = 3;

    // Bank gold a bot needs to open a shop: 3 days of the smallest vendor charge (60 gp a day).
    internal const int NewShopBankGold = 180;

    // Bot serial -> its vendor's serial.
    private static readonly Dictionary<uint, uint> _shops = new();

    // Vendor serial -> what was listed at the last visit (item serial -> type, amount, price).
    private static readonly Dictionary<uint, Dictionary<uint, (Type Type, int Amount, int Price)>> _listed = new();

    private static readonly Dictionary<Serial, long> _nextTend = new();

    // Listings another bot bought, until their shop is tended: such a sale is no trade with a player.
    private static readonly HashSet<uint> _soldToBots = new();

    /// <summary>The most of one type a shop keeps for bots that lack it.</summary>
    internal const int StockPerType = 2;

    internal static void NoteSoldToBot(Item item) => _soldToBots.Add(item.Serial.Value);

    /// <summary>
    /// <see cref="IBotAddon.ShopPrice"/>: what the crafter's shop would ask for one <paramref name="type"/> that bots
    /// nearby lack, or 0 without a shop, with <see cref="StockPerType"/> of them already, or when the shops about it
    /// have enough for everybody.
    /// </summary>
    internal static int PriceForBots(BotBrain brain, Type type)
    {
        if (!MarketConfig.BotShops || brain.Body is not { Deleted: false } bot || VendorOf(brain) is not { } vendor)
        {
            return 0;
        }

        var demand = BotAddons.ShopDemand(vendor.Map, vendor.Location, type);

        if (demand <= 0 || CountListings(vendor) >= MaxListings)
        {
            return 0;
        }

        var mine = CountOf(vendor.Backpack, type) + CountOf(bot.Backpack, type);

        if (mine >= StockPerType || mine >= demand)
        {
            return 0;
        }

        var others = 0;

        foreach (var (_, other) in OpenShops(vendor.Map))
        {
            if (other != vendor && BotEconomy.Distance(other.Location, vendor.Location) <= BotConfig.MaxWorkDistance)
            {
                others += CountOf(other.Backpack, type);
            }
        }

        return others + mine < demand && MarketPrices.TryQuote(type, 1, 0, out var quote) ? (int)Math.Min(int.MaxValue, MarketPrices.AskFor(brain, quote)) : 0;
    }

    /// <summary>One of the pieces a crafter carries to its shop for bots that lack them: not for an NPC.</summary>
    internal static bool KeepsForBots(BotBrain brain, Item item)
    {
        if (!MarketConfig.BotShops || item is not (BaseWeapon or BaseArmor) || VendorOf(brain) is not { } vendor || item.Parent is not Container pack)
        {
            return false;
        }

        var demand = BotAddons.ShopDemand(vendor.Map, vendor.Location, item.GetType());

        if (demand <= 0)
        {
            return false;
        }

        var room = Math.Min(StockPerType, demand) - CountOf(vendor.Backpack, item.GetType());

        foreach (var other in pack.Items)
        {
            if (room <= 0)
            {
                return false;
            }

            if (other == item)
            {
                return true;
            }

            room -= other.GetType() == item.GetType() ? 1 : 0;
        }

        return false;
    }

    private static PlayerVendor VendorOf(BotBrain brain) =>
        BotCrafting.IsCrafter(brain.Profile) && _shops.TryGetValue(brain.Profile.Serial, out var serial) &&
        World.FindMobile((Serial)serial) is PlayerVendor { Deleted: false } vendor
            ? vendor
            : null;

    private static int CountOf(Container pack, Type type)
    {
        var count = 0;

        if (pack != null)
        {
            foreach (var item in pack.Items)
            {
                count += item.GetType() == type ? 1 : 0;
            }
        }

        return count;
    }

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

        // Only an existing shop (or stock left in the moving crate by a vendor that quit) is tended
        // without goods to put out; a new one waits for goods.
        if (FindShop(bot, house) == null && !BotHouses.HasCrateGoods(house) &&
            (ShopsOn(house.Map) >= MarketConfig.ShopsPerFacet || MarketGoods.AllOwnGoods(brain, bot).Count == 0))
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

    internal static bool HasShop(uint bot) => _shops.ContainsKey(bot);

    /// <summary>The bot stands at the house it just bought: its shop opens now, or, if it cannot yet, at one of its next thinks.</summary>
    internal static void OpenNow(BotBrain brain, PlayerMobile bot)
    {
        _nextTend.Remove(bot.Serial);

        if (Tend(brain, bot) != null)
        {
            _nextTend[bot.Serial] = Core.TickCount + TendEveryMs + Utility.Random(TendEveryMs / 2);
        }
    }

    // With two houses (there should never be) the one its vendor is in, or it would open a second shop.
    private static BaseHouse HouseOf(PlayerMobile bot)
    {
        BaseHouse first = null;

        foreach (var house in BaseHouse.GetHouses(bot))
        {
            if (house is { Deleted: false } && house.Map == bot.Map && house.IsOwner(bot))
            {
                if (FindShop(bot, house) != null)
                {
                    return house;
                }

                first ??= house;
            }
        }

        return first;
    }

    /// <summary>The bot's house with its own vendor at work in it, wherever the bot is.</summary>
    internal static bool TryGetShop(PlayerMobile bot, out BaseHouse house, out PlayerVendor vendor)
    {
        foreach (var h in BaseHouse.GetHouses(bot))
        {
            if (h.Map != null && h.Map != Map.Internal && FindShop(bot, h) is { } v && v.Map == h.Map)
            {
                house = h;
                vendor = v;
                return true;
            }
        }

        house = null;
        vendor = null;
        return false;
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

    /// <summary>
    /// At home: place the vendor if there is none, pay wages, collect, note sales, restock. Returns
    /// what it did (also logged), or null if it could not tend.
    /// </summary>
    public static string Tend(BotBrain brain, PlayerMobile bot)
    {
        if (!MarketConfig.BotShops || bot.Deleted || !bot.Alive || MarketTrade.IsBusy(bot))
        {
            return null;
        }

        var house = HouseOf(bot);

        if (house == null || !house.Region.Contains(bot.Location) && bot.GetDistanceToSqrt(house.Sign?.Location ?? house.BanLocation) > 4)
        {
            return null;
        }

        var vendor = FindShop(bot, house);
        string recovered = null;

        if (vendor == null && BotHouses.HasCrateGoods(house))
        {
            // Its vendor quit unpaid: the stock and gold went to the house's moving crate.
            recovered = BotHouses.RecoverFromCrate(bot, house);
            _shops.Remove(bot.Serial.Value);
            MarketPrices.Dirty = true;
            logger.Information("Shardfolk.Market: {Bot}'s vendor had quit unpaid; {Recovered}", bot.Name, recovered);
        }

        if (vendor == null)
        {
            var first = recovered == null && IsFirstShop(brain);
            vendor = PlaceShop(brain, bot, house);

            if (vendor == null)
            {
                return recovered;
            }

            if (first)
            {
                BotNews.ShopOpened(brain, vendor.Map, vendor.Location);
            }
        }

        _shops[bot.Serial.Value] = vendor.Serial.Value;
        MarketPrices.Dirty = true;

        var (sold, soldGold) = NoteSales(bot, vendor);
        var (paid, banked, fee) = PayAndCollect(bot, vendor, soldGold);
        var listed = Restock(brain, bot, vendor);
        Remember(vendor);

        var report =
            $"{sold} listing(s) sold since the last visit ({soldGold} gp), paid {paid} gp wages, banked {banked} gp takings{(fee > 0 ? $" after a shop fee of {fee} gp" : "")}, " +
            $"{listed} listed; the vendor holds {vendor.HoldGold} gp and charges {Charge(vendor)} gp a day";

        logger.Information("Shardfolk.Market: {Bot} tended its shop at {Spot} on {Map}: {Report}", bot.Name, vendor.Location, vendor.Map, report);
        return report;
    }

    private static int Charge(PlayerVendor vendor) => BaseHouse.NewVendorSystem ? vendor.ChargePerRealWorldDay : vendor.ChargePerDay;

    internal const string OpenedNote = "Set up a shop in my house.";

    // Only a bot's first shop is news: of an earlier one the shop records or its memory know.
    internal static bool IsFirstShop(BotBrain brain) => !_shops.ContainsKey(brain.Profile.Serial) && !brain.Profile.Memory.Contains(OpenedNote);

    private static PlayerVendor PlaceShop(BotBrain brain, PlayerMobile bot, BaseHouse house)
    {
        // A bot that could not pay wages for a while opens no shop: it would only quit again.
        if (ShopsOn(house.Map) >= MarketConfig.ShopsPerFacet || MarketGoods.AllOwnGoods(brain, bot).Count == 0 ||
            Banker.GetBalance(bot) < NewShopBankGold || !house.CanPlaceNewVendor() || !TryFindSpot(house, out var spot))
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

        brain.Profile.Remember(OpenedNote);
        logger.Information("Shardfolk.Market: {Bot} placed a shop at {Spot} on {Map}", bot.Name, spot, house.Map);
        return vendor;
    }

    internal static bool TryFindSpot(BaseHouse house, out Point3D spot)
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

    // Listings gone since the last visit, and their gold.
    private static (int Sold, long Gold) NoteSales(PlayerMobile bot, PlayerVendor vendor)
    {
        if (!_listed.TryGetValue(vendor.Serial.Value, out var listed))
        {
            return (0, 0);
        }

        var sold = 0;
        long gold = 0;

        foreach (var (serial, (type, amount, price)) in listed)
        {
            if (World.FindItem((Serial)serial) is { Deleted: false } item && item.IsChildOf(vendor.Backpack))
            {
                _soldToBots.Remove(serial); // Given back.
                continue;
            }

            // Gone from the vendor: bought by a player, unless a bot is known to have bought it.
            if (!_soldToBots.Remove(serial))
            {
                MarketPrices.Record(type, amount, false, price);
            }

            sold++;
            gold += price;
        }

        return (sold, gold);
    }

    /// <summary>The shop fee on <paramref name="sold"/> gold of sales: never more than the takings there are.</summary>
    internal static int ShopFee(long sold, int takings, int percent) =>
        (int)Math.Clamp(sold * percent / 100, 0, Math.Max(0, takings));

    // Wages paid into the vendor, takings banked, and the shop fee taken out of them.
    private static (long Paid, long Banked, long Fee) PayAndCollect(PlayerMobile bot, PlayerVendor vendor, long sold)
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

                return (need, 0, 0);
            }

            return (0, 0, 0);
        }

        // Takings: everything on the vendor above the wages it keeps.
        var takings = (int)Math.Min(newSystem ? vendor.HoldGold - wages : vendor.HoldGold, int.MaxValue);

        // Taken before the rest is banked: at the next visit these sales are no longer known.
        var fee = ShopFee(sold, takings, MarketConfig.ShopFeePercent);

        if (fee > 0)
        {
            vendor.HoldGold -= fee;
            takings -= fee;
            BotStats.Add(BotStat.GoldShopFees, fee);
        }

        if (takings > 0 && Banker.Deposit(bot, takings))
        {
            vendor.HoldGold -= takings;
            return (0, takings, fee);
        }

        return (0, 0, fee);
    }

    // Reprices and restocks; returns how many listings the vendor has.
    private static int Restock(BotBrain brain, PlayerMobile bot, PlayerVendor vendor)
    {
        var pack = vendor.Backpack;

        if (pack == null)
        {
            return 0;
        }

        var listings = 0;
        var isMerchant = brain.Profile.Job?.ToLowerInvariant() == "merchant";

        // Reprice what is there; take back what can no longer be priced, and a merchant's magic goods.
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

            if (!(isMerchant && MarketGoods.IsMagic(item)) && TryAsk(brain, item, out var ask))
            {
                vi.Price = ask;
                listings++;
            }
            else if (!bot.PlaceInBackpack(item))
            {
                // No room in the pack: it waits here, not for sale, until the next visit.
                vi.Price = -1;
            }
        }

        if (listings >= MaxListings)
        {
            return listings;
        }

        foreach (var item in MarketGoods.AllOwnGoods(brain, bot))
        {
            if (listings >= MaxListings)
            {
                break;
            }

            var type = item.GetType();

            // Offered to a player who may still come to buy it from the bot itself.
            if (MarketTrade.KeepsGoods(brain, type))
            {
                continue;
            }

            // A merchant puts out no more of a stacking type than it bought.
            if (isMerchant && item.Stackable && MarketGoods.BoughtUnits(bot, type) < item.Amount)
            {
                continue;
            }

            if (!TryAsk(brain, item, out var ask))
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

        return listings;
    }

    // The shop owner's asking price for this listing as it is (quality included, its Greed applied).
    private static bool TryAsk(BotBrain brain, Item item, out int ask)
    {
        ask = 0;

        if (!MarketGoods.IsTradeable(item) ||
            !MarketPrices.TryQuote(item.GetType(), item.Amount, MarketPrices.ItemFloor(item, item.Amount), out var quote) ||
            quote.Ask > 100000000)
        {
            return false;
        }

        ask = (int)MarketPrices.AskFor(brain, quote);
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

    // ---- Dev setup ([BotMarket shop / tend, shardfolk.devCommands) ------------------

    /// <summary>
    /// Dev: one pay day of the bot's vendor, now, through ModernUO's own pay timer tick: it pays
    /// one day's charge from the gold it holds, or quits if that is short. Repeatable. A vendor that
    /// quits leaves its stock and gold in the house's moving crate, which the bot takes back at
    /// once, as it would at its next visit; the floor around the vendor is checked.
    /// </summary>
    internal static string DevPayday(BotBrain brain, PlayerMobile bot)
    {
        var house = AnyHouseOf(bot);

        if (house == null || FindShop(bot, house) is not { } vendor)
        {
            return $"{brain.Profile.Name} has no vendor.";
        }

        var charge = Charge(vendor);
        var held = vendor.HoldGold;
        var spot = vendor.Location;
        var map = vendor.Map;
        var listed = CountListings(vendor);
        var floorBefore = LooseItemsNear(map, spot);

        if (!RunPayDay(vendor))
        {
            return "Could not reach the vendor's pay timer (ModernUO changed PlayerVendor).";
        }

        if (!vendor.Deleted)
        {
            return $"{brain.Profile.Name}'s vendor was paid {held - vendor.HoldGold} gp and holds {vendor.HoldGold} gp now; " +
                   $"it quits at a pay day that finds less than {charge} gp.";
        }

        var recovered = BotHouses.HasCrateGoods(house) ? BotHouses.RecoverFromCrate(bot, house) : "nothing was in the moving crate";
        _shops.Remove(bot.Serial.Value);
        MarketPrices.Dirty = true;
        var floor = LooseItemsNear(map, spot) - floorBefore;

        return $"{brain.Profile.Name}'s vendor quit unpaid (it held {held} gp, owed {charge} gp, had {listed} listing(s)): " +
               $"{recovered}; {(floor == 0 ? "nothing new on the floor" : $"{floor} new item(s) on the floor near it")}.";
    }

    /// <summary>
    /// One pay day of <paramref name="vendor"/>, now: ModernUO's PayTimer tick, run directly (its
    /// own schedule is unchanged). False if PlayerVendor no longer has that timer.
    /// </summary>
    internal static bool RunPayDay(PlayerVendor vendor)
    {
        var timer = typeof(PlayerVendor).GetField("_payTimer", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(vendor) as Timer;
        var tick = timer?.GetType().GetMethod("OnTick", BindingFlags.NonPublic | BindingFlags.Instance);

        if (tick == null)
        {
            return false;
        }

        tick.Invoke(timer, null);
        return true;
    }

    internal static int CountListings(PlayerVendor vendor)
    {
        var listings = 0;

        foreach (var item in vendor.Backpack?.Items ?? [])
        {
            if (vendor.GetVendorItem(item) is { IsForSale: true })
            {
                listings++;
            }
        }

        return listings;
    }

    private static int LooseItemsNear(Map map, Point3D spot)
    {
        var count = 0;

        foreach (var item in map.GetItemsInRange(spot, 3))
        {
            if (item.Parent == null && item.Movable)
            {
                count++;
            }
        }

        return count;
    }

    // Goods of its own make the dev setup gives a crafter that has none.
    private const int DevStockCount = 6;

    /// <summary>
    /// Dev: a crafter bot's shop, now. A small brick house on the first spot near its home that the
    /// normal placement rules allow, if it has no house; a few goods of its own make, if it has
    /// none; then it is moved into its house and tends at once. Returns what was done.
    /// </summary>
    internal static string DevSetUp(BotBrain brain, PlayerMobile bot)
    {
        var name = brain.Profile.Name;

        if (!BotCrafting.IsCrafter(brain.Profile))
        {
            return $"{name} is not a crafter.";
        }

        if (!MarketConfig.BotShops)
        {
            return "shardfolk.market.botShops is off.";
        }

        if (bot.Deleted || !bot.Alive || bot.Map == null || bot.Map == Map.Internal || bot.Backpack == null)
        {
            return $"{name} is not alive in the world.";
        }

        var house = AnyHouseOf(bot);
        var placed = false;

        if (house == null)
        {
            var near = bot.Map.Name == brain.Profile.HomeMap ? brain.Home : bot.Location;
            house = DevPlaceHouse(bot, near);

            if (house == null)
            {
                return $"No house spot found within {ShopPlotSearch.Range} tiles of {near} on {bot.Map} for {name}.";
            }

            placed = true;
            brain.Profile.Remember("Got a house.");
        }

        var stocked = DevStock(brain, bot);

        // A new shop needs NewShopBankGold in the bank; a fresh bot rarely has it.
        var topUp = Math.Max(0, NewShopBankGold - Banker.GetBalance(bot));

        if (topUp > 0 && !Banker.Deposit(bot, topUp))
        {
            topUp = 0;
        }

        var tended = DevTendNow(brain, bot, house);

        return $"{name}: {(placed ? "placed a house" : "has a house")} at {house.Location} on {house.Map}" +
               $"{(stocked > 0 ? $", made {stocked} goods to sell" : "")}{(topUp > 0 ? $", {topUp} gp put in its bank for wages" : "")}; tend: {tended}";
    }

    /// <summary>Dev: moves the bot into its house and tends its shop now. Returns the tend report or why not.</summary>
    internal static string DevTendNow(BotBrain brain, PlayerMobile bot, BaseHouse house = null)
    {
        house ??= AnyHouseOf(bot);

        if (house == null)
        {
            return $"{brain.Profile.Name} has no house.";
        }

        if (!TryFindSpot(house, out var spot))
        {
            return "no free spot inside its house to stand on.";
        }

        bot.MoveToWorld(spot, house.Map);

        return Tend(brain, bot) ??
               "could not tend (in a trade, botShops off, or for a new shop: no goods of its own, less than 180 gp in its bank, shopsPerFacet reached, or no room for a vendor).";
    }

    private static BaseHouse AnyHouseOf(PlayerMobile bot)
    {
        foreach (var house in BaseHouse.GetHouses(bot))
        {
            if (house is { Deleted: false } && house.IsOwner(bot))
            {
                return house;
            }
        }

        return null;
    }

    // The first plot near that the placement rules allow, free of charge.
    private static BaseHouse DevPlaceHouse(PlayerMobile bot, Point3D near)
    {
        var search = new ShopPlotSearch(bot.Map, near);
        BotRoads.PieceOf(bot.Map, near); // Known from here on, so the search never waits for it (HomeReady).

        while (!search.Done)
        {
            if (search.Next(bot, int.MaxValue, out var site) && BotEconomy.TryBuyAndPlaceHouse(bot, ShopHouse.Small.NewDeed(bot.Serial.Value), site, 0))
            {
                return AnyHouseOf(bot);
            }
        }

        return null;
    }

    // A crafter with nothing of its own make to sell gets a few of the traded things its craft makes.
    private static int DevStock(BotBrain brain, PlayerMobile bot)
    {
        if (MarketGoods.AllOwnGoods(brain, bot).Count > 0)
        {
            return 0;
        }

        var made = 0;

        foreach (var entry in BotCrafting.Catalogue(BotCrafting.SpecOf(brain.Profile)))
        {
            if (made >= DevStockCount)
            {
                break;
            }

            if (!MarketPrices.IsTraded(entry.Type) || MarketGoods.Stacks(entry.Type))
            {
                continue;
            }

            Item item;

            try
            {
                item = entry.Type.CreateInstance<Item>();
            }
            catch (Exception)
            {
                continue;
            }

            if (item == null)
            {
                continue;
            }

            item.PlayerConstructed = true;
            bot.Backpack.DropItem(item);

            if (!TryAsk(brain, item, out _) || !MarketGoods.IsOwnGoods(brain, bot, item))
            {
                item.Delete();
                continue;
            }

            made++;
        }

        return made;
    }

    /// <summary>The bot shops on <paramref name="map"/> with a vendor in them: the owner bot and its vendor. Game loop.</summary>
    internal static IEnumerable<(Mobile Owner, PlayerVendor Vendor)> OpenShops(Map map)
    {
        foreach (var (botSerial, vendorSerial) in _shops)
        {
            if (World.FindMobile((Serial)botSerial) is { Deleted: false } bot &&
                World.FindMobile((Serial)vendorSerial) is PlayerVendor { Deleted: false } vendor && vendor.Map == map)
            {
                yield return (bot, vendor);
            }
        }
    }

    /// <summary>One line per bot shop: where, what it holds, and the bot's bank.</summary>
    internal static List<string> Describe()
    {
        var lines = new List<string>();

        foreach (var (botSerial, vendorSerial) in _shops)
        {
            var bot = World.FindMobile((Serial)botSerial);

            if (World.FindMobile((Serial)vendorSerial) is not PlayerVendor { Deleted: false } vendor)
            {
                lines.Add($"{bot?.Name ?? $"bot {botSerial}"}: vendor gone");
                continue;
            }

            var listings = CountListings(vendor);
            var house = vendor.House ?? BaseHouse.FindHouseAt(vendor);
            var trade = bot != null && BotManager.GetBrain(bot) is { } brain ? $" ({BotCrafting.ShortJobLabel(brain.Profile)})" : "";

            lines.Add(
                $"{bot?.Name ?? $"bot {botSerial}"}{trade}: sign \"{house?.Sign?.Name ?? "none"}\", vendor \"{vendor.ShopName}\", in a {(house != null ? ShopHouse.NameOf(house) : "house")} " +
                $"at {vendor.Location} on {vendor.Map}, {listings} listed, " +
                $"vendor holds {vendor.HoldGold} gp, charges {Charge(vendor)} gp a day; bot's bank {(bot != null ? Banker.GetBalance(bot) : 0)} gp"
            );
        }

        return lines;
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

        // The vendor's serial may have been reused since it was noted.
        if (World.FindMobile((Serial)vendorSerial) is PlayerVendor { Deleted: false } vendor && vendor.Owner?.Serial.Value == bot)
        {
            vendor.Delete();
        }
    }

    internal static Dictionary<uint, uint> CopyShops() => new(_shops);

    /// <summary>
    /// Start-up. With <paramref name="savedAt"/>, a shop is dropped when its bot is gone or the vendor's
    /// serial now belongs to something that is not this bot's vendor. Without it (a file from before
    /// 2.11.0) every record is kept.
    /// </summary>
    internal static void LoadShops(Dictionary<uint, uint> shops, DateTime? savedAt = null)
    {
        _shops.Clear();

        if (shops != null)
        {
            foreach (var (bot, vendor) in shops)
            {
                if (savedAt == null || StillOwns(bot, vendor))
                {
                    _shops[bot] = vendor;
                }
            }
        }
    }

    // A vendor that is gone (it quit) still counts: the bot's next visit deals with that.
    private static bool StillOwns(uint bot, uint vendorSerial) =>
        World.FindMobile((Serial)bot) != null && World.FindMobile((Serial)vendorSerial) switch
        {
            null                => true,
            PlayerVendor vendor => vendor.Owner?.Serial.Value == bot,
            _                   => false
        };

    internal static void ClearForTests()
    {
        _shops.Clear();
        _listed.Clear();
        _nextTend.Clear();
        _soldToBots.Clear();
    }
}
