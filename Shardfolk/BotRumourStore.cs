// =====================================================================================
//  Shardfolk / BotRumourStore.cs
//
//  Data/Shardfolk/rumours.json: the news list (BotNews) and what each bot knows of it
//  (BotRumours). Each item once, and per bot only its id, tellings, teller and when it was
//  heard. Written with every world save and only then, so it matches the saved world (copied
//  on the loop, written on the save writer thread through BotSaveWriter.WriteAtomic, previous
//  file kept as .bak). Tick counts do not survive a restart, so the file holds ages: time the
//  server is off does not count. Holds players' names. Runtime data: never committed.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Server.Logging;

namespace Server.Shardfolk;

public static class BotRumourStore
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotRumourStore));

    private static readonly SaveJob _job = new();

    public const int Version = 1;

    // Longer than any text made here: a longer one was not written by this file.
    private const int MaxTextLength = 300;

    internal sealed class FileData
    {
        public int Version { get; set; } = BotRumourStore.Version;
        public List<SavedItem> Items { get; set; } = [];
        public Dictionary<uint, List<SavedRumour>> Bots { get; set; } = [];
    }

    internal sealed class SavedItem
    {
        public long Id { get; set; }
        public string Kind { get; set; }
        public string Facet { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int Z { get; set; }

        /// <summary>Its age in ms of the time the bots ran.</summary>
        public long Age { get; set; }

        /// <summary>Its age in ms as the news list counts it, or null if it was not in the list any more.</summary>
        public long? NewsAge { get; set; }

        public string Text { get; set; }
        public string Vague { get; set; }
        public string Named { get; set; }
        public string ToThem { get; set; }
        public uint Player { get; set; }
        public string PlayerName { get; set; }
        public uint Subject { get; set; }
        public uint Doer { get; set; }
        public bool Test { get; set; }
    }

    /// <summary>Item id, tellings, teller, and how long ago (ms of running) it was heard.</summary>
    internal readonly record struct SavedRumour(long Id, int Tellings, uint Teller, long Heard);

    public static string FilePath => Path.Combine(ShardfolkPaths.DataDir, "rumours.json");

    public static void Configure()
    {
        if (BotConfig.Enabled && BotConfig.Rumours)
        {
            BotSaveWriter.Register(_job);
        }
    }

    // ---- Saving ------------------------------------------------------------------------

    // Game loop.
    internal static FileData Capture()
    {
        var data = new FileData();
        var saved = new HashSet<long>();

        foreach (var item in BotNews.Items)
        {
            saved.Add(item.Id);
            data.Items.Add(Save(item, Core.TickCount - item.Tick));
        }

        var now = BotManager.RunningMs;

        foreach (var (bot, r) in BotRumours.CopyHeld())
        {
            if (saved.Add(r.Item.Id))
            {
                data.Items.Add(Save(r.Item, null));
            }

            if (!data.Bots.TryGetValue(bot, out var held))
            {
                data.Bots[bot] = held = new List<SavedRumour>(BotRumours.MaxHeld);
            }

            held.Add(new SavedRumour(r.Item.Id, r.Tellings, r.Teller, now - r.HeardAt));
        }

        return data;
    }

    private static SavedItem Save(BotNewsItem item, long? newsAge) =>
        new()
        {
            Id = item.Id, Kind = item.Kind.ToString(), Facet = item.Map.Name, X = item.At.X, Y = item.At.Y, Z = item.At.Z,
            Age = BotRumours.AgeMs(item), NewsAge = newsAge, Text = item.Text, Vague = item.Vague, Named = item.Named, ToThem = item.ToThem,
            Player = item.Player, PlayerName = item.PlayerName, Subject = item.Subject, Doer = item.Doer, Test = item.IsTest
        };

    // Any thread: the copy only.
    internal static bool Write(FileData data) => BotSaveWriter.WriteAtomic(FilePath, JsonSerializer.Serialize(data));

    private sealed class SaveJob : BotSaveJob
    {
        public override string Name => "rumours.json";

        // Without the profiles nothing was loaded either: the file on disk is worth more than this.
        public override object Capture() => BotManager.ProfilesLoaded ? BotRumourStore.Capture() : null;

        public override void Write(object state) => BotRumourStore.Write((FileData)state);

        // The world is not saved at a shutdown, and the file goes with the world.
        public override void WriteAtShutdown()
        {
        }
    }

    // ---- Loading -----------------------------------------------------------------------

    /// <summary>
    /// Reads rumours.json at start-up, once the bots' profiles are known. No file is an empty list; an unreadable one too,
    /// with one warning and a copy kept as .broken-*. Whatever does not fit this world any more is left out.
    /// </summary>
    internal static void Load()
    {
        if (!BotConfig.Rumours || !File.Exists(FilePath))
        {
            return;
        }

        try
        {
            var data = JsonSerializer.Deserialize<FileData>(File.ReadAllText(FilePath)) ?? new FileData();
            Restore(data, out var news, out var bots);
            logger.Information("Shardfolk: rumours.json loaded, {News} news items, {Bots} bots know some", news, bots);
        }
        catch (Exception ex)
        {
            logger.Warning(ex, "Shardfolk: could not read {Path}; the bots start with no news", FilePath);

            try
            {
                File.Copy(FilePath, $"{FilePath}.broken-{DateTime.Now:yyyy-MM-dd-HH-mm-ss}", true);
            }
            catch
            {
                // Best effort: the next save overwrites the bad file either way.
            }
        }
    }

    private static void Restore(FileData data, out int news, out int bots)
    {
        var items = new Dictionary<long, BotNewsItem>();
        var list = new List<BotNewsItem>();

        foreach (var saved in data.Items ?? [])
        {
            if (saved == null || items.ContainsKey(saved.Id) || ToItem(saved) is not { } item)
            {
                continue;
            }

            items[item.Id] = item;

            if (saved.NewsAge is >= 0 and < BotNews.KeepMs)
            {
                list.Add(item);
            }
        }

        BotNews.Restore(list, items.Keys);
        news = BotNews.Items.Count;

        var profiles = BotManager.ProfileSerials();
        var now = BotManager.RunningMs;

        foreach (var (bot, held) in data.Bots ?? [])
        {
            if (held == null || !profiles.Contains(bot))
            {
                continue;
            }

            foreach (var r in held)
            {
                if (r.Tellings >= 0 && r.Tellings <= BotConfig.RumourTellings && items.TryGetValue(r.Id, out var item))
                {
                    BotRumours.Restore(bot, new BotRumour(item, r.Tellings, r.Teller, now - Math.Max(0, r.Heard)));
                }
            }
        }

        bots = BotRumours.HoldingCount();
    }

    // Null if it says something this server cannot use.
    private static BotNewsItem ToItem(SavedItem saved)
    {
        if (saved.Id <= 0 || saved.Id == long.MaxValue || saved.Age < 0 || !Enum.TryParse<BotNewsKind>(saved.Kind, out var kind) || !Enum.IsDefined(kind) ||
            string.IsNullOrWhiteSpace(saved.Text) || saved.Text.Length > MaxTextLength || Facet(saved.Facet) is not { } map)
        {
            return null;
        }

        // Names off since the save: the next one must not write them again.
        var names = BotConfig.RumourPlayerNames;

        // No Creature: a serial of a dead one may be another creature's by now.
        return new BotNewsItem(saved.Id, kind, map, new Point3D(saved.X, saved.Y, saved.Z), Core.TickCount - (saved.NewsAge ?? BotNews.KeepMs), saved.Text, saved.Subject)
        {
            Vague = saved.Vague,
            Named = names ? saved.Named : null,
            ToThem = names ? saved.ToThem : null,
            Player = names ? saved.Player : 0,
            PlayerName = names ? saved.PlayerName : null,
            Doer = saved.Doer,
            RanAt = BotManager.RunningMs - saved.Age,
            IsTest = saved.Test
        };
    }

    // Not Map.Parse: it throws for a name it does not know, and takes a number for a facet.
    private static Map Facet(string name)
    {
        foreach (var map in Map.AllMaps)
        {
            if (map != Map.Internal && map.Name == name)
            {
                return map;
            }
        }

        return null;
    }
}
