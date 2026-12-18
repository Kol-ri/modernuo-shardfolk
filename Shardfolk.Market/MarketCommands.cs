// =====================================================================================
//  Shardfolk.Market / MarketCommands.cs
//
//  [BotMarket                 traded item types of the last 7 days: NPC bounds, reference,
//                             bid and ask per unit, units bots bought and sold (GameMaster)
//  [BotMarket <item> [amount] one item type, with the bid and ask for that lot
// =====================================================================================

using System;
using Server.Commands;

namespace Server.Shardfolk;

public static class MarketCommands
{
    private const int MaxListed = 20;

    internal static void Register() => CommandSystem.Register("BotMarket", AccessLevel.GameMaster, BotMarket_OnCommand);

    [Usage("BotMarket [item] [amount]")]
    [Description("Shows the bot market: prices and the last 7 days' volumes per item type, or one item type in detail.")]
    private static void BotMarket_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;

        if (e.Length == 0)
        {
            ShowAll(from);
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
        var spread = MarketConfig.SpreadPercent / 100.0;

        BotReply.Send(
            from,
            $"{MarketGoods.NameOf(type)}: NPC {floor}-{ceiling}, ref {reference:F2}, bid {reference * (1 - spread):F2}, ask {reference * (1 + spread):F2}; 7d bots bought {bought}, sold {sold}, {trades} trades, {gold}gp"
        );
    }

    private static void ShowOne(Mobile from, Type type, int amount)
    {
        Line(from, type);

        if (MarketPrices.TryQuote(type, amount, 0, out var quote))
        {
            BotReply.Send(from, $"Lot of {amount}: bots pay {quote.Bid}gp, bots ask {quote.Ask}gp (plain goods).");
        }
        else
        {
            BotReply.Send(from, $"A lot of {amount} is not traded: no two whole prices fit strictly between the NPC prices.");
        }
    }
}
