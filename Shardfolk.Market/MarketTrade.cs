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
//  side is put back in its pack on its first think (SweepLeftovers).
// =====================================================================================

using System;
using System.Collections.Generic;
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
    private const int OpenRange = 3;
    private const int KeepRange = 8;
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

        public string LastComplaint;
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
    private static readonly HashSet<Serial> _swept = new();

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

    private static bool BlockedBuyBack(Mobile player, Type type, long now) =>
        _boughtFromBots.TryGetValue((player.Serial, type), out var at) && now - at < BuyBackBlockMs;

    // ---- State --------------------------------------------------------------------

    public static bool IsBusy(Mobile bot) =>
        bot != null && (_dealsByBot.ContainsKey(bot.Serial) || _offersByBot.TryGetValue(bot.Serial, out var o) && Core.TickCount - o.ExpiresAt < 0);

    public static bool PlayerBusy(Mobile player) =>
        player != null && (_dealsByPlayer.ContainsKey(player.Serial) || player.HasTrade);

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

    // A "yes" this soon after a bot answered a wts/wtb, with no offer open, gets told why.
    private const int RecentMs = 2 * 60 * 1000;

    private static readonly Dictionary<Serial, (BotBrain Brain, long At, bool HadOffer)> _recent = new();

    private static void NoteContact(PlayerMobile player, BotBrain brain, bool hadOffer, long now) =>
        _recent[player.Serial] = (brain, now, hadOffer);

    /// <summary>
    /// The bot that last answered this player's wts/wtb within 2 minutes, and whether that answer
    /// was an offer (now lapsed or taken) or a refusal. False if none.
    /// </summary>
    public static bool TryGetRecent(Mobile player, out BotBrain brain, out bool hadOffer)
    {
        brain = null;
        hadOffer = false;

        if (!_recent.TryGetValue(player.Serial, out var r))
        {
            return false;
        }

        if (Core.TickCount - r.At >= RecentMs || r.Brain.Body is not { Deleted: false })
        {
            _recent.Remove(player.Serial);
            return false;
        }

        brain = r.Brain;
        hadOffer = r.HadOffer;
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

        if (!MarketConfig.TradeWithPlayers || bot == null || player == null || type == null ||
            !CanDeal(bot, player, MarketConfig.TradeWithPlayers) || IsBusy(bot) || PlayerBusy(player))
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
                NoteContact(player, brain, false, now);
            }

            return null;
        }

        if (_offersByPlayer.TryGetValue(player.Serial, out var old))
        {
            DropOffer(old);
        }

        _offersByPlayer[player.Serial] = offer;
        _offersByBot[bot.Serial] = offer;
        NoteContact(player, brain, true, now);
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
            Requested = amount, Price = price, Hue = 0, Quality = PlainQuality(type), ExpiresAt = now + OfferSeconds * 1000L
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

        var price = quote.Ask;

        if (price > int.MaxValue || price > BudgetLeft(bot, true, now) || price > BudgetLeft(player, false, now))
        {
            refusal = $"{take} {MarketGoods.Plural(name, take)} would be {price} gold, more trading than I can do this hour.";
            return null;
        }

        return new MarketOffer
        {
            Brain = brain, Bot = bot.Serial, Player = player.Serial, Side = MarketSide.BotSells, Type = type, Amount = take,
            Requested = amount, Price = price, Hue = hue, Quality = quality, Goods = goods, ExpiresAt = now + OfferSeconds * 1000L
        };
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

    // Same rule as player-vendor buying: pack and bank, keeping a quarter of the reserve.
    private static bool Affordable(BotBrain brain, PlayerMobile bot, long price)
    {
        var gold = (long)BotEconomy.PackGold(bot) + Banker.GetBalance(bot);
        return gold >= price && gold - price >= brain.Profile.GoldReserve / 4;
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

        if (bot == null || bot.Serial != offer.Bot || brain.IsControlled)
        {
            return;
        }

        void Fail(string line) => BotManager.Say(brain, line, player, holdReplies: false);

        if (!CanDeal(bot, player, true) || PlayerBusy(player) || _dealsByBot.ContainsKey(bot.Serial))
        {
            Fail("Not now, sorry.");
            return;
        }

        if (!bot.InRange(player.Location, OpenRange))
        {
            Fail("Come a little closer and say yes again.");
            NoteContact(player, brain, true, Core.TickCount);
            _offersByPlayer[player.Serial] = offer;
            _offersByBot[bot.Serial] = offer;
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

        brain.TakeControl($"trading with {player.Name}");
        bot.Direction = bot.GetDirectionTo(player);
        BotManager.Say(
            brain,
            offer.Side == MarketSide.BotSells
                ? $"There you go. Put in {offer.Price} gold coins and accept."
                : $"Put in the {offer.Amount} {MarketGoods.NameOf(offer.Type)} and accept.",
            player,
            holdReplies: false
        );

        StartWatch();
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

        if (_dealsByBot.Count == 0)
        {
            _watch.Cancel();
        }
    }

    private static void Check(Deal deal)
    {
        var trade = deal.Trade;
        var player = deal.Player;
        var bot = deal.Bot;

        if (!trade.Valid)
        {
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

        var complaint = PlayerSideProblem(deal, out var itemFloor);

        if (complaint == null && !MarketPrices.IsInsideBounds(deal.Offer.Type, deal.Offer.Amount, deal.Offer.Price, itemFloor))
        {
            complaint = "Those are worth more than I offered. Take them back.";
        }

        if (complaint == null && deal.Offer.Side == MarketSide.BotBuys && !PackHolds(bot, deal.Trade.From))
        {
            complaint = "My pack is too full for those.";
        }

        var now = Core.TickCount;

        if (complaint == null && (deal.Offer.Price > BudgetLeft(bot, true, now) || deal.Offer.Price > BudgetLeft(player, false, now)))
        {
            complaint = "That's more trading than I can do this hour.";
        }

        if (complaint != null)
        {
            if (complaint != deal.LastComplaint)
            {
                deal.LastComplaint = complaint;
                bot.SayTo(player, complaint);
            }

            return;
        }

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
        Spend(bot, true, now, deal.Offer.Price);
        Spend(player, false, now, deal.Offer.Price);
        OnCompleted(deal, now);
        End(deal, true);
    }

    /// <summary>Why the deal must stop now, or null.</summary>
    private static string StopReason(Deal deal)
    {
        var player = deal.Player;
        var bot = deal.Bot;

        if (Core.TickCount - deal.ExpiresAt >= 0)
        {
            return "Took too long. Maybe later.";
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
            return "";
        }

        if (deal.Trade.To.Gold != 0 || deal.Trade.To.Plat != 0)
        {
            return "";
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

    // The goods must fit in the bot's pack: a full pack would drop them at its feet.
    private static bool PackHolds(PlayerMobile bot, SecureTradeInfo info)
    {
        var pack = bot.Backpack;

        if (pack == null)
        {
            return false;
        }

        int items = 0, weight = 0;

        foreach (var item in info.Container.Items)
        {
            if (item == info.VirtualCheck)
            {
                continue;
            }

            if (!pack.CheckHold(bot, item, false, true, items, weight))
            {
                return false;
            }

            items += item.TotalItems + 1;
            weight += item.TotalWeight + item.PileWeight;
        }

        return true;
    }

    /// <summary>What is wrong with the player's side, or null if it is exactly the deal.</summary>
    private static string PlayerSideProblem(Deal deal, out long itemFloor)
    {
        itemFloor = 0;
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
            return gold == offer.Price ? null : $"That's not {offer.Price} gold.";
        }

        return goods == offer.Amount ? null : $"That's not {offer.Amount} {MarketGoods.NameOf(offer.Type)}.";
    }

    private static void OnCompleted(Deal deal, long now)
    {
        var offer = deal.Offer;
        var name = MarketGoods.NameOf(offer.Type);
        var botBought = offer.Side == MarketSide.BotBuys;

        MarketPrices.Record(offer.Type, offer.Amount, botBought, offer.Price);

        if (botBought)
        {
            if (offer.Brain.Profile.Job?.ToLowerInvariant() == "merchant")
            {
                MarketGoods.NoteBought(deal.Bot, null, offer.Type, offer.Amount);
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

        BotManager.SaveProfiles();
        BotManager.Say(offer.Brain, "Pleasure doing business.", deal.Player, holdReplies: false);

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
            deal.Bot.SayTo(deal.Player, why);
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

        deal.Offer.Brain.ReleaseControl();
    }

    // ---- Brain lifecycle -------------------------------------------------------

    /// <summary>The bot is going away (deleted, retired, uninstalled): any trade of its is cancelled.</summary>
    public static void OnBrainStopped(BotBrain brain)
    {
        var serial = (Serial)brain.Profile.Serial;

        if (_offersByBot.TryGetValue(serial, out var offer))
        {
            DropOffer(offer);
        }

        if (_dealsByBot.TryGetValue(serial, out var deal))
        {
            Cancel(deal, null);
        }

        _swept.Remove(serial);
    }

    /// <summary>
    /// First think of a bot since start-up: a trade container left on it by a crash or a save
    /// taken mid-trade is emptied into its pack and removed.
    /// </summary>
    public static void SweepLeftovers(PlayerMobile bot)
    {
        if (!_swept.Add(bot.Serial) || _dealsByBot.ContainsKey(bot.Serial))
        {
            return;
        }

        for (var i = bot.Items.Count - 1; i >= 0; i--)
        {
            if (i >= bot.Items.Count || bot.Items[i] is not SecureTradeContainer cont || cont.Trade?.Valid == true)
            {
                continue;
            }

            for (var j = cont.Items.Count - 1; j >= 0; j--)
            {
                if (j < cont.Items.Count && cont.Items[j] is not VirtualCheck)
                {
                    bot.AddToBackpack(cont.Items[j]);
                }
            }

            logger.Information("Shardfolk.Market: {Bot} had a trade container left from before a restart; its goods are back in its pack", bot.Name);
            cont.Delete();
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
        _offersByPlayer.Clear();
        _offersByBot.Clear();
        _dealsByBot.Clear();
        _dealsByPlayer.Clear();
        _botBudgets.Clear();
        _playerBudgets.Clear();
        _boughtFromBots.Clear();
        _swept.Clear();
        _recent.Clear();
        _watch.Cancel();
        Completed = 0;
        CompletedGold = 0;
        Cancelled = 0;
    }

    /// <summary>Tests: one watchdog pass now.</summary>
    internal static void WatchForTests() => Watch();
}
