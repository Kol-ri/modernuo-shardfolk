// =====================================================================================
//  Shardfolk.Market / MarketStore.cs
//
//  Data/Shardfolk/market.json: the last 7 days of trades between bots and players per
//  item type, the goods merchants bought (what they may resell) and which vendor is each
//  bot's shop. Written with every world save (copied on the loop, written on the save
//  writer thread, crash-safe through BotSaveWriter.WriteAtomic, previous file kept as
//  .bak) and at shutdown. Runtime data: never committed.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Server.Logging;

namespace Server.Shardfolk;

public static class MarketStore
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(MarketStore));
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    public const int Version = 1;

    public sealed class FileData
    {
        public int Version { get; set; } = MarketStore.Version;

        /// <summary>When the records were copied (UTC); null in a file from before 2.11.0.</summary>
        public DateTime? SavedAt { get; set; }

        public Dictionary<string, List<MarketDay>> Days { get; set; } = new();
        public Dictionary<uint, List<uint>> BoughtItems { get; set; } = new();
        public Dictionary<uint, Dictionary<string, int>> BoughtUnits { get; set; } = new();
        public Dictionary<uint, uint> Shops { get; set; } = new();
    }

    public static string FilePath => Path.Combine(ShardfolkPaths.DataDir, "market.json");

    internal static void Register() => BotSaveWriter.Register(new SaveJob());

    /// <summary>Reads market.json (start-up). A missing file is a fresh market; an unreadable one is kept as .broken-*.</summary>
    public static void Load()
    {
        var path = FilePath;

        if (!File.Exists(path))
        {
            return;
        }

        FileData data;

        try
        {
            data = JsonSerializer.Deserialize<FileData>(File.ReadAllText(path), Options) ?? new FileData();
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk.Market: could not read {Path}; starting a fresh market", path);

            try
            {
                File.Copy(path, $"{path}.broken-{DateTime.Now:yyyy-MM-dd-HH-mm-ss}", true);
            }
            catch
            {
                // Best effort: the next save overwrites the bad file either way.
            }

            return;
        }

        MarketPrices.LoadHistory(data.Days);
        MarketGoods.LoadBought(data.BoughtItems, data.BoughtUnits, data.SavedAt);
        MarketShops.LoadShops(data.Shops, data.SavedAt);
        MarketPrices.Dirty = false;

        logger.Information(
            "Shardfolk.Market: market.json loaded, {Types} item types traded in the last {Days} days, {Shops} bot shops",
            data.Days?.Count ?? 0, MarketPrices.HistoryDays, MarketShops.ShopCount
        );
    }

    // Game loop.
    internal static FileData Capture() =>
        new()
        {
            SavedAt = DateTime.UtcNow,
            Days = MarketPrices.CopyHistory(),
            BoughtItems = MarketGoods.CopyBoughtItems(),
            BoughtUnits = MarketGoods.CopyBoughtUnits(),
            Shops = MarketShops.CopyShops()
        };

    private sealed class SaveJob : BotSaveJob
    {
        // Set on the writer thread, read on the loop: the file is behind the memory, so write again even with no
        // new change. The world save copies the file when there is none, and must not copy an old one.
        private volatile bool _failed;

        public override string Name => "market.json";

        public override string FilePath => MarketStore.FilePath;

        public override object Capture()
        {
            if (!MarketPrices.Dirty && !_failed)
            {
                return null;
            }

            MarketPrices.Dirty = false;
            return MarketStore.Capture();
        }

        public override void Discard(object state) => MarketPrices.Dirty = true;

        public override string ToText(object state) => JsonSerializer.Serialize((FileData)state, Options);

        public override void Written(object state, string text, bool ok, double ms) => _failed = !ok;

        public override void WriteAtShutdown()
        {
            if (Capture() is { } data)
            {
                BotSaveWriter.WriteAtomic(FilePath, ToText(data));
            }
        }
    }
}
