// =====================================================================================
//  Shardfolk.Market / MarketRequests.cs
//
//  "Bob, sell me 50 boards" and "buy my hides", asked of one bot in plain words (another
//  add-on, Mind, reads them), are that bot's wtb and wts: its own goods, prices and secure
//  trade. With no amount it asks how many. A bot with none of the goods names a bot shop
//  that stocks them and, if it may lead the player there, offers to; else it gives directions.
//  Every line is canned. Also the places called "Briar's shop". Game loop only, nothing saved.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Mobiles;
using Server.Multis;

namespace Server.Shardfolk;

public static class MarketRequests
{
    // An answer to "How many?" or "Shall I take you there?" counts for this long.
    private const int PendingMs = 60 * 1000;
    private const int MaxPending = 256;

    // Shop is null for "How many?".
    private sealed record Pending(BotBrain Brain, BotRequestKind Kind, string Item, BotPlace? Shop, long Until);

    private static readonly Dictionary<Serial, Pending> _pending = new();

    internal static void ClearForTests() => _pending.Clear();

    private static readonly string[] NoWords = { "no", "no thanks", "no thank you", "nah", "nope", "not now", "never mind", "nevermind", "nvm", "none", "forget it" };

    private static readonly string[] LeadWords =
    {
        "yes", "yes please", "yeah", "yep", "aye", "sure", "ok", "okay", "please", "please do", "lead the way", "lead on", "take me there", "take me",
        "show me", "show me the way", "yes take me there", "yes lead the way", "go on"
    };

    /// <summary>
    /// The player's answer to a bot's "How many?" or "Shall I take you there?". True if it was one and is
    /// handled. An open offer goes first: "yes" is for that.
    /// </summary>
    public static bool OnAnswer(PlayerMobile player, string text)
    {
        if (_pending.Count == 0 || !_pending.TryGetValue(player.Serial, out var asked))
        {
            return false;
        }

        if (Core.TickCount - asked.Until >= 0 || asked.Brain.Body is not { Deleted: false, Alive: true } bot || bot.Map != player.Map ||
            !bot.InRange(player.Location, BotConfig.HearingRange) || MarketTrade.TryGetOffer(player, out _))
        {
            _pending.Remove(player.Serial);
            return false;
        }

        // The answer may name the bot ("50 please, Bob").
        var answer = BotIntent.Strip(text, BotChat.IsNamed(text, bot.Name) ? bot.Name : null);

        if (Array.IndexOf(NoWords, answer) >= 0)
        {
            _pending.Remove(player.Serial);
            BotRequests.Reply(asked.Brain, player, text, "As you like.");
            return true;
        }

        // Told of another place since: "take me there" means that one.
        if (asked.Shop != null && BotKnowledge.TryGetNotedPlace(player, out _))
        {
            _pending.Remove(player.Serial);
            return false;
        }

        if (asked.Shop is { } shop)
        {
            // Stripping takes the "please" off "yes please", and all of a bare "ok".
            if (Array.IndexOf(LeadWords, answer) < 0 && !MarketChat.IsYes(text))
            {
                return false;
            }

            _pending.Remove(player.Serial);
            BotRequests.Ask(asked.Brain, player, new BotRequest(BotRequestKind.Guide, text, shop.Name) { Target = shop });
            return true;
        }

        var amount = BotIntent.ParseAmount(answer);

        if (amount <= 0)
        {
            return false;
        }

        _pending.Remove(player.Serial);
        BotRequests.Ask(asked.Brain, player, new BotRequest(asked.Kind, text, Item: asked.Item, Amount: amount));
        return true;
    }

    /// <summary>
    /// "Bob, sell me boards" about goods the market knows, said to a bot by name or in talk with it, while an
    /// add-on turns such lines into requests: not a line for every seller around.
    /// </summary>
    public static bool IsRequestLine(PlayerMobile player, string text)
    {
        if (!BotIntent.MayAsk(text) || !BotAddons.RequestsTaken ||
            BotManager.PickListener(player, text, _ => true, ignoreReplyCooldown: true) is not { Body: { } bot } brain)
        {
            return false;
        }

        var named = BotChat.IsNamed(text, bot.Name);

        return (named || brain.Request?.Player == player || BotManager.IsTalkingWith(player, bot)) &&
               BotIntent.Parse(text, named ? bot.Name : null) is { Kind: BotRequestKind.Buy or BotRequestKind.Sell } request &&
               TryFindGoods(request.Item, out _);
    }

    private static bool TryFindGoods(string item, out Type type) =>
        MarketGoods.TryFindType(item, out type) || (type = MarketGoods.FindItemIn(item)) != null;

    public static BotRequestResult TryRequest(BotBrain brain, PlayerMobile player, BotRequest request)
    {
        if (!MarketConfig.TradeWithPlayers || request.Kind is not (BotRequestKind.Buy or BotRequestKind.Sell))
        {
            return BotRequestResult.NotHandled;
        }

        if (!TryFindGoods(request.Item, out var type))
        {
            return No(brain, player, request, "not traded goods", "I don't deal in that.");
        }

        // An open trade window, with this bot or another, comes first.
        if (MarketTrade.PlayerBusy(player))
        {
            return No(brain, player, request, "in a trade", "Finish the trade you have open first.");
        }

        // The player's "buy" is the bot selling.
        var side = request.Kind == BotRequestKind.Buy ? MarketSide.BotSells : MarketSide.BotBuys;
        var many = MarketGoods.Plural(MarketGoods.NameOf(type), 2);

        if (!brain.Body.InRange(player.Location, MarketTrade.KeepRange))
        {
            return No(brain, player, request, "too far off", "Come closer if you want to trade.");
        }

        if (BotAddons.RefusesTrade(brain, player))
        {
            return No(brain, player, request, "will not trade with this player", MarketTrade.NotWithYou);
        }

        if (MarketChat.WhyNot(brain, player, side, type) is { } why)
        {
            if (side == MarketSide.BotBuys)
            {
                return No(brain, player, request, why, MarketGoods.WantedAmount(brain, brain.Body, type) > 0 ? "I can't trade right now." : $"I'm not buying {many}.");
            }

            return MarketGoods.OwnGoodsOf(brain, brain.Body, type).Count > 0
                ? No(brain, player, request, why, "I can't trade right now.")
                : NoneToSell(brain, player, request, type, many);
        }

        var amount = request.Amount;

        if (amount <= 0 && MarketGoods.Stacks(type))
        {
            if (!request.Probe)
            {
                SetPending(player, new Pending(brain, request.Kind, request.Item, null, Core.TickCount + PendingMs));
                BotRequests.Reply(brain, player, request.Text, $"How many {many}?");
            }

            return BotRequestResult.Asked;
        }

        if (request.Probe)
        {
            return BotRequestResult.Started;
        }

        _pending.Remove(player.Serial);
        var offer = MarketTrade.TryMakeOffer(brain, player, side, type, Math.Max(1, amount), out var refusal);

        if (offer == null)
        {
            return No(brain, player, request, refusal ?? "cannot trade", refusal ?? "I can't trade right now.");
        }

        BotManager.NoteAnswer(player, brain.Body);
        MarketChat.AnnouncePlain(offer, player);
        return BotRequestResult.Started;
    }

    /// <summary>It has none: whose shop does, and the way there, led by the bot if it may.</summary>
    private static BotRequestResult NoneToSell(BotBrain brain, PlayerMobile player, BotRequest request, Type type, string many)
    {
        var bot = brain.Body;

        if (!TryFindShop(bot, (_, vendor) => Stocks(vendor, type), out var shop))
        {
            return No(brain, player, request, "has none", $"I have no {many} to sell.");
        }

        if (request.Probe)
        {
            return BotRequestResult.Refused("has none");
        }

        var sells = $"I have no {many} to sell, but there are some at {shop.Name}.";
        var guide = new BotRequest(BotRequestKind.Guide, request.Text, shop.Name) { Target = shop, Probe = true };

        if (BotRequests.Ask(brain, player, guide).Outcome == BotRequestOutcome.Started)
        {
            SetPending(player, new Pending(brain, BotRequestKind.Guide, null, shop, Core.TickCount + PendingMs));
            BotRequests.Reply(brain, player, request.Text, $"{sells} Shall I take you there?");
            return BotRequestResult.Asked;
        }

        var directions = BotPlaces.Directions(shop, bot.Location, null);
        return No(brain, player, request, "has none", directions == null ? sells : $"{sells} {directions}");
    }

    private static BotRequestResult No(BotBrain brain, PlayerMobile player, BotRequest request, string why, string line)
    {
        if (!request.Probe)
        {
            BotRequests.Reply(brain, player, request.Text, line);
        }

        return BotRequestResult.Refused(why);
    }

    private static void SetPending(PlayerMobile player, Pending pending)
    {
        if (_pending.Count >= MaxPending)
        {
            _pending.Clear();
        }

        _pending[player.Serial] = pending;

        if (pending.Shop != null)
        {
            BotKnowledge.ForgetPlace(player);
        }
    }

    public static void Forget(BotBrain brain)
    {
        foreach (var (player, pending) in _pending)
        {
            if (pending.Brain == brain)
            {
                _pending.Remove(player);
            }
        }
    }

    // ---- Bot shops as places ----------------------------------------------------------

    // A shop asked for by its trade is looked for this far around, a walk the bot can make; else the
    // words mean the town's NPC.
    private const int TradeShopTiles = 500;

    // What a player calls the shop of each crafter's trade.
    private static readonly Dictionary<CrafterSpeciality, string[]> TradeWords = new()
    {
        [CrafterSpeciality.Blacksmith] = ["blacksmith", "smith", "smithy"],
        [CrafterSpeciality.Tailor] = ["tailor", "clothes", "clothing"],
        [CrafterSpeciality.Carpenter] = ["carpenter", "woodworker", "furniture"],
        [CrafterSpeciality.Tinker] = ["tinker"],
        [CrafterSpeciality.Bowyer] = ["bowyer", "fletcher", "bow"]
    };

    private static readonly string[] MerchantWords = ["merchant", "trader"];

    /// <summary>
    /// The bot shop on this bot's facet that <paramref name="name"/> means, or null: by its owner ("briar's
    /// shop", "briar holt's store", "your shop"), by the name on its sign or vendor ("needle and thread"), or
    /// by its trade ("tailor's shop", the nearest within a walk).
    /// </summary>
    public static BotPlace? FindPlace(BotBrain brain, string name)
    {
        if (brain?.Body is not { } bot || string.IsNullOrEmpty(name))
        {
            return null;
        }

        var isShopOf = TryShopOwner(name, out var owner);

        if (isShopOf && TryFindShop(bot, (o, _) => owner == "your" ? o == bot : IsOwner(o.Name, owner), out var shop))
        {
            return shop;
        }

        // "needle and thread", also with "shop" after it.
        var bare = name;

        foreach (var word in ShopWords)
        {
            if (name.Length > word.Length && name.EndsWith(word, StringComparison.Ordinal))
            {
                bare = name[..^word.Length];
                break;
            }
        }

        string signed = null;

        bool IsSigned(Mobile o, PlayerVendor vendor)
        {
            foreach (var sign in new[] { (vendor.House ?? BaseHouse.FindHouseAt(vendor))?.Sign?.Name, vendor.ShopName })
            {
                if (!string.IsNullOrWhiteSpace(sign) && BotPlaces.CleanName(sign) is { Length: > 0 } said && (said == name || said == bare))
                {
                    signed = sign.Trim();
                    return true;
                }
            }

            return false;
        }

        if (TryFindShop(bot, IsSigned, out shop))
        {
            return shop with { Name = signed };
        }

        return isShopOf && TryFindShop(bot, (o, _) => IsTrade(o, owner), out shop) &&
               BotEconomy.Distance(bot.Location, shop.Location) <= TradeShopTiles &&
               BotPlaces.MayWalk(shop.Map, shop.Location, BotPlaceKind.Shop)
            ? shop
            : null;
    }

    private static bool IsTrade(Mobile owner, string said)
    {
        if (BotManager.GetBrain(owner)?.Profile is not { } profile)
        {
            return false;
        }

        return BotCrafting.IsCrafter(profile)
            ? Array.IndexOf(TradeWords[BotCrafting.SpecOf(profile).Id], said) >= 0
            : profile.Job?.Equals("merchant", StringComparison.OrdinalIgnoreCase) == true && Array.IndexOf(MerchantWords, said) >= 0;
    }

    /// <summary>"briar's shop" -> "briar"; false if the words are not a shop of someone's.</summary>
    internal static bool TryShopOwner(string name, out string owner)
    {
        owner = null;

        foreach (var word in ShopWords)
        {
            if (name.Length > word.Length && name.EndsWith(word, StringComparison.Ordinal))
            {
                owner = name[..^word.Length].TrimEnd();
                break;
            }
        }

        if (string.IsNullOrEmpty(owner))
        {
            return false;
        }

        if (owner.EndsWith("'s", StringComparison.Ordinal))
        {
            owner = owner[..^2];
        }
        else if (owner.EndsWith('\''))
        {
            owner = owner[..^1];
        }

        return owner.Length > 0;
    }

    private static readonly string[] ShopWords = { " shop", " store", " house", " vendor" };

    /// <summary>The owner by full or first name, also typed without the apostrophe ("briars shop").</summary>
    internal static bool IsOwner(string botName, string said)
    {
        if (string.IsNullOrWhiteSpace(botName))
        {
            return false;
        }

        var full = BotIntent.Normalize(botName);
        var space = full.IndexOf(' ');
        var first = space > 0 ? full[..space] : full;
        var bare = said.EndsWith('s') ? said[..^1] : said;
        return said == full || said == first || bare == full || bare == first;
    }

    // The nearest bot shop on the bot's facet that fits.
    private static bool TryFindShop(PlayerMobile bot, Func<Mobile, PlayerVendor, bool> fits, out BotPlace shop)
    {
        shop = default;
        var best = int.MaxValue;

        foreach (var (owner, vendor) in MarketShops.OpenShops(bot.Map))
        {
            if (!fits(owner, vendor) || (vendor.House ?? BaseHouse.FindHouseAt(vendor)) is not { Deleted: false } house)
            {
                continue;
            }

            // Where the owner itself goes to tend it: outside, by the door.
            var at = house.Sign is { Deleted: false } sign ? sign.Location : house.BanLocation;
            var distance = BotEconomy.Distance(bot.Location, at);

            if (distance < best)
            {
                best = distance;
                shop = new BotPlace(owner == bot ? "my shop" : $"{owner.Name}'s shop", bot.Map, at, 3, BotPlaceKind.Shop);
            }
        }

        return best != int.MaxValue;
    }

    /// <summary>The nearest bot shop on this bot's facet with <paramref name="type"/> for sale, or null.</summary>
    internal static BotPlace? FindSeller(BotBrain brain, Type type) =>
        brain?.Body is { } bot && TryFindShop(bot, (_, vendor) => Stocks(vendor, type), out var shop) ? shop : null;

    private static bool Stocks(PlayerVendor vendor, Type type)
    {
        if (vendor.Backpack is not { } pack)
        {
            return false;
        }

        foreach (var item in pack.Items)
        {
            if (item.GetType() == type && vendor.GetVendorItem(item) is { IsForSale: true })
            {
                return true;
            }
        }

        return false;
    }
}
