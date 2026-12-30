// =====================================================================================
//  Shardfolk / BotConfig.cs
//
//  Every tunable in one place. Each value is read once at start-up from the "settings"
//  block of Distribution/Configuration/modernuo.json under the key shown in its comment
//  (e.g. "shardfolk.maxBots": "500"). A missing key uses the default here. Keys are only
//  read, never written back, so modernuo.json holds just what a shard overrides.
//  Change a value, then restart; no rebuild needed. docs/settings.md lists every key.
// =====================================================================================

using System;

namespace Server.Shardfolk;

public static class BotConfig
{
    private static int Int(string key, int defaultValue) => ServerConfiguration.GetSetting(ShardfolkSettings.Key(key), defaultValue);

    private static bool Bool(string key, bool defaultValue) => ServerConfiguration.GetSetting(ShardfolkSettings.Key(key), defaultValue);

    private static double Double(string key, double defaultValue) => ServerConfiguration.GetSetting(ShardfolkSettings.Key(key), defaultValue);

    private static string String(string key, string defaultValue) => ServerConfiguration.GetSetting(ShardfolkSettings.Key(key), defaultValue);

    /// <summary>Comma-separated list, e.g. "Felucca,Trammel".</summary>
    private static string[] List(string key, string defaultValue) =>
        (String(key, defaultValue) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // ---- Master switches ----------------------------------------------------------
    /// <summary>shardfolk.enabled: off = no bots start and no speech hook is installed.</summary>
    public static readonly bool Enabled = Bool("enabled", true);

    /// <summary>shardfolk.maxBots: hard cap on how many bots [BotCreate/[BotPopulate and
    /// auto-populate will create. Dormant bots (MaxActiveBots) count.</summary>
    public static readonly int MaxBots = Int("maxBots", 500);

    /// <summary>shardfolk.autoPopulateTarget: if above 0, the server creates bots at start-up
    /// until this many exist (never more than MaxBots). It only tops up, so restarts don't add
    /// more once the target is met. 0 = off; use [BotPopulate instead.</summary>
    public static readonly int AutoPopulateTarget = Int("autoPopulateTarget", 0);

    /// <summary>shardfolk.autoPopulateFacets: bot targets per facet, e.g.
    /// "Felucca=1000,Trammel=1000,Malas=400". When set, it replaces AutoPopulateTarget: start-up
    /// tops each facet up to its target, and each new bot from [BotPopulate (without 'here')
    /// goes to the facet furthest below its target. Empty = AutoPopulateTarget, spread over
    /// all spawn points.</summary>
    public static readonly string[] AutoPopulateFacets = List("autoPopulateFacets", "");

    /// <summary>shardfolk.maxActive: if above 0, only this many bots get a brain at start-up;
    /// the rest are dormant: they keep their body and profile but are hidden, blessed and idle
    /// until an active bot is gone (BotManager.WakeDormant) or the cap is raised.
    /// Useful for a test shard that shares a large population. 0 = no cap.</summary>
    public static readonly int MaxActiveBots = Int("maxActive", 0);

    /// <summary>shardfolk.fixBotNames: at start-up, renames bots whose name has a digit, a job as
    /// last name, fails ModernUO's player-name check, is a player character's, or repeats another
    /// bot's (the lowest serial keeps it). Off: names are left as they are.</summary>
    public static readonly bool FixBotNames = Bool("fixBotNames", true);

    /// <summary>shardfolk.skillTitles: bots show their profession and level as a title, "the Expert Swordsman"
    /// (BotTitles). Off: those titles are removed at start-up. Titles given by staff stay either way.</summary>
    public static bool SkillTitles { get; internal set; } = Bool("skillTitles", true);

    /// <summary>shardfolk.devCommands: registers test-only GM commands ([GoBot).</summary>
    public static readonly bool DevCommands = Bool("devCommands", false);

    /// <summary>shardfolk.statsHighlight: texts separated by '|'. Staff replies in the normal colour that contain
    /// one are shown in yellow (BotReply). For testing: empty without devCommands.</summary>
    public static string[] StatsHighlight { get; internal set; } = HighlightTexts(String("statsHighlight", ""), DevCommands);

    internal static string[] HighlightTexts(string setting, bool devCommands) =>
        devCommands ? (setting ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];

    // ---- Brain tick ---------------------------------------------------------------
    /// <summary>shardfolk.thinkIntervalMs: how often each bot thinks. Bots are staggered so
    /// they don't all think on the same tick. Higher = cheaper, but jerkier movement.</summary>
    public static readonly int ThinkIntervalMs = Int("thinkIntervalMs", 400);

    /// <summary>shardfolk.idleThinkMultiplier: if no real player is within PlayerNearbyRange
    /// tiles, a bot thinks this many times less often. 0 disables the saving.</summary>
    public static readonly int IdleThinkMultiplier = Int("idleThinkMultiplier", 10);

    /// <summary>shardfolk.playerNearbyRange (tiles): a player this near makes a bot think at full rate.</summary>
    public static readonly int PlayerNearbyRange = Int("playerNearbyRange", 40);

    /// <summary>
    /// shardfolk.playerSightRange (tiles): a player this near can see a bot or a spot. Bots never
    /// appear, vanish or get moved within it (fast travel, approach spots, rescues).
    /// </summary>
    public static readonly int PlayerSightRange = Int("playerSightRange", 24);

    // ---- LLM (KoboldCpp, OpenAI-compatible endpoint) ------------------------------
    /// <summary>shardfolk.llmEnabled: off makes bots fall back to canned lines. [BotLlm on|off
    /// flips it until the next restart.</summary>
    public static bool LlmEnabled = Bool("llmEnabled", true);

    /// <summary>shardfolk.llmBaseUrl: KoboldCpp serves an OpenAI-compatible API under /v1.
    /// Point this at wherever it runs (from Docker, use the host's LAN IP or the container
    /// name, not 127.0.0.1).</summary>
    public static string LlmBaseUrl { get; internal set; } = String("llmBaseUrl", "http://127.0.0.1:5001/v1");

    /// <summary>shardfolk.llmModel: KoboldCpp ignores this (it serves whatever model is
    /// loaded) but the OpenAI request format requires the field.</summary>
    public static string LlmModel { get; internal set; } = String("llmModel", "koboldcpp");

    /// <summary>shardfolk.llmApiKey: sent as "Authorization: Bearer <key>" when set; empty sends
    /// none (KoboldCpp needs none). Stored in plain text in modernuo.json.</summary>
    public static string LlmApiKey { get; internal set; } = String("llmApiKey", "");

    /// <summary>shardfolk.llmMaxTokens: short replies feel like UO chat.</summary>
    public static int LlmMaxTokens { get; internal set; } = Int("llmMaxTokens", 60);

    /// <summary>shardfolk.llmTemperature.</summary>
    public static readonly double LlmTemperature = Double("llmTemperature", 0.8);

    /// <summary>shardfolk.llmTimeoutSeconds.</summary>
    public static int LlmTimeoutSeconds { get; internal set; } = Int("llmTimeoutSeconds", 30);

    /// <summary>shardfolk.llmMaxConcurrent: requests in flight across ALL bots. KoboldCpp
    /// answers one request at a time, so a second one would only wait behind the first; raise
    /// it only for a server that runs requests in parallel. Extra requests are dropped, not queued.</summary>
    public static int LlmMaxConcurrent { get; internal set; } = Int("llmMaxConcurrent", 1);

    /// <summary>shardfolk.llmBackoffSeconds: after a failed request (no server, timeout, HTTP
    /// error, bad reply) no request is sent for this long and bots use canned lines; one
    /// warning is logged per back-off. 0 = retry on every message.</summary>
    public static readonly int LlmBackoffSeconds = Int("llmBackoffSeconds", 300);

    /// <summary>shardfolk.llmWorldNote: a short note about the shard put first in every bot's
    /// prompt (the same for all bots, so the LLM server can reuse it from its cache). "" = none.</summary>
    public static readonly string LlmWorldNote = String("llmWorldNote", "");

    /// <summary>shardfolk.llmHistoryLines: the last exchanges between a bot and one speaker sent
    /// with each request (kept in memory only, dropped after 10 minutes of silence). 0 = none.</summary>
    public static readonly int LlmHistoryLines = Math.Clamp(Int("llmHistoryLines", 3), 0, 10);

    /// <summary>shardfolk.whereAnswers: "where is Minoc bank?" gets an instant answer with the
    /// direction and rough distance, without the LLM.</summary>
    public static readonly bool WhereAnswers = Bool("whereAnswers", true);

    // ---- Rumours (BotRumours) -----------------------------------------------------------
    /// <summary>shardfolk.rumours: a bot knows only the news it saw or was told, and bots pass it on where they
    /// gather. Off: every bot knows all the news of its facet at once.</summary>
    public static bool Rumours { get; internal set; } = Bool("rumours", true);

    /// <summary>shardfolk.rumourTellings: how often a piece of news is passed on, from the bot that saw it.</summary>
    public static int RumourTellings { get; internal set; } = Math.Clamp(Int("rumourTellings", 4), 1, 10);

    /// <summary>shardfolk.rumourHours: bots forget a piece of news this long after it happened. Time in which all
    /// bots are paused (pauseWhenEmpty) or the server is off does not count.</summary>
    public static int RumourHours { get; internal set; } = Math.Clamp(Int("rumourHours", 3), 1, 24);

    /// <summary>shardfolk.rumourPlayerNames: a rumour told in full names the player in it, as others saw them
    /// (never staff or a hidden player). Off: "a player".</summary>
    public static bool RumourPlayerNames { get; internal set; } = Bool("rumourPlayerNames", true);

    // ---- Daily rhythm (BotRhythm) -------------------------------------------------------
    /// <summary>shardfolk.dailyRhythm: bots log out and in over the day, following the curve
    /// below. Off: every bot that is logged out comes back, a few at a time. [BotRhythm on|off
    /// flips it until the next restart (through BotRhythm.SetEnabled).</summary>
    public static bool DailyRhythm = Bool("dailyRhythm", false);

    /// <summary>shardfolk.dailyRhythm as read at start-up: what a restart goes back to.</summary>
    public static readonly bool DailyRhythmSetting = DailyRhythm;

    /// <summary>shardfolk.rhythmPeakPercent: the share of each facet's bots online at rhythmPeakHour.</summary>
    public static readonly int RhythmPeakPercent = Math.Clamp(Int("rhythmPeakPercent", 75), 0, 100);

    /// <summary>shardfolk.rhythmPeakHour: the hour (0-23) with the most bots online.</summary>
    public static readonly int RhythmPeakHour = Math.Clamp(Int("rhythmPeakHour", 20), 0, 23);

    /// <summary>shardfolk.rhythmLowPercent: the share of each facet's bots online at rhythmLowHour.</summary>
    public static readonly int RhythmLowPercent = Math.Clamp(Int("rhythmLowPercent", 25), 0, 100);

    /// <summary>shardfolk.rhythmLowHour: the hour (0-23) with the fewest bots online.</summary>
    public static readonly int RhythmLowHour = Math.Clamp(Int("rhythmLowHour", 5), 0, 23);

    /// <summary>shardfolk.rhythmTimeZone: the clock the hours are read on, a TimeZoneInfo id such
    /// as "Europe/London"; "" = the server's local time.</summary>
    public static readonly string RhythmTimeZone = String("rhythmTimeZone", "");

    // ---- Chat behaviour -----------------------------------------------------------
    /// <summary>shardfolk.hearingRange: bots only "hear" speech within this many tiles.</summary>
    public static readonly int HearingRange = Int("hearingRange", 12);

    /// <summary>shardfolk.replyCooldownSeconds: minimum time between replies from one bot.</summary>
    public static readonly int ReplyCooldownSeconds = Int("replyCooldownSeconds", 6);

    /// <summary>
    /// shardfolk.chatFollowUpSeconds: a player who talks again within this long, without
    /// naming a bot, gets the answer from the bot that answered them last (if it can still hear).
    /// </summary>
    public static readonly int ChatFollowUpSeconds = Int("chatFollowUpSeconds", 30);

    /// <summary>
    /// shardfolk.chatHoldSeconds: a bot a player talks to (by name, or as their conversation
    /// partner) stops its errand, faces them and waits until this long after their last line, or
    /// until they walk out of hearing range. 0 = off.
    /// </summary>
    public static int ChatHoldSeconds { get; internal set; } = Int("chatHoldSeconds", 30);

    /// <summary>
    /// shardfolk.chatAmbientCooldownSeconds: after a bot answers a player's line that named no
    /// bot and followed no conversation, no bot answers such a line from that player for this long.
    /// </summary>
    public static readonly int ChatAmbientCooldownSeconds = Int("chatAmbientCooldownSeconds", 20);

    /// <summary>
    /// shardfolk.llmBlockedWords: comma-separated words or phrases; an LLM reply containing
    /// one (as a whole word) is dropped for a canned line, like the built-in list.
    /// </summary>
    public static readonly string LlmBlockedWords = String("llmBlockedWords", "");

    /// <summary>shardfolk.typingMsPerChar: fake "typing" delay per character of a reply.</summary>
    public static readonly int TypingMsPerChar = Int("typingMsPerChar", 60);

    /// <summary>shardfolk.maxMemoryNotes: how many remembered events a bot keeps.</summary>
    public static readonly int MaxMemoryNotes = Int("maxMemoryNotes", 12);

    // ---- Idle life ----------------------------------------------------------------
    /// <summary>
    /// shardfolk.idleLife: a bot a player can see while it waits (standing around, a deferred
    /// rescue, a watched goal) turns, glances at players, shuffles, bows or emotes now and then,
    /// and a bot that is standing or working greets a player who comes close.
    /// </summary>
    public static readonly bool IdleLife = Bool("idleLife", true);

    /// <summary>shardfolk.idleWanderTiles: how far an idle bot may shuffle from the spot where its wait began.</summary>
    public static readonly int IdleWanderTiles = Int("idleWanderTiles", 2);

    /// <summary>
    /// shardfolk.spotSpread: bots at a bank, shop, forge, mine, tree, dungeon, hangout or home
    /// each pick their own tile around it (BotSpots) and keep it while they use it. false = every
    /// bot stops on the first tile in range, as before.
    /// </summary>
    public static readonly bool SpotSpread = Bool("spotSpread", true);

    /// <summary>shardfolk.spotRingTiles: the farthest (tiles) a spot may be from its bank, shop or waypoint; each kind has its own smaller limit too (docs/daily-life.md, "Personal spots").</summary>
    public static readonly int SpotRingTiles = Math.Clamp(Int("spotRingTiles", 4), 0, 4);

    /// <summary>
    /// shardfolk.spotHangoutRingTiles / spotDungeonRingTiles: the farthest (tiles) a spot may be
    /// from a Hangout or Dungeon waypoint (or a dungeon's landing tile). Their crowds are the
    /// largest, so they have their own limit instead of spotRingTiles.
    /// </summary>
    public static readonly int SpotHangoutRingTiles = Math.Clamp(Int("spotHangoutRingTiles", 6), 0, BotSpots.MaxRingTiles);

    public static readonly int SpotDungeonRingTiles = Math.Clamp(Int("spotDungeonRingTiles", 6), 0, BotSpots.MaxRingTiles);

    /// <summary>shardfolk.spotClaimSeconds: a spot's claim lapses after this long if nothing renews or releases it.</summary>
    public static readonly int SpotClaimSeconds = Math.Max(10, Int("spotClaimSeconds", 180));

    /// <summary>
    /// shardfolk.idleEmotePercent: chance, in percent, that an idle action is a text emote
    /// (*yawns*), at Chattiness 100; quieter bots emote less in proportion. 0 = no text emotes.
    /// </summary>
    public static readonly int IdleEmotePercent = Int("idleEmotePercent", 3);

    /// <summary>shardfolk.greetRange: tiles within which a standing or working bot may greet a player.</summary>
    public static readonly int GreetRange = Int("greetRange", 5);

    /// <summary>shardfolk.greetRepeatMinutes: a bot greets (or decides not to greet) the same player at most once in this long.</summary>
    public static readonly int GreetRepeatMinutes = Int("greetRepeatMinutes", 30);

    /// <summary>shardfolk.greetCooldownSeconds: after any bot greets a player, no bot greets that player for this long.</summary>
    public static readonly int GreetCooldownSeconds = Int("greetCooldownSeconds", 60);

    // ---- Economy ------------------------------------------------------------------
    /// <summary>shardfolk.shopRange: how close a bot must be to a player vendor to buy.</summary>
    public static readonly int ShopRange = Int("shopRange", 2);

    // ---- Facets -------------------------------------------------------------------
    /// <summary>shardfolk.facets: which facets bots live on. Bot CPU cost depends on the
    /// number of bots, not facets.</summary>
    public static readonly string[] Facets = List("facets", "Felucca,Trammel");

    // A "Both" spawn point or waypoint stands for Britannia's pair only: their towns, mines
    // and forges share coordinates, while every other facet has a map of its own.
    private static readonly string[] _bothFacets = { "Felucca", "Trammel" };

    /// <summary>True for an entry stored as "Both" (Felucca and Trammel).</summary>
    public static bool IsBoth(string entryMap) => entryMap.Equals("Both", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for Felucca and Trammel, the facets a "Both" entry applies to.</summary>
    public static bool IsBothFacet(string facet) =>
        facet != null && Array.Exists(_bothFacets, f => f.Equals(facet, StringComparison.OrdinalIgnoreCase));

    /// <summary>True if the facet is listed in shardfolk.facets.</summary>
    public static bool IsListedFacet(string facet) =>
        facet != null && Array.Exists(Facets, f => f.Equals(facet, StringComparison.OrdinalIgnoreCase));

    /// <summary>True if an entry stored for <paramref name="entryMap"/> ("Both" or a facet
    /// name) applies on <paramref name="facet"/>.</summary>
    public static bool AppliesOn(string entryMap, string facet) =>
        facet != null && (entryMap.Equals(facet, StringComparison.OrdinalIgnoreCase) || IsBoth(entryMap) && IsBothFacet(facet));

    /// <summary>The other facet of the "Both" pair if <paramref name="facet"/> is one of them
    /// and the other is listed in shardfolk.facets; else null.</summary>
    public static string OtherBothFacet(string facet)
    {
        if (!IsBothFacet(facet))
        {
            return null;
        }

        foreach (var f in _bothFacets)
        {
            if (!f.Equals(facet, StringComparison.OrdinalIgnoreCase) && IsListedFacet(f))
            {
                return f;
            }
        }

        return null;
    }

    /// <summary>The facets of the "Both" pair that are listed in shardfolk.facets.</summary>
    public static string[] ListedBothFacets => _listedBothFacets ??= Array.FindAll(Facets, IsBothFacet);

    private static string[] _listedBothFacets;

    private static Map _defaultFacet;

    /// <summary>The first facet in shardfolk.facets that names a map: used wherever a bot,
    /// spawn point or profile has no usable facet of its own. Felucca only if no listed name
    /// is a map. Resolved on first use, because the maps do not exist yet when settings are
    /// read.</summary>
    public static Map DefaultFacet
    {
        get
        {
            if (_defaultFacet != null)
            {
                return _defaultFacet;
            }

            foreach (var name in Facets)
            {
                if (Map.TryParse(name, null, out var map) && map != null && map != Map.Internal)
                {
                    return _defaultFacet = map;
                }
            }

            // Not cached: the maps may not be loaded yet, so a later call may still find one.
            return Map.Felucca;
        }
    }

    // ---- Jobs: general ------------------------------------------------------------
    /// <summary>shardfolk.disabledJobs: jobs never given to new bots, e.g. "socialite".
    /// Existing bots keep their job.</summary>
    public static readonly string[] DisabledJobs = List("disabledJobs", "");

    /// <summary>shardfolk.raiseStatsOnStartup: at start-up, raise any bot's Str/Dex/Int that
    /// is below its job's starting range up to it (bots made before jobs had stats start at
    /// 0). Never lowers a stat or exceeds the stat cap.</summary>
    public static readonly bool RaiseStatsOnStartup = Bool("raiseStatsOnStartup", true);

    // ---- Outfits ------------------------------------------------------------------
    /// <summary>shardfolk.outfits: dress bots by job and level (BotOutfits): armour, weapons and
    /// spellbooks for adventurers and mages, job clothes for the rest. Off = plain shirt, pants
    /// and shoes. Everything given is blessed and cannot be moved, so it is never sold or looted.</summary>
    public static readonly bool Outfits = Bool("outfits", true);

    /// <summary>shardfolk.outfitTools: workers hold their tool (pickaxe, smith's hammer, hatchet).</summary>
    public static readonly bool OutfitTools = Bool("outfitTools", true);

    /// <summary>shardfolk.outfitRelevelExisting: existing adventurers, mages, crafters, miners and
    /// builders roll a level once (BotLevels), which sets their main skills and stat, even if
    /// that lowers them. Off = they keep their skills and are dressed for them.</summary>
    public static readonly bool OutfitRelevelExisting = Bool("outfitRelevelExisting", true);

    /// <summary>shardfolk.outfitUpgrades: a fighter or mage whose skills reach a new level buys
    /// the better pieces from an NPC shop with its own gold, never going below its gold reserve.
    /// Off = it keeps its outfit until staff re-dress it ([BotOutfit).</summary>
    public static readonly bool OutfitUpgrades = Bool("outfitUpgrades", true);

    /// <summary>shardfolk.removeOrphans: at start-up, delete orphan bot bodies (bot bodies
    /// whose profile is gone, see BotOrphans) instead of only logging them. Orphans that own a
    /// house are never deleted automatically, and none are at a start where bots.json does not
    /// match the world save (BotSaveCheck).</summary>
    public static bool RemoveOrphans { get; internal set; } = Bool("removeOrphans", false);

    /// <summary>shardfolk.copyIntoWorldSave: each world save also holds the bots' files, in its own
    /// Shardfolk folder, so ModernUO's backups and archives can be restored with the bots.json that
    /// matches them; start-up compares the two. Off: nothing is written into the save or compared.</summary>
    public static bool CopyIntoWorldSave { get; internal set; } = Bool("copyIntoWorldSave", true);

    /// <summary>shardfolk.profileBackups: at every world save, write a timestamped copy of the
    /// bot profiles to Backups/Shardfolk and keep this many; restore the one matching the
    /// world save you roll back to. 0 = off.</summary>
    public static readonly int ProfileBackups = Int("profileBackups", 20);

    /// <summary>shardfolk.pauseWhenEmpty: bots freeze while no real player is online (saves
    /// CPU, stops the economy drifting unwatched) and resume when someone logs in.</summary>
    public static readonly bool PauseWhenEmpty = Bool("pauseWhenEmpty", true);

    /// <summary>shardfolk.resumeSpreadSeconds: at start-up, and when the first player logs in
    /// to an empty shard, each bot waits a random 0 to this many seconds before it walks or
    /// plans again, so they don't all plan on the same tick. A bot a player can see resumes
    /// at once. 0 = no spread.</summary>
    public static readonly int ResumeSpreadSeconds = Math.Max(0, Int("resumeSpreadSeconds", 10));

    /// <summary>shardfolk.packFullPercent: a bot whose backpack holds this share of its item
    /// or weight limit stops gathering and working, and sells or banks its surplus first.</summary>
    public static readonly int PackFullPercent = Math.Clamp(Int("packFullPercent", 85), 1, 100);

    /// <summary>shardfolk.statsLogMinutes: logs a one-line [BotStats summary every this many
    /// minutes. 0 = off.</summary>
    public static readonly int StatsLogMinutes = Math.Max(0, Int("statsLogMinutes", 0));

    /// <summary>shardfolk.farTravelTiles / farTravelMsPerTile: trips longer than this are
    /// "fast travel" if nobody can see the bot leave or arrive: it waits roughly the walking
    /// time, then appears at the goal. If a player is watching, the bot really walks.</summary>
    public static readonly int FarTravelTiles = Int("farTravelTiles", 40);
    public static readonly int FarTravelMsPerTile = Int("farTravelMsPerTile", 350);

    /// <summary>shardfolk.walkTimeoutSeconds: give up a walk step (and re-plan) after this much
    /// walking, counted in thinks (this / thinkIntervalMs), so a bot thinking 1 tick in N gets N
    /// times as long. Fast-travel waits don't count. An unwatched bot whose goal stays watched
    /// this long blocks that goal for walkBlockMinutes.</summary>
    public static readonly int WalkTimeoutSeconds = Int("walkTimeoutSeconds", 150);

    /// <summary>shardfolk.walkLegTiles: a walk to a goal farther than this is split into legs of
    /// about this many tiles, each checked with the pathfinder before it is used. The pathfinder
    /// only searches a 38-tile box, so keep it well under that. 0 = no legs.</summary>
    public static readonly int WalkLegTiles = Int("walkLegTiles", 20);

    /// <summary>shardfolk.walkStuckSeconds: a walk gives up when it has not got at least one tile
    /// closer to its current leg in this long, counted in thinks like walkTimeoutSeconds.</summary>
    public static readonly int WalkStuckSeconds = Int("walkStuckSeconds", 10);

    /// <summary>shardfolk.walkBlockMinutes: a goal a bot still failed to reach after a sidestep
    /// is skipped by that bot's planner for this long.</summary>
    public static readonly int WalkBlockMinutes = Int("walkBlockMinutes", 10);

    /// <summary>shardfolk.walkLog: logs one line per walk outcome (arrived, sidestep, blocked,
    /// rescue...). For diagnosing pathing; noisy with many bots.</summary>
    public static readonly bool WalkLog = Bool("walkLog", false);

    /// <summary>shardfolk.vendorLog: logs what a bot decided at each player vendor it browses (what it
    /// bought, or why nothing: out of reach, not wanted, price over its cap, too little gold, pack full).</summary>
    public static readonly bool VendorLog = Bool("vendorLog", false);

    /// <summary>
    /// shardfolk.openDoors: bots open closed doors in their way, by player rules (never a locked
    /// door; a house door only in a house the bot owns or co-owns). Off = doors are walls to bots.
    /// </summary>
    public static readonly bool OpenDoors = Bool("openDoors", true);

    // ---- Road graph ---------------------------------------------------------------
    /// <summary>shardfolk.roadGraph: a watched bot walking farther than walkLegTiles follows a
    /// route over the facet's road graph ([BotRoads build). Off, or with no graph file, bots
    /// walk with legs alone.</summary>
    public static readonly bool RoadGraph = Bool("roadGraph", true);

    /// <summary>shardfolk.roadGridTiles: one graph node per this many tiles. Changing it needs
    /// a [BotRoads build (a file built with another value is not loaded).</summary>
    public static readonly int RoadGridTiles = Int("roadGridTiles", 16);

    /// <summary>shardfolk.roadCostFactor: what a step on a road land tile costs, against 1 for
    /// any other step. Baked into the graph at build time.</summary>
    public static readonly double RoadCostFactor = Double("roadCostFactor", 0.6);

    /// <summary>shardfolk.roadTileIds: land ids counted as road IN ADDITION to the built-in list
    /// (dirt roads, cobblestones, flagstone), e.g. "0x547-0x556,0x5A0". Baked in at build time.</summary>
    public static readonly string RoadTileIds = String("roadTileIds", "");

    /// <summary>shardfolk.roadMaxExpand: a route search gives up after expanding this many nodes.</summary>
    public static readonly int RoadMaxExpand = Int("roadMaxExpand", 20000);

    /// <summary>shardfolk.roadSearchesPerTick: at most this many route searches per server tick,
    /// across all bots; the rest wait a think.</summary>
    public static readonly int RoadSearchesPerTick = Int("roadSearchesPerTick", 2);

    /// <summary>shardfolk.roadPenaltyMinutes: an edge a bot gave up on costs x4 (doubling while
    /// it keeps failing) for all bots for this long.</summary>
    public static readonly int RoadPenaltyMinutes = Int("roadPenaltyMinutes", 30);

    /// <summary>shardfolk.vendorSearchRange: how far from home to look for NPC vendors,
    /// bankers and player shops.</summary>
    public static readonly int VendorSearchRange = Int("vendorSearchRange", 80);

    /// <summary>shardfolk.maxWorkDistance: how far from home a waypoint (mine, forge,
    /// dungeon...) may be and still be used.</summary>
    public static readonly int MaxWorkDistance = Int("maxWorkDistance", 800);

    /// <summary>shardfolk.pickFromAllWaypoints: waypoint kinds where a bot picks at random from
    /// every waypoint within MaxWorkDistance instead of the 3 nearest to its home.</summary>
    public static readonly string[] PickFromAllWaypoints = List("pickFromAllWaypoints", "Mine");

    /// <summary>
    /// shardfolk.waypointSpreadTiles: kinds that pick among the 3 nearest waypoints (all but
    /// pickFromAllWaypoints) only consider waypoints at most this much farther than the nearest
    /// one, so a town with one hangout or forge doesn't send its bots to the next town.
    /// </summary>
    public static readonly int WaypointSpreadTiles = Int("waypointSpreadTiles", 40);

    // ---- Jobs: economy knobs ------------------------------------------------------
    /// <summary>shardfolk.goldPayoutPercent: scales ALL gold bots receive from NPC sales and
    /// adventurer loot. 100 = normal. The main lever against bots inflating the economy.</summary>
    public static readonly int GoldPayoutPercent = Int("goldPayoutPercent", 100);

    /// <summary>shardfolk.livingCostPercent (0-25, decimals allowed): for each hour it runs, a bot pays this
    /// much of its gold above livingCostFree, from its bank (BotLivingCosts). 0 = off.</summary>
    public static double LivingCostPercent { get; internal set; } = Math.Clamp(Double("livingCostPercent", 0), 0, 25);

    /// <summary>shardfolk.livingCostFree: the gold (pack and bank) no living costs are asked for. Keep it above
    /// what bots save for: a shop house, its first wages and their reserve.</summary>
    public static int LivingCostFree { get; internal set; } = Math.Max(0, Int("livingCostFree", 12000));

    /// <summary>shardfolk.workCycleSeconds: one mining swing / craft / hunt "round".</summary>
    public static readonly int WorkCycleSeconds = Int("workCycleSeconds", 12);
    public static readonly int MinerCyclesPerTrip = Int("minerCyclesPerTrip", 12);
    public static readonly int CrafterCyclesPerTrip = Int("crafterCyclesPerTrip", 8);
    public static readonly int AdventurerCyclesPerTrip = Int("adventurerCyclesPerTrip", 12);

    /// <summary>shardfolk.adventurerGoldMin / adventurerGoldMax: gold per hunting round,
    /// before GoldPayoutPercent.</summary>
    public static readonly int AdventurerGoldMin = Int("adventurerGoldMin", 10);
    public static readonly int AdventurerGoldMax = Int("adventurerGoldMax", 60);

    /// <summary>shardfolk.ingotsToSell: a miner sells once it holds this many.</summary>
    public static readonly int IngotsToSell = Int("ingotsToSell", 30);
    public static readonly int OreToSmelt = Int("oreToSmelt", 24);

    /// <summary>shardfolk.crafterIngotsWanted: how much of each material a crafter buys at once
    /// (ingots, cloth, hides, boards); it buys again below a quarter of it.</summary>
    public static readonly int CrafterIngotsWanted = Int("crafterIngotsWanted", 100);

    /// <summary>shardfolk.crafterPractiseGold: gold a day a crafter with nothing that pays at its
    /// skill may spend on materials to practise (only above its gold reserve). 0 = never.</summary>
    public static readonly int CrafterPractiseGold = Int("crafterPractiseGold", 500);

    /// <summary>shardfolk.crafterTrainPercent: while something pays, this share of a crafter's choices
    /// goes to the cheapest item it can still gain skill on (raw chance 0.5 to 1). 0 = off.</summary>
    public static readonly int CrafterTrainPercent = Math.Clamp(Int("crafterTrainPercent", 20), 0, 100);

    /// <summary>shardfolk.crafterSpecialities: new crafters roll a speciality by crafterMix, and
    /// crafters from before specialities roll one once. Off: new crafters are blacksmiths and none
    /// is upgraded; crafters that already have a speciality keep it (a rollout switch, not an undo).</summary>
    public static readonly bool CrafterSpecialities = Bool("crafterSpecialities", true);

    /// <summary>shardfolk.crafterMix: the weights of the specialities new and upgraded crafters roll.</summary>
    public static readonly string CrafterMix = String("crafterMix", "blacksmith:35,tailor:25,carpenter:20,tinker:12,bowyer:8");

    /// <summary>shardfolk.mageReagentsWanted: a mage keeps this many of each of the eight
    /// reagents, restocking at an NPC shop when any falls below a quarter of it. Each hunting
    /// round uses up a couple.</summary>
    public static readonly int MageReagentsWanted = Int("mageReagentsWanted", 20);

    /// <summary>shardfolk.houseDeedCost: what a builder pays for a house deed.</summary>
    public static readonly int HouseDeedCost = Int("houseDeedCost", 45000);

    /// <summary>shardfolk.buildSiteMaxTiles: a builder takes no BuildSite plot farther away than this;
    /// the plot waits for a nearer builder. 0 = any distance.</summary>
    public static readonly int BuildSiteMaxTiles = Math.Max(0, Int("buildSiteMaxTiles", 1000));

    // ---- Buying from player vendors -----------------------------------------------
    /// <summary>shardfolk.vendorPriceMultiplier: a bot skips a player-vendor listing that costs
    /// more than this many times what an NPC shop charges for the same item (times its amount).</summary>
    public static readonly double VendorPriceMultiplier = Double("vendorPriceMultiplier", 3.0);

    /// <summary>shardfolk.vendorFlatPriceCap: the most a bot pays for one listing of an item that
    /// no NPC shop sells, so it has no NPC price to compare against.</summary>
    public static readonly int VendorFlatPriceCap = Int("vendorFlatPriceCap", 500);

    /// <summary>shardfolk.vendorSpendPerHour: the most gold one bot spends at player vendors in an
    /// hour. A listing over it is never bought. 0 = no limit.</summary>
    public static readonly int VendorSpendPerHour = Int("vendorSpendPerHour", 2000);

    // ---- Death --------------------------------------------------------------------
    /// <summary>shardfolk.reviveDelaySeconds: time spent as a ghost.</summary>
    public static readonly int ReviveDelaySeconds = Int("reviveDelaySeconds", 30);

    /// <summary>shardfolk.reviveGoldLossPercent: fee taken from pack gold when revived.</summary>
    public static readonly int ReviveGoldLossPercent = Int("reviveGoldLossPercent", 10);

    /// <summary>
    /// shardfolk.deathRobe: a revived bot wears its death robe, its outfit (clothes, armour,
    /// weapon) held out of reach until it reaches its corpse (BotDeathRobe).
    /// </summary>
    public static readonly bool DeathRobe = Bool("deathRobe", true);

    /// <summary>shardfolk.deathRobeSeconds: how soon the outfit goes back on when the bot is not going back for its corpse, or gave up on the way.</summary>
    public static readonly int DeathRobeSeconds = Int("deathRobeSeconds", 30);

    /// <summary>shardfolk.reviveBandages: a revived bot with fewer bandages than this is given enough to have this many (0 = none).</summary>
    public static readonly int ReviveBandages = Int("reviveBandages", 5);

    // ---- Combat and danger (BotFight, BotDanger) ------------------------------------
    /// <summary>shardfolk.selfDefence: attacked fighters fight back and everyone flees when low.
    /// Off: an attacked bot stands, as before.</summary>
    public static readonly bool SelfDefence = Bool("selfDefence", true);

    /// <summary>shardfolk.fleeHealthPercent: a bot flees at or below this share of its max hits.</summary>
    public static readonly int FleeHealthPercent = Math.Clamp(Int("fleeHealthPercent", 35), 0, 100);

    /// <summary>shardfolk.fleeDanger: a fighter flees at once from an attacker whose threat/power
    /// ratio (BotCombat.DangerRatio) is at or above this, instead of fighting it. 0 = never.</summary>
    public static readonly double FleeDanger = Math.Max(0, Double("fleeDanger", 1.5));

    /// <summary>shardfolk.fleeGiveUpSeconds: a fleeing bot stops running once its attacker has been
    /// gone this long, and carries on home.</summary>
    public static readonly int FleeGiveUpSeconds = Math.Max(1, Int("fleeGiveUpSeconds", 30));

    /// <summary>shardfolk.watchedHunting: an adventurer or mage a player watches at a Dungeon waypoint
    /// fights real creatures nobody else is fighting, and loots its own kills.</summary>
    public static readonly bool WatchedHunting = Bool("watchedHunting", true);

    /// <summary>shardfolk.huntLog: logs, for every dungeon cycle a player character watches, whether
    /// the bot found a creature to hunt and why not (for testing; [BotWatch shows it anyway).</summary>
    public static readonly bool HuntLog = Bool("huntLog", false);

    /// <summary>shardfolk.huntRange: tiles from the Dungeon waypoint a watched bot looks for a
    /// creature to hunt, walking out to it; a hunt is given up past this plus 4 (the leash).</summary>
    public static readonly int HuntRange = Int("huntRange", 24);

    /// <summary>shardfolk.huntMaxDanger: creatures with a threat/power ratio at or above this are left
    /// alone (for an average adventurer an orc is about 0.6, an ogre 1.0, a dragon 4.0).</summary>
    public static readonly double HuntMaxDanger = Double("huntMaxDanger", 1.0);

    /// <summary>shardfolk.bandagesWanted: bandages an adventurer or mage with Healing keeps, bought
    /// from an NPC when below a quarter of it. 0 = never buys any.</summary>
    public static readonly int BandagesWanted = Int("bandagesWanted", 20);

    /// <summary>shardfolk.dangerHours: a bot avoids the waypoint it died at for this long, if it has
    /// another choice. 0 = off.</summary>
    public static readonly double DangerHours = Double("dangerHours", 6);

    /// <summary>shardfolk.dangerRadius: a death counts against the nearest waypoint within this many tiles.</summary>
    public static readonly int DangerRadius = Int("dangerRadius", 24);

    /// <summary>shardfolk.dangerDeaths: this many bot deaths at one waypoint within dangerWindowMinutes
    /// mark it dangerous for every bot for that long. 0 = off.</summary>
    public static readonly int DangerDeaths = Int("dangerDeaths", 3);

    /// <summary>shardfolk.dangerWindowMinutes: the window for dangerDeaths, and how long the mark lasts.</summary>
    public static readonly int DangerWindowMinutes = Int("dangerWindowMinutes", 60);
}
