// =====================================================================================
//  Shardfolk.Market / MarketAddon.cs
//
//  Registers the market add-on with the core (BotAddons): market prices from NPC shops and
//  bot trades, "wts"/"wtb" secure trades between players and bots, and bot shops. It also
//  gives the core its player-vendor price cap, so bots pay at most the market bid there.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Mobiles;

namespace Server.Shardfolk;

public sealed class MarketAddon : IBotAddon
{
    private static readonly MarketAddon Instance = new();

    public static void Configure()
    {
        BotAddons.Declare(
            "Shardfolk.Market", "market.enabled", MarketConfig.Enabled, "Market prices, wts/wtb trades with players, and bot shops."
        );

        if (!BotConfig.Enabled || !MarketConfig.Enabled)
        {
            return;
        }

        BotAddons.Register(Instance);
        MarketStore.Register();
        MarketCommands.Register();
        BotEconomy.PlayerVendorPriceCap = VendorCap;
        BotEvents.ItemBought += OnItemBought;
    }

    public static void Initialize()
    {
        if (BotConfig.Enabled && MarketConfig.Enabled)
        {
            BotPrices.Build();
            MarketStore.Load();
            MarketShopHouses.ReportUnknownFacets();
        }
    }

    public string Name => "Shardfolk.Market";

    public bool OnThink(BotBrain brain, PlayerMobile bot)
    {
        MarketChat.MaybeOffer(brain, bot);
        MarketShops.MaybeTend(brain, bot);
        MarketShopHouses.OnThink(brain, bot);
        return false;
    }

    public bool OnSpeech(Mobile speaker, string text) => MarketChat.OnSpeech(speaker, text);

    public BotRequestResult TryRequest(BotBrain brain, PlayerMobile player, BotRequest request) => MarketRequests.TryRequest(brain, player, request);

    public BotPlace? FindPlace(BotBrain brain, string name) => MarketRequests.FindPlace(brain, name);

    public BotPlace? FindSeller(BotBrain brain, Type type) => MarketRequests.FindSeller(brain, type);

    // The market's reference price: between bid and ask, so nobody's offer.
    public int? GoingPrice(Type type) => MarketPrices.IsTraded(type) ? Math.Max(1, (int)Math.Round((double)MarketPrices.ReferenceUnit(type))) : null;

    // Chat about trading outside a wts/wtb line: the bot sends the player to the market words.
    public string PromptExtra(BotBrain brain, Mobile speaker) => MarketConfig.TradeWithPlayers ? TradeGuidance : null;

    // A chat reply may not claim goods the bot cannot sell; the market's own lines say what it has.
    public string RejectReply(BotBrain brain, Mobile speaker, string reply) => MarketChat.GoodsClaim(brain, reply);

    public bool WaitsOnPlayer(BotBrain brain, Mobile player) => MarketTrade.IsHeldFor(brain.Body, player);

    public bool HoldsItem(BotBrain brain, Item item) => MarketTrade.KeepsGoods(brain, item.GetType()) || MarketShops.KeepsForBots(brain, item);

    public int ShopPrice(BotBrain brain, Type type) => MarketShops.PriceForBots(brain, type);

    // A bot saving for its shop house keeps its gold for it.
    public int SavingFor(BotBrain brain) => MarketShopHouses.SavingFor(brain);

    public BotGoal? Goal(BotBrain brain) => MarketShopHouses.GoalOf(brain);

    public void WatchLines(BotBrain brain, List<string> lines)
    {
        if (MarketTrade.KeptLine(brain) is { } line)
        {
            lines.Add(line);
        }

        if (MarketShopHouses.WatchLine(brain) is { } saving)
        {
            lines.Add(saving);
        }
    }

    public const string TradeGuidance =
        "You can't agree prices, trades or meeting places in chat, and never promise to buy or sell anything. " +
        "Never say what goods you have for sale: if asked, tell them to ask \"what's for sale?\". " +
        "If someone wants to buy or sell, tell them to stand near you and say for example \"wts 50 boards\" to sell or \"wtb 50 boards\" to buy.";

    public void OnBrainStopped(BotBrain brain)
    {
        MarketTrade.OnBrainStopped(brain);
        MarketRequests.Forget(brain);
        MarketShopHouses.Forget(brain.Profile.Serial);

        var serial = brain.Profile.Serial;
        MarketChat.Forget((Serial)serial);

        // Stopped is not gone: a retired or deleted bot's body is deleted right after this.
        Timer.DelayCall(() =>
        {
            if (World.FindMobile((Serial)serial) is not { Deleted: false })
            {
                MarketShops.OnBotGone(serial);
                MarketGoods.Forget(serial);
            }
        });
    }

    public string Describe(BotBrain brain) =>
        brain.Body is { } body && MarketTrade.IsBusy(body) ? "trading" : null;

    public void AddStatsLines(List<string> lines) =>
        lines.Add(
            $"Market: {MarketTrade.Completed} trades ({MarketTrade.CompletedGold}gp), {MarketTrade.Cancelled} cancelled, {MarketTrade.OpenDeals} open, {MarketShops.ShopCount} bot shops, {MarketShopHouses.Bought} shop houses bought, {MarketShopHouses.SaverCount} bots saving for one{MarketShopHouses.UpgradeStats()}"
        );

    // Bots pay at most the market bid for a player-vendor listing of a traded type, and leave a magic item of
    // any type there: no price they know counts its magic.
    internal static long? VendorCap(Item item)
    {
        if (MarketGoods.IsMagic(item))
        {
            return 0;
        }

        if (item == null || !MarketPrices.IsTraded(item.GetType()))
        {
            return null;
        }

        return MarketPrices.TryQuote(item.GetType(), item.Amount, 0, out var quote) ? quote.Bid : 0;
    }

    private static void OnItemBought(BotBrain brain, Mobile vendor, Mobile owner, Item item, int price)
    {
        var type = item.GetType();

        if (vendor is PlayerVendor && BotManager.IsBot(owner))
        {
            MarketShops.NoteSoldToBot(item);
        }

        // Only trades with players move the market: a bot buying from a bot's shop does not.
        if (owner != null && !BotManager.IsBot(owner) && MarketPrices.IsTraded(type))
        {
            MarketPrices.Record(type, item.Amount, true, price);
        }

        if (brain.Profile.Job?.ToLowerInvariant() == "merchant")
        {
            MarketGoods.NoteBought(brain.Body, item, type, item.Amount);
        }
    }
}
