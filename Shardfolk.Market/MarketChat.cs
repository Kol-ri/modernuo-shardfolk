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
                return false;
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

            BotManager.Say(brain, refusal, player);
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

    private static void Announce(MarketOffer offer, PlayerMobile player, bool unprompted)
    {
        var name = MarketGoods.NameOf(offer.Type);
        var what = offer.Quality == 2 ? $"exceptional {name}" : name;

        if (offer.Side == MarketSide.BotBuys)
        {
            BotManager.Say(offer.Brain, $"I'll give you {offer.Price} gold for {offer.Amount} {what}. Say yes to trade.", player, holdReplies: false);
        }
        else if (unprompted)
        {
            BotManager.Say(offer.Brain, $"{player.Name}, need {what}? {offer.Amount} for {offer.Price} gold. Say deal to trade.", player, holdReplies: false);
        }
        else
        {
            BotManager.Say(offer.Brain, $"I can sell you {offer.Amount} {what} for {offer.Price} gold. Say deal to trade.", player, holdReplies: false);
        }
    }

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
        var space = rest.IndexOf(' ');
        var first = space > 0 ? rest[..space] : rest;

        // "-5", "5x", "1e3": a first word with a digit in it must be a plain amount.
        if (first.IndexOfAnyInRange('0', '9') >= 0 && !IsDigits(first))
        {
            return false;
        }


        if (space > 0 && IsDigits(rest[..space]))
        {
            if (!int.TryParse(rest[..space], out amount) || amount <= 0 || amount > MarketPrices.MaxAmount)
            {
                return false;
            }

            rest = rest[(space + 1)..].Trim();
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
