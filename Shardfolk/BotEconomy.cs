// =====================================================================================
//  Shardfolk / BotEconomy.cs
//
//  The "do real player things" actions: buy from player vendors, buy from NPC vendors,
//  and place a house. Each one is a plain static method that takes the bot's body, so
//  you can call them from the brain, from a command, or from your own code.
//
//  IMPORTANT: bots are real PlayerMobiles with no network connection (NetState == null).
//  ModernUO's own code mostly copes with that (SendMessage etc. just do nothing), but
//  any code that *opens a gump* for the player will not work for a bot - so instead of
//  driving the gumps we call the same underlying methods the gumps call.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Items;
using Server.Logging;
using Server.Mobiles;
using Server.Multis;
using Server.Multis.Deeds;

namespace Server.Shardfolk;

public static class BotEconomy
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotEconomy));

    // ---- 1. PLAYER VENDORS ------------------------------------------------------------
    //
    // The normal flow is: player double-clicks an item -> PlayerVendor.TryToBuy ->
    // PlayerVendorBuyGump -> OnResponse does the actual work. The gump can't be used by a
    // bot, so this method repeats the gump's checks and payment steps.
    //
    // MAINTENANCE NOTE: this duplicates logic from Gumps/PlayerVendorGumps.cs
    // (PlayerVendorBuyGump.OnResponse). If you update ModernUO and that code changes,
    // compare the two.
    //
    // Returns true if something was bought. What it decided (bought, or why nothing) goes to
    // [BotWatch and, with shardfolk.vendorLog on, to the log.
    public static bool TryBuyFromPlayerVendor(PlayerMobile bot, PlayerVendor vendor, BotProfile profile)
    {
        if (vendor?.Backpack == null || bot.Backpack == null || vendor.Deleted)
        {
            return false;
        }

        // Same gate the gump uses: range, line of sight/visibility, bans, alive.
        if (vendor.IsOwner(bot))
        {
            return false;
        }

        if (!vendor.CanInteractWith(bot, false))
        {
            NoteShopping(bot, vendor, $"out of reach ({Distance(bot.Location, vendor.Location)} tiles, or no line of sight)");
            return false;
        }

        var now = Core.TickCount;
        var budget = profile.SpendLeftThisHour(now, SpendPerHour(bot));

        // Snapshot first so we never modify the vendor's pack while enumerating it.
        var candidates = new List<VendorItem>();
        List<string> passed = null;
        int listings = 0, unwanted = 0;

        foreach (var item in vendor.Backpack.Items)
        {
            var vi = vendor.GetVendorItem(item);

            if (vi == null || !vi.IsForSale || !vi.Valid)
            {
                continue;
            }

            listings++;
            var why = WhyNotListing(profile, vi, budget);

            if (why == null)
            {
                candidates.Add(vi);
            }
            else if (why == NotWanted)
            {
                unwanted++;
            }
            else
            {
                (passed ??= []).Add($"{vi.Item.Amount} {vi.Item.GetType().Name} at {vi.Price} gp: {why}");
            }
        }

        if (candidates.Count == 0)
        {
            NoteShopping(
                bot, vendor,
                $"nothing to buy: {listings} listing(s), {unwanted} not wanted{(passed != null ? $"; {string.Join("; ", passed)}" : "")}"
            );
            return false;
        }

        // Pick one at random. Replace with scoring (cheapest, best quality, ...) if you like.
        var chosen = candidates[Utility.Random(candidates.Count)];
        var price = chosen.Price;

        var gold = (long)PackGold(bot) + Banker.GetBalance(bot);
        var keeps = Keeps(bot, profile.GoldReserve / 4);

        if (gold < price || gold - price < keeps)
        {
            // Can't afford it, or it would leave the bot broke.
            NoteShopping(bot, vendor, $"can't afford {chosen.Item.GetType().Name} at {price} gp (has {gold} gp, keeps {keeps} gp)");
            return false;
        }

        if (!bot.Backpack.CheckHold(bot, chosen.Item, false, true))
        {
            NoteShopping(bot, vendor, $"pack too full for {chosen.Item.GetType().Name}");
            return false;
        }

        if (!TakeListing(bot, vendor, chosen, price))
        {
            return false;
        }

        profile.RecordSpend(now, price);
        profile.Remember($"Bought {chosen.Item.GetType().Name} for {price}gp from {vendor.Name}'s shop.");
        return true;
    }

    // The payment and the hand-over; the caller has checked everything else.
    private static bool TakeListing(PlayerMobile bot, PlayerVendor vendor, VendorItem chosen, int price)
    {
        // Pay before taking the item, so a failed payment leaves it on the vendor.
        if (!TryPay(bot, price))
        {
            NoteShopping(bot, vendor, $"could not pay {price} gp");
            return false;
        }

        if (!bot.PlaceInBackpack(chosen.Item))
        {
            Refund(bot, price);
            NoteShopping(bot, vendor, $"could not take {chosen.Item.GetType().Name}");
            return false;
        }

        vendor.HoldGold += price; // The vendor holds the owner's takings.
        BotStats.Add(BotStat.GoldPlayerVendors, price);
        NoteShopping(bot, vendor, $"bought {chosen.Item.Amount} {chosen.Item.GetType().Name} for {price} gp");
        BotEvents.RaiseVendorBought(BotManager.GetBrain(bot), vendor, vendor.Owner, BotPrompt.Words(chosen.Item.GetType().Name), chosen.Item.Amount, price);
        BotEvents.RaiseItemBought(BotManager.GetBrain(bot), vendor, vendor.Owner, chosen.Item, price);
        return true;
    }

    /// <summary>
    /// For an add-on with a use of its own for one listing (a piece of armour the bot lacks): what it asks now, or 0 if
    /// it is not for sale, listed less than a minute ago, or not an ordinary item.
    /// </summary>
    public static int ListingPrice(PlayerVendor vendor, Item item) =>
        vendor?.GetVendorItem(item) is { IsForSale: true, Valid: true, Price: > 0 } vi && vi.Created + TimeSpan.FromMinutes(1.0) <= Core.Now &&
        item is { Movable: true, LootType: LootType.Regular }
            ? vi.Price
            : 0;

    /// <summary>
    /// Buys exactly <paramref name="item"/> from another bot's shop at the asking price, never above
    /// <paramref name="most"/>, and only if the bot has <paramref name="reserve"/> left. This one purchase is not bound
    /// by <see cref="PlayerVendorPriceCap"/>, the want list or the hourly spending; a player's own vendor is refused.
    /// The shop fee applies as for any sale. Returns what it paid, or 0.
    /// </summary>
    public static int BuyListing(PlayerMobile bot, PlayerVendor vendor, Item item, int most, int reserve)
    {
        if (vendor?.Backpack == null || vendor.Deleted || bot.Backpack == null || vendor.IsOwner(bot) ||
            vendor.Owner == null || BotManager.ProfileOf(vendor.Owner.Serial.Value) == null || !vendor.CanInteractWith(bot, false))
        {
            return 0;
        }

        var price = ListingPrice(vendor, item);

        return price > 0 && price <= most && (long)PackGold(bot) + Banker.GetBalance(bot) - price >= reserve &&
               bot.Backpack.CheckHold(bot, item, false, true) && TakeListing(bot, vendor, vendor.GetVendorItem(item), price)
            ? price
            : 0;
    }

    private const string NotWanted = "not on its want list";

    /// <summary>
    /// Why the bot passes over this listing, or null if it would buy it: listed under a minute
    /// ago, not on its want list, over its own price limit, over this hour's spending left, or
    /// over <see cref="FairPriceCap(Item)"/> (the cap is named).
    /// </summary>
    public static string WhyNotListing(BotProfile profile, VendorItem vi, int budgetLeft)
    {
        // The server blocks buying items listed less than a minute ago. Match that.
        if (vi.Created + TimeSpan.FromMinutes(1.0) > Core.Now)
        {
            return "listed less than a minute ago";
        }

        var item = vi.Item;
        var price = vi.Price;

        if (item == null || !WantsItem(profile, item))
        {
            return NotWanted;
        }

        if (price <= 0)
        {
            return "no price";
        }

        if (price > profile.MaxPricePerItem)
        {
            return $"over its own limit of {profile.MaxPricePerItem} gp";
        }

        if (price > budgetLeft)
        {
            return $"over its spending left this hour ({budgetLeft} gp)";
        }

        var cap = FairPriceCap(item);
        return price > cap ? $"over the most it pays for it ({cap} gp)" : null;
    }

    private static void NoteShopping(PlayerMobile bot, PlayerVendor vendor, string outcome)
    {
        BotManager.GetBrain(bot)?.Watch?.Add($"shop {vendor.Name}: {outcome}");

        if (BotConfig.VendorLog)
        {
            logger.Information("Shardfolk vendor: {Bot} at {Vendor}'s shop ({Owner}): {Outcome}", bot.Name, vendor.Name, vendor.Owner?.Name, outcome);
        }
    }

    /// <summary>
    /// Would this bot buy <paramref name="item"/> at <paramref name="price"/>? It must be on the
    /// want list, within the bot's own price limit and this hour's spending
    /// (<paramref name="budgetLeft"/>), and not dearer than <see cref="FairPriceCap(Item)"/>.
    /// </summary>
    public static bool IsGoodBuy(BotProfile profile, Item item, int price, int budgetLeft) =>
        item != null && price > 0 && price <= profile.MaxPricePerItem && price <= budgetLeft &&
        price <= FairPriceCap(item) && WantsItem(profile, item);

    /// <summary>
    /// Set by an add-on to lower what bots pay at player vendors: the most to pay for this
    /// listing, or null for no opinion. It can only lower <see cref="FairPriceCap(Item)"/>,
    /// never raise it above the NPC shop price.
    /// </summary>
    /// <summary>This bot's vendorSpendPerHour, tuned by add-ons (IBotAddon.Tune); 0 (no limit) stays 0.</summary>
    internal static int SpendPerHour(PlayerMobile bot)
    {
        var perHour = BotConfig.VendorSpendPerHour;

        if (perHour <= 0)
        {
            return perHour;
        }

        var tuned = BotAddons.Tune(BotManager.GetBrain(bot), BotKnob.VendorSpendPerHour, perHour);
        return (int)Math.Clamp(Math.Round(tuned), 1, int.MaxValue);
    }

    public static Func<Item, long?> PlayerVendorPriceCap { get; set; }

    /// <summary>The most a bot pays for this listing, using the shardfolk.vendor* settings
    /// and <see cref="PlayerVendorPriceCap"/>.</summary>
    public static long FairPriceCap(Item item)
    {
        var cap = FairPriceCap(item, BotConfig.VendorPriceMultiplier, BotConfig.VendorFlatPriceCap);

        if (PlayerVendorPriceCap?.Invoke(item) is { } addonCap)
        {
            cap = Math.Min(cap, Math.Max(0, addonCap));
        }

        return cap;
    }

    /// <summary>
    /// For an item an NPC shop sells: <paramref name="multiplier"/> times the NPC shop price of
    /// the whole listing (unit price times amount), and never more than that NPC price less 1 gp,
    /// so buying from an NPC to sell to a bot never pays. <paramref name="flatCap"/> for an item
    /// no NPC shop sells.
    /// </summary>
    public static long FairPriceCap(Item item, double multiplier, int flatCap)
    {
        if (!BotPrices.TryGetNpcPrice(item.GetType(), out var unitPrice))
        {
            return flatCap;
        }

        var npcPrice = unitPrice * (double)Math.Max(1, item.Amount);
        var cap = Math.Min(npcPrice * Math.Max(0.0, multiplier), npcPrice - 1);
        return cap <= 0 ? 0 : cap >= long.MaxValue ? long.MaxValue : (long)cap;
    }

    /// <summary>Does this bot want this item? Each want-list entry must match whole words of the
    /// item's type name (see <see cref="MatchesWholeWords"/>).</summary>
    public static bool WantsItem(BotProfile profile, Item item)
    {
        if (profile.WantList == null || profile.WantList.Count == 0)
        {
            return false; // No wants = window shopper only.
        }

        var typeName = item.GetType().Name;

        foreach (var want in profile.WantList)
        {
            if (MatchesWholeWords(typeName, want))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True if <paramref name="want"/> appears in <paramref name="typeName"/> as one or more whole
    /// words, ignoring case. Words are split the way type names are written: "WideBrimHat" is
    /// Wide + Brim + Hat, "GMRobe" is GM + Robe. So "Hat" matches WideBrimHat but not Hatchet,
    /// and "PlateChest" matches PlateChest.
    /// </summary>
    public static bool MatchesWholeWords(string typeName, string want)
    {
        if (string.IsNullOrEmpty(typeName) || string.IsNullOrWhiteSpace(want))
        {
            return false;
        }

        var wanted = want.AsSpan().Trim();
        var name = typeName.AsSpan();
        var from = 0;

        while (from <= name.Length - wanted.Length)
        {
            var at = name[from..].IndexOf(wanted, StringComparison.OrdinalIgnoreCase);

            if (at < 0)
            {
                return false;
            }

            at += from;

            if (IsWordStart(name, at) && IsWordStart(name, at + wanted.Length))
            {
                return true;
            }

            from = at + 1;
        }

        return false;
    }

    /// <summary>Does a new word begin at <paramref name="i"/>? The start and end of the name count.</summary>
    private static bool IsWordStart(ReadOnlySpan<char> name, int i)
    {
        if (i <= 0 || i >= name.Length)
        {
            return true;
        }

        var prev = name[i - 1];
        var cur = name[i];

        if (prev == '_' || cur == '_' || char.IsDigit(prev) != char.IsDigit(cur))
        {
            return true;
        }

        if (!char.IsUpper(cur))
        {
            return false;
        }

        // "brimHat": a capital after a small letter. In a run of capitals ("GMRobe"), the last
        // capital starts the next word when a small letter follows it.
        return char.IsLower(prev) || i + 1 < name.Length && char.IsLower(name[i + 1]);
    }

    // ---- PAYING -----------------------------------------------------------------------
    //
    // Pack gold first, then the bank - the order the player-vendor gump uses. Banker.Withdraw
    // takes gold from the bank (account gold, bank-box gold, then cheques) and puts nothing in
    // the pack, so only the pack's share is taken from the pack.

    /// <summary>Takes <paramref name="amount"/> from the bot's pack and bank. All or nothing:
    /// false leaves the bot's gold as it was.</summary>
    public static bool TryPay(PlayerMobile bot, int amount)
    {
        if (amount <= 0)
        {
            return true;
        }

        var pack = bot.Backpack;

        if (pack == null)
        {
            return false;
        }

        var fromPack = Math.Min(pack.GetAmount(typeof(Gold)), amount);
        var fromBank = amount - fromPack;

        // The bank part first: Withdraw is all or nothing, so a refusal has taken nothing.
        if (fromBank > 0 && !Banker.Withdraw(bot, fromBank))
        {
            return false;
        }

        if (fromPack > 0 && !pack.ConsumeTotal(typeof(Gold), fromPack))
        {
            Refund(bot, fromBank);
            return false;
        }

        return true;
    }

    /// <summary>At a banker: moves <paramref name="amount"/> gold, or what there is, from the bank to the pack.</summary>
    internal static void WithdrawAt(PlayerMobile bot, Banker banker, int amount)
    {
        amount = Math.Min(amount, Banker.GetBalance(bot));

        if (amount > 0 && bot.Backpack != null && banker is { Deleted: false } && banker.Map == bot.Map &&
            bot.InRange(banker.Location, BankerRange) && Banker.Withdraw(bot, amount))
        {
            GiveGold(bot, amount);
        }
    }

    /// <summary>Gives back gold taken by <see cref="TryPay"/>: to the bank, else the pack.</summary>
    public static void Refund(PlayerMobile bot, int amount)
    {
        if (amount > 0 && !Banker.Deposit(bot, amount))
        {
            GiveGold(bot, amount);
        }
    }

    /// <summary>A builder buys a house deed for <paramref name="cost"/>. Returns true if it did.</summary>
    public static bool TryBuyHouseDeed(PlayerMobile bot, int cost)
    {
        if (bot.Backpack == null || (long)PackGold(bot) + Banker.GetBalance(bot) < cost || !TryPay(bot, cost))
        {
            return false;
        }

        BotStats.Add(BotStat.GoldDeeds, cost);

        // Whatever the pack weighs: a deed put in the bank instead would not be found, and the bot
        // would buy another.
        bot.Backpack.DropItem(NewSmallHouseDeed(bot.Serial.Value));
        return true;
    }

    /// <summary>How many kinds of house <see cref="NewSmallHouseDeed"/> picks from.</summary>
    internal const int SmallHouseKinds = 8;

    /// <summary>
    /// A new deed for the bot's kind of small (7x7) house: always the same for a serial, so the plot it
    /// looks for and the house it then places match.
    /// </summary>
    internal static HouseDeed NewSmallHouseDeed(uint serial) =>
        SmallHouseDeed((int)(BotOutfitBuilder.Roll(BotOutfitBuilder.SeedOf(serial), HouseKindSalt) % SmallHouseKinds));

    // Its own roll, not one an outfit choice uses.
    private const int HouseKindSalt = 90;

    internal static HouseDeed SmallHouseDeed(int kind) =>
        kind switch
        {
            0 => new StonePlasterHouseDeed(),
            1 => new FieldStoneHouseDeed(),
            2 => new SmallBrickHouseDeed(),
            3 => new WoodHouseDeed(),
            4 => new WoodPlasterHouseDeed(),
            5 => new ThatchedRoofCottageDeed(),
            6 => new StoneWorkshopDeed(),
            _ => new MarbleWorkshopDeed()
        };

    // ---- 2. NPC VENDORS ---------------------------------------------------------------
    //
    // WHY NOT JUST CALL vendor.OnSellItems / OnBuyItems?
    // Those methods also open bulk-order gumps and create Bulk Order Deeds for the seller.
    // A bot has no client to answer the gump, so every sale could leave an orphaned BOD item
    // in the world. So these methods do the same price lookups and payments through the
    // vendor's public data (GetSellInfo / GetBuyInfo) and skip the BOD and buyback parts.
    //
    // MAINTENANCE NOTE: this mirrors BaseVendor.OnSellItems / OnBuyItems, and VendorBuy's hourly
    // restock (RestockIfDue). If you update ModernUO and vendor behaviour changes, compare them.

    /// <summary>
    /// A vendor refills its stock only when a player opens its buy list an hour or more after the
    /// last refill (BaseVendor.VendorBuy); a bot opens no list, so it makes the same check wherever
    /// it looks at or buys from that stock. Without it a shop bots emptied stays empty until a
    /// player shops there or the server restarts.
    /// </summary>
    internal static void RestockIfDue(BaseVendor vendor)
    {
        if (Core.Now - vendor.LastRestock > vendor.RestockDelay)
        {
            vendor.Restock();
        }
    }

    /// <summary>Tile distance (the bigger of the X and Y gaps), the way UO measures range.</summary>
    public static int Distance(Point3D a, Point3D b) => Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    public static int PackGold(PlayerMobile bot) => bot.Backpack?.GetAmount(typeof(Gold)) ?? 0;

    /// <summary>
    /// The gold a bot keeps back when buying something it can do without: <paramref name="reserve"/>, or
    /// what an add-on has it saving for (<see cref="BotAddons.SavingFor"/>) if that is more.
    /// </summary>
    internal static int Keeps(PlayerMobile bot, int reserve) => Math.Max(reserve, BotAddons.SavingFor(BotManager.GetBrain(bot)));

    /// <summary>Applies BotConfig.GoldPayoutPercent. Use for every gold payout to a bot.</summary>
    public static int Scale(int gold) => (int)(gold * (long)BotConfig.GoldPayoutPercent / 100);

    /// <summary>
    /// Puts gold in the bot's pack; what the pack refuses is deposited in its bank instead
    /// (Mobile.AddToBackpack would drop it on the ground). Gold the bank refuses too is lost
    /// and counted.
    /// </summary>
    public static void GiveGold(PlayerMobile bot, int amount)
    {
        while (amount > 0)
        {
            var stack = Math.Min(amount, 60000);
            amount -= stack;

            var gold = new Gold(stack);

            if (bot.Backpack?.TryDropItem(bot, gold, false) == true)
            {
                continue;
            }

            gold.Delete();
            PackRefused(bot, "Gold", stack, Banker.Deposit(bot, stack));
        }
    }

    /// <summary>
    /// Puts <paramref name="item"/> in the bot's pack. Mobile.AddToBackpack drops what the pack
    /// refuses on the ground; here it goes to the bot's bank box instead, and if that is full
    /// too it is deleted. Both are counted in [BotStats: with the pack-full check
    /// (BotJobs.PackFull) they should be rare. Returns false if the item was deleted.
    /// </summary>
    public static bool GiveItem(PlayerMobile bot, Item item)
    {
        if (bot.Backpack?.TryDropItem(bot, item, false) == true)
        {
            return true;
        }

        var name = item.GetType().Name;
        var amount = item.Amount;

        if (bot.BankBox?.TryDropItem(bot, item, false) == true)
        {
            PackRefused(bot, name, amount, true);
            return true;
        }

        item.Delete();
        PackRefused(bot, name, amount, false);
        return false;
    }

    // Rare by design (docs/jobs.md, "Full packs"): name the bot and the item, so a [BotStats count
    // can be traced to its cause.
    private static void PackRefused(PlayerMobile bot, string item, int amount, bool banked)
    {
        BotStats.Add(banked ? BotStat.ItemsBankedFromAfar : BotStat.ItemsDeleted);

        var pack = bot.Backpack;
        logger.Information(
            "Shardfolk: {Name}: pack refused {Amount} {Item} (pack {Items}/{MaxItems} items, {Weight}/{MaxWeight} stones); {Result}",
            bot.Name, amount, item, pack?.TotalItems ?? 0, pack?.MaxItems ?? 0, pack?.TotalWeight ?? 0, pack?.MaxWeight ?? 0,
            banked ? "banked from afar" : "bank full too, deleted"
        );

        var watch = BotManager.GetBrain(bot)?.Watch;

        if (watch != null)
        {
            var result = banked ? "banked from afar" : "bank full too, deleted";
            watch.Add($"pack refused {amount} {item}: {result}");
        }
    }

    // Banker.HandlesOnSpeech: "bank" works within 12 tiles of a banker.
    private const int BankerRange = 12;

    /// <summary>
    /// At a banker: moves every pack item matching <paramref name="filter"/> into the bank box,
    /// until the box is full. Returns how many items (stacks) were moved.
    /// </summary>
    public static int DepositGoods(PlayerMobile bot, Banker banker, Func<Item, bool> filter)
    {
        var pack = bot.Backpack;
        var bank = bot.BankBox;

        // A player opens the bank within the banker's speech range; so does a bot.
        if (pack == null || bank == null || banker == null || banker.Deleted || banker.Map != bot.Map ||
            !bot.InRange(banker.Location, BankerRange))
        {
            return 0;
        }

        var items = new List<Item>(pack.Items); // Snapshot: the pack changes as items move.
        var moved = 0;

        foreach (var item in items)
        {
            if (item.Deleted || !item.Movable || !filter(item) || item is Container c && !EmptyCrafted(bot, c))
            {
                continue;
            }

            if (!bank.TryDropItem(bot, item, false))
            {
                break; // Bank full.
            }

            moved++;
        }

        BotStats.Add(BotStat.ItemsDepositedAtBank, moved);
        return moved;
    }

    /// <summary>Would this vendor buy at least one pack item that matches <paramref name="filter"/>?</summary>
    private static bool WouldBuyAny(BaseVendor vendor, PlayerMobile bot, Func<Item, bool> filter)
    {
        var sellInfo = vendor.GetSellInfo();

        foreach (var item in bot.Backpack.Items)
        {
            if (!filter(item))
            {
                continue;
            }

            foreach (var ssi in sellInfo)
            {
                if (ssi.IsSellable(item))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Nearest NPC vendor (within range of <paramref name="near"/>) that would buy something the bot carries.</summary>
    /// <summary>Stops bots piling into one shop: when choosing a forge, vendor, banker, mine or
    /// hangout, every bot already within 6 tiles of it counts as this many extra tiles of
    /// distance, so the next bot picks a quieter one. 0 = always the nearest.</summary>
    public const int CrowdPenaltyTiles = 15;

    /// <summary>A mine/spot with this many bots or more is skipped when there are alternatives.</summary>
    public const int CrowdedAt = 5;

    /// <summary>How many bots are within <paramref name="radius"/> tiles of p.</summary>
    public static int CrowdAt(Map map, Point3D p, int radius = 6)
    {
        var n = 0;
        foreach (var m in map.GetMobilesInRange<PlayerMobile>(p, radius))
        {
            if (BotManager.IsBot(m))
            {
                n++;
            }
        }

        return n;
    }

    /// <summary>Distance, plus a penalty for every bot already there (CrowdPenaltyTiles).</summary>
    public static int CrowdedDistance(Map map, Point3D from, Point3D to) =>
        Distance(from, to) + (CrowdPenaltyTiles > 0 ? CrowdAt(map, to) * CrowdPenaltyTiles : 0);

    public static BaseVendor FindVendorBuying(PlayerMobile bot, Point3D near, int range, Func<Item, bool> filter, Predicate<Mobile> exclude = null)
    {
        if (bot.Map == null || bot.Map == Map.Internal || bot.Backpack == null)
        {
            return null;
        }

        BaseVendor best = null;
        var bestDist = int.MaxValue;
        var from = BotDungeons.MeasureFrom(bot);

        foreach (var v in bot.Map.GetMobilesInRange<BaseVendor>(near, range))
        {
            if (v.Deleted || exclude?.Invoke(v) == true || !v.IsActiveBuyer || !v.CheckVendorAccess(bot) || !WouldBuyAny(v, bot, filter))
            {
                continue;
            }

            var d = CrowdedDistance(bot.Map, from, v.Location);

            if (d < bestDist)
            {
                best = v;
                bestDist = d;
            }
        }

        return best;
    }

    /// <summary>Nearest NPC vendor that currently has <paramref name="type"/> in stock.</summary>
    public static BaseVendor FindVendorSelling(PlayerMobile bot, Point3D near, int range, Type type, Predicate<Mobile> exclude = null)
    {
        if (bot.Map == null || bot.Map == Map.Internal)
        {
            return null;
        }

        BaseVendor best = null;
        var bestDist = int.MaxValue;
        var from = BotDungeons.MeasureFrom(bot);

        foreach (var v in bot.Map.GetMobilesInRange<BaseVendor>(near, range))
        {
            if (v.Deleted || exclude?.Invoke(v) == true || !v.IsActiveSeller || !v.CheckVendorAccess(bot))
            {
                continue;
            }

            RestockIfDue(v);

            foreach (var bii in v.GetBuyInfo())
            {
                if (bii is GenericBuyInfo g && g.Type == type && g.Amount > 0)
                {
                    var d = CrowdedDistance(bot.Map, from, v.Location);

                    if (d < bestDist)
                    {
                        best = v;
                        bestDist = d;
                    }

                    break;
                }
            }
        }

        return best;
    }

    /// <summary>
    /// The first of <paramref name="types"/> (in order) that some vendor within range sells, and
    /// the nearest vendor selling it, from one pass over the vendors: for a long search where
    /// one <see cref="FindVendorSelling"/> per type would scan the area again and again.
    /// Returns the index into <paramref name="types"/>, or -1.
    /// </summary>
    public static int FindVendorSellingFirst(
        PlayerMobile bot, Point3D near, int range, IReadOnlyList<Type> types, out BaseVendor vendor, Predicate<Mobile> exclude = null
    )
    {
        vendor = null;

        if (bot.Map == null || bot.Map == Map.Internal || types.Count == 0)
        {
            return -1;
        }

        var bestIndex = int.MaxValue;
        var bestDist = int.MaxValue;
        var from = BotDungeons.MeasureFrom(bot);

        foreach (var v in bot.Map.GetMobilesInRange<BaseVendor>(near, range))
        {
            if (v.Deleted || exclude?.Invoke(v) == true || !v.IsActiveSeller || !v.CheckVendorAccess(bot))
            {
                continue;
            }

            RestockIfDue(v);

            foreach (var bii in v.GetBuyInfo())
            {
                if (bii is not GenericBuyInfo { Amount: > 0 } g)
                {
                    continue;
                }

                var index = -1;

                for (var i = 0; i < types.Count && i <= bestIndex; i++)
                {
                    if (types[i] == g.Type)
                    {
                        index = i;
                        break;
                    }
                }

                if (index < 0)
                {
                    continue;
                }

                var d = CrowdedDistance(bot.Map, from, v.Location);

                if (index < bestIndex || d < bestDist)
                {
                    vendor = v;
                    bestIndex = index;
                    bestDist = d;
                }
            }
        }

        return vendor == null ? -1 : bestIndex;
    }

    public static Banker FindBanker(Map map, Point3D near, int range, Predicate<Mobile> exclude = null)
    {
        if (map == null || map == Map.Internal)
        {
            return null;
        }

        Banker best = null;
        var bestDist = int.MaxValue;

        foreach (var b in map.GetMobilesInRange<Banker>(near, range))
        {
            var d = CrowdedDistance(map, near, b.Location);

            if (!b.Deleted && d < bestDist && exclude?.Invoke(b) != true)
            {
                best = b;
                bestDist = d;
            }
        }

        return best;
    }

    /// <summary>
    /// Empties a crafted container before it is sold or banked, as a player would: NPCs buy only
    /// empty ones. The key a lockable craft puts inside it (LockableContainer.OnCraft) is thrown
    /// away with the box; anything else goes into the pack. False if it is not one the bot made, or
    /// something would not fit; an empty container is true.
    /// </summary>
    internal static bool EmptyCrafted(PlayerMobile bot, Container box)
    {
        if (box.Items.Count == 0)
        {
            return true;
        }

        if (!box.PlayerConstructed || bot.Backpack == null)
        {
            return false;
        }

        var keyValue = box is ILockable lockable ? lockable.KeyValue : 0;

        for (var i = box.Items.Count - 1; i >= 0; i--)
        {
            var inner = box.Items[i];

            if (inner is Key key && keyValue != 0 && key.KeyValue == keyValue)
            {
                key.Delete();
            }
            else if (!bot.Backpack.TryDropItem(bot, inner, false))
            {
                return false;
            }
        }

        return box.Items.Count == 0;
    }

    /// <summary>
    /// Sells every pack item matching <paramref name="filter"/> that this vendor buys.
    /// Returns the gold earned (already added to the bot's pack).
    /// </summary>
    public static int SellToNpcVendor(PlayerMobile bot, BaseVendor vendor, Func<Item, bool> filter)
    {
        if (vendor == null || vendor.Deleted || bot.Backpack == null || !vendor.IsActiveBuyer ||
            !vendor.CheckVendorAccess(bot))
        {
            return 0;
        }

        var sellInfo = vendor.GetSellInfo();
        var buyInfo = vendor.GetBuyInfo();
        var items = new List<Item>(bot.Backpack.Items); // Snapshot: we change the pack as we go
        var total = 0;
        var emptied = false;

        foreach (var item in items)
        {
            if (item.Deleted || !item.Movable || !filter(item))
            {
                continue;
            }

            foreach (var ssi in sellInfo)
            {
                if (!ssi.IsSellable(item))
                {
                    continue;
                }

                if (item is Container c)
                {
                    var had = c.Items.Count != 0;

                    if (!EmptyCrafted(bot, c))
                    {
                        break;
                    }

                    emptied |= had;
                }

                var amount = item.Amount;
                var price = ssi.GetSellPriceFor(item) * amount; // Read BEFORE consuming the item

                // If the vendor resells this kind of item, put it back into the vendor's stock
                // so players (and crafter bots) can buy it. Otherwise it just vanishes.
                var restocked = false;

                if (ssi.IsResellable(item))
                {
                    foreach (var bii in buyInfo)
                    {
                        if (bii.Restock(item, amount))
                        {
                            item.Consume(amount);
                            restocked = true;
                            break;
                        }
                    }
                }

                if (!restocked)
                {
                    item.Delete();
                }

                total += price;
                break;
            }
        }

        total = Scale(total);

        if (total > 0)
        {
            BotStats.Add(BotStat.GoldNpcSales, total);
            GiveGold(bot, total);
            bot.PlaySound(0x37); // Gold dropping
        }

        // What came out of a box is in the pack now, not in the snapshot: one more pass sells it.
        return emptied ? total + SellToNpcVendor(bot, vendor, filter) : total;
    }

    /// <summary>
    /// Buys up to <paramref name="wanted"/> of <paramref name="type"/> (a stackable item such
    /// as IronIngot) from the vendor's stock, keeping at least <paramref name="keepGold"/>
    /// in the pack. Returns how many were bought (0 if out of stock or too poor).
    /// </summary>
    public static int BuyFromNpcVendor(PlayerMobile bot, BaseVendor vendor, Type type, int wanted, int keepGold)
    {
        if (vendor == null || vendor.Deleted || bot.Backpack == null || !vendor.IsActiveSeller ||
            !vendor.CheckVendorAccess(bot))
        {
            return 0;
        }

        RestockIfDue(vendor);

        foreach (var bii in vendor.GetBuyInfo())
        {
            if (bii is not GenericBuyInfo g || g.Type != type || g.Amount <= 0 || g.Price <= 0)
            {
                continue;
            }

            // One that carries only its share pays the rest from the bank.
            var purse = BotAddons.CarriedGold(bot) != null ? (long)PackGold(bot) + Banker.GetBalance(bot) : PackGold(bot);
            var afford = (int)Math.Min(int.MaxValue, (purse - keepGold) / g.Price);
            var count = Math.Min(Math.Min(wanted, g.Amount), afford);

            if (count <= 0)
            {
                return 0;
            }

            if (g.GetEntity() is not Item item)
            {
                return 0;
            }

            if (!TryPay(bot, count * g.Price))
            {
                item.Delete();
                return 0;
            }

            item.Amount = count;
            g.Amount -= count; // Vendor stock goes down; it restocks on its own timer.
            BotStats.Add(BotStat.GoldNpcBuys, (long)count * g.Price);
            GiveItem(bot, item);
            bot.PlaySound(0x37);
            BotEvents.RaiseVendorBought(BotManager.GetBrain(bot), vendor, null, BotPrompt.Words(type.Name), count, count * g.Price);

            return count;
        }

        return 0;
    }

    /// <summary>What this vendor asks for one <paramref name="type"/> it has in stock, or 0 if it has none.</summary>
    public static int NpcPriceAt(BaseVendor vendor, Type type)
    {
        RestockIfDue(vendor);

        foreach (var bii in vendor.GetBuyInfo())
        {
            if (bii is GenericBuyInfo g && g.Type == type && g.Amount > 0 && g.Price > 0)
            {
                return g.Price;
            }
        }

        return 0;
    }

    /// <summary>
    /// Buys one <paramref name="type"/> (a single item, such as a piece of armour) from the
    /// vendor's stock at its price, paid from the pack and then the bank (TryPay), only if the
    /// bot still has at least <paramref name="reserve"/> in pack and bank together afterwards.
    /// Returns the item, in the bot's pack, or null (nothing paid).
    /// </summary>
    public static Item BuyOneFromNpcVendor(PlayerMobile bot, BaseVendor vendor, Type type, int reserve, out int price)
    {
        price = 0;

        if (vendor == null || vendor.Deleted || bot.Backpack == null || !vendor.IsActiveSeller ||
            !vendor.CheckVendorAccess(bot))
        {
            return null;
        }

        RestockIfDue(vendor);

        foreach (var bii in vendor.GetBuyInfo())
        {
            if (bii is not GenericBuyInfo g || g.Type != type || g.Amount <= 0 || g.Price <= 0)
            {
                continue;
            }

            if ((long)PackGold(bot) + Banker.GetBalance(bot) - g.Price < reserve)
            {
                return null;
            }

            if (g.GetEntity() is not Item item)
            {
                return null;
            }

            if (!TryPay(bot, g.Price))
            {
                item.Delete();
                return null;
            }

            g.Amount--; // Vendor stock goes down; it restocks on its own timer.
            price = g.Price;
            BotStats.Add(BotStat.GoldNpcBuys, price);
            bot.Backpack.DropItem(item);
            bot.PlaySound(0x37);
            BotEvents.RaiseVendorBought(BotManager.GetBrain(bot), vendor, null, BotPrompt.Words(item.GetType().Name), 1, price);
            return item;
        }

        return null;
    }

    /// <summary>
    /// Moves gold above <paramref name="keep"/> from the pack into the bank box. A bot with a share of its own to
    /// carry (<see cref="IBotAddon.CarriedGold"/>) keeps that instead, draws what is missing from it, and does
    /// either only beside a banker.
    /// </summary>
    public static void DepositExtraGold(PlayerMobile bot, int keep)
    {
        if (BotAddons.CarriedGold(bot) is { } own)
        {
            if (FindBanker(bot.Map, bot.Location, BankerRange) is not { } banker)
            {
                return;
            }

            keep = own;
            WithdrawAt(bot, banker, keep - PackGold(bot));
        }

        var extra = PackGold(bot) - keep;

        if (extra <= 0 || bot.Backpack == null)
        {
            return;
        }

        if (bot.Backpack.ConsumeTotal(typeof(Gold), extra) && !Banker.Deposit(bot, extra))
        {
            GiveGold(bot, extra); // Bank full: keep the money rather than destroy it
        }
    }

    // ---- DEATH ------------------------------------------------------------------------
    //
    // A dead bot is a ghost for ReviveDelaySeconds, then is carried to the nearest decent
    // healer (or its home spot), resurrected, re-dressed, and charged a gold fee.
    public static void ReviveAtHealer(PlayerMobile bot, BotProfile profile)
    {
        var map = bot.Map == null || bot.Map == Map.Internal ? BotConfig.DefaultFacet : bot.Map;
        var home = new Point3D(profile.HomeX, profile.HomeY, profile.HomeZ);

        BaseHealer best = null;
        var bestDist = int.MaxValue;

        foreach (var h in map.GetMobilesInRange<BaseHealer>(home, 200))
        {
            // Evil healers only resurrect murderers; skip them.
            if (h.Deleted || h is EvilHealer or EvilWanderingHealer)
            {
                continue;
            }

            var d = Distance(home, h.Location);

            if (d < bestDist)
            {
                best = h;
                bestDist = d;
            }
        }

        var target = best != null ? best.Location : home;

        if (!BotPopulator.TryFindSpot(map, target.X, target.Y, target.Z, 3, out var spot, bot) &&
            !BotPopulator.TryFindNearestSpot(map, target, 8, out spot, bot))
        {
            spot = target;
        }

        bot.MoveToWorld(spot, map);
        BotManager.ResurrectAndDress(bot);

        bot.Hits = bot.HitsMax;
        bot.Stam = bot.StamMax;
        bot.Mana = bot.ManaMax;

        var fee = PackGold(bot) * BotConfig.ReviveGoldLossPercent / 100;

        if (fee > 0 && bot.Backpack.ConsumeTotal(typeof(Gold), fee))
        {
            BotStats.Add(BotStat.GoldReviveFees, fee);
        }
    }

    // ---- 3. HOUSES --------------------------------------------------------------------
    //
    // A house is created by a HouseDeed. HouseDeed.OnPlacement(from, point) does ALL the
    // checks the normal "click the deed, then target the ground" flow does (terrain,
    // blocking items, region rules, one-house-per-account) and creates the house.
    // So bots use it exactly like players, and your housing rules apply to them too.
    //
    // The bot needs a deed in its backpack. Give it one with [add SmallBrickHouseDeed
    // (target the bot's pack), or have your manager buy/spawn one as part of a "builder" job.
    //
    // 'site' is the spot the player would have clicked on (the house centre is computed
    // from the deed's offset). Pre-scan good plots yourself and keep them in a list; the
    // BotManager.BuildSites list is where to put them.
    public static bool TryPlaceHouse(PlayerMobile bot, Point3D site) =>
        TryPlaceHouse(bot, bot.Backpack?.FindItemByType<HouseDeed>(), site);

    /// <summary>
    /// Pays <paramref name="cost"/> for <paramref name="deed"/> (a new one, not yet anywhere) and places its
    /// house at <paramref name="site"/>. All or nothing: false leaves the bot its gold and deletes the deed.
    /// </summary>
    public static bool TryBuyAndPlaceHouse(PlayerMobile bot, HouseDeed deed, Point3D site, int cost)
    {
        if (bot.Backpack == null || BaseHouse.HasHouse(bot) || !TryPay(bot, cost))
        {
            deed.Delete();
            return false;
        }

        bot.Backpack.DropItem(deed);

        if (!TryPlaceHouse(bot, deed, site))
        {
            deed.Delete();
            Refund(bot, cost);
            return false;
        }

        BotStats.Add(BotStat.GoldDeeds, cost);
        return true;
    }

    private static bool TryPlaceHouse(PlayerMobile bot, HouseDeed deed, Point3D site)
    {
        // Bots have no account, so HasAccountHouse is always false for them; check the
        // character itself so one bot can't place a house every cycle.
        return deed != null && !BaseHouse.HasHouse(bot) && PlaceNow(bot, deed, site);
    }

    /// <summary>
    /// The one way past a bot's own one-house rule: for a bot that moves house, and takes the old one down in the
    /// same call (or this one, if the move fails). Asks no gold. Returns the new house, or null with the deed deleted.
    /// </summary>
    internal static BaseHouse TryPlaceNextHouse(PlayerMobile bot, HouseDeed deed, Point3D site)
    {
        if (bot.Backpack == null)
        {
            deed.Delete();
            return null;
        }

        var before = BaseHouse.GetHouses(bot);
        bot.Backpack.DropItem(deed);

        if (!PlaceNow(bot, deed, site))
        {
            deed.Delete();
            return null;
        }

        foreach (var house in BaseHouse.GetHouses(bot))
        {
            if (!before.Contains(house))
            {
                return house;
            }
        }

        return null;
    }

    private static bool PlaceNow(PlayerMobile bot, HouseDeed deed, Point3D site)
    {
        // OnPlacement deletes the deed and creates the house on success. It reports
        // failures via messages to 'bot', which a bot never sees - so check the result
        // by looking at whether the deed is gone.
        deed.OnPlacement(bot, site);
        BotHouses.OnPlaced(bot);

        return deed.Deleted;
    }
}
