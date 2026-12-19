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
using Server.Logging;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class MarketChat
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(MarketChat));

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

    /// <summary>
    /// Player speech, before the core's chat. True if it was a market line and is handled. With
    /// trading on, every wts/wtb line is the market's: a bot answers it with an offer or the reason
    /// there is none, and it never goes on to ordinary chat.
    /// </summary>
    public static bool OnSpeech(Mobile speaker, string text)
    {
        if (!MarketConfig.TradeWithPlayers || speaker is not PlayerMobile player || !player.Alive)
        {
            return false;
        }

        if (IsYes(text))
        {
            return OnYes(player, text);
        }

        if (!IsMarketLine(text))
        {
            return false;
        }

        if (!TryParse(text, out var side, out var amount, out var type))
        {
            Reply(AnyBot(player, text), player, text, HowToLine);
            return true;
        }

        if (MarketTrade.TryGetDeal(player, out var trading))
        {
            Reply(trading, player, null, "Let's finish this trade first.");
            return true;
        }

        if (MarketTrade.PlayerBusy(player))
        {
            return true;
        }

        var brain = BotManager.PickListener(
            player,
            text,
            b => WhyNot(b, player, side, type) == null,
            ignoreReplyCooldown: true
        );

        if (brain == null)
        {
            if (MarketConfig.Log)
            {
                logger.Information(
                    "Shardfolk.Market: nobody took {Player}'s \"{Text}\": {Reasons}", player.Name, text, WhyNobody(player, text, side, type)
                );
            }

            var plural = MarketGoods.Plural(MarketGoods.NameOf(type), 2);
            Reply(
                AnyBot(player, text), player, text,
                side == MarketSide.BotBuys ? $"Nobody here is buying {plural} right now." : $"Nobody here has {plural} to sell right now."
            );
            return true;
        }

        var offer = MarketTrade.TryMakeOffer(brain, player, side, type, amount, out var refusal);

        if (offer == null)
        {
            Reply(brain, player, text, refusal ?? "I can't trade right now.");
            return true;
        }

        Announce(offer, player, $"{player.Name} says: {text}");
        return true;
    }

    public const string HowToLine = "Say it like \"wts 50 boards\" to sell or \"wtb 50 boards\" to buy.";

    private static bool OnYes(PlayerMobile player, string text)
    {
        if (MarketTrade.TryGetOffer(player, out var offer))
        {
            MarketTrade.Accept(player, offer);
            return true;
        }

        if (MarketTrade.TryGetDeal(player, out var trading))
        {
            Reply(trading, player, null, "The trade window's open: put yours in and accept.");
            return true;
        }

        // Right after a bot answered a wts/wtb: that bot says why nothing happens. A bare "deal"
        // is always a market word: the nearest bot answers it.
        if (MarketTrade.TryGetRecent(player, out var recent, out var hadOffer))
        {
            Reply(recent, player, null, NoOfferLine(hadOffer));
            return true;
        }

        if (IsDeal(text) && AnyBot(player, text) is { } anyone)
        {
            Reply(anyone, player, null, NoOfferLine(false));
            return true;
        }

        return false;
    }

    // The bot that would answer this line, interested in trading or not.
    private static BotBrain AnyBot(PlayerMobile player, string text) =>
        BotManager.PickListener(player, text, _ => true, ignoreReplyCooldown: true);

    private static void Reply(BotBrain brain, PlayerMobile player, string heard, string line)
    {
        if (brain?.Body is { Deleted: false, Alive: true })
        {
            MarketVoice.Say(brain, player, heard != null ? $"{player.Name} says: {heard}" : null, line);
        }
    }

    /// <summary>
    /// Null if this bot takes the player's wts/wtb; else why not, for the market log. side is the
    /// bot's side: a player's "wts" is the bot buying.
    /// </summary>
    internal static string WhyNot(BotBrain brain, PlayerMobile player, MarketSide side, Type type)
    {
        if (brain.Body is not { } bot)
        {
            return "no body";
        }

        if (brain.IsControlled && !MarketTrade.IsHeld(bot))
        {
            return $"busy ({brain.Activity})";
        }

        if (!bot.InRange(player.Location, MarketTrade.KeepRange))
        {
            return $"too far ({BotEconomy.Distance(bot.Location, player.Location)} tiles, offers need {MarketTrade.KeepRange})";
        }

        if (MarketTrade.IsBusyFor(bot, player))
        {
            return "in a deal with someone else";
        }

        if (MarketTrade.Declines(bot, player))
        {
            return "declines: restarts used up with this player";
        }

        if (side == MarketSide.BotBuys)
        {
            return MarketGoods.WantedAmount(brain, bot, type) > 0 ? null : MarketGoods.WhyNotWanted(brain, bot, type);
        }

        return MarketGoods.OwnGoodsOf(brain, bot, type).Count > 0 ? null : "has none of its own to sell";
    }

    // Every bot in earshot and why it did not take the line, then the player's own limits.
    private static string WhyNobody(PlayerMobile player, string text, MarketSide side, Type type)
    {
        var reasons = new List<string>();

        BotManager.PickListener(
            player, text,
            b =>
            {
                if (reasons.Count < 8)
                {
                    reasons.Add($"{b.Profile.Name}: {WhyNot(b, player, side, type) ?? "would take it"}");
                }

                return false;
            },
            ignoreReplyCooldown: true
        );

        if (reasons.Count == 0)
        {
            reasons.Add("no bot in earshot");
        }

        var now = Core.TickCount;
        var left = MarketTrade.BudgetLeft(player, false, now);

        if (left != long.MaxValue)
        {
            reasons.Add($"player's trade gold left this hour: {left}");
        }

        if (side == MarketSide.BotBuys && MarketTrade.BlockedBuyBack(player, type, now))
        {
            reasons.Add("player is under the sell-back rule for this item (bought it from a bot today)");
        }

        return string.Join("; ", reasons);
    }

    // The offer is said (phrased by the LLM if it keeps the count and gold); its 30 s start then.
    private static void Announce(MarketOffer offer, PlayerMobile player, string situation) =>
        MarketVoice.Say(
            offer.Brain, player, situation, OfferMeaning(offer, player, situation == null), dealHint: true,
            mustName: MarketVoice.ItemWord(offer.Type), stillWanted: () => MarketTrade.IsOpen(offer),
            onSaid: () => MarketTrade.StartOfferClock(offer), count: offer.Amount, gold: offer.Price
        );

    /// <summary>The canned offer line as said: count, total gold, "(say deal)".</summary>
    public static string OfferLine(MarketOffer offer, PlayerMobile player, bool unprompted) =>
        $"{OfferMeaning(offer, player, unprompted)} {MarketVoice.DealHint}";

    /// <summary>What an offer says, before "(say deal)": the count and the total gold.</summary>
    public static string OfferMeaning(MarketOffer offer, PlayerMobile player, bool unprompted)
    {
        var name = MarketGoods.Plural(MarketGoods.NameOf(offer.Type), offer.Amount);
        var what = offer.Quality == 2 ? $"{offer.Amount} exceptional {name}" : $"{offer.Amount} {name}";

        if (offer.Side == MarketSide.BotBuys)
        {
            return offer.Amount < offer.Requested
                ? $"I only need {offer.Amount}. I'll pay {offer.Price} gold for {what}."
                : $"I'll pay {offer.Price} gold for {what}.";
        }

        if (unprompted)
        {
            return $"{player.Name}, need {name}? {what} for {offer.Price} gold.";
        }

        return offer.Amount < offer.Requested
            ? $"I only have {offer.Amount}. {what} for {offer.Price} gold."
            : $"{what} for {offer.Price} gold.";
    }

    /// <summary>What a bot says to a "deal" with no offer open: its offer ran out, or it made none.</summary>
    public static string NoOfferLine(bool hadOffer) =>
        hadOffer
            ? "My offer ran out. Say wts or wtb again for a fresh one."
            : "There's no deal on the table. Say wts or wtb with an amount first.";

    /// <summary>"deal", "deal!", "it's a deal": the word only the market uses.</summary>
    public static bool IsDeal(string text) =>
        IsYes(text) && text.Contains("deal", StringComparison.OrdinalIgnoreCase);

    /// <summary>A line starting with the word wts or wtb.</summary>
    public static bool IsMarketLine(string text)
    {
        var t = text.AsSpan().TrimStart();

        return t.Length >= 3 && (t[..3].Equals("wts", StringComparison.OrdinalIgnoreCase) || t[..3].Equals("wtb", StringComparison.OrdinalIgnoreCase)) &&
               (t.Length == 3 || char.IsWhiteSpace(t[3]) || t[3] == ':');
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
        offer.Unprompted = true;
        Announce(offer, target, null);
    }

    public static void Forget(Serial bot) => _nextOfferCheck.Remove(bot);

    internal static void ClearForTests()
    {
        _nextOfferCheck.Clear();
        _playerOfferedAt.Clear();
    }
}
