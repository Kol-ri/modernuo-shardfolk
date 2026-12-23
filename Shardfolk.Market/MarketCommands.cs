// =====================================================================================
//  Shardfolk.Market / MarketCommands.cs
//
//  [BotMarket                 traded item types of the last 7 days: NPC bounds, reference,
//                             bid and ask per unit, units bots bought and sold (GameMaster)
//  [BotMarket <item> [amount] one item type (traded or not): NPC prices, reference, trades, and
//                             the bid and ask for that lot
//  [BotMarket test <bot>     a sample offer from that bot: the canned line, the LLM's line, and
//                             which a real offer would use
//  [BotMarket log [on|off]   log every market line and its source, until restart
//  [BotMarket shops          every bot shop: where, listings, vendor gold, the bot's bank;
//                             then shop houses per facet, those with no shop yet, and who is saving
//  [BotMarket shop <bot>     dev (shardfolk.devCommands): give a crafter bot a house near home,
//                             a few goods if it has none, and its shop now
//  [BotMarket tend <bot>     dev: move the bot into its house and tend its shop now
//  [BotMarket tend <bot> payday  dev: one pay day of its vendor now (paid, or quits); repeatable
//  [BotMarket upgrade <bot>  dev: a shop owner saves for a bigger house from now on
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Commands;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class MarketCommands
{
    private const int MaxListed = 20;

    internal static void Register() => CommandSystem.Register("BotMarket", AccessLevel.GameMaster, BotMarket_OnCommand);

    [Usage("BotMarket [item] [amount] | test <bot name> | log [on|off] | shops | shop <bot name> | tend <bot name> [payday] | upgrade <bot name>")]
    [Description("Shows the bot market: prices and the last 7 days' volumes per item type, or one item type in detail.")]
    private static void BotMarket_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;

        if (e.Length == 0)
        {
            ShowAll(from);
            return;
        }

        if (e.Arguments[0].Equals("test", StringComparison.OrdinalIgnoreCase))
        {
            if (e.Length < 2)
            {
                BotReply.Send(from, "Usage: [BotMarket test <bot name>");
                return;
            }

            TestLine(from, string.Join(" ", e.Arguments, 1, e.Length - 1));
            return;
        }

        if (e.Arguments[0].Equals("shops", StringComparison.OrdinalIgnoreCase))
        {
            var lines = MarketShops.Describe();
            BotReply.Send(from, lines.Count == 0 ? "No bot shops yet." : $"Bot shops ({lines.Count}):");

            foreach (var line in lines)
            {
                BotReply.Send(from, line);
            }

            foreach (var line in MarketShopHouses.Describe())
            {
                BotReply.Send(from, line);
            }

            return;
        }

        if (e.Arguments[0].Equals("shop",StringComparison.OrdinalIgnoreCase) ||
            e.Arguments[0].Equals("tend", StringComparison.OrdinalIgnoreCase) ||
            e.Arguments[0].Equals("upgrade", StringComparison.OrdinalIgnoreCase))
        {
            var setUp = e.Arguments[0].Equals("shop", StringComparison.OrdinalIgnoreCase);
            var upgrade = e.Arguments[0].Equals("upgrade", StringComparison.OrdinalIgnoreCase);

            if (!BotConfig.DevCommands)
            {
                BotReply.Send(from, "That is a dev command: set shardfolk.devCommands to True first.");
                return;
            }

            if (e.Length < 2)
            {
                BotReply.Send(from, $"Usage: [BotMarket {(setUp ? "shop <bot name>" : upgrade ? "upgrade <bot name>" : "tend <bot name> [payday]")}");
                return;
            }

            var payday = !setUp && !upgrade && e.Length > 2 && e.Arguments[^1].Equals("payday", StringComparison.OrdinalIgnoreCase);
            var botName = string.Join(" ", e.Arguments, 1, e.Length - (payday ? 2 : 1));

            if (BotManager.FindBrainByName(botName) is not { Body: { Deleted: false } body } shopBrain)
            {
                BotReply.Send(from, $"No bot called \"{botName}\".");
                return;
            }

            if (upgrade)
            {
                BotReply.Send(from, MarketShopHouses.DevUpgrade(shopBrain, body));
                return;
            }

            if (payday)
            {
                BotReply.Send(from, MarketShops.DevPayday(shopBrain, body));
                return;
            }

            BotReply.Send(from, setUp ? MarketShops.DevSetUp(shopBrain, body) : $"{shopBrain.Profile.Name}: {MarketShops.DevTendNow(shopBrain, body)}");
            return;
        }

        if (e.Arguments[0].Equals("log", StringComparison.OrdinalIgnoreCase))
        {
            if (e.Length > 1)
            {
                MarketConfig.Log = e.Arguments[1].Equals("on", StringComparison.OrdinalIgnoreCase);
            }

            BotReply.Send(from, $"Market line log: {(MarketConfig.Log ? "on" : "off")} (until restart; shardfolk.market.log sets it for good).");
            return;
        }

        var amount = 1;
        var nameEnd = e.Length;

        if (e.Length > 1 && int.TryParse(e.Arguments[^1], out var a))
        {
            amount = a;
            nameEnd--;
        }

        var name = string.Join(" ", e.Arguments, 0, nameEnd);

        if (!MarketGoods.TryFindType(name, out var type))
        {
            BotReply.Send(from, $"No traded item type called \"{name}\" (an NPC shop must sell it, for less than NPCs pay).");
            return;
        }

        ShowOne(from, type, amount);
    }

    private static void TestLine(Mobile from, string botName)
    {
        var brain = BotManager.FindBrainByName(botName);

        if (brain?.Body is not { Deleted: false } bot)
        {
            BotReply.Send(from, $"No bot called \"{botName}\".");
            return;
        }

        if (!TrySampleOffer(brain, bot, from, out var offer))
        {
            BotReply.Send(from, $"{brain.Profile.Name} has nothing to buy or sell that can be priced, so there is no sample offer.");
            return;
        }

        var player = from as PlayerMobile;
        var plural = MarketGoods.Plural(MarketGoods.NameOf(offer.Type), offer.Amount);
        var situation = $"{from.Name} says: {(offer.Side == MarketSide.BotBuys ? "wts" : "wtb")} {offer.Amount} {plural}";
        var meaning = MarketChat.OfferMeaning(offer, player, false);
        var canned = MarketChat.OfferLine(offer, player, false);
        var wait = MarketConfig.LlmWaitSeconds;

        BotReply.Send(from, $"Sample offer from {brain.Profile.Name}, as if you said \"{situation[(from.Name.Length + 7)..]}\".");
        BotReply.Send(from, $"Canned: {canned}");

        if (BotConfig.LlmEnabled && BotLlm.ForegroundFull)
        {
            BotReply.Send(from, "The LLM is busy with other requests: a real offer now would use the canned line at once (reason: busy).");
        }

        BotReply.Send(from, $"Asking the LLM (no time limit here; real offers wait {wait} s)...");
        var started = Core.TickCount;

        brain.RequestPhrasing(
            from,
            situation,
            meaning,
            (line, outcome, raw) =>
            {
                if (from.Deleted || from.NetState == null)
                {
                    return;
                }

                var ms = Core.TickCount - started;

                if (line == null)
                {
                    BotReply.Send(from, $"LLM ({ms} ms): no line ({outcome}){(raw != null ? $"; it said: \"{raw}\"" : "")}.");
                    BotReply.Send(from, $"A real offer would use: canned (reason: {outcome}).");
                    return;
                }

                var reason = MarketVoice.Check(meaning, line, MarketVoice.ItemWord(offer.Type), offer.Amount, offer.Price);
                BotReply.Send(from, $"LLM ({ms} ms): {line}");

                if (reason != null)
                {
                    BotReply.Send(from, $"A real offer would use: canned (reason: {reason}).");
                }
                else if (wait <= 0 || ms > wait * 1000L)
                {
                    BotReply.Send(from, $"It keeps the numbers, but took longer than {wait} s: a real offer would use canned (reason: timeout).");
                }
                else
                {
                    BotReply.Send(from, $"A real offer would use: llm -> {line.Trim()} {MarketVoice.DealHint}");
                }
            }
        );
    }

    // What the bot would offer: a lot of something it needs, else of its own goods.
    private static bool TrySampleOffer(BotBrain brain, PlayerMobile bot, Mobile from, out MarketOffer offer)
    {
        offer = null;

        foreach (var type in BotPrices.NpcSoldTypes)
        {
            var wanted = MarketPrices.TryGetBounds(type, out _, out _) ? MarketGoods.WantedAmount(brain, bot, type) : 0;

            if (wanted <= 0)
            {
                continue;
            }

            var amount = MarketGoods.Stacks(type) ? Math.Max(Math.Min(wanted, 50), MarketPrices.SmallestLot(type, 0)) : 1;

            if (amount > 0 && amount <= wanted && MarketPrices.TryQuote(type, amount, 0, out var quote))
            {
                offer = Sample(brain, bot, from, MarketSide.BotBuys, type, amount, quote.Bid);
                return true;
            }
        }

        foreach (var item in MarketGoods.AllOwnGoods(brain, bot))
        {
            var type = item.GetType();
            var amount = MarketGoods.Stacks(type) ? Math.Min(item.Amount, 50) : 1;

            if (MarketPrices.TryQuote(type, amount, MarketPrices.ItemFloor(item, amount), out var quote))
            {
                offer = Sample(brain, bot, from, MarketSide.BotSells, type, amount, MarketPrices.AskFor(brain, quote, from));
                return true;
            }
        }

        return false;
    }

    private static MarketOffer Sample(BotBrain brain, PlayerMobile bot, Mobile from, MarketSide side, Type type, int amount, long price) =>
        new()
        {
            Brain = brain, Bot = bot.Serial, Player = from.Serial, Side = side, Type = type, Amount = amount, Requested = amount,
            Price = price
        };

    private static void ShowAll(Mobile from)
    {
        var types = MarketPrices.TradedTypes();

        BotReply.Send(
            from,
            $"Market: swing {MarketConfig.SwingPercent}%, spread {MarketConfig.SpreadPercent}%, trades {(MarketConfig.TradeWithPlayers ? "on" : "off")}, shops {(MarketConfig.BotShops ? "on" : "off")}; {MarketTrade.OpenOffers} offers, {MarketTrade.OpenDeals} open trades, {MarketTrade.Completed} done ({MarketTrade.CompletedGold}gp) since start-up, {MarketShops.ShopCount} bot shops."
        );

        if (types.Count == 0)
        {
            BotReply.Send(from, $"No trades with players in the last {MarketPrices.HistoryDays} days. [BotMarket <item> shows any item's prices.");
            return;
        }

        types.Sort((x, y) => Volume(y).CompareTo(Volume(x)));

        for (var i = 0; i < types.Count && i < MaxListed; i++)
        {
            Line(from, types[i]);
        }

        if (types.Count > MaxListed)
        {
            BotReply.Send(from, $"... and {types.Count - MaxListed} more.");
        }
    }

    private static long Volume(Type type)
    {
        MarketPrices.Totals(type, out var bought, out var sold, out _, out _);
        return bought + sold;
    }

    private static void Line(Mobile from, Type type)
    {
        MarketPrices.TryGetBounds(type, out var floor, out var ceiling);
        MarketPrices.Totals(type, out var bought, out var sold, out var gold, out var trades);
        var reference = MarketPrices.ReferenceUnit(type);
        var lot = MarketGoods.Stacks(type) ? 100 : 1;
        var prices = MarketPrices.TryQuote(type, lot, 0, out var quote)
            ? $"lot of {lot}: bid {quote.Bid}, ask {quote.Ask}"
            : $"no price for a lot of {lot}";

        BotReply.Send(
            from,
            $"{MarketGoods.NameOf(type)}: NPC {floor}-{ceiling}, ref {reference:F2}, {prices}; 7d bots bought {bought}, sold {sold}, {trades} trades, {gold}gp"
        );
    }

    private static void ShowOne(Mobile from, Type type, int amount)
    {
        foreach (var line in DescribeOne(type, amount))
        {
            BotReply.Send(from, line);
        }
    }

    /// <summary>
    /// [BotMarket &lt;item&gt; [amount]: one item type's NPC prices, market reference and recent trades
    /// (shown with none too), then the bid and ask for that lot, and the lowest ask a generous bot makes.
    /// </summary>
    internal static List<string> DescribeOne(Type type, int amount)
    {
        var lines = new List<string>();
        var name = MarketGoods.NameOf(type);
        MarketPrices.TryGetBounds(type, out var floor, out var ceiling);
        MarketPrices.Totals(type, out var bought, out var sold, out var gold, out var trades);
        var reference = MarketPrices.ReferenceUnit(type);

        var history = trades == 0
            ? $"no trades in the last {MarketPrices.HistoryDays} days"
            : $"last {MarketPrices.HistoryDays} days bots bought {bought}, sold {sold}, {trades} trades, {gold}gp";

        lines.Add($"{name}: NPC shops pay {floor}gp and sell for {ceiling}gp each; market reference {reference:F2}; {history}.");

        if (MarketPrices.TryQuote(type, amount, 0, out var quote))
        {
            var generous = MarketPrices.AskFor(quote, 0);
            var greed = generous < quote.Ask ? $", a generous bot (Greed 0) down to {generous}gp" : "";
            lines.Add(
                $"Lot of {amount} (plain goods): bots pay {quote.Bid}gp, bots ask {quote.Ask}gp{greed}; NPCs would pay {(long)amount * floor}gp."
            );
        }
        else
        {
            lines.Add($"A lot of {amount} is not traded: no two whole prices fit strictly between the NPC prices.");
        }

        return lines;
    }
}
