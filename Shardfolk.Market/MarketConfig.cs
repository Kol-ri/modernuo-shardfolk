// =====================================================================================
//  Shardfolk.Market / MarketConfig.cs
//
//  Settings for the market add-on, read once at start-up from modernuo.json under
//  "shardfolk.market.*" (e.g. "shardfolk.market.swingPercent": "30"). A missing key uses
//  the default here; keys are never written back. Shardfolk.Market/README.md lists every key.
// =====================================================================================

using System;

namespace Server.Shardfolk;

public static class MarketConfig
{
    private static int Int(string key, int defaultValue) => ServerConfiguration.GetSetting(ShardfolkSettings.Key("market." + key), defaultValue);

    private static bool Bool(string key, bool defaultValue) => ServerConfiguration.GetSetting(ShardfolkSettings.Key("market." + key), defaultValue);

    /// <summary>shardfolk.market.enabled: off = the add-on does not register; bots buy at player
    /// vendors by the core rules only.</summary>
    public static readonly bool Enabled = Bool("enabled", true);

    /// <summary>shardfolk.market.swingPercent (0-90): how far the last 7 days of trades with
    /// players move an item's reference price away from the middle of its NPC prices.</summary>
    public static readonly int SwingPercent = Math.Clamp(Int("swingPercent", 30), 0, 90);

    /// <summary>shardfolk.market.trendUnits (at least 10): how many units traded with players in the last
    /// 7 days, all one way, move the reference price half of swingPercent. Higher = prices react less.</summary>
    public static readonly int TrendUnits = Math.Max(10, Int("trendUnits", 200));

    /// <summary>shardfolk.market.spreadPercent (1-45): bots buy this much below the reference
    /// price and sell this much above it.</summary>
    public static readonly int SpreadPercent = Math.Clamp(Int("spreadPercent", 10), 1, 45);

    /// <summary>shardfolk.market.tradeWithPlayers: "wts"/"wtb" offers and secure trades with bots.</summary>
    public static readonly bool TradeWithPlayers = Bool("tradeWithPlayers", true);

    /// <summary>shardfolk.market.tradeGoldPerHour: the most gold one bot, and one player, moves in
    /// trades between players and bots in an hour. 0 = no limit.</summary>
    public static readonly int TradeGoldPerHour = Math.Max(0, Int("tradeGoldPerHour", 5000));

    /// <summary>shardfolk.market.botShops: crafters and merchants with a house keep a player vendor.</summary>
    public static readonly bool BotShops = Bool("botShops", true);

    /// <summary>shardfolk.market.shopsPerFacet: the most bot shops on one facet.</summary>
    public static readonly int ShopsPerFacet = Math.Max(0, Int("shopsPerFacet", 20));

    /// <summary>shardfolk.market.shopHouseCost (0-1,000,000): what a crafter or merchant pays for the
    /// house its shop goes in. Builders pay shardfolk.houseDeedCost instead.</summary>
    public static readonly int ShopHouseCost = Math.Clamp(Int("shopHouseCost", 10000), 0, 1000000);

    /// <summary>shardfolk.market.shopHouseFacets: the facets bots buy shop houses on, e.g. "Trammel,Malas".
    /// Empty = every facet bots live on; "none" = nowhere. Houses and shops that already stand are not affected.</summary>
    public static readonly string[] ShopHouseFacets =
        (ServerConfiguration.GetSetting(ShardfolkSettings.Key("market.shopHouseFacets"), "") ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>shardfolk.market.shopFeePercent (0-50): this much of what a bot's own shop sold disappears from its
    /// takings when the bot tends it. Buyers pay the same. 0 = off.</summary>
    public static int ShopFeePercent { get; internal set; } = Math.Clamp(Int("shopFeePercent", 0), 0, 50);

    /// <summary>shardfolk.market.shopUpgrades: bots with a shop save up and move it to a bigger house.</summary>
    public static bool ShopUpgrades { get; internal set; } = Bool("shopUpgrades", true);

    /// <summary>shardfolk.market.shopUpgradeDays: real days a shop house stands before its bot saves for a bigger one.</summary>
    public static int ShopUpgradeDays { get; internal set; } = Math.Clamp(Int("shopUpgradeDays", 7), 0, 3650);

    /// <summary>
    /// shardfolk.market.llmWaitSeconds: with the LLM on, how long a bot waits for it to phrase an
    /// offer, thanks or refusal before saying the plain line (0 = always the plain line). With every
    /// LLM slot busy the plain line is said at once.
    /// </summary>
    public static readonly int LlmWaitSeconds = Math.Clamp(Int("llmWaitSeconds", 4), 0, 20);

    /// <summary>
    /// shardfolk.market.holdGoodsMinutes: goods a bot has offered or named to a player (an offer, or
    /// an answer to "what's for sale") stay in its backpack this long: no NPC sell trip, no shop
    /// listing. Long enough to walk over, count gold and haggle (0 = off).
    /// </summary>
    public static readonly int HoldGoodsMinutes = Math.Clamp(Int("holdGoodsMinutes", 8), 0, 60);

    /// <summary>
    /// shardfolk.market.log: log every market line a bot says, with its source (llm, or canned and
    /// why) and the LLM's text when it was not used. [BotMarket log on|off switches it until restart.
    /// </summary>
    public static bool Log { get; internal set; } = Bool("log", false);
}
