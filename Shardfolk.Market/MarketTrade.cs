// =====================================================================================
//  Shardfolk.Market / MarketTrade.cs
//
//  Offers and real secure trades between a player and a bot.
//
//  A bot has no client, so the add-on opens the trade itself (new SecureTrade(player, bot))
//  instead of ModernUO's drag-and-drop path, which needs both clients. The bot puts in
//  exactly its side of the deal and never sits in an accepted state: a watchdog checks
//  every open deal each 250 ms, and only when the player has accepted, and every check
//  passes, does it accept for the bot and complete the trade in the same call, so nothing
//  can change between the last check and the transfer.
//
//  The trade is not in the player's NetState, so ModernUO's own cancels (death, logout,
//  disconnect, delete) do not reach it: the watchdog cancels on all of them, and on range,
//  facet, visibility, a second trade, the timeout and any change to the bot's side. Bots
//  have no account, so account (virtual) gold could never reach them: the bot refuses while
//  either side holds any, and counts only gold coins.
//
//  The bot's side waits in a container on the bot. A world save can hold an open trade;
//  after a crash the player's side comes back at their next login (ModernUO), and the bot's
//  side is put back in its pack at start-up by the core (BotHouses), also with Market off.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Text;
using Server.Items;
using Server.Logging;
using Server.Mobiles;

namespace Server.Shardfolk;

public enum MarketSide
{
    /// <summary>The bot sells goods; the player pays gold.</summary>
    BotSells,

    /// <summary>The bot buys goods; it pays gold.</summary>
    BotBuys
}

public sealed class MarketOffer
{
    public BotBrain Brain { get; init; }
    public Serial Bot { get; init; }
    public Serial Player { get; init; }
    public MarketSide Side { get; init; }
    public Type Type { get; init; }
    public int Amount { get; init; }
    /// <summary>What the player asked for; more than <see cref="Amount"/> when the bot needs or has fewer.</summary>
    public int Requested { get; init; }

    /// <summary>The same deal offered again after the player closed the trade window.</summary>
    public bool Restart { get; internal set; }

    /// <summary>Offered by the bot unasked: nothing is said when it lapses.</summary>
    public bool Unprompted { get; internal set; }

    public long Price { get; init; }
    public int Hue { get; init; }

    /// <summary>-1 = no quality (materials).</summary>
    public int Quality { get; init; } = -1;

    /// <summary>The bot's goods for a BotSells offer (its own items, in its pack).</summary>
    public List<Item> Goods { get; init; }

    public long ExpiresAt { get; internal set; }
}

public static class MarketTrade
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(MarketTrade));

    private const int OfferSeconds = 30;
    private const int TradeSeconds = 60;

    // An offer is open OfferSeconds from when it is said; until then it waits for the LLM too.
    private static long OfferWaitMs => (OfferSeconds + MarketConfig.LlmWaitSeconds) * 1000L;

    /// <summary>The offer has been said: its OfferSeconds start now.</summary>
    public static void StartOfferClock(MarketOffer offer) => offer.ExpiresAt = Core.TickCount + OfferSeconds * 1000L;

    /// <summary>True while this is the player's open offer (not replaced, taken or lapsed).</summary>
    public static bool IsOpen(MarketOffer offer) =>
        offer != null && _offersByPlayer.TryGetValue(offer.Player, out var o) && o == offer && Core.TickCount - o.ExpiresAt < 0;
    private const int OpenRange = 3;
    // An offer or trade lasts while the player stays this close; offers are only made this close.
    internal const int KeepRange = 8;
    private const int WatchMs = 250;

    // A player who bought a type from a bot cannot sell that type to a bot for this long.
    private const int BuyBackBlockMs = 24 * 60 * 60 * 1000;

    private const long HourMs = 60 * 60 * 1000;

    private sealed class Deal
    {
        public MarketOffer Offer;
        public SecureTrade Trade;
        public PlayerMobile Player;
        public PlayerMobile Bot;
        public long ExpiresAt;

        // What the bot put in, as it was: any change cancels the deal.
        public readonly List<(Item Item, int Amount, int Hue)> BotSide = new();

        /// <summary>Goods that don't stack, as the player put them in, noted just before the trade completes.</summary>
        public List<Item> Bought;

        public string LastComplaint;

        /// <summary>Gold over the price the bot has asked about: the player's next accept makes it a tip.</summary>
        public long TipAsked;
    }

    private sealed class HourBudget
    {
        public long Start;
        public long Spent;
    }

    private static readonly Dictionary<Serial, MarketOffer> _offersByPlayer = new();
    private static readonly Dictionary<Serial, MarketOffer> _offersByBot = new();
    private static readonly Dictionary<Serial, Deal> _dealsByPlayer = new();
    private static readonly Dictionary<Serial, Deal> _dealsByBot = new();
    private static readonly Dictionary<Serial, HourBudget> _botBudgets = new();
    private static readonly Dictionary<Serial, HourBudget> _playerBudgets = new();
    private static readonly Dictionary<(Serial, Type), long> _boughtFromBots = new();

    private static TimerExecutionToken _watch;

    public static int OpenDeals => _dealsByBot.Count;
    public static int OpenOffers => _offersByPlayer.Count;
    public static int Completed { get; private set; }
    public static long CompletedGold { get; private set; }
    public static int Cancelled { get; private set; }

    // ---- Budgets ------------------------------------------------------------------

    /// <summary>Gold this bot or player may still move in trades this hour (long.MaxValue = no limit).</summary>
    public static long BudgetLeft(Mobile m, bool isBot, long now)
    {
        var perHour = MarketConfig.TradeGoldPerHour;

        if (perHour <= 0)
        {
            return long.MaxValue;
        }

        var budgets = isBot ? _botBudgets : _playerBudgets;

        if (!budgets.TryGetValue(m.Serial, out var b) || now - b.Start >= HourMs)
        {
            return perHour;
        }

        return Math.Max(0, perHour - b.Spent);
    }

    private static void Spend(Mobile m, bool isBot, long now, long gold)
    {
        var budgets = isBot ? _botBudgets : _playerBudgets;

        if (!budgets.TryGetValue(m.Serial, out var b))
        {
            budgets[m.Serial] = b = new HourBudget { Start = now };
        }
        else if (now - b.Start >= HourMs)
        {
            b.Start = now;
            b.Spent = 0;
        }

        b.Spent += gold;
    }

    internal static bool BlockedBuyBack(Mobile player, Type type, long now) =>
        _boughtFromBots.TryGetValue((player.Serial, type), out var at) && now - at < BuyBackBlockMs;

    // ---- State --------------------------------------------------------------------

    public static bool IsBusy(Mobile bot) =>
        bot != null && (_dealsByBot.ContainsKey(bot.Serial) || _offersByBot.TryGetValue(bot.Serial, out var o) && Core.TickCount - o.ExpiresAt < 0);

    /// <summary>Busy for this player: in a deal, or holding an open offer for someone else.</summary>
    public static bool IsBusyFor(Mobile bot, Mobile player) =>
        bot != null && (_dealsByBot.ContainsKey(bot.Serial) ||
                        _offersByBot.TryGetValue(bot.Serial, out var o) && Core.TickCount - o.ExpiresAt < 0 && o.Player != player?.Serial);

    public static bool PlayerBusy(Mobile player) =>
        player != null && (_dealsByPlayer.ContainsKey(player.Serial) || player.HasTrade);

    /// <summary>The bot this player has a trade window open with, if any.</summary>
    public static bool TryGetDeal(Mobile player, out BotBrain brain)
    {
        brain = _dealsByPlayer.TryGetValue(player.Serial, out var deal) ? deal.Offer.Brain : null;
        return brain != null;
    }

    // Bots the market holds still (their job paused) from their offer until the deal ends.
    private static readonly HashSet<Serial> _held = new();

    /// <summary>True if the market is holding this bot for an offer or a trade.</summary>
    public static bool IsHeld(Mobile bot) => bot != null && _held.Contains(bot.Serial);

    /// <summary>True if the market is holding this bot for an offer to, or a trade with, this very player.</summary>
    public static bool IsHeldFor(Mobile bot, Mobile player) =>
        player != null && IsHeld(bot) && (_dealsByBot.TryGetValue(bot.Serial, out var deal) ? deal.Player == player :
            _offersByBot.TryGetValue(bot.Serial, out var offer) && offer.Player == player.Serial);

    private static void Hold(BotBrain brain, string activity)
    {
        if (!brain.IsControlled)
        {
            brain.TakeControl(activity);
            _held.Add(brain.Body.Serial);
        }
    }

    // Lets the bot go back to its job, unless it is still in an offer or a trade.
    private static void Unhold(BotBrain brain)
    {
        var bot = brain?.Body;

        if (bot == null || _dealsByBot.ContainsKey(bot.Serial) || _offersByBot.ContainsKey(bot.Serial) || !_held.Remove(bot.Serial))
        {
            return;
        }

        brain.ReleaseControl();
    }

    public static bool TryGetOffer(Mobile player, out MarketOffer offer)
    {
        if (_offersByPlayer.TryGetValue(player.Serial, out offer))
        {
            if (Core.TickCount - offer.ExpiresAt < 0)
            {
                return true;
            }

            DropOffer(offer);
        }

        offer = null;
        return false;
    }

    private static void DropOffer(MarketOffer offer)
    {
        if (_offersByPlayer.TryGetValue(offer.Player, out var p) && p == offer)
        {
            _offersByPlayer.Remove(offer.Player);
        }

        if (_offersByBot.TryGetValue(offer.Bot, out var b) && b == offer)
        {
            _offersByBot.Remove(offer.Bot);
        }
    }

    // ---- Offers -------------------------------------------------------------------

    // A "yes" this soon after a bot answered a wts/wtb, with no offer open, gets told why; a price
    // question or counter-offer this soon is about that same wts/wtb.
    private const int RecentMs = 2 * 60 * 1000;

    private static readonly Dictionary<Serial, RecentTalk> _recent = new();

    /// <summary>The last wts/wtb a bot answered for a player: the bot, when, whether it made an offer, and what was asked.</summary>
    public readonly record struct RecentTalk(BotBrain Brain, long At, bool HadOffer, MarketSide Side, Type Type, int Amount);

    private static void NoteContact(PlayerMobile player, BotBrain brain, bool hadOffer, long now, MarketSide side, Type type, int amount)
    {
        _recent[player.Serial] = new RecentTalk(brain, now, hadOffer, side, type, amount);

        if (hadOffer && side == MarketSide.BotSells)
        {
            KeepGoods(brain, type);
        }
    }

    // ---- Goods held for players ------------------------------------------------------------

    // Per bot serial: each type it has offered or named to a player, and until when it keeps it.
    private static readonly Dictionary<uint, Dictionary<Type, long>> _keptGoods = new();
    private const int KeptPruneAt = 256;

    /// <summary>
    /// The bot offered or named <paramref name="type"/> to a player: its NPC sell trips and its
    /// shop leave that type alone for holdGoodsMinutes (from now, renewed by each offer). Game loop.
    /// </summary>
    public static void KeepGoods(BotBrain brain, Type type)
    {
        if (brain?.Profile == null || type == null || MarketConfig.HoldGoodsMinutes <= 0)
        {
            return;
        }

        if (!_keptGoods.TryGetValue(brain.Profile.Serial, out var types))
        {
            PruneKept();
            _keptGoods[brain.Profile.Serial] = types = new Dictionary<Type, long>();
        }

        types[type] = Core.TickCount + MarketConfig.HoldGoodsMinutes * 60_000L;
    }

    /// <summary>True while the bot keeps <paramref name="type"/> for a player (<see cref="KeepGoods"/>). Game loop.</summary>
    public static bool KeepsGoods(BotBrain brain, Type type)
    {
        if (brain?.Profile == null || type == null || !_keptGoods.TryGetValue(brain.Profile.Serial, out var types) ||
            !types.TryGetValue(type, out var until))
        {
            return false;
        }

        if (Core.TickCount - until < 0)
        {
            return true;
        }

        types.Remove(type);

        if (types.Count == 0)
        {
            _keptGoods.Remove(brain.Profile.Serial);
        }

        return false;
    }

    /// <summary>
    /// For [BotWatch: "Market: keeping iron ingots (7 min), fukiyas (3 min) for players", or null if
    /// it keeps nothing. Game loop.
    /// </summary>
    public static string KeptLine(BotBrain brain)
    {
        if (brain?.Profile == null || !_keptGoods.TryGetValue(brain.Profile.Serial, out var types))
        {
            return null;
        }

        var now = Core.TickCount;
        using var sb = ValueStringBuilder.Create();

        foreach (var (type, until) in types)
        {
            if (now - until >= 0)
            {
                continue;
            }

            sb.Append(sb.Length == 0 ? "Market: keeping " : ", ");
            sb.Append($"{MarketGoods.Plural(MarketGoods.NameOf(type), 2)} ({(until - now + 59_999) / 60_000} min)");
        }

        if (sb.Length == 0)
        {
            return null;
        }

        sb.Append(" for players");
        return sb.ToString();
    }

    /// <summary>Tests only: the hold on <paramref name="type"/> has run out.</summary>
    internal static void ExpireKeptForTests(BotBrain brain, Type type)
    {
        if (_keptGoods.TryGetValue(brain.Profile.Serial, out var types) && types.ContainsKey(type))
        {
            types[type] = Core.TickCount - 1;
        }
    }

    // Bots that left or whose holds ran out without being looked at again.
    private static void PruneKept()
    {
        if (_keptGoods.Count < KeptPruneAt)
        {
            return;
        }

        var now = Core.TickCount;
        List<uint> empty = null;

        foreach (var (serial, types) in _keptGoods)
        {
            List<Type> expired = null;

            foreach (var (type, until) in types)
            {
                if (now - until >= 0)
                {
                    (expired ??= []).Add(type);
                }
            }

            if (expired != null)
            {
                foreach (var type in expired)
                {
                    types.Remove(type);
                }
            }

            if (types.Count == 0)
            {
                (empty ??= []).Add(serial);
            }
        }

        if (empty != null)
        {
            foreach (var serial in empty)
            {
                _keptGoods.Remove(serial);
            }
        }
    }

    /// <summary>
    /// The bot that last answered this player's wts/wtb within 2 minutes, and whether that answer
    /// was an offer (now lapsed or taken) or a refusal. False if none.
    /// </summary>
    public static bool TryGetRecent(Mobile player, out BotBrain brain, out bool hadOffer)
    {
        var found = TryGetRecentTalk(player, out var talk);
        brain = talk.Brain;
        hadOffer = talk.HadOffer;
        return found;
    }

    /// <summary>The last wts/wtb a bot answered for this player within 2 minutes. False if none.</summary>
    public static bool TryGetRecentTalk(Mobile player, out RecentTalk talk)
    {
        if (player == null || !_recent.TryGetValue(player.Serial, out talk))
        {
            talk = default;
            return false;
        }

        if (Core.TickCount - talk.At >= RecentMs || talk.Brain.Body is not { Deleted: false })
        {
            _recent.Remove(player.Serial);
            talk = default;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Makes an offer from <paramref name="brain"/>'s bot to <paramref name="player"/>, or says why
    /// not in <paramref name="refusal"/> (null = this bot has nothing to say about it). A bot that
    /// needs, or has, fewer than <paramref name="amount"/> offers that many instead
    /// (<see cref="MarketOffer.Requested"/> keeps what was asked).
    /// </summary>
    public static MarketOffer TryMakeOffer(BotBrain brain, PlayerMobile player, MarketSide side, Type type, int amount, out string refusal)
    {
        refusal = null;
        var bot = brain?.Body;
        var now = Core.TickCount;

        if (BotAddons.RefusesTrade(brain, player))
        {
            refusal = NotWithYou;
            return null;
        }

        if (!MarketConfig.TradeWithPlayers || bot == null || player == null || type == null ||
            !CanDeal(bot, player, MarketConfig.TradeWithPlayers) || !bot.InRange(player.Location, KeepRange) || IsBusyFor(bot, player) ||
            PlayerBusy(player) || Declines(bot, player) || brain.IsControlled && !IsHeld(bot) || bot.Combatant != null)
        {
            return null;
        }

        var offer = side == MarketSide.BotBuys
            ? BuyOffer(brain, bot, player, type, amount, now, out refusal)
            : SellOffer(brain, bot, player, type, amount, now, out refusal);

        if (offer == null)
        {
            if (refusal != null)
            {
                NoteContact(player, brain, false, now, side, type, amount);
            }

            return null;
        }

        if (_offersByPlayer.TryGetValue(player.Serial, out var old))
        {
            DropOffer(old);
        }

        if (_offersByBot.TryGetValue(bot.Serial, out var mine))
        {
            DropOffer(mine);
        }

        if (old != null && old.Brain != brain)
        {
            Unhold(old.Brain);
        }

        _offersByPlayer[player.Serial] = offer;
        _offersByBot[bot.Serial] = offer;
        NoteContact(player, brain, true, now, side, type, amount);

        // The bot stands still from its offer until the deal ends.
        Hold(brain, $"making a deal with {player.Name}");
        bot.Direction = bot.GetDirectionTo(player);
        StartWatch();
        return offer;
    }

    private static MarketOffer BuyOffer(BotBrain brain, PlayerMobile bot, PlayerMobile player, Type type, int amount, long now, out string refusal)
    {
        refusal = null;
        var name = MarketGoods.NameOf(type);
        var wanted = MarketGoods.WantedAmount(brain, bot, type);

        if (wanted <= 0)
        {
            return null;
        }

        if (amount <= 0 || amount > MarketPrices.MaxAmount)
        {
            refusal = "That's not an amount I can deal in.";
            return null;
        }

        if (!MarketGoods.Stacks(type) && amount != 1)
        {
            refusal = $"One {name} at a time, please.";
            return null;
        }

        if (BlockedBuyBack(player, type, now))
        {
            refusal = $"You just bought {name} from one of us. Not buying it back today.";
            return null;
        }

        var take = Math.Min(amount, wanted);

        if (!MarketPrices.TryQuote(type, take, 0, out var quote))
        {
            refusal = TooSmall(type, take, 0, take < amount ? wanted : MarketPrices.MaxAmount, take < amount);
            return null;
        }

        var price = quote.Bid;

        if (price > int.MaxValue || !Affordable(brain, bot, price) || price > BudgetLeft(bot, true, now) ||
            price > BudgetLeft(player, false, now) ||
            brain.Profile.Job?.ToLowerInvariant() == "merchant" && price > brain.Profile.MaxPricePerItem)
        {
            refusal = $"I can't spend {price} gold on {take} {MarketGoods.Plural(name, take)} right now.";
            return null;
        }

        return new MarketOffer
        {
            Brain = brain, Bot = bot.Serial, Player = player.Serial, Side = MarketSide.BotBuys, Type = type, Amount = take,
            Requested = amount, Price = price, Hue = 0, Quality = PlainQuality(type), ExpiresAt = now + OfferWaitMs
        };
    }

    private static MarketOffer SellOffer(BotBrain brain, PlayerMobile bot, PlayerMobile player, Type type, int amount, long now, out string refusal)
    {
        refusal = null;
        var name = MarketGoods.NameOf(type);
        var available = Available(brain, bot, type);

        if (available <= 0)
        {
            return null;
        }

        if (amount <= 0 || amount > MarketPrices.MaxAmount)
        {
            refusal = "That's not an amount I can deal in.";
            return null;
        }

        if (!MarketGoods.Stacks(type) && amount != 1)
        {
            refusal = $"One {name} at a time, please.";
            return null;
        }

        var take = Math.Min(amount, available);

        if (!TryPickGoods(brain, bot, type, take, out var goods, out var hue, out var quality, out var itemFloor))
        {
            return null;
        }

        if (!MarketPrices.TryQuote(type, take, itemFloor, out var quote))
        {
            refusal = TooSmall(type, take, itemFloor / take, available, take < amount);
            return null;
        }

        var price = MarketPrices.AskFor(brain, quote, player);

        if (price > int.MaxValue || price > BudgetLeft(bot, true, now) || price > BudgetLeft(player, false, now))
        {
            refusal = $"{take} {MarketGoods.Plural(name, take)} would be {price} gold, more trading than I can do this hour.";
            return null;
        }

        return new MarketOffer
        {
            Brain = brain, Bot = bot.Serial, Player = player.Serial, Side = MarketSide.BotSells, Type = type, Amount = take,
            Requested = amount, Price = price, Hue = hue, Quality = quality, Goods = goods, ExpiresAt = now + OfferWaitMs
        };
    }

    /// <summary>One kind of goods a bot can sell now: the lot a wtb for all of it would get, and its ask for that lot.</summary>
    public readonly record struct Sale(Type Type, int Amount, long Price);

    /// <summary>
    /// What the bot could sell right now, one entry per item type of its own goods: the amount and
    /// ask (after Greed) a player's wtb for all of it would be offered, by the same rules as a real
    /// offer to <paramref name="player"/> (null = to anyone). Lots too small or too large to price are left
    /// out. Biggest ask first.
    /// </summary>
    public static List<Sale> ForSale(BotBrain brain, Mobile player = null)
    {
        var list = new List<Sale>();

        if (brain?.Body is not { Deleted: false, Alive: true } bot)
        {
            return list;
        }

        var seen = new HashSet<Type>();

        foreach (var item in MarketGoods.AllOwnGoods(brain, bot))
        {
            var type = item.GetType();

            if (seen.Add(type) && TryQuoteSale(brain, bot, type, out var amount, out var price, player))
            {
                list.Add(new Sale(type, amount, price));
            }
        }

        list.Sort((a, b) => b.Price.CompareTo(a.Price));
        return list;
    }

    /// <summary>
    /// The lot of <paramref name="type"/> the bot would offer for a wtb of all it has, and its ask:
    /// SellOffer's amount, goods and price, without making the offer. False if it has none, or the
    /// lot cannot be priced.
    /// </summary>
    public static bool TryQuoteSale(BotBrain brain, PlayerMobile bot, Type type, out int amount, out long price, Mobile player = null)
    {
        price = 0;
        amount = Available(brain, bot, type);

        if (amount <= 0 || !TryPickGoods(brain, bot, type, amount, out _, out _, out _, out var itemFloor) ||
            !MarketPrices.TryQuote(type, amount, itemFloor, out var quote))
        {
            return false;
        }

        price = MarketPrices.AskFor(brain, quote, player);
        return price <= int.MaxValue;
    }

    // How many of its own goods of this type (one hue) the bot can sell now; a merchant no more
    // stacking goods than it bought.
    private static int Available(BotBrain brain, PlayerMobile bot, Type type)
    {
        var own = MarketGoods.OwnGoodsOf(brain, bot, type);

        if (own.Count == 0)
        {
            return 0;
        }

        if (!MarketGoods.Stacks(type))
        {
            return 1;
        }

        long total = 0;

        foreach (var item in own)
        {
            if (item.Hue == own[0].Hue)
            {
                total += item.Amount;
            }
        }

        if (brain.Profile.Job?.ToLowerInvariant() == "merchant")
        {
            total = Math.Min(total, MarketGoods.BoughtUnits(bot, type));
        }

        return (int)Math.Min(total, MarketPrices.MaxAmount);
    }

    /// <summary>
    /// Why a lot of <paramref name="amount"/> cannot be priced: the real reason, with the smallest
    /// lot that can be, if it is within <paramref name="most"/> (what the bot needs or has).
    /// </summary>
    internal static string TooSmall(Type type, int amount, long unitFloor, int most, bool cutDown)
    {
        var name = MarketGoods.NameOf(type);
        var plural = MarketGoods.Plural(name, amount);
        var min = MarketPrices.SmallestLot(type, unitFloor);
        var only = cutDown ? $"I could only do {amount}, but " : "";

        if (min <= 0)
        {
            return $"I can't price {name}: NPC shops pay as much as they charge for it.";
        }

        if (min > most)
        {
            return $"{only}{amount} {plural} is too small a lot to price between NPC prices; it takes {min} or more.";
        }

        return $"{only}{amount} {plural} is too small a lot to price between NPC prices. Make it {min} or more.";
    }

    // A merchant sells no more stacking goods than it bought.
    private static bool BlockedResale(BotBrain brain, PlayerMobile bot, Type type, int amount) =>
        brain.Profile.Job?.ToLowerInvariant() == "merchant" && MarketGoods.Stacks(type) && MarketGoods.BoughtUnits(bot, type) < amount;

    private static int PlainQuality(Type type) =>
        typeof(BaseWeapon).IsAssignableFrom(type) ? (int)WeaponQuality.Regular :
        typeof(BaseArmor).IsAssignableFrom(type) ? (int)ArmorQuality.Regular :
        typeof(BaseClothing).IsAssignableFrom(type) ? (int)ClothingQuality.Regular : -1;

    // Same rule as player-vendor buying: pack and bank, keeping a quarter of the reserve, or what it
    // is saving for its shop house.
    private static bool Affordable(BotBrain brain, PlayerMobile bot, long price)
    {
        var gold = (long)BotEconomy.PackGold(bot) + Banker.GetBalance(bot);
        return gold >= price && gold - price >= Math.Max(brain.Profile.GoldReserve / 4, MarketShopHouses.SavingFor(brain));
    }

    /// <summary>
    /// The bot's own goods for a sale: one stack type, one hue, one quality. Stacking goods may
    /// come from several stacks; non-stacking goods one item only.
    /// </summary>
    private static bool TryPickGoods(
        BotBrain brain, PlayerMobile bot, Type type, int amount, out List<Item> goods, out int hue, out int quality, out long itemFloor
    )
    {
        goods = null;
        hue = 0;
        quality = -1;
        itemFloor = 0;

        var own = MarketGoods.OwnGoodsOf(brain, bot, type);

        if (own.Count == 0)
        {
            return false;
        }

        if (!MarketGoods.Stacks(type))
        {
            if (amount != 1)
            {
                return false;
            }

            var item = own[0];
            goods = [item];
            hue = item.Hue;
            quality = MarketGoods.QualityOf(item);
            itemFloor = MarketPrices.ItemFloor(item, 1);
            return true;
        }

        hue = own[0].Hue;
        var picked = new List<Item>();
        var total = 0;

        foreach (var item in own)
        {
            if (item.Hue != hue)
            {
                continue;
            }

            picked.Add(item);
            total += item.Amount;
            itemFloor = Math.Max(itemFloor, MarketPrices.ItemFloor(item, 1));

            if (total >= amount)
            {
                break;
            }
        }

        if (total < amount)
        {
            return false;
        }

        goods = picked;
        itemFloor *= amount;
        return true;
    }

    // ---- Opening the trade --------------------------------------------------------

    /// <summary>The player said yes to their open offer: opens the secure trade, or says why not.</summary>
    public static void Accept(PlayerMobile player, MarketOffer offer)
    {
        DropOffer(offer);
        _recent.Remove(player.Serial);

        var brain = offer.Brain;
        var bot = brain?.Body;

        if (bot == null || bot.Serial != offer.Bot || brain.IsControlled && !IsHeld(bot))
        {
            return;
        }

        void Fail(string line)
        {
            Unhold(brain);
            MarketVoice.Say(brain, player, null, line);
        }

        if (BotAddons.RefusesTrade(brain, player))
        {
            Fail(NotWithYou);
            return;
        }

        if (!CanDeal(bot, player, true) || PlayerBusy(player) || _dealsByBot.ContainsKey(bot.Serial))
        {
            Fail("Not now, sorry.");
            return;
        }

        if (!bot.InRange(player.Location, OpenRange))
        {
            // The offer stays open (and the bot held) until its own time runs out.
            _offersByPlayer[player.Serial] = offer;
            _offersByBot[bot.Serial] = offer;
            NoteContact(player, brain, true, Core.TickCount, offer.Side, offer.Type, offer.Requested);
            MarketVoice.Say(brain, player, null, "Come a little closer and say deal again.");
            return;
        }

        var now = Core.TickCount;

        if (offer.Price > BudgetLeft(bot, true, now) || offer.Price > BudgetLeft(player, false, now))
        {
            Fail("That's more trading than I can do this hour.");
            return;
        }

        var deal = new Deal { Offer = offer, Player = player, Bot = bot, ExpiresAt = now + TradeSeconds * 1000L };
        var stake = new List<Item>();

        if (offer.Side == MarketSide.BotSells)
        {
            if (!PrepareGoods(brain, bot, offer, stake))
            {
                Fail("Hm, I don't have those any more.");
                return;
            }
        }
        else
        {
            if (!MarketPrices.IsInsideBounds(offer.Type, offer.Amount, offer.Price, 0) || !Affordable(brain, bot, offer.Price) ||
                !BotEconomy.TryPay(bot, (int)offer.Price))
            {
                Fail("I can't pay that right now.");
                return;
            }

            for (var left = offer.Price; left > 0;)
            {
                var stack = (int)Math.Min(left, 60000);
                stake.Add(new Gold(stack));
                left -= stack;
            }

            // A cancelled trade returns the stake through AddToBackpack, which drops what the pack
            // cannot hold at the bot's feet: part of it came from the bank, so it must fit first.
            if (!StakeFitsBack(bot, stake))
            {
                foreach (var pile in stake)
                {
                    pile.Delete();
                }

                Banker.Deposit(bot, (int)offer.Price);
                Fail("My pack is too heavy to trade right now.");
                return;
            }
        }

        var trade = new SecureTrade(player, bot);
        deal.Trade = trade;

        foreach (var item in stake)
        {
            trade.To.Container.DropItem(item);
            deal.BotSide.Add((item, item.Amount, item.Hue));
        }

        _dealsByBot[bot.Serial] = deal;
        _dealsByPlayer[player.Serial] = deal;

        Hold(brain, $"trading with {player.Name}");
        bot.Direction = bot.GetDirectionTo(player);
        MarketVoice.Say(brain, player, null, PutInLine(offer));

        StartWatch();
    }

    /// <summary>What the player is to put in the trade window: "Put in 50 boards and accept."</summary>
    public static string PutInLine(MarketOffer offer)
    {
        if (offer.Side == MarketSide.BotSells)
        {
            return $"There you go. Put in {offer.Price} gold and accept.";
        }

        var name = MarketGoods.Plural(MarketGoods.NameOf(offer.Type), offer.Amount);
        return offer.Quality == 2 ? $"Put in {offer.Amount} exceptional {name} and accept." : $"Put in {offer.Amount} {name} and accept.";
    }

    /// <summary>Moves exactly the offered goods out of the bot's pack into a stake list, splitting a stack if needed.</summary>
    private static bool PrepareGoods(BotBrain brain, PlayerMobile bot, MarketOffer offer, List<Item> stake)
    {
        var need = offer.Amount;
        long itemFloor = 0;

        foreach (var item in offer.Goods)
        {
            if (!MarketGoods.IsOwnGoods(brain, bot, item) || item.GetType() != offer.Type || item.Hue != offer.Hue ||
                MarketGoods.QualityOf(item) != offer.Quality)
            {
                return false;
            }
        }

        if (BlockedResale(brain, bot, offer.Type, offer.Amount))
        {
            return false;
        }

        var have = 0;

        foreach (var item in offer.Goods)
        {
            have += item.Amount;
        }

        if (have < need)
        {
            return false;
        }

        foreach (var item in offer.Goods)
        {
            if (need <= 0)
            {
                break;
            }

            if (item.Amount > need)
            {
                // LiftItemDupe leaves `need` on this item and puts the rest beside it in the pack.
                if (Mobile.LiftItemDupe(item, need) == null)
                {
                    return false;
                }
            }

            itemFloor = Math.Max(itemFloor, MarketPrices.ItemFloor(item, item.Amount));
            need -= item.Amount;
            stake.Add(item);
        }

        if (!MarketPrices.IsInsideBounds(offer.Type, offer.Amount, offer.Price, itemFloor))
        {
            stake.Clear();
            return false;
        }

        return true;
    }

    // ---- Watchdog -----------------------------------------------------------------

    private static void StartWatch()
    {
        if (!_watch.Running)
        {
            Timer.StartTimer(TimeSpan.FromMilliseconds(WatchMs), TimeSpan.FromMilliseconds(WatchMs), Watch, out _watch);
        }
    }

    private static readonly List<Deal> _scratch = new();
    private static readonly List<MarketOffer> _offerScratch = new();

    private static void Watch()
    {
        _scratch.Clear();
        _scratch.AddRange(_dealsByBot.Values);

        foreach (var deal in _scratch)
        {
            try
            {
                Check(deal);
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Shardfolk.Market: trade check failed; cancelling the trade");
                Cancel(deal, null);
            }
        }

        _scratch.Clear();

        _offerScratch.Clear();
        _offerScratch.AddRange(_offersByBot.Values);

        foreach (var offer in _offerScratch)
        {
            CheckOffer(offer);
        }

        _offerScratch.Clear();

        CheckLingering();

        if (_dealsByBot.Count == 0 && _offersByBot.Count == 0 && _lingerUntil.Count == 0)
        {
            _watch.Cancel();
        }
    }

    // An open offer ends when its time runs out or the player walks off, and the bot says so.
    private static void CheckOffer(MarketOffer offer)
    {
        var bot = offer.Brain?.Body;
        var player = World.FindMobile(offer.Player) as PlayerMobile;

        if (bot is not { Deleted: false, Alive: true } || player is not { Deleted: false } || player.NetState == null || !player.Alive)
        {
            EndOffer(offer, null);
        }
        else if (Core.TickCount - offer.ExpiresAt >= 0)
        {
            EndOffer(offer, TooSlow);
        }
        else if (bot.Hidden || player.Map != bot.Map || !bot.InRange(player.Location, KeepRange) || !bot.CanSee(player))
        {
            EndOffer(offer, ChangedMind);
        }
    }

    /// <summary>Said to a player the bot will not trade with (<see cref="BotAddons.RefusesTrade"/>).</summary>
    public const string NotWithYou = "I don't trade with you.";

    public const string TooSlow = "Too slow, friend. The offer's off.";
    public const string ChangedMind = "Changed your mind? Another time, then.";

    private static void EndOffer(MarketOffer offer, string why)
    {
        DropOffer(offer);

        if (World.FindMobile(offer.Player) is PlayerMobile player && offer.Brain?.Body is { Deleted: false } bot)
        {
            NoteContact(player, offer.Brain, true, Core.TickCount, offer.Side, offer.Type, offer.Requested);

            if (offer.Restart && why == TooSlow)
            {
                why = RestartLapsed;
            }

            if (why != null && bot.Alive && !(offer.Unprompted && why == TooSlow))
            {
                MarketVoice.Tell(bot, player, why);
            }
        }

        Unhold(offer.Brain);
    }

    private static void Check(Deal deal)
    {
        var trade = deal.Trade;
        var player = deal.Player;
        var bot = deal.Bot;

        if (!trade.Valid)
        {
            // The player closed the window (ModernUO cancelled it): their goods are back already.
            Cancelled++;

            if (bot is { Deleted: false, Alive: true } && player is { Deleted: false, Alive: true } && player.NetState != null)
            {
                // Like a player would: the bot waits a little and offers the same deal again.
                var restart = TryRestart(deal, out var exhausted);

                if (restart != null)
                {
                    MarketVoice.Tell(bot, player, $"{TryAgain} {MarketVoice.DealHint}");
                }
                else
                {
                    MarketVoice.Tell(bot, player, exhausted ? RestartsUsed : ChangedMind);
                }
            }

            End(deal, false);
            return;
        }

        var why = StopReason(deal);

        if (why != null)
        {
            Cancel(deal, why);
            return;
        }

        if (!BotSideUnchanged(deal))
        {
            Cancel(deal, "Something's off with my side. Let's not.");
            return;
        }

        if (!trade.From.Accepted)
        {
            return;
        }

        var complaint = PlayerSideProblem(deal, out var itemFloor, out var tip);
        var gold = deal.Offer.Price + tip;

        if (complaint == null && !MarketPrices.IsInsideBounds(deal.Offer.Type, deal.Offer.Amount, deal.Offer.Price, itemFloor))
        {
            complaint = "Those are worth more than I offered. Take them back.";
        }

        // Whatever the player puts in (goods, or the gold for a bot's sale) must fit in the bot's
        // pack: what does not is dropped at its feet when the trade completes.
        if (complaint == null && !PackHolds(bot, deal.Trade.From, out var oneStack))
        {
            complaint = deal.Offer.Side == MarketSide.BotBuys
                ? oneStack ? "My pack's nearly full: put them in as one stack, please." : "My pack is too full for those."
                : oneStack ? "My pack's nearly full: put the gold in as one pile, please." : "My pack is too full to take your gold.";
        }

        var now = Core.TickCount;

        if (complaint == null && (gold > BudgetLeft(bot, true, now) || gold > BudgetLeft(player, false, now)))
        {
            complaint = "That's more trading than I can do this hour.";
        }

        if (complaint != null)
        {
            if (complaint != deal.LastComplaint)
            {
                deal.LastComplaint = complaint;
                MarketVoice.Tell(bot, player, complaint);
            }

            return;
        }

        // Too much gold may be a slip: the player's accept is taken back, and only a new one makes it a tip.
        if (tip > 0 && deal.TipAsked != tip)
        {
            deal.TipAsked = tip;
            trade.From.Accepted = false;
            trade.Update();
            MarketVoice.Tell(bot, player, TipQuestion(tip));
            return;
        }

        NoteSingleItems(deal);

        // Accept and complete in this same call: nothing runs between the checks above and the transfer.
        trade.To.Accepted = true;
        trade.Update();

        if (trade.Valid)
        {
            // ModernUO refused it (an item's own trade rule): the bot is not left accepting.
            trade.To.Accepted = false;
            return;
        }

        Completed++;
        CompletedGold += deal.Offer.Price;
        Spend(bot, true, now, gold);
        Spend(player, false, now, gold);
        OnCompleted(deal, now, (int)tip);
        End(deal, true);
    }

    /// <summary>What the bot says to gold over the price.</summary>
    public static string TipQuestion(long over) => $"That's {over} over. Is the rest for me?";

    // ---- Restarting after the player cancels ---------------------------------------

    private const int RestartSeconds = 20;
    private const int RestartsAllowed = 3;
    private const long RestartWindowMs = 10 * 60 * 1000;

    public const string TryAgain = "Want to try again?";
    public const string RestartsUsed = "Let's leave it there for now. Another time, friend.";
    public const string RestartLapsed = "No matter. Another time, then.";

    // Restarts offered per (player, bot): when each was offered.
    private static readonly Dictionary<(Serial Player, Serial Bot), List<long>> _restarts = new();

    // How many restarts this player had from this bot in the last 10 minutes.
    private static int RecentRestarts(Serial player, Serial bot, long now)
    {
        if (!_restarts.TryGetValue((player, bot), out var list))
        {
            return 0;
        }

        list.RemoveAll(at => now - at >= RestartWindowMs);

        if (list.Count == 0)
        {
            _restarts.Remove((player, bot));
        }

        return list.Count;
    }

    /// <summary>True while this bot declines new deals with this player: it has used up its restarts with them.</summary>
    public static bool Declines(Mobile bot, Mobile player) =>
        bot != null && player != null && RecentRestarts(player.Serial, bot.Serial, Core.TickCount) >= RestartsAllowed;

    /// <summary>
    /// After the player closed the trade window: the same deal (count, price, side) offered again
    /// for 20 s, the bot still held, if it still holds (goods, NPC bounds, purse, hourly caps) and
    /// the player has restarts left with this bot. Null otherwise; <paramref name="exhausted"/> =
    /// because the restarts are used up.
    /// </summary>
    private static MarketOffer TryRestart(Deal deal, out bool exhausted)
    {
        var old = deal.Offer;
        var brain = old.Brain;
        var bot = deal.Bot;
        var player = deal.Player;
        var now = Core.TickCount;
        exhausted = RecentRestarts(player.Serial, bot.Serial, now) >= RestartsAllowed;

        // A player who closed the window by walking off is not asked again.
        if (exhausted || BotAddons.RefusesTrade(brain, player) || !CanDeal(bot, player, MarketConfig.TradeWithPlayers) || !bot.InRange(player.Location, KeepRange) ||
            old.Price > BudgetLeft(bot, true, now) || old.Price > BudgetLeft(player, false, now))
        {
            return null;
        }

        List<Item> goods = null;

        if (old.Side == MarketSide.BotSells)
        {
            if (BlockedResale(brain, bot, old.Type, old.Amount) ||
                !TryPickGoods(brain, bot, old.Type, old.Amount, out goods, out var hue, out var quality, out var itemFloor) ||
                hue != old.Hue || quality != old.Quality || !MarketPrices.IsInsideBounds(old.Type, old.Amount, old.Price, itemFloor))
            {
                return null;
            }
        }
        else if (!MarketPrices.IsInsideBounds(old.Type, old.Amount, old.Price, 0) || !Affordable(brain, bot, old.Price) ||
                 MarketGoods.WantedAmount(brain, bot, old.Type) < old.Amount)
        {
            return null;
        }

        var offer = new MarketOffer
        {
            Brain = brain, Bot = bot.Serial, Player = player.Serial, Side = old.Side, Type = old.Type, Amount = old.Amount,
            Requested = old.Requested, Price = old.Price, Hue = old.Hue, Quality = old.Quality, Goods = goods,
            ExpiresAt = now + RestartSeconds * 1000L, Restart = true
        };

        if (!_restarts.TryGetValue((player.Serial, bot.Serial), out var list))
        {
            _restarts[(player.Serial, bot.Serial)] = list = new List<long>();
        }

        list.Add(now);

        _offersByPlayer[player.Serial] = offer;
        _offersByBot[bot.Serial] = offer;
        NoteContact(player, brain, true, now, offer.Side, offer.Type, offer.Requested);
        return offer;
    }

    /// <summary>Why the deal must stop now, or null.</summary>
    private static string StopReason(Deal deal)
    {
        var player = deal.Player;
        var bot = deal.Bot;

        if (Core.TickCount - deal.ExpiresAt >= 0)
        {
            return TooSlow;
        }

        if (player.Deleted || bot.Deleted || player.NetState == null || !player.Alive || !bot.Alive)
        {
            return "";
        }

        if (player.HasTrade)
        {
            return "You're trading with someone else. Another time.";
        }

        if (bot.Hidden || player.Map != bot.Map || player.Map == null || player.Map == Map.Internal ||
            !bot.InRange(player.Location, KeepRange) || !bot.CanSee(player))
        {
            return ChangedMind;
        }

        if (deal.Trade.To.Gold != 0 || deal.Trade.To.Plat != 0)
        {
            return "";
        }

        if (BotAddons.RefusesTrade(deal.Offer.Brain, player))
        {
            return NotWithYou;
        }

        return null;
    }

    private static bool BotSideUnchanged(Deal deal)
    {
        var cont = deal.Trade.To.Container;
        var check = deal.Trade.To.VirtualCheck;

        if (cont == null || cont.Deleted)
        {
            return false;
        }

        var count = 0;

        foreach (var item in cont.Items)
        {
            if (item == check)
            {
                continue;
            }

            count++;
            var found = false;

            foreach (var (staked, amount, hue) in deal.BotSide)
            {
                if (staked == item)
                {
                    found = !item.Deleted && item.Amount == amount && item.Hue == hue && item.Items.Count == 0;
                    break;
                }
            }

            if (!found)
            {
                return false;
            }
        }

        return count == deal.BotSide.Count;
    }

    // The goods must land in the bot's pack: whatever does not fit is dropped at its feet. This
    // follows how a finished trade adds each item (Mobile.AddToBackpack): the pack's item count
    // is checked for every stack, even one that then joins a stack already there.
    private static bool PackHolds(PlayerMobile bot, SecureTradeInfo info, out bool oneStackWouldFit)
    {
        oneStackWouldFit = false;
        var pack = bot.Backpack;

        if (pack == null)
        {
            return false;
        }

        int items = 0, weight = 0, stacks = 0;
        List<(Type, int)> kinds = null;
        Item first = null;

        foreach (var item in info.Container.Items)
        {
            if (item == info.VirtualCheck)
            {
                continue;
            }

            stacks++;
            first ??= item;
            var merges = item.Stackable && ((kinds ??= new List<(Type, int)>()).Contains((item.GetType(), item.Hue)) || JoinsAStack(pack, item));

            if (!pack.CheckHold(bot, item, false, true, items, weight))
            {
                // One stack of the same total would have fitted where these several do not.
                oneStackWouldFit = stacks > 1 && first.Stackable && pack.CheckHold(bot, first, false, true, 0, 0);
                return false;
            }

            if (!merges)
            {
                items += item.TotalItems + 1;
            }

            if (item.Stackable)
            {
                kinds!.Add((item.GetType(), item.Hue));
            }

            weight += item.TotalWeight + item.PileWeight;
        }

        return true;
    }

    // A stack in the pack this item would be added to (same kind, room left in it).
    /// <summary>True if the bot's pack could take every pile of its stake back (weight and item slots).</summary>
    private static bool StakeFitsBack(PlayerMobile bot, List<Item> stake)
    {
        var pack = bot.Backpack;

        if (pack == null)
        {
            return false;
        }

        int items = 0, weight = 0;
        var joins = JoinsAStack(pack, stake[0]);

        foreach (var pile in stake)
        {
            if (!pack.CheckHold(bot, pile, false, !joins, items, weight))
            {
                return false;
            }

            items += joins ? 0 : 1;
            weight += pile.PileWeight;
        }

        return true;
    }

    private static bool JoinsAStack(Container pack, Item item)
    {
        foreach (var other in pack.Items)
        {
            if (other.GetType() == item.GetType() && other.Hue == item.Hue && other.Stackable && other.Items.Count == 0 &&
                other.Amount + item.Amount <= 60000)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// What is wrong with the player's side, or null if it is exactly the deal, or the price and more:
    /// <paramref name="tip"/> is the gold over it. Without an add-on that keeps standings nobody would
    /// remember a gift, so only the exact price will do.
    /// </summary>
    private static string PlayerSideProblem(Deal deal, out long itemFloor, out long tip)
    {
        itemFloor = 0;
        tip = 0;
        var offer = deal.Offer;
        var info = deal.Trade.From;

        if (info.Gold != 0 || info.Plat != 0)
        {
            return "Gold coins only, please. No account gold.";
        }

        long gold = 0;
        long goods = 0;

        foreach (var item in info.Container.Items)
        {
            if (item == info.VirtualCheck)
            {
                continue;
            }

            if (offer.Side == MarketSide.BotSells)
            {
                if (item.GetType() != typeof(Gold) || item.Items.Count != 0)
                {
                    return "Just the gold, please.";
                }

                gold += item.Amount;
                continue;
            }

            if (item.GetType() != offer.Type || !MarketGoods.IsPlain(item) || item.Hue != offer.Hue ||
                MarketGoods.QualityOf(item) != offer.Quality)
            {
                return $"I only take plain {MarketGoods.NameOf(offer.Type)}.";
            }

            goods += item.Amount;
            itemFloor += MarketPrices.ItemFloor(item, item.Amount);
        }

        if (offer.Side == MarketSide.BotSells)
        {
            if (gold > offer.Price && gold <= int.MaxValue && BotAddons.StandingOf(offer.Brain, deal.Player) != null)
            {
                tip = gold - offer.Price;
                return null;
            }

            return gold == offer.Price ? null : $"That's not {offer.Price} gold.";
        }

        return goods == offer.Amount ? null : $"That's not {offer.Amount} {MarketGoods.NameOf(offer.Type)}.";
    }

    // Goods that don't stack are known one by one (stacks join others in the pack and are counted in units).
    // The completed trade empties its containers, so they are noted while they are still in it.
    private static void NoteSingleItems(Deal deal)
    {
        deal.Bought = null;

        if (deal.Offer.Side != MarketSide.BotBuys || MarketGoods.Stacks(deal.Offer.Type))
        {
            return;
        }

        deal.Bought = new List<Item>();

        foreach (var item in deal.Trade.From.Container.Items)
        {
            if (item != deal.Trade.From.VirtualCheck)
            {
                deal.Bought.Add(item);
            }
        }
    }

    // What a merchant just bought is its stock: it may sell it again.
    private static void NoteMerchantStock(Deal deal)
    {
        if (deal.Bought == null)
        {
            MarketGoods.NoteBought(deal.Bot, null, deal.Offer.Type, deal.Offer.Amount);
            return;
        }

        foreach (var item in deal.Bought)
        {
            if (!item.Deleted && item.Parent == deal.Bot.Backpack)
            {
                MarketGoods.NoteBought(deal.Bot, item, item.GetType(), item.Amount);
            }
        }
    }

    private static void OnCompleted(Deal deal, long now, int tip)
    {
        var offer = deal.Offer;
        var name = MarketGoods.NameOf(offer.Type);
        var botBought = offer.Side == MarketSide.BotBuys;

        MarketPrices.Record(offer.Type, offer.Amount, botBought, offer.Price);

        if (botBought)
        {
            if (offer.Brain.Profile.Job?.ToLowerInvariant() == "merchant")
            {
                NoteMerchantStock(deal);
            }

            offer.Brain.Profile.Remember($"Bought {offer.Amount} {name} from {deal.Player.Name} for {offer.Price}gp.");
        }
        else
        {
            _boughtFromBots[(deal.Player.Serial, offer.Type)] = now;

            foreach (var (item, amount, _) in deal.BotSide)
            {
                MarketGoods.NoteGone(deal.Bot, item, amount);
            }

            offer.Brain.Profile.Remember($"Sold {offer.Amount} {name} to {deal.Player.Name} for {offer.Price}gp.");
        }

        var lot = $"{offer.Amount} {MarketGoods.Plural(name, offer.Amount)}";
        BotEvents.RaisePlayerDeed(
            offer.Brain, deal.Player,
            new BotPlayerDeed(BotDeed.Traded, What: botBought ? $"you bought {lot} from them for {offer.Price} gold" : $"you sold them {lot} for {offer.Price} gold")
        );

        if (tip > 0)
        {
            // The tip came in with the price, in the pack: it goes to the bank, the price stays.
            BotEconomy.DepositExtraGold(deal.Bot, BotEconomy.PackGold(deal.Bot) - tip);
            BotEvents.RaisePlayerDeed(offer.Brain, deal.Player, new BotPlayerDeed(BotDeed.GaveGold, tip));
            logger.Information("Shardfolk.Market: {Player} tipped {Bot} {Gold}gp", deal.Player.Name, deal.Bot.Name, tip);
        }

        BotManager.SaveProfiles();
        MarketVoice.Say(
            offer.Brain, deal.Player,
            $"You just traded {lot} with {deal.Player.Name} for {offer.Price} gold{(tip > 0 ? ", and they left you a tip" : "")}.",
            tip > 0 ? "Most kind of you. Pleasure doing business." : "Pleasure doing business."
        );

        logger.Information(
            "Shardfolk.Market: {Bot} {Did} {Amount} {Item} {Dir} {Player} for {Price}gp",
            deal.Bot.Name, botBought ? "bought" : "sold", offer.Amount, offer.Type.Name, botBought ? "from" : "to",
            deal.Player.Name, offer.Price
        );
    }

    // ---- Ending -------------------------------------------------------------------

    private static void Cancel(Deal deal, string why)
    {
        var trade = deal.Trade;

        if (trade.Valid)
        {
            // A player who died mid-trade: their side goes to their corpse, as ModernUO's own cancel
            // before death would have dropped it there. A dead bot keeps its side (never its corpse,
            // where its bank gold would become loot); gold it staked goes back to its bank in End.
            ToCorpse(trade.From, deal.Player);
            trade.Cancel();
        }

        Cancelled++;

        if (!string.IsNullOrEmpty(why) && deal.Bot is { Deleted: false, Alive: true } && deal.Player is { Deleted: false })
        {
            MarketVoice.Tell(deal.Bot, deal.Player, why);
        }

        End(deal, false);
    }

    private static void ToCorpse(SecureTradeInfo info, Mobile m)
    {
        if (m == null || m.Alive || m.Corpse is not Container { Deleted: false } corpse || info?.Container == null)
        {
            return;
        }

        var items = info.Container.Items;

        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (i < items.Count && items[i] != info.VirtualCheck)
            {
                corpse.DropItem(items[i]);
            }
        }
    }

    private static void End(Deal deal, bool completed)
    {
        if (_dealsByBot.TryGetValue(deal.Bot.Serial, out var b) && b == deal)
        {
            _dealsByBot.Remove(deal.Bot.Serial);
        }

        if (_dealsByPlayer.TryGetValue(deal.Player.Serial, out var p) && p == deal)
        {
            _dealsByPlayer.Remove(deal.Player.Serial);
        }

        if (!completed && deal.Offer.Side == MarketSide.BotBuys && deal.Bot is { Deleted: false })
        {
            // The bot's stake came back to its pack as coins; bank what it does not keep on hand.
            BotEconomy.DepositExtraGold(deal.Bot, deal.Bot.Alive ? deal.Offer.Brain.Profile.GoldReserve : 0);
        }

        if (completed)
        {
            Linger(deal.Offer.Brain);
            return;
        }

        Unhold(deal.Offer.Brain);
    }

    // After a deal the bot stays put while it thanks the player (the LLM may take up to
    // llmWaitSeconds) and a little longer, so a quick "wts" for the rest finds it still there.
    internal const int LingerSeconds = 8;

    private static void Linger(BotBrain brain)
    {
        var bot = brain.Body;

        if (bot == null || !_held.Contains(bot.Serial))
        {
            return;
        }

        _lingerUntil[bot.Serial] = (brain, Core.TickCount + (MarketConfig.LlmWaitSeconds + LingerSeconds) * 1000L);
        StartWatch();
    }

    // Bots lingering after a deal: when they go back to their jobs.
    private static readonly Dictionary<Serial, (BotBrain Brain, long Until)> _lingerUntil = new();
    private static readonly List<Serial> _lingerScratch = new();

    private static void CheckLingering()
    {
        if (_lingerUntil.Count == 0)
        {
            return;
        }

        var now = Core.TickCount;
        _lingerScratch.Clear();

        foreach (var (serial, (_, until)) in _lingerUntil)
        {
            if (now - until >= 0)
            {
                _lingerScratch.Add(serial);
            }
        }

        foreach (var serial in _lingerScratch)
        {
            if (_lingerUntil.Remove(serial, out var entry))
            {
                Unhold(entry.Brain);
            }
        }

        _lingerScratch.Clear();
    }

    /// <summary>True while the bot stays put after a finished deal.</summary>
    public static bool IsLingering(Mobile bot) => bot != null && _lingerUntil.ContainsKey(bot.Serial);

    // ---- Brain lifecycle -------------------------------------------------------

    /// <summary>The bot is going away (deleted, retired, uninstalled): any trade of its is cancelled.</summary>
    public static void OnBrainStopped(BotBrain brain)
    {
        var serial = (Serial)brain.Profile.Serial;

        if (_offersByBot.TryGetValue(serial, out var offer))
        {
            EndOffer(offer, null);
        }

        if (_dealsByBot.TryGetValue(serial, out var deal))
        {
            Cancel(deal, null);
        }

        _lingerUntil.Remove(serial);

        if (_held.Remove(serial))
        {
            brain.ReleaseControl();
        }
    }

    // ---- Shared checks -------------------------------------------------------------

    /// <summary>Both can trade at all: alive, present, the player online and not hidden from the bot.</summary>
    public static bool CanDeal(PlayerMobile bot, PlayerMobile player, bool enabled) =>
        enabled && bot is { Deleted: false, Alive: true, Hidden: false } && player is { Deleted: false, Alive: true } &&
        player.NetState != null && bot.Map != null && bot.Map != Map.Internal && bot.Map == player.Map &&
        bot.CanSee(player) && !BotManager.IsBot(player);

    internal static void ClearForTests()
    {
        _keptGoods.Clear();
        _offersByPlayer.Clear();
        _offersByBot.Clear();
        _dealsByBot.Clear();
        _dealsByPlayer.Clear();
        _botBudgets.Clear();
        _playerBudgets.Clear();
        _boughtFromBots.Clear();
        _recent.Clear();
        _held.Clear();
        _restarts.Clear();
        _lingerUntil.Clear();
        _watch.Cancel();
        MarketVoice.ClearForTests();
        Completed = 0;
        CompletedGold = 0;
        Cancelled = 0;
    }

    /// <summary>Tests: one watchdog pass now.</summary>
    internal static void WatchForTests() => Watch();

    /// <summary>Tests: the lingering after a deal runs out now.</summary>
    internal static void EndLingerForTests(Mobile bot)
    {
        if (bot != null && _lingerUntil.TryGetValue(bot.Serial, out var entry))
        {
            _lingerUntil[bot.Serial] = (entry.Brain, Core.TickCount - 1);
        }
    }

    /// <summary>Tests: this player may not sell this type to bots for now (the 24 h rule).</summary>
    internal static bool SellBackBlockedForTests(Mobile player, Type type) => BlockedBuyBack(player, type, Core.TickCount);

    /// <summary>Tests: this player's open offer is gone (lapsed or turned down).</summary>
    internal static void DropOfferForTests(Mobile player)
    {
        if (_offersByPlayer.TryGetValue(player.Serial, out var offer))
        {
            DropOffer(offer);
        }
    }

    /// <summary>Tests: this bot's trade has run out of time.</summary>
    internal static void ExpireDealForTests(Mobile bot)
    {
        if (_dealsByBot.TryGetValue(bot.Serial, out var deal))
        {
            deal.ExpiresAt = Core.TickCount - 1;
        }
    }
}
