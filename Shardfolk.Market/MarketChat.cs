// =====================================================================================
//  Shardfolk.Market / MarketChat.cs
//
//  "wts <amount> <item>" (the player wants to sell) and "wtb <amount> <item>" (wants to
//  buy), said near bots, get one offer from one bot (the core's one-bot routing: a bot
//  named in the line, else the bot the player is talking with, else the nearest that can
//  deal). "yes" or "deal" while that offer is open opens the secure trade. Bots with spare
//  goods also offer them now and then to a player standing close by, by their Chattiness.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class MarketChat
{
    // A bot that offered on its own waits this long before the next unprompted offer.
    private const int OfferCooldownMs = 15 * 60 * 1000;

    // How often a bot considers an unprompted offer.
    private const int OfferCheckMs = 60 * 1000;

    // Unprompted offers go to a player within this many tiles.
    private const int OfferRange = 5;

    // A player gets at most one unprompted offer from any bot in this long.
    private const int PlayerOfferCooldownMs = 5 * 60 * 1000;

    private static readonly Dictionary<Serial, long> _nextOfferCheck = new();
    private static readonly Dictionary<Serial, long> _playerOfferedAt = new();

    /// <summary>Player speech, before the core's chat. True if it was a market line and is handled.</summary>
    public static bool OnSpeech(Mobile speaker, string text)
    {
        if (!MarketConfig.TradeWithPlayers || speaker is not PlayerMobile player || !player.Alive)
        {
            return false;
        }

        if (IsYes(text))
        {
            if (!MarketTrade.TryGetOffer(player, out var offer))
            {
                // A yes right after a bot answered a wts/wtb: say why nothing happens, not silence.
                if (!MarketTrade.TryGetRecent(player, out var recent, out var hadOffer))
                {
                    return false;
                }

                BotManager.Say(recent, NoOfferLine(hadOffer), player, holdReplies: false);
                return true;
            }

            MarketTrade.Accept(player, offer);
            return true;
        }

        if (!TryParse(text, out var side, out var amount, out var type))
        {
            return false;
        }

        if (MarketTrade.PlayerBusy(player))
        {
            return true;
        }

        var brain = BotManager.PickListener(
            player,
            text,
            b => !b.IsControlled && b.Body is { } body && !MarketTrade.IsBusy(body) && Interested(b, body, side, type)
        );

        if (brain == null)
        {
            return false;
        }

        var offer2 = MarketTrade.TryMakeOffer(brain, player, side, type, amount, out var refusal);

        if (offer2 == null)
        {
            if (refusal == null)
            {
                return false;
            }

            BotManager.Say(brain, refusal, player, holdReplies: false);
            return true;
        }

        Announce(offer2, player, false);
        return true;
    }

    // side is the bot's side: a player's "wts" is the bot buying.
    private static bool Interested(BotBrain brain, PlayerMobile bot, MarketSide side, Type type) =>
        side == MarketSide.BotBuys
            ? MarketGoods.WantedAmount(brain, bot, type) > 0
            : MarketGoods.OwnGoodsOf(brain, bot, type).Count > 0;

    private static void Announce(MarketOffer offer, PlayerMobile player, bool unprompted) =>
        BotManager.Say(offer.Brain, OfferLine(offer, player, unprompted), player, holdReplies: false);

    /// <summary>What the bot says for an offer: the count, the total gold and "(say deal)".</summary>
    public static string OfferLine(MarketOffer offer, PlayerMobile player, bool unprompted)
    {
        var name = MarketGoods.Plural(MarketGoods.NameOf(offer.Type), offer.Amount);
        var what = offer.Quality == 2 ? $"{offer.Amount} exceptional {name}" : $"{offer.Amount} {name}";

        if (offer.Side == MarketSide.BotBuys)
        {
            return offer.Amount < offer.Requested
                ? $"I only need {offer.Amount}. I'll pay {offer.Price} gold for {what} (say deal)."
                : $"I'll pay {offer.Price} gold for {what} (say deal).";
        }

        if (unprompted)
        {
            return $"{player.Name}, need {name}? {what} for {offer.Price} gold (say deal).";
        }

        return offer.Amount < offer.Requested
            ? $"I only have {offer.Amount}. {what} for {offer.Price} gold (say deal)."
            : $"{what} for {offer.Price} gold (say deal).";
    }

    /// <summary>What a bot says to a "deal" with no offer open: its offer ran out, or it made none.</summary>
    public static string NoOfferLine(bool hadOffer) =>
        hadOffer
            ? "My offer ran out. Say wts or wtb again for a fresh one."
            : "There's no deal on the table. Say wts or wtb with an amount first.";

    /// <summary>"yes", "deal", "ok", "sure", "yes deal", "deal!" - the whole line.</summary>
    public static bool IsYes(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var t = text.Trim().TrimEnd('!', '.').Trim().ToLowerInvariant();
        return t is "yes" or "deal" or "ok" or "okay" or "sure" or "yes deal" or "ok deal" or "it's a deal" or "its a deal";
    }

    /// <summary>
    /// "wts 100 iron ingots" / "wtb longsword": the bot's side (wts = the bot buys), the amount
    /// (1 if left out) and the item type. False if the line is not one, or names no traded item.
    /// </summary>
    public static bool TryParse(string text, out MarketSide side, out int amount, out Type type)
    {
        side = default;
        amount = 1;
        type = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var span = text.AsSpan().Trim();

        if (span.Length < 5)
        {
            return false;
        }

        var head = span[..3];

        if (head.Equals("wts", StringComparison.OrdinalIgnoreCase))
        {
            side = MarketSide.BotBuys;
        }
        else if (head.Equals("wtb", StringComparison.OrdinalIgnoreCase))
        {
            side = MarketSide.BotSells;
        }
        else
        {
            return false;
        }

        var rest = span[3..];

        if (rest.Length == 0 || !char.IsWhiteSpace(rest[0]) && rest[0] != ':')
        {
            return false;
        }

        rest = rest.TrimStart(':').Trim();

        // The amount may come first ("wts 50 iron ingots") or last ("wts iron ingots 50"); any
        // other word with a digit in it ("-5", "5x", a second number) makes the line not a trade.
        var firstSpace = rest.IndexOf(' ');
        var lastSpace = rest.LastIndexOf(' ');
        var first = firstSpace > 0 ? rest[..firstSpace] : rest;
        var last = lastSpace > 0 ? rest[(lastSpace + 1)..] : ReadOnlySpan<char>.Empty;
        ReadOnlySpan<char> number = default;

        if (firstSpace > 0 && IsDigits(first))
        {
            number = first;
            rest = rest[(firstSpace + 1)..].Trim();
        }
        else if (lastSpace > 0 && IsDigits(last))
        {
            number = last;
            rest = rest[..lastSpace].Trim();
        }

        if (rest.IndexOfAnyInRange('0', '9') >= 0)
        {
            return false;
        }

        if (!number.IsEmpty && (!int.TryParse(number, out amount) || amount <= 0 || amount > MarketPrices.MaxAmount))
        {
            return false;
        }

        return MarketGoods.TryFindType(rest.ToString(), out type);
    }

    private static bool IsDigits(ReadOnlySpan<char> s)
    {
        foreach (var c in s)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return s.Length > 0;
    }

    // ---- Unprompted offers --------------------------------------------------------

    /// <summary>On a bot's think: now and then, a bot with spare goods offers some to a player close by.</summary>
    public static void MaybeOffer(BotBrain brain, PlayerMobile bot)
    {
        if (!MarketConfig.TradeWithPlayers)
        {
            return;
        }

        var now = Core.TickCount;

        if (_nextOfferCheck.TryGetValue(bot.Serial, out var next) && now - next < 0)
        {
            return;
        }

        _nextOfferCheck[bot.Serial] = now + OfferCheckMs + Utility.Random(OfferCheckMs);

        if (!brain.RollChattiness() || MarketTrade.IsBusy(bot) || bot.Map == null || bot.Map == Map.Internal)
        {
            return;
        }

        var job = brain.Profile.Job?.ToLowerInvariant();

        if (job is not ("crafter" or "miner" or "merchant"))
        {
            return;
        }

        PlayerMobile target = null;

        foreach (var m in bot.Map.GetMobilesInRange<PlayerMobile>(bot.Location, OfferRange))
        {
            if (m != bot && MarketTrade.CanDeal(bot, m, true) && !MarketTrade.PlayerBusy(m) && brain.CanReply(m) &&
                !MarketTrade.TryGetOffer(m, out _) &&
                (!_playerOfferedAt.TryGetValue(m.Serial, out var at) || now - at >= PlayerOfferCooldownMs))
            {
                target = m;
                break;
            }
        }

        if (target == null)
        {
            return;
        }

        var goods = MarketGoods.AllOwnGoods(brain, bot);

        if (goods.Count == 0)
        {
            return;
        }

        var item = goods[Utility.Random(goods.Count)];
        var type = item.GetType();
        var amount = MarketGoods.Stacks(type) ? Math.Min(item.Amount, 100) : 1;

        if (job == "merchant" && MarketGoods.Stacks(type))
        {
            amount = Math.Min(amount, MarketGoods.BoughtUnits(bot, type));
        }

        if (amount <= 0)
        {
            return;
        }

        var offer = MarketTrade.TryMakeOffer(brain, target, MarketSide.BotSells, type, amount, out _);

        if (offer == null)
        {
            return;
        }

        _nextOfferCheck[bot.Serial] = now + OfferCooldownMs;
        _playerOfferedAt[target.Serial] = now;
        Announce(offer, target, true);
    }

    public static void Forget(Serial bot) => _nextOfferCheck.Remove(bot);

    internal static void ClearForTests()
    {
        _nextOfferCheck.Clear();
        _playerOfferedAt.Clear();
    }
}
