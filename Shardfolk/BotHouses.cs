// =====================================================================================
//  Shardfolk / BotHouses.cs
//
//  Keeps what bots own from getting lost.
//
//  Houses: from AOS on, ModernUO condemns a house whose owner has no account, and a condemned
//  house cannot be refreshed: a bot's house would fall within days, its vendor's stock dropped
//  on the ground and its moving crate deleted. BaseHouse.RestrictDecay is checked before the
//  account, so it is set when a bot places a house and at every start-up.
//
//  A house already due to fall when the world loads cannot be saved: ModernUO has queued the
//  collapse by then. It runs on the first timer tick, after start-up, so the goods are moved
//  to the bot's bank first.
//
//  Trade boxes: a save taken mid-trade keeps the trade container on the bot, with its goods.
//  No trade survives a restart, so at start-up each one is emptied and removed.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Items;
using Server.Logging;
using Server.Mobiles;
using Server.Multis;

namespace Server.Shardfolk;

public static class BotHouses
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotHouses));

    private const int MaxCheck = 1000000;

    /// <summary>Start-up, before any timer runs: every bot with a profile, dormant and logged-out ones too.</summary>
    internal static (int Protected, int Rescued) AtStartup(IEnumerable<BotProfile> profiles)
    {
        var kept = 0;
        var rescued = 0;
        var named = 0;

        foreach (var profile in profiles)
        {
            if (World.FindMobile((Serial)profile.Serial) is not PlayerMobile { Deleted: false } bot)
            {
                continue;
            }

            EmptyTradeBoxes(bot);

            var houses = BaseHouse.GetHouses(bot);

            if (houses.Count > 1)
            {
                logger.Warning(
                    "Shardfolk: {Bot} owns {Count} houses, the first at {First} and the second at {Second}; all are kept",
                    bot.Name, houses.Count, $"{houses[0].Location} on {houses[0].Map}", $"{houses[1].Location} on {houses[1].Map}"
                );
            }

            foreach (var house in houses)
            {
                if (house.Deleted)
                {
                    continue;
                }

                if (house.DecayLevel == DecayLevel.Collapsed)
                {
                    logger.Warning(
                        "Shardfolk: {Bot}'s house at {Location} on {Map} had decayed and is falling; {Goods}",
                        bot.Name, house.Location, house.Map, RescueGoods(bot, house)
                    );
                    rescued++;
                    continue;
                }

                house.RestrictDecay = true;
                kept++;

                if (BotHouseNames.NameIfUnnamed(house, bot, profile))
                {
                    named++;
                }
            }
        }

        logger.Information("Shardfolk: protected {Houses} bot houses, rescued goods from {Fallen}", kept, rescued);

        if (named > 0)
        {
            logger.Information("Shardfolk: named {Houses} bot houses", named);
        }

        return (kept, rescued);
    }

    /// <summary>The bot placed a house: it will not decay, and its sign gets a name.</summary>
    public static void OnPlaced(PlayerMobile bot)
    {
        foreach (var house in BaseHouse.GetHouses(bot))
        {
            house.RestrictDecay = true;
            BotHouseNames.NameIfUnnamed(house, bot, BotManager.ProfileOf(bot.Serial.Value));
        }
    }

    /// <summary>
    /// Moves the stock and takings of the bot's vendors in <paramref name="house"/>, and what is in
    /// its moving crate, to the bot's bank, past the bank's item limit. Returns what was moved.
    /// </summary>
    internal static string RescueGoods(PlayerMobile bot, BaseHouse house)
    {
        var stock = 0;
        long takings = 0;

        foreach (var vendor in house.PlayerVendors)
        {
            // Another owner's vendor (a rented one) is not the bot's to empty.
            if (vendor.Deleted || vendor.Owner != bot)
            {
                continue;
            }

            if (vendor.HoldGold > 0)
            {
                takings += vendor.HoldGold;
                BankGold(bot, vendor.HoldGold);
                vendor.HoldGold = 0;
            }

            if (vendor.Backpack is not { } pack)
            {
                continue;
            }

            foreach (var item in new List<Item>(pack.Items))
            {
                bot.BankBox.DropItem(item);
                stock++;
            }
        }

        var report = $"{stock} item(s) of vendor stock and {takings} gp takings moved to its bank";

        return HasCrateGoods(house) ? $"{report}; moving crate: {RecoverFromCrate(bot, house, true)}" : report;
    }

    // Banker.Deposit is all or nothing and refuses when the bank box is full.
    private static void BankGold(PlayerMobile bot, int amount)
    {
        if (Banker.Deposit(bot, amount))
        {
            return;
        }

        while (amount > 0)
        {
            var worth = Math.Min(amount, MaxCheck);
            bot.BankBox.DropItem(new BankCheck(worth));
            amount -= worth;
        }
    }

    // ---- Moving crate ------------------------------------------------------------------

    public static bool HasCrateGoods(BaseHouse house) => house.MovingCrate is { Deleted: false, Items.Count: > 0 };

    /// <summary>
    /// Takes the goods out of the house's moving crate (they are packed in packing boxes there): gold
    /// to the bot's bank, goods to its pack, else its bank box. Anything that fits in neither stays in
    /// the crate, or with <paramref name="everything"/> all of it goes to the bank box past its item
    /// limit. Returns what was moved.
    /// </summary>
    public static string RecoverFromCrate(PlayerMobile bot, BaseHouse house, bool everything = false)
    {
        int pack = 0, bank = 0, left = 0;
        long gold = 0;
        var boxes = new List<Item>(house.MovingCrate.Items);

        foreach (var box in boxes)
        {
            List<Item> items = box is Container ? new List<Item>(box.Items) : [box];

            foreach (var item in items)
            {
                var worth = item switch
                {
                    Gold g      => g.Amount,
                    BankCheck c => c.Worth,
                    _           => -1
                };

                if (worth >= 0 && Banker.Deposit(bot, worth))
                {
                    gold += worth;
                    item.Delete();
                }
                else if (everything)
                {
                    bot.BankBox.DropItem(item);
                    bank++;
                }
                else if (worth >= 0)
                {
                    left++;
                }
                else if (bot.Backpack?.TryDropItem(bot, item, false) == true)
                {
                    pack++;
                }
                else if (bot.BankBox?.TryDropItem(bot, item, false) == true)
                {
                    bank++;
                }
                else
                {
                    left++;
                }
            }

            if (box is Container { Deleted: false, Items.Count: 0 } emptied)
            {
                emptied.Delete();
            }
        }

        return $"{pack} item(s) back to its pack, {bank} to its bank box, {gold} gp to its bank, {left} left in the moving crate";
    }

    // ---- Trade boxes -------------------------------------------------------------------

    /// <summary>
    /// Empties trade containers whose trade is over into the bot's pack (else its bank box, past its
    /// item limit) and removes them. One in an open trade is left alone.
    /// </summary>
    internal static void EmptyTradeBoxes(PlayerMobile bot)
    {
        for (var i = bot.Items.Count - 1; i >= 0; i--)
        {
            if (bot.Items[i] is not SecureTradeContainer cont || cont.Trade?.Valid == true)
            {
                continue;
            }

            foreach (var item in new List<Item>(cont.Items))
            {
                // A VirtualCheck only shows account gold in the trade window: it is not goods.
                if (item is not VirtualCheck && bot.Backpack?.TryDropItem(bot, item, false) != true)
                {
                    bot.BankBox.DropItem(item);
                }
            }

            logger.Information("Shardfolk: {Bot} had a trade box left from before a restart; its goods are back in its pack", bot.Name);
            cont.Delete();
        }
    }
}
