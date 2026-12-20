// =====================================================================================
//  Shardfolk.Market / MarketPrices.cs
//
//  The market price of each item type, and the golden rule that keeps it honest: every
//  price a bot pays or asks lies strictly between what NPC shops pay for the goods and what
//  NPC shops charge for them, so no buy-here-sell-there loop between NPCs and bots pays.
//
//  An item type is traded only if an NPC shop sells it (the ceiling) and pays less for it
//  than it charges (the floor; 0 if no NPC buys it). Its reference price starts in the
//  middle and moves with the last 7 days of trades between bots and players by up to
//  swingPercent: bots selling to players pushes it up, bots buying from players pushes it
//  down, so dumping goods on bots lowers what they pay. Bots buy at spreadPercent below
//  the reference and sell at spreadPercent above, and a deal's price is checked on its
//  whole amount: 100 ingots that NPCs buy at 4 and sell at 5 go for 401 to 499 gold, and a
//  lot too small to fit two whole prices strictly inside is not traded at all.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Factions;

namespace Server.Shardfolk;

/// <summary>What bots pay (Bid) and ask (Ask) for one lot; Bid is always below Ask.</summary>
public readonly record struct MarketQuote(long Bid, long Ask);

public sealed class MarketDay
{
    public int Day { get; set; }

    /// <summary>Units bots bought from players.</summary>
    public long BotBought { get; set; }

    /// <summary>Units bots sold to players.</summary>
    public long BotSold { get; set; }

    public long Gold { get; set; }

    public int Trades { get; set; }
}

public static class MarketPrices
{
    public const int HistoryDays = 7;

    /// <summary>The largest lot one deal or listing may hold.</summary>
    public const int MaxAmount = 60000;

    // Volume (in units) that counts as a strong trend: a few trades barely move the price.
    private const double Damping = 50;

    private static readonly Dictionary<Type, List<MarketDay>> _history = new();

    internal static bool Dirty { get; set; }

    internal static int Today => (int)(Core.Now - DateTime.UnixEpoch).TotalDays;

    /// <summary>
    /// NPC bounds for one unit: <paramref name="floor"/> = the most an NPC pays (0 if none buys it),
    /// <paramref name="ceiling"/> = the least an NPC charges. False if the type is never traded:
    /// no NPC sells it, or NPCs pay at least what they charge.
    /// </summary>
    public static bool TryGetBounds(Type type, out int floor, out int ceiling)
    {
        floor = 0;

        if (type == null || !BotPrices.NpcBuyPricesKnown || !BotPrices.TryGetNpcPrice(type, out ceiling) || ceiling <= 0)
        {
            ceiling = 0;
            return false;
        }

        ceiling = LowestCharge(ceiling);

        if (BotPrices.TryGetNpcBuyPrice(type, out var paid))
        {
            floor = paid;
        }

        return floor < ceiling;
    }

    // A faction town's finance minister can cut its NPC prices (a negative Town.Tax), so the ceiling
    // is what the cheapest town charges now, rounded as GenericBuyInfo.Price rounds.
    private static int LowestCharge(int basePrice)
    {
        var lowestTax = 0;

        foreach (var town in Town.Towns)
        {
            lowestTax = Math.Min(lowestTax, town.Tax);
        }

        return lowestTax == 0 ? basePrice : (int)(((long)basePrice * (100 + lowestTax) + 50) / 100);
    }

    public static bool IsTraded(Type type) => TryGetBounds(type, out _, out _);

    /// <summary>The reference price of one unit, strictly inside its NPC bounds.</summary>
    public static double ReferenceUnit(Type type)
    {
        if (!TryGetBounds(type, out var floor, out var ceiling))
        {
            return 0;
        }

        return ReferenceUnit(type, floor, ceiling);
    }

    private static double ReferenceUnit(Type type, int floor, int ceiling)
    {
        Totals(type, out var bought, out var sold, out _, out _);

        var middle = (floor + ceiling) / 2.0;
        var trend = (sold - bought) / (sold + bought + Damping);
        var reference = middle * (1 + MarketConfig.SwingPercent / 100.0 * trend);

        return Math.Clamp(reference, floor + 0.01, ceiling - 0.01);
    }

    /// <summary>
    /// Bid and ask for <paramref name="amount"/> of <paramref name="type"/>. Both are strictly
    /// above amount times the NPC floor and above <paramref name="itemFloor"/> (what NPCs would
    /// pay for the actual goods, quality included), and strictly below amount times the NPC
    /// ceiling. False if no such pair of whole prices exists.
    /// </summary>
    public static bool TryQuote(Type type, int amount, long itemFloor, out MarketQuote quote)
    {
        quote = default;

        if (amount <= 0 || amount > MaxAmount || !TryGetBounds(type, out var floor, out var ceiling))
        {
            return false;
        }

        var lo = Math.Max((long)amount * floor, itemFloor) + 1;
        var hi = (long)amount * ceiling - 1;

        if (lo >= hi)
        {
            return false;
        }

        var reference = ReferenceUnit(type, floor, ceiling) * amount;
        var spread = MarketConfig.SpreadPercent / 100.0;
        var bid = Math.Clamp((long)Math.Floor(reference * (1 - spread)), lo, hi - 1);
        var ask = Math.Clamp((long)Math.Ceiling(reference * (1 + spread)), bid + 1, hi);

        quote = new MarketQuote(bid, ask);
        return true;
    }

    /// <summary>
    /// What this bot asks when it sells, for a quote: the ask, or with a Greed below 50 (a generous bot,
    /// BotTraits) up to half of the ask's margin over the middle of bid and ask taken off. Never above the
    /// ask and never below the middle plus 1 (nor the bid plus 1), so it stays inside the spread: strictly
    /// above the bid, and so above what NPCs pay, and below the NPC price. Greed 50 or more, or no
    /// personality add-on, gives the ask unchanged. The bid (what bots pay) is never changed.
    /// </summary>
    public static long AskFor(BotBrain brain, MarketQuote quote) => AskFor(quote, BotTraits.Of(brain?.Profile).Greed);

    /// <inheritdoc cref="AskFor(BotBrain, MarketQuote)"/>
    internal static long AskFor(MarketQuote quote, int greed)
    {
        if (greed >= BotTraits.NeutralValue || quote.Ask <= quote.Bid + 1)
        {
            return quote.Ask;
        }

        var mid = quote.Bid + (quote.Ask - quote.Bid) / 2;
        var lowest = Math.Min(quote.Ask, Math.Max(mid, quote.Bid) + 1);
        var share = 0.5 + Math.Clamp(greed, 0, 100) / 100.0;
        var price = mid + (long)Math.Ceiling((quote.Ask - mid) * share);

        return Math.Clamp(price, lowest, quote.Ask);
    }

    /// <summary>
    /// The smallest lot of <paramref name="type"/> that has a quote, for goods NPCs would pay
    /// <paramref name="unitFloor"/> each for (0 = plain); 0 if no lot up to 1000 has one.
    /// </summary>
    public static int SmallestLot(Type type, long unitFloor)
    {
        for (var n = 1; n <= 1000; n++)
        {
            if (TryQuote(type, n, unitFloor * n, out _))
            {
                return n;
            }
        }

        return 0;
    }

    /// <summary>The golden rule for one finished deal: <paramref name="price"/> is strictly inside the bounds.</summary>
    public static bool IsInsideBounds(Type type, int amount, long price, long itemFloor) =>
        amount > 0 && TryGetBounds(type, out var floor, out var ceiling) &&
        price > Math.Max((long)amount * floor, itemFloor) && price < (long)amount * ceiling;

    /// <summary>What NPCs would pay for these goods as they are (quality included), in total.</summary>
    public static long ItemFloor(Item item, int amount) => (long)BotPrices.NpcBuyPriceFor(item) * Math.Max(0, amount);

    /// <summary>Counts a trade between a bot and a player.</summary>
    public static void Record(Type type, int amount, bool botBought, long gold)
    {
        if (type == null || amount <= 0)
        {
            return;
        }

        var today = Today;

        if (!_history.TryGetValue(type, out var days))
        {
            _history[type] = days = new List<MarketDay>();
        }

        var day = days.Count > 0 && days[^1].Day == today ? days[^1] : null;

        if (day == null)
        {
            day = new MarketDay { Day = today };
            days.Add(day);
        }

        if (botBought)
        {
            day.BotBought += amount;
        }
        else
        {
            day.BotSold += amount;
        }

        day.Gold += gold;
        day.Trades++;
        Dirty = true;
    }

    /// <summary>The last 7 days (today included) for one type.</summary>
    public static void Totals(Type type, out long botBought, out long botSold, out long gold, out int trades)
    {
        botBought = botSold = gold = 0;
        trades = 0;

        if (type == null || !_history.TryGetValue(type, out var days))
        {
            return;
        }

        var oldest = Today - (HistoryDays - 1);

        foreach (var day in days)
        {
            if (day.Day >= oldest)
            {
                botBought += day.BotBought;
                botSold += day.BotSold;
                gold += day.Gold;
                trades += day.Trades;
            }
        }
    }

    /// <summary>Types with trades in the last 7 days.</summary>
    internal static List<Type> TradedTypes()
    {
        Prune();
        return new List<Type>(_history.Keys);
    }

    private static void Prune()
    {
        var oldest = Today - (HistoryDays - 1);
        List<Type> empty = null;

        foreach (var (type, days) in _history)
        {
            if (days.RemoveAll(d => d.Day < oldest) > 0)
            {
                Dirty = true;
            }

            if (days.Count == 0)
            {
                (empty ??= new List<Type>()).Add(type);
            }
        }

        if (empty != null)
        {
            foreach (var type in empty)
            {
                _history.Remove(type);
            }
        }
    }

    internal static Dictionary<string, List<MarketDay>> CopyHistory()
    {
        Prune();

        var copy = new Dictionary<string, List<MarketDay>>(_history.Count);

        foreach (var (type, days) in _history)
        {
            var list = new List<MarketDay>(days.Count);

            foreach (var d in days)
            {
                list.Add(new MarketDay { Day = d.Day, BotBought = d.BotBought, BotSold = d.BotSold, Gold = d.Gold, Trades = d.Trades });
            }

            copy[type.FullName!] = list;
        }

        return copy;
    }

    internal static void LoadHistory(Dictionary<string, List<MarketDay>> saved)
    {
        _history.Clear();

        if (saved == null)
        {
            return;
        }

        foreach (var (name, days) in saved)
        {
            if (days == null || AssemblyHandler.FindTypeByFullName(name, false) is not { } type || !type.IsSubclassOf(typeof(Item)))
            {
                continue;
            }

            var list = new List<MarketDay>();

            foreach (var d in days)
            {
                // Hand-edited or corrupt numbers must not swing prices the other way.
                if (d != null && d.BotBought >= 0 && d.BotSold >= 0 && d.Gold >= 0 && d.Trades >= 0)
                {
                    list.Add(d);
                }
            }

            list.Sort((a, b) => a.Day.CompareTo(b.Day));
            _history[type] = list;
        }

        Prune();
        Dirty = false;
    }

    internal static void ClearForTests() => _history.Clear();
}
