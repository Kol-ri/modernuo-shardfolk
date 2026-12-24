// =====================================================================================
//  Shardfolk / BotPrices.cs
//
//  What NPC shops charge for each item type, so a bot can tell a fair player-vendor price
//  from an absurd one, and what NPC shops pay for an item, so a price between players and
//  bots never leaves room to buy from one side and sell to the other at a profit. Read
//  once from every shop list (SBInfo) in the loaded assemblies - the same lists NPC vendors
//  buy and sell from - so it follows the shard's own shops and needs no configuration.
//  Where several shops sell an item, the cheapest price is kept; where several buy it,
//  the best price paid is kept.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Reflection;
using Server.Logging;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class BotPrices
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotPrices));

    private static Dictionary<Type, int> _lowest;
    private static Dictionary<Type, int> _bestPaid;
    private static List<IShopSellInfo> _sellInfos;

    /// <summary>Builds the tables now (start-up) instead of on the first shopping trip.</summary>
    public static void Build()
    {
        if (_lowest == null)
        {
            Load();
        }
    }

    /// <summary>The lowest price any NPC shop charges for one <paramref name="type"/>.</summary>
    public static bool TryGetNpcPrice(Type type, out int price)
    {
        Build();
        return _lowest.TryGetValue(type, out price);
    }

    /// <summary>Every item type some NPC shop sells (read-only view).</summary>
    public static IReadOnlyCollection<Type> NpcSoldTypes
    {
        get
        {
            Build();
            return _lowest.Keys;
        }
    }

    /// <summary>
    /// The most any NPC shop pays for one plain <paramref name="type"/> (its listed price, before
    /// quality, durability or protection raise it). False if no NPC shop buys it.
    /// </summary>
    public static bool TryGetNpcBuyPrice(Type type, out int price)
    {
        Build();
        return _bestPaid.TryGetValue(type, out price);
    }

    /// <summary>
    /// The most any NPC shop pays for one of <paramref name="item"/> as it is (quality,
    /// durability and protection included), or 0 if none buys it.
    /// </summary>
    public static int NpcBuyPriceFor(Item item)
    {
        Build();

        if (item == null)
        {
            return 0;
        }

        var best = 0;

        foreach (var info in _sellInfos)
        {
            if (info.IsSellable(item))
            {
                best = Math.Max(best, info.GetSellPriceFor(item));
            }
        }

        return best;
    }

    private static void Load()
    {
        var lowest = new Dictionary<Type, int>();
        var bestPaid = new Dictionary<Type, int>();
        var sellInfos = new List<IShopSellInfo>();
        var shops = 0;
        var failed = 0;

        foreach (var assembly in AssemblyHandler.Assemblies ?? [])
        {
            foreach (var type in AssemblyHandler.GetTypeCache(assembly).Types)
            {
                if (type.IsAbstract || type.ContainsGenericParameters || !type.IsSubclassOf(typeof(SBInfo)) ||
                    type.GetConstructor(Type.EmptyTypes) == null)
                {
                    continue;
                }

                SBInfo shop;

                try
                {
                    shop = (SBInfo)Activator.CreateInstance(type);
                }
                catch (Exception)
                {
                    // A shop list that cannot be built without its vendor; its items keep no price.
                    failed++;
                    continue;
                }

                if (shop == null)
                {
                    continue;
                }

                shops++;
                AddBuyInfo(shop.BuyInfo, lowest);

                if (shop.SellInfo is { } sellInfo)
                {
                    sellInfos.Add(sellInfo);
                    AddSellInfo(sellInfo, bestPaid);
                }
            }
        }

        _bestPaid = bestPaid;
        _sellInfos = sellInfos;
        _lowest = lowest;

        logger.Information(
            "Shardfolk: NPC prices for {Items} item types sold and {Bought} bought, from {Shops} shop lists ({Failed} skipped)",
            lowest.Count,
            bestPaid.Count,
            shops,
            failed
        );
    }

    private static void AddBuyInfo(List<GenericBuyInfo> buyInfo, Dictionary<Type, int> table)
    {
        if (buyInfo == null)
        {
            return;
        }

        foreach (var info in buyInfo)
        {
            if (info?.Type == null || info.Price <= 0)
            {
                continue;
            }

            if (!table.TryGetValue(info.Type, out var known) || info.Price < known)
            {
                table[info.Type] = info.Price;
            }
        }
    }

    // GenericSellInfo keeps its listed prices private and prices only an item instance, so the
    // per-type table reads its dictionary. Missing (a ModernUO change): NpcBuyPricesKnown is false,
    // and callers that need a floor (the market) must trade nothing rather than trade without one.
    private static readonly FieldInfo _sellTable =
        typeof(GenericSellInfo).GetField("m_Table", BindingFlags.Instance | BindingFlags.NonPublic);

    private static bool _warnedSellTable;

    /// <summary>False if what NPC shops pay could not be read: every type then looks unbought, so
    /// anything pricing above an NPC buy price must not trade.</summary>
    public static bool NpcBuyPricesKnown
    {
        get
        {
            Build();
            return !_warnedSellTable;
        }
    }

    private static readonly Dictionary<Type, int> _nothing = new();

    /// <summary>What one vendor's sell list pays per type (plain items); empty for a list that cannot be read.</summary>
    internal static Dictionary<Type, int> ListedPrices(IShopSellInfo sellInfo) =>
        sellInfo is GenericSellInfo generic && _sellTable?.GetValue(generic) is Dictionary<Type, int> listed ? listed : _nothing;

    private static void AddSellInfo(IShopSellInfo sellInfo, Dictionary<Type, int> table)
    {
        if (sellInfo is not GenericSellInfo generic)
        {
            return;
        }

        if (_sellTable?.GetValue(generic) is not Dictionary<Type, int> listed)
        {
            if (!_warnedSellTable)
            {
                _warnedSellTable = true;
                logger.Warning("Shardfolk: cannot read what NPC shops pay (GenericSellInfo changed); no item type has an NPC buy price");
            }

            return;
        }

        foreach (var (type, price) in listed)
        {
            if (type == null || price <= 0)
            {
                continue;
            }

            if (!table.TryGetValue(type, out var known) || price > known)
            {
                table[type] = price;
            }
        }
    }
}
