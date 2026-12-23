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
using Server.Text;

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

        if (MarketRequests.OnAnswer(player, text))
        {
            return true;
        }

        if (IsYes(text))
        {
            return OnYes(player, text);
        }

        if (!IsMarketLine(text))
        {
            if (MarketRequests.IsRequestLine(player, text))
            {
                return false;
            }

            // A question about the world: the add-on that answers those has the line, but for what the market knows better.
            if (BotKnowledge.Ask(player, text, out _) is { } question)
            {
                if (question.Kind == BotQuestionKind.Price)
                {
                    // About the goods of the wts/wtb a moment ago it is price talk; about others it is not.
                    if (!MarketTrade.TryGetRecentTalk(player, out var talk) || talk.Type != question.Item)
                    {
                        return false;
                    }
                }
                else if (question.Kind == BotQuestionKind.WhoSells)
                {
                    if (question.Item is { } item && Sellers(player, item).Count > 0)
                    {
                        OnSaleQuestion(player, text, item);
                        return true;
                    }

                    if (!BotAddons.RefusesTrade(AnyBot(player, text), player))
                    {
                        return false;
                    }
                }
                else
                {
                    return false;
                }
            }

            // Right after a wts/wtb, "how much would you sell for?" is about that deal, not a survey.
            if (OnPriceTalk(player, text))
            {
                return true;
            }

            if (IsSaleQuestion(text, out var wanted))
            {
                OnSaleQuestion(player, text, wanted);
                return true;
            }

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
            var anyone = AnyBot(player, text);
            var grudge = BotAddons.RefusesTrade(anyone, player);

            // One of them would deal, but for what it is doing for someone else: it says so itself.
            if (!grudge && BusyTrader(player, text, side, type) is { Request: { } request } busy)
            {
                Reply(busy, player, null, BusyLine(request.Player.Name));
                return true;
            }

            Reply(
                anyone, player, text,
                grudge ? MarketTrade.NotWithYou :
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

    // ---- Who sells what ----------------------------------------------------------

    /// <summary>How many bots answer one "what's for sale" line.</summary>
    public const int MaxSaleAnswers = 3;

    // Seconds between those bots' answers, so they do not all type at once.
    private const double SaleAnswerGapSeconds = 1.5;

    public const string NobodySelling = "Nobody nearby has anything to sell right now.";

    // A line about buying from bots: one of these, in a question or from someone asking.
    private static readonly string[] SaleWords =
    {
        "for sale", "to sell", "selling", "who sells", "anyone sell", "anybody sell", "you sell", "do you sell",
        "does anyone sell", "do you have", "have you got", "got anything", "you got"
    };

    // A line that starts like this is the player talking about their own goods, not asking.
    private static readonly string[] OwnGoodsStarts = { "i ", "i'm ", "im ", "i've ", "ive ", "we ", "my " };

    /// <summary>
    /// "who has anything for sale", "what are you selling", "anything for sale?", "who sells iron
    /// ingots": a player asking what bots have to sell. <paramref name="type"/> is the item named,
    /// or null for anything. False for other lines, including a player saying what they sell.
    /// </summary>
    public static bool IsSaleQuestion(string text, out Type type)
    {
        type = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var t = Normalize(text).Trim();

        foreach (var start in OwnGoodsStarts)
        {
            if (t.StartsWith(start, StringComparison.Ordinal))
            {
                return false;
            }
        }

        if (!BotChat.ContainsAnyWord(t, SaleWords))
        {
            return false;
        }

        // "do you have", "you got" alone are too broad: they ask about goods only with "sale", "sell", an
        // item, or as the whole line ("what have you got?").
        var sells = t.Contains("sale", StringComparison.Ordinal) || t.Contains("sell", StringComparison.Ordinal) ||
                    t is "what have you got" or "what you got" or "what've you got" or "whatcha got" or "what do you have" or
                        "what have you got today" or "what do you have today";
        type = MarketGoods.FindItemIn(t);
        return sells || type != null;
    }

    /// <summary>
    /// Up to <see cref="MaxSaleAnswers"/> bots near the player that can sell now (nearest first) say
    /// what they carry and their ask, by the same rules as a real offer; else one bot says nobody
    /// has anything. Canned lines only: an LLM must not invent goods.
    /// </summary>
    private static void OnSaleQuestion(PlayerMobile player, string text, Type wanted)
    {
        var sellers = Sellers(player, wanted);

        if (sellers.Count == 0)
        {
            var anyone = AnyBot(player, text);
            var none = BotAddons.RefusesTrade(anyone, player) ? MarketTrade.NotWithYou :
                wanted == null
                ? NobodySelling
                : $"Nobody nearby has {MarketGoods.Plural(MarketGoods.NameOf(wanted), 2)} to sell right now.";
            Reply(anyone, player, null, none);
            return;
        }

        // The answer counts as an offer to this player: no bot pitches to them unasked for a while.
        _playerOfferedAt[player.Serial] = Core.TickCount;

        for (var i = 0; i < sellers.Count; i++)
        {
            var (brain, sales) = sellers[i];
            var line = SaleLine(sales);

            // What it names it keeps for the player, so an NPC sell trip doesn't take it first.
            for (var s = 0; s < Math.Min(sales.Count, SaleLineGoods); s++)
            {
                MarketTrade.KeepGoods(brain, sales[s].Type);
            }

            // Its own offer to this player is already open (an unasked pitch said a moment ago): that is its answer.
            if (MarketTrade.TryGetOffer(player, out var open) && open.Brain == brain && MarketTrade.IsOpen(open))
            {
                continue;
            }

            if (i == 0)
            {
                // The nearest seller opens the offer at once, so "deal" takes it.
                var offer = MarketTrade.TryMakeOffer(brain, player, MarketSide.BotSells, sales[0].Type, sales[0].Amount, out _);

                if (offer != null)
                {
                    Announce(offer, player, null, false); // canned: sale answers never go to the LLM
                }
                else
                {
                    Reply(brain, player, null, line);
                }

                continue;
            }

            Timer.StartTimer(
                TimeSpan.FromSeconds(SaleAnswerGapSeconds * i),
                () =>
                {
                    if (!player.Deleted && player.NetState != null)
                    {
                        Reply(brain, player, null, line);
                    }
                }
            );
        }
    }

    /// <summary>
    /// The bots near <paramref name="player"/> (within trading range, free to deal with them) that
    /// can sell now, nearest first, at most <see cref="MaxSaleAnswers"/>, each with what it has
    /// (only <paramref name="wanted"/> if given).
    /// </summary>
    public static List<(BotBrain Brain, List<MarketTrade.Sale> Sales)> Sellers(PlayerMobile player, Type wanted)
    {
        var found = new List<(int Distance, BotBrain Brain, List<MarketTrade.Sale> Sales)>();

        if (player?.Map == null || player.Map == Map.Internal)
        {
            return [];
        }

        foreach (var m in player.Map.GetMobilesInRange<PlayerMobile>(player.Location, MarketTrade.KeepRange))
        {
            if (m == player || BotManager.GetBrain(m) is not { } brain || !m.Alive ||
                brain.IsControlled && !MarketTrade.IsHeld(m) || MarketTrade.IsBusyFor(m, player) || MarketTrade.Declines(m, player) ||
                m.Combatant != null || brain.Request is { } request && request.Player != player || brain.IsAvoiding(player) ||
                BotAddons.RefusesTrade(brain, player))
            {
                continue;
            }

            var sales = MarketTrade.ForSale(brain, player);

            if (wanted != null)
            {
                sales.RemoveAll(s => s.Type != wanted);
            }

            if (sales.Count > 0)
            {
                found.Add((BotEconomy.Distance(player.Location, m.Location), brain, sales));
            }
        }

        found.Sort((a, b) => a.Distance.CompareTo(b.Distance));

        var result = new List<(BotBrain, List<MarketTrade.Sale>)>();

        for (var i = 0; i < found.Count && i < MaxSaleAnswers; i++)
        {
            result.Add((found[i].Brain, found[i].Sales));
        }

        return result;
    }

    /// <summary>How many kinds of goods <see cref="SaleLine"/> names.</summary>
    public const int SaleLineGoods = 2;

    /// <summary>
    /// "I've got 40 iron ingots for 199 gold (about 5 each). Say wtb 40 iron ingots." With a second
    /// kind of goods: "... and 1 fukiya for 17 gold. Say wtb 40 iron ingots."
    /// </summary>
    public static string SaleLine(List<MarketTrade.Sale> sales)
    {
        var first = sales[0];
        var line = $"I've got {Lot(first)}";

        if (sales.Count > 1)
        {
            line = $"{line} and {Lot(sales[1])}";
        }

        var name = MarketGoods.Plural(MarketGoods.NameOf(first.Type), first.Amount);
        return $"{line}. Say wtb {first.Amount} {name}.";

        static string Lot(MarketTrade.Sale s)
        {
            var what = $"{s.Amount} {MarketGoods.Plural(MarketGoods.NameOf(s.Type), s.Amount)} for {s.Price} gold";

            if (s.Amount == 1)
            {
                return what;
            }

            var each = s.Price / (double)s.Amount;
            var rounded = (long)Math.Round(each);
            return s.Price % s.Amount == 0 ? $"{what} ({rounded} each)" : $"{what} (about {rounded} each)";
        }
    }

    // ---- Claims about goods in LLM replies -------------------------------------------

    // Saying the bot has something: with an item named, a claim to have it.
    private static readonly string[] HaveWords =
    {
        "i have", "i've got", "ive got", "i got", "i've some", "ive some", "i might have", "i may have", "i carry",
        "got some", "have some", "plenty of", "i've plenty", "in stock"
    };

    // Saying the bot sells: a claim to have goods for sale, item named or not.
    private static readonly string[] SellWords =
    {
        "for sale", "to sell", "i'm selling", "im selling", "i am selling", "i sell", "i can sell", "i could sell",
        "selling some", "on sale", "in stock"
    };

    private static readonly string[] Negations =
    {
        "no", "not", "none", "don't", "dont", "haven't", "havent", "nothing", "never", "out of", "fresh out", "sold out",
        "have to", "got to"
    };

    /// <summary>
    /// Why an LLM chat reply must not be said because it claims goods the bot cannot sell, or null:
    /// "I have some boards" or "I might have boards for sale" from a bot with no tradeable surplus
    /// of boards, or "I have lots for sale" from a bot with nothing to sell. A line that denies
    /// having goods ("I'm out of ingots") is fine.
    /// </summary>
    public static string GoodsClaim(BotBrain brain, string reply)
    {
        if (brain?.Body is not { } bot || string.IsNullOrWhiteSpace(reply))
        {
            return null;
        }

        var t = Normalize(reply);

        if (BotChat.ContainsAnyWord(t, Negations))
        {
            return null;
        }

        var sells = BotChat.ContainsAnyWord(t, SellWords);
        var has = BotChat.ContainsAnyWord(t, HaveWords);

        if (!sells && !has)
        {
            return null;
        }

        var item = MarketGoods.FindItemIn(t);

        if (item != null)
        {
            return MarketTrade.TryQuoteSale(brain, bot, item, out _, out _)
                ? null
                : $"claims {MarketGoods.Plural(MarketGoods.NameOf(item), 2)} it has none of to sell";
        }

        return sells && MarketTrade.ForSale(brain).Count == 0 ? "claims goods for sale it does not have" : null;
    }

    // ---- Price talk ---------------------------------------------------------------

    /// <summary>How a counter-offer's number is meant: per item ("50 a board"), for the lot ("400 for the lot"), or unclear.</summary>
    public enum CounterKind
    {
        Either,
        PerItem,
        Total
    }

    /// <summary>
    /// Within 2 minutes of a bot answering this player's wts/wtb, about that same item and amount:
    /// a price question ("how much?") gets the bot's price as a real offer, and a counter-offer
    /// ("50 a board", "400 for the lot") gets the bot's price back as a real offer, with a canned
    /// line saying how it compares. The price is always the market's (its ask after Greed when the
    /// bot sells, its bid when it buys), so a counter-offer never moves it. False = not price talk.
    /// </summary>
    private static bool OnPriceTalk(PlayerMobile player, string text)
    {
        if (!MarketTrade.TryGetRecentTalk(player, out var talk))
        {
            return false;
        }

        var question = IsPriceQuestion(text);
        long number = 0;
        var kind = CounterKind.Either;

        if (!question && !TryParseCounter(text, out number, out kind))
        {
            return false;
        }

        if (MarketTrade.TryGetDeal(player, out var trading))
        {
            Reply(trading, player, null, "Let's finish this trade first.");
            return true;
        }

        var brain = talk.Brain;
        var offer = MarketTrade.TryMakeOffer(brain, player, talk.Side, talk.Type, talk.Amount, out var refusal);

        if (offer == null)
        {
            Reply(brain, player, text, refusal ?? "I can't trade right now.");
            return true;
        }

        if (question)
        {
            Announce(offer, player, $"{player.Name} asks: {text}");
            return true;
        }

        var theirs = CounterTotal(number, kind, offer.Amount, offer.Requested, offer.Price);

        // Canned, no LLM: the line names a price the player did not offer.
        MarketVoice.Say(
            offer.Brain, player, null, CounterLine(offer, player, theirs), dealHint: true, stillWanted: () => MarketTrade.IsOpen(offer),
            onSaid: () => MarketTrade.StartOfferClock(offer), count: offer.Amount, gold: offer.Price
        );
        return true;
    }

    /// <summary>The answer to a counter-offer of <paramref name="theirs"/> gold in all: how it compares, then the bot's own offer.</summary>
    public static string CounterLine(MarketOffer offer, PlayerMobile player, long theirs)
    {
        var meaning = OfferMeaning(offer, player, false);

        if (theirs == offer.Price)
        {
            return $"That works. {meaning}";
        }

        if (offer.Side == MarketSide.BotSells)
        {
            return theirs < offer.Price ? $"Can't go that low. {meaning}" : $"No need to pay that much. {meaning}";
        }

        return theirs > offer.Price ? $"Can't pay that much. {meaning}" : $"I'll pay more than that. {meaning}";
    }

    /// <summary>
    /// A counter-offer's gold for the whole offer: per item times the amount offered, or the total
    /// (scaled down when the bot offers fewer than were asked for). When the line does not say
    /// which, the reading nearer the bot's own price.
    /// </summary>
    public static long CounterTotal(long number, CounterKind kind, int amount, int requested, long price)
    {
        var perItem = number * amount;
        var total = requested > amount && requested > 0 ? number * amount / requested : number;

        return kind switch
        {
            CounterKind.PerItem => perItem,
            CounterKind.Total   => total,
            _                   => Ratio(perItem, price) <= Ratio(total, price) ? perItem : total
        };

        static double Ratio(long a, long b) => a <= 0 || b <= 0 ? double.MaxValue : Math.Max(a, b) / (double)Math.Min(a, b);
    }

    private static readonly string[] PriceQuestions =
    {
        "how much", "your price", "what price", "what's the price", "whats the price", "what is the price", "what do you want for", "what would you want",
        "what would you take", "what will you take", "what'll it cost", "what will it cost", "what does it cost",
        "what's it cost", "what would it cost", "what are you asking", "what're you asking", "what do you ask",
        "what would you pay", "what will you pay", "what'll you pay", "what do you pay", "what you paying", "what are you paying"
    };

    /// <summary>"how much?", "what's your price", "price?", "what would you pay": asking a bot for its price.</summary>
    public static bool IsPriceQuestion(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var t = Normalize(text);
        var bare = t.Trim().TrimEnd('?', '!', '.').Trim();
        return bare is "price" or "cost" or "how much" || BotChat.ContainsAnyWord(t, PriceQuestions);
    }

    private static readonly string[] PerItemWords = { "each", "apiece", "ea", "per" };

    private static readonly string[] TotalWords = { "total", "altogether", "lot", "all", "everything", "them", "those" };

    private static readonly string[] GoldWords = { "gold", "gp", "g", "coins", "coin" };

    // A word just after the number that makes it a price: "50 for", "50 then".
    private static readonly string[] CueAfter = { "for", "then", "and" };

    // A word just before the number that makes it a price: "for 50", "how about 50", "I'll give 50".
    private static readonly string[] CueBefore = { "for", "about", "take", "give", "pay", "it", "at", "offer", "do", "accept" };

    /// <summary>
    /// "50 a board", "50 each", "400 for the lot", "how about 45?", "500 gold": a counter-offer with
    /// one number (digits, "1,200" and "50gp" count) in a short line, and a word that makes it a
    /// price. False for other lines with a number ("I need 50 more").
    /// </summary>
    public static bool TryParseCounter(string text, out long number, out CounterKind kind)
    {
        number = 0;
        kind = CounterKind.Either;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var words = Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (words.Length is 0 or > 10)
        {
            return false;
        }

        var at = -1;
        var goldSuffix = false;

        for (var i = 0; i < words.Length; i++)
        {
            var w = words[i];

            if (w.AsSpan().IndexOfAnyInRange('0', '9') < 0)
            {
                continue;
            }

            var digits = 0;

            while (digits < w.Length && char.IsAsciiDigit(w[digits]))
            {
                digits++;
            }

            var suffix = w[digits..];

            // A second number, or a word like "5x" or "x2": not a counter-offer.
            if (at >= 0 || digits == 0 || suffix.Length > 0 && Array.IndexOf(GoldWords, suffix) < 0 || digits > 9)
            {
                return false;
            }

            at = i;
            goldSuffix = suffix.Length > 0;
            number = long.Parse(w.AsSpan(0, digits));
        }

        if (at < 0 || number <= 0)
        {
            return false;
        }

        var next = at + 1 < words.Length ? words[at + 1] : null;
        var after = next != null && Array.IndexOf(GoldWords, next) >= 0 ? at + 2 : at + 1;
        var perItem = false;
        var total = false;

        for (var i = 0; i < words.Length; i++)
        {
            perItem |= Array.IndexOf(PerItemWords, words[i]) >= 0;
            total |= Array.IndexOf(TotalWords, words[i]) >= 0;
        }

        // "50 a board", "50 gold an ingot".
        if (after + 1 < words.Length && words[after] is "a" or "an" && words[after + 1] is not ("lot" or "total" or "deal"))
        {
            perItem = true;
        }

        var cue = goldSuffix || perItem || total || words.Length == 1 ||
                  next != null && (Array.IndexOf(GoldWords, next) >= 0 || Array.IndexOf(CueAfter, next) >= 0) ||
                  at > 0 && Array.IndexOf(CueBefore, words[at - 1]) >= 0;

        if (!cue)
        {
            return false;
        }

        kind = perItem == total ? CounterKind.Either : perItem ? CounterKind.PerItem : CounterKind.Total;
        return true;
    }

    // Lower case, straight apostrophes, digit groups joined ("1,200"), punctuation as spaces.
    private static string Normalize(string text)
    {
        using var sb = ValueStringBuilder.Create(text.Length);

        for (var i = 0; i < text.Length; i++)
        {
            var c = char.ToLowerInvariant(text[i]);

            if (c is '\u2019' or '\u2018')
            {
                c = '\'';
            }

            if (c == ',' && i > 0 && i + 1 < text.Length && char.IsAsciiDigit(text[i - 1]) && char.IsAsciiDigit(text[i + 1]))
            {
                continue;
            }

            sb.Append(char.IsLetterOrDigit(c) || c == '\'' ? c : ' ', 1);
        }

        return sb.ToString();
    }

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

    // The bot that would take this wts/wtb if it were not on a request for another player.
    private static BotBrain BusyTrader(PlayerMobile player, string text, MarketSide side, Type type) =>
        BotManager.PickListener(
            player, text,
            b => b.Request is { } request && request.Player != player && WhyNot(b, player, side, type, ignoreRequest: true) == null,
            ignoreReplyCooldown: true
        );

    /// <summary>What a bot on a request for another player ({0}) says to a wts/wtb it would otherwise take.</summary>
    internal static readonly string[] BusyLines =
    {
        "I'm with {0} just now.",
        "Not just now, I promised {0} my time.",
        "I can't trade right now, I'm helping {0}."
    };

    private static string BusyLine(string other) => string.Format(BusyLines[Utility.Random(BusyLines.Length)], other);

    private static void Reply(BotBrain brain, PlayerMobile player, string heard, string line)
    {
        if (brain?.Body is { Deleted: false, Alive: true })
        {
            MarketVoice.Say(brain, player, heard != null ? $"{player.Name} says: {heard}" : null, line);
        }
    }

    /// <summary>
    /// Null if this bot takes the player's wts/wtb; else why not, for the market log. side is the
    /// bot's side: a player's "wts" is the bot buying. <paramref name="ignoreRequest"/>: as if it were not
    /// on a request for another player.
    /// </summary>
    internal static string WhyNot(BotBrain brain, PlayerMobile player, MarketSide side, Type type, bool ignoreRequest = false)
    {
        if (brain.Body is not { } bot)
        {
            return "no body";
        }

        if (brain.IsControlled && !MarketTrade.IsHeld(bot))
        {
            return $"busy ({brain.Activity})";
        }

        if (!ignoreRequest && brain.Request is { } request && request.Player != player)
        {
            return $"on a request for {request.Player.Name}";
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

        if (BotAddons.RefusesTrade(brain, player))
        {
            return "will not trade with this player";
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

    // The offer is said (phrased by the LLM if it keeps the count and gold; a null situation is
    // always the plain line); its 30 s start then. With no situation it is unprompted unless told.
    private static void Announce(MarketOffer offer, PlayerMobile player, string situation, bool? unprompted = null) =>
        MarketVoice.Say(
            offer.Brain, player, situation, OfferMeaning(offer, player, unprompted ?? situation == null), dealHint: true,
            mustName: MarketVoice.ItemWord(offer.Type), stillWanted: () => MarketTrade.IsOpen(offer),
            onSaid: () => MarketTrade.StartOfferClock(offer), count: offer.Amount, gold: offer.Price
        );

    /// <summary>The offer in the bot's plain words, never the LLM's: the answer to a request.</summary>
    internal static void AnnouncePlain(MarketOffer offer, PlayerMobile player) => Announce(offer, player, null, false);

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

        if (!brain.RollChattiness() || brain.Request != null || MarketTrade.IsBusy(bot) || bot.Map == null || bot.Map == Map.Internal)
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
                !MarketTrade.TryGetOffer(m, out _) && !brain.IsAvoiding(m) && !BotAddons.RefusesTrade(brain, m) &&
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
        MarketRequests.ClearForTests();
    }
}
