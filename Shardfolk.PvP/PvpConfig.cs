// =====================================================================================
//  Shardfolk.PvP / PvpConfig.cs
//
//  Settings for the PvP add-on, read once at start-up from modernuo.json under
//  "shardfolk.pvp.*". A missing key uses the default here; keys are never written back, except
//  shardfolk.pvp.facets when staff switch a facet (PvpFacets). README.md lists every key.
//  Settable for tests; nothing else changes them after start-up.
// =====================================================================================

using System;

namespace Server.Shardfolk;

public static class PvpConfig
{
    private static string Key(string key) => ShardfolkSettings.Key("pvp." + key);

    private static int Int(string key, int defaultValue, int min, int max) =>
        Math.Clamp(ServerConfiguration.GetSetting(Key(key), defaultValue), min, max);

    private static double Double(string key, double defaultValue, double min, double max)
    {
        var value = ServerConfiguration.GetSetting(Key(key), defaultValue);
        return double.IsFinite(value) ? Math.Clamp(value, min, max) : defaultValue;
    }

    /// <summary>shardfolk.pvp.enabled: off = the add-on does not register, and takes back the murder counts it gave.</summary>
    public static readonly bool Enabled = ServerConfiguration.GetSetting(Key("enabled"), false);

    /// <summary>shardfolk.pvp.facets: the facets with PvP by bots, comma separated; empty = none.</summary>
    public static readonly string Facets = ServerConfiguration.GetSetting(Key("facets"), "") ?? "";

    /// <summary>shardfolk.pvp.killerPercent: this share of a facet's adventurers and mages above novice are killers.</summary>
    public static double KillerPercent = Double("killerPercent", 10, 0, 100);

    /// <summary>shardfolk.pvp.hunterPercent: and this share hunt criminals and murderers.</summary>
    public static double HunterPercent = Double("hunterPercent", 5, 0, 100);

    /// <summary>shardfolk.pvp.maxKillersPerFacet: never more killers than this on one facet; 0 = no limit.</summary>
    public static int MaxKillersPerFacet = Int("maxKillersPerFacet", 0, 0, 100_000);

    /// <summary>shardfolk.pvp.victimRestMinutes: bots leave somebody a bot killed alone for this long.</summary>
    public static int VictimRestMinutes = Int("victimRestMinutes", 30, 0, 24 * 60);

    /// <summary>shardfolk.pvp.maxAttackersPerTarget: at most this many bots start on one target.</summary>
    public static int MaxAttackersPerTarget = Int("maxAttackersPerTarget", 2, 1, 20);

    /// <summary>shardfolk.pvp.reactionMinMs: the quickest a killer or hunter reacts.</summary>
    public static int ReactionMinMs = Int("reactionMinMs", 400, 0, 10_000);

    /// <summary>shardfolk.pvp.reactionMaxMs: and the slowest, but for a slip now and then. Never below the quickest.</summary>
    public static int ReactionMaxMs = Math.Max(ReactionMinMs, Int("reactionMaxMs", 1200, 0, 20_000));

    /// <summary>shardfolk.pvp.guardDive: very brave and greedy killers may, rarely, follow a nearly dead target past the guard line.</summary>
    public static bool GuardDive = ServerConfiguration.GetSetting(Key("guardDive"), true);

    /// <summary>shardfolk.pvp.murderDecayHours: one murder count wears off per this many hours the bot runs.</summary>
    public static double MurderDecayHours = Double("murderDecayHours", 40, 0.1, 10_000);

    /// <summary>shardfolk.pvp.lieLowDecayHours: the same while it lies low.</summary>
    public static double LieLowDecayHours = Double("lieLowDecayHours", 2, 0.1, 10_000);

    /// <summary>shardfolk.pvp.maxMurders: a killer with this many counts lies low.</summary>
    public static int MaxMurders = Int("maxMurders", 10, 1, 1000);
}
