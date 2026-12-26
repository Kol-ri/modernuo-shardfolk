// =====================================================================================
//  Shardfolk / BotStats.cs
//
//  Counters for [BotStats: what the bots did over the last 60 minutes and since start-up
//  (or the last [BotStats reset). Each counter is a plain long, bumped on the game loop where
//  the event already happens; the last hour is kept as 60 one-minute rows. Once a minute every
//  brain's state (walking, working, ...) is sampled, which gives the activity shares, and
//  the tiles where two or more live bots stand are counted ("Stacked"). The busiest small
//  areas ("Crowds", BotDensity) are worked out only when the report is asked for.
//
//  COMMANDS (GameMaster+)
//    [BotStats [reset]            Show the counters, or clear them
//    [BotWatch <name> | off       Keep the last 20 decisions of one bot; [BotWatch shows them
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Commands;
using Server.Logging;
using Server.Mobiles;

namespace Server.Shardfolk;

/// <summary>A counted event. The Activity* entries are once-a-minute samples of brain states.</summary>
public enum BotStat
{
    WalkStarted,
    WalkFinished,
    WalkGiveUp,
    Sidestep,
    SpotPicked,
    SpotRingFull,
    SpotNudged,
    SpotNextHangout,
    SpotStrollInstead,
    DungeonExitFirst,
    DungeonNoExit,
    GateTravel,
    GoalBlocked,
    RescueDeferred,
    RescueDone,
    FastTravel,
    FastTravelCancelled,
    RoutePlanned,
    RouteFailed,

    ChatHeard,
    ChatAnswered,
    LlmOk,
    LlmTimeout,
    LlmFailed,
    LlmFiltered,
    LlmBackoff,
    LlmBusy,
    CannedReply,
    Greeting,

    Death,
    Revive,
    CorpseTrip,
    CorpseRecovered,
    CorpseGone,
    CorpseLeft,
    CorpseUnreached,

    FightBack,
    DefendKill,
    Fled,
    FledTooStrong,
    GuardCall,
    Bandaged,
    HuntStarted,
    HuntKill,
    LootCorpses,
    LootGold,
    LootGems,
    WatchedCycleNoLoot,
    DangerMarked,

    GoldLoot,
    GoldNpcSales,
    GoldNpcBuys,
    GoldPlayerVendors,
    GoldReviveFees,
    GoldDeeds,
    GoldLessons,
    GoldLivingCosts,
    GoldShopFees,

    PackFullUnload,
    PackFullSmelt,
    PackFullBankTrip,
    PackFullIdle,
    ItemsDepositedAtBank,
    ItemsBankedFromAfar,
    ItemsDeleted,
    NoForgeInRange,

    OutfitDressed,
    OutfitRerolled,
    OutfitPieceGiven,
    OutfitUpgradeWanted,
    OutfitPieceBought,
    GoldOutfits,
    OutfitTooPoor,
    OutfitNoVendor,

    ActivityWalking,
    ActivityWorking,
    ActivityWaiting,
    ActivityFastTravel,
    ActivityDead,
    ActivityPaused,
    ActivityAddonControl,
    ActivityOffline,

    RhythmLogin,
    RhythmLogout,

    LlmRequests,
    LlmReplyMs,
    LlmPromptChars,
    WhereAnswered,
    LlmBackgroundRequests,
    LlmBackgroundReplyMs,

    GoalReached,
    GoalDropped,
    Lesson,

    NewsItem,
    NewsPushedOut,
    NewsStayedMinutes,
    RumourSwap,
    RumourTold,
}

/// <summary>What a brain is doing, for the activity samples.</summary>
public enum BotActivity
{
    Walking,
    Working,
    Waiting,
    FastTravel,
    Dead,
    Paused,
    AddonControl,
    Offline,
}

public static class BotStats
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotStats));

    private static readonly int StatCount = Enum.GetValues<BotStat>().Length;

    private const int WindowMinutes = 60;

    private static readonly long[] _total = new long[StatCount];
    private static readonly long[,] _minutes = new long[WindowMinutes, StatCount];
    private static readonly long[] _minuteOf = NewMinuteRows();
    private static DateTime _since = DateTime.UtcNow;

    private static long[] NewMinuteRows()
    {
        var a = new long[WindowMinutes];
        Array.Fill(a, long.MinValue);
        return a;
    }

    /// <summary>One bots.json write at a world save: loop part (copy) and writer part (serialize + write).</summary>
    public sealed record SaveTime(DateTime At, int Profiles, double LoopMs, double WriterMs, bool Written);

    // Set on the world-save writer thread, read on the loop: an immutable array swapped whole.
    private static volatile SaveTime[] _saves = Array.Empty<SaveTime>();

    /// <summary>The newest bots.json write at a world save, or null if none yet.</summary>
    internal static SaveTime LastSave => _saves is { Length: > 0 } s ? s[0] : null;
    private const int SavesKept = 5;

    public static void Configure()
    {
        CommandSystem.Register("BotStats", AccessLevel.GameMaster, BotStats_OnCommand);
        CommandSystem.Register("BotWatch", AccessLevel.GameMaster, BotWatch_OnCommand);
    }

    public static void Initialize()
    {
        if (!BotConfig.Enabled)
        {
            return;
        }

        Timer.StartTimer(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1), SampleActivity);

        if (BotConfig.StatsLogMinutes > 0)
        {
            var every = TimeSpan.FromMinutes(BotConfig.StatsLogMinutes);
            Timer.StartTimer(every, every, LogSummary);
        }
    }

    /// <summary>Counts <paramref name="n"/> of <paramref name="stat"/>. Game thread.</summary>
    public static void Add(BotStat stat, long n = 1)
    {
        if (n == 0)
        {
            return;
        }

        var row = Row();
        _minutes[row, (int)stat] += n;
        _total[(int)stat] += n;
    }

    private static int Row()
    {
        var minute = Core.TickCount / 60000;
        var row = (int)((minute % WindowMinutes + WindowMinutes) % WindowMinutes);

        if (_minuteOf[row] != minute)
        {
            _minuteOf[row] = minute;

            for (var s = 0; s < StatCount; s++)
            {
                _minutes[row, s] = 0;
            }
        }

        return row;
    }

    /// <summary>The last 60 minutes' count of <paramref name="stat"/>.</summary>
    public static long LastHour(BotStat stat)
    {
        var now = Core.TickCount / 60000;
        long sum = 0;

        for (var row = 0; row < WindowMinutes; row++)
        {
            var minute = _minuteOf[row];

            // Subtraction, so a wrapping tick count still ages rows correctly.
            if (minute != long.MinValue && now - minute >= 0 && now - minute < WindowMinutes)
            {
                sum += _minutes[row, (int)stat];
            }
        }

        return sum;
    }

    public static long SinceStart(BotStat stat) => _total[(int)stat];

    // ---- Requests from players, by kind (BotRequests): since start-up only, there are few -----

    private static readonly long[,] _requests = new long[Enum.GetValues<BotRequestKind>().Length, Enum.GetValues<BotRequestOutcome>().Length];
    private static readonly long[,] _requestEnds = new long[Enum.GetValues<BotRequestKind>().Length, Enum.GetValues<BotRequestEnd>().Length];

    /// <summary>Counts what became of a player's request. Game thread.</summary>
    internal static void AddRequest(BotRequestKind kind, BotRequestOutcome outcome) => _requests[(int)kind, (int)outcome]++;

    /// <summary>Counts how a started request ended. Game thread.</summary>
    internal static void AddRequestEnd(BotRequestKind kind, BotRequestEnd end) => _requestEnds[(int)kind, (int)end]++;

    internal static long RequestCount(BotRequestKind kind, BotRequestOutcome outcome) => _requests[(int)kind, (int)outcome];

    internal static long RequestEnds(BotRequestKind kind, BotRequestEnd end) => _requestEnds[(int)kind, (int)end];

    /// <summary>One short line per kind asked for: "  Guide: Started 3, Refused 1; ended Arrived 2, LeftBehind 1".</summary>
    internal static void AddRequestLines(List<string> lines)
    {
        lines.Add("Requests from players, since start:");
        var any = false;

        foreach (var kind in Enum.GetValues<BotRequestKind>())
        {
            var counts = new List<string>();
            var ends = new List<string>();

            foreach (var outcome in Enum.GetValues<BotRequestOutcome>())
            {
                if (_requests[(int)kind, (int)outcome] is > 0 and var n)
                {
                    counts.Add($"{outcome} {n}");
                }
            }

            foreach (var end in Enum.GetValues<BotRequestEnd>())
            {
                if (_requestEnds[(int)kind, (int)end] is > 0 and var n)
                {
                    ends.Add($"{end} {n}");
                }
            }

            if (counts.Count + ends.Count > 0)
            {
                any = true;
                lines.Add($"  {kind}: {string.Join(", ", counts)}{(ends.Count > 0 ? $"; ended {string.Join(", ", ends)}" : "")}");
            }
        }

        if (!any)
        {
            lines.Add("  none");
        }
    }

    private static void Reset()
    {
        Array.Clear(_total);
        Array.Clear(_minutes);
        Array.Fill(_minuteOf, long.MinValue);
        Array.Clear(_stacked);
        Array.Clear(_stackedWatched);
        _stackSamples = 0;
        _since = DateTime.UtcNow;
        ResetCrafters();
        Array.Clear(_requests);
        Array.Clear(_requestEnds);
        BotDanger.ResetStats();
        BotSpots.ResetStats();
    }

    /// <summary>World-save writer thread: records one bots.json write.</summary>
    internal static void RecordSave(SaveTime save)
    {
        var old = _saves;
        var keep = Math.Min(old.Length, SavesKept - 1);
        var next = new SaveTime[keep + 1];
        next[0] = save;
        Array.Copy(old, 0, next, 1, keep);
        _saves = next;
    }

    // ---- Stacking -------------------------------------------------------------------
    // Once a minute, one pass over the bots: tiles where two or more live bots stand. A tile is
    // "watched" when a player is near any bot on it.

    private static readonly Dictionary<(Map Map, Point3D Tile), (int Bots, bool Watched)> _tiles = new();

    // The last WindowMinutes samples, as a ring: stacked tiles and watched stacked tiles.
    private static readonly int[] _stacked = new int[WindowMinutes];
    private static readonly int[] _stackedWatched = new int[WindowMinutes];
    private static int _stackSamples;

    /// <summary>The last sample: tiles with 2+ live bots.</summary>
    public static int Stacked { get; private set; }

    /// <summary>The last sample: stacked tiles a player is near.</summary>
    public static int StackedWatched { get; private set; }

    private static void SampleStacking()
    {
        foreach (var brain in BotManager.AllBrains)
        {
            if (brain.Body is not { Deleted: false, Alive: true } bot || bot.Map == null || bot.Map == Map.Internal)
            {
                continue;
            }

            var key = (bot.Map, bot.Location);
            _tiles.TryGetValue(key, out var t);
            _tiles[key] = (t.Bots + 1, t.Watched || brain.PlayersNear);
        }

        var stacked = 0;
        var watched = 0;

        foreach (var (_, t) in _tiles)
        {
            if (t.Bots >= 2)
            {
                stacked++;

                if (t.Watched)
                {
                    watched++;
                }
            }
        }

        _tiles.Clear();

        Stacked = stacked;
        StackedWatched = watched;
        var row = _stackSamples % WindowMinutes;
        _stacked[row] = stacked;
        _stackedWatched[row] = watched;
        _stackSamples++;
    }

    private static string StackedLine()
    {
        var n = Math.Min(_stackSamples, WindowMinutes);

        if (n == 0)
        {
            return "Stacked: no samples yet";
        }

        long sum = 0;
        long sumWatched = 0;
        var max = 0;

        for (var i = 0; i < n; i++)
        {
            sum += _stacked[i];
            sumWatched += _stackedWatched[i];
            max = Math.Max(max, _stacked[i]);
        }

        return $"Stacked: {Stacked} tiles with 2+ bots (watched {StackedWatched}); last {n} min avg {(double)sum / n:F1} (watched {(double)sumWatched / n:F1}), max {max}";
    }

    private static string SpotsLine() =>
        BotConfig.SpotSpread
            ? $"Spots: {BotSpots.ClaimCount} claimed, {BotSpots.CachedRings} rings cached; picked {Pair(BotStat.SpotPicked)}, ring full {Pair(BotStat.SpotRingFull)}, moved off a shared tile {Pair(BotStat.SpotNudged)}, hangout full: next hangout {Pair(BotStat.SpotNextHangout)}, strolled instead {Pair(BotStat.SpotStrollInstead)}; no tile since start: {BotSpots.DescribeMisses()}; hangouts full most often: {BotSpots.TopFullHangouts(5)}"
            : "Spots: off (spotSpread false)";

    private static string DungeonExitsLine() =>
        $"Dungeon exits: left by the gate before a trip {Pair(BotStat.DungeonExitFirst)}, fast travel timed via a gate {Pair(BotStat.GateTravel)}, walks out of a dungeon with no known gate {Pair(BotStat.DungeonNoExit)}";

    private static void SampleActivity()
    {
        SampleStacking();

        foreach (var brain in BotManager.AllBrains)
        {
            Add(
                brain.CurrentActivity switch
                {
                    BotActivity.Walking    => BotStat.ActivityWalking,
                    BotActivity.Working    => BotStat.ActivityWorking,
                    BotActivity.FastTravel => BotStat.ActivityFastTravel,
                    BotActivity.Dead       => BotStat.ActivityDead,
                    BotActivity.Paused     => BotStat.ActivityPaused,
                    BotActivity.Offline    => BotStat.ActivityOffline,
                    BotActivity.AddonControl => BotStat.ActivityAddonControl,
                    _                      => BotStat.ActivityWaiting
                }
            );
        }
    }

    // ---- Output -------------------------------------------------------------------

    private static readonly (BotStat Stat, string Name)[] ActivityNames =
    {
        (BotStat.ActivityWalking, "walking"), (BotStat.ActivityWorking, "working"), (BotStat.ActivityWaiting, "waiting"),
        (BotStat.ActivityFastTravel, "fast travel"), (BotStat.ActivityDead, "dead"), (BotStat.ActivityPaused, "paused"),
        (BotStat.ActivityAddonControl, "add-on control"), (BotStat.ActivityOffline, "offline")
    };

    private static string Pair(BotStat stat) => $"{LastHour(stat)}/{SinceStart(stat)}";

    private static string Shares(bool lastHour)
    {
        long all = 0;

        foreach (var (stat, _) in ActivityNames)
        {
            all += lastHour ? LastHour(stat) : SinceStart(stat);
        }

        if (all == 0)
        {
            return "no samples yet";
        }

        var parts = new List<string>();

        foreach (var (stat, name) in ActivityNames)
        {
            var n = lastHour ? LastHour(stat) : SinceStart(stat);

            if (n > 0)
            {
                parts.Add($"{name} {n * 100.0 / all:F0}%");
            }
        }

        return string.Join(", ", parts);
    }

    /// <summary>Average LLM reply time and system prompt length, last 60 minutes and since start.</summary>
    private static string LlmTimingLine()
    {
        var hourN = LastHour(BotStat.LlmRequests);
        var allN = SinceStart(BotStat.LlmRequests);
        var hourMs = hourN > 0 ? LastHour(BotStat.LlmReplyMs) / hourN : 0;
        var allMs = allN > 0 ? SinceStart(BotStat.LlmReplyMs) / allN : 0;
        var hourChars = hourN > 0 ? LastHour(BotStat.LlmPromptChars) / hourN : 0;
        var allChars = allN > 0 ? SinceStart(BotStat.LlmPromptChars) / allN : 0;

        var bgN = SinceStart(BotStat.LlmBackgroundRequests);
        var bgMs = bgN > 0 ? SinceStart(BotStat.LlmBackgroundReplyMs) / bgN : 0;

        return $"LLM requests {hourN}/{allN}: average reply {hourMs}/{allMs} ms, system prompt {hourChars}/{allChars} chars (about {hourChars / 4}/{allChars / 4} tokens); where-answers {Pair(BotStat.WhereAnswered)}; background (add-ons) {Pair(BotStat.LlmBackgroundRequests)}, average {bgMs} ms since start";
    }

    private static string FacetCounts()
    {
        var counts = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var brain in BotManager.AllBrains)
        {
            var name = BotManager.EffectiveMap(brain.Body)?.Name ?? "(none)";
            counts[name] = counts.TryGetValue(name, out var n) ? n + 1 : 1;
        }

        var parts = new List<string>(counts.Count);

        foreach (var (facet, n) in counts)
        {
            parts.Add($"{facet} {n}");
        }

        return parts.Count > 0 ? string.Join(", ", parts) : "none";
    }

    private static string Since()
    {
        var span = DateTime.UtcNow - _since;
        return span.TotalHours >= 1 ? $"{(int)span.TotalHours}h {span.Minutes}m" : $"{span.Minutes}m";
    }

    [Usage("BotStats [fights | reset]")]
    [Description("Shows what the bots did in the last 60 minutes and since start-up (or the last reset). 'fights' shows only fights, hunts, loot and dangerous waypoints.")]
    private static void BotStats_OnCommand(CommandEventArgs e)
    {
        var m = e.Mobile;

        if (e.Length > 0 && e.GetString(0).Equals("reset", StringComparison.OrdinalIgnoreCase))
        {
            Reset();
            BotReply.Send(m, "Shardfolk stats cleared.");
            return;
        }

        if (e.Length > 0 && e.GetString(0).Equals("fights", StringComparison.OrdinalIgnoreCase))
        {
            var fights = new List<string>(8) { $"Shardfolk {BotVersion.Version} fights, each as last 60 min / since start ({Since()}):" };
            AddFightLines(fights);

            foreach (var line in fights)
            {
                BotReply.Send(m, line);
            }

            return;
        }

        foreach (var line in ReportLines())
        {
            var red = BotSaveCheck.Current is { Red: true } check && (line == check.Text || line == check.Detail);
            BotReply.Send(m, red ? 33 : BotReply.NormalHue, line);
        }
    }

    /// <summary>The [BotStats report, one entry per line ([BotStats, [Bots).</summary>
    internal static List<string> ReportLines()
    {
        var lines = new List<string>(20);

        lines.Add($"Shardfolk {BotVersion.Version} stats, each as last 60 min / since start ({Since()}):");
        lines.Add($"Bots: {BotManager.BotCount} active, {BotManager.DormantCount} dormant; active per facet: {FacetCounts()}; players online {BotManager.PlayersOnline}");
        lines.Add($"Daily rhythm {(BotConfig.DailyRhythm ? "on" : "off")}, online share now {BotRhythm.SharePercentNow():F0}%: {BotRhythm.CountsLine()}; logins {Pair(BotStat.RhythmLogin)}, logouts {Pair(BotStat.RhythmLogout)}");
        lines.Add($"Activity, last 60 min: {Shares(true)}");
        lines.Add($"Activity, since start: {Shares(false)}");
        lines.Add(StackedLine());
        BotDensity.AddReportLines(lines);
        lines.Add(SpotsLine());
        lines.Add(DungeonExitsLine());
        lines.Add(
            $"Walks: started {Pair(BotStat.WalkStarted)}, finished {Pair(BotStat.WalkFinished)}, give-ups {Pair(BotStat.WalkGiveUp)}, sidesteps {Pair(BotStat.Sidestep)}, goal blocks {Pair(BotStat.GoalBlocked)}"
        );
        lines.Add(
            $"Rescues: deferred {Pair(BotStat.RescueDeferred)}, done {Pair(BotStat.RescueDone)}. Fast travel {Pair(BotStat.FastTravel)}, cancelled {Pair(BotStat.FastTravelCancelled)}. Road routes planned {Pair(BotStat.RoutePlanned)}, failed {Pair(BotStat.RouteFailed)}"
        );
        lines.Add(
            $"Chat: heard {Pair(BotStat.ChatHeard)}, answered {Pair(BotStat.ChatAnswered)}, greetings {Pair(BotStat.Greeting)}, canned {Pair(BotStat.CannedReply)}"
        );
        lines.Add(
            $"LLM: ok {Pair(BotStat.LlmOk)}, timeout {Pair(BotStat.LlmTimeout)}, failed {Pair(BotStat.LlmFailed)}, filtered {Pair(BotStat.LlmFiltered)}, back-off {Pair(BotStat.LlmBackoff)}, busy {Pair(BotStat.LlmBusy)}"
        );
        lines.Add(LlmTimingLine());
        lines.Add($"Deaths {Pair(BotStat.Death)}, revives {Pair(BotStat.Revive)}");
        lines.Add(
            $"Corpses: trips back {Pair(BotStat.CorpseTrip)}, belongings taken {Pair(BotStat.CorpseRecovered)}, gone on arrival {Pair(BotStat.CorpseGone)}, left (danger, distance, shut in) {Pair(BotStat.CorpseLeft)}, gave up on the way {Pair(BotStat.CorpseUnreached)}"
        );
        AddFightLines(lines);
        lines.Add(
            $"Gold in: loot {Pair(BotStat.GoldLoot)}, NPC sales {Pair(BotStat.GoldNpcSales)}. Out: NPC buys {Pair(BotStat.GoldNpcBuys)} (outfit pieces {Pair(BotStat.GoldOutfits)}), player vendors {Pair(BotStat.GoldPlayerVendors)}, revive fees {Pair(BotStat.GoldReviveFees)}, deeds {Pair(BotStat.GoldDeeds)}{(BotAddons.GoalsAnswered || SinceStart(BotStat.GoldLessons) > 0 ? $", lessons {Pair(BotStat.GoldLessons)}" : "")}{(BotConfig.LivingCostPercent > 0 || SinceStart(BotStat.GoldLivingCosts) > 0 ? $", living costs {Pair(BotStat.GoldLivingCosts)}" : "")}{(SinceStart(BotStat.GoldShopFees) > 0 ? $", shop fees {Pair(BotStat.GoldShopFees)}" : "")}"
        );
        lines.Add(GoldHeldLine());
        lines.Add(
            $"Pack full: smelting {Pair(BotStat.PackFullSmelt)}, sell trips {Pair(BotStat.PackFullUnload)}, bank trips {Pair(BotStat.PackFullBankTrip)}, no trip possible {Pair(BotStat.PackFullIdle)}; items deposited at a bank {Pair(BotStat.ItemsDepositedAtBank)}, banked from afar (pack refused) {Pair(BotStat.ItemsBankedFromAfar)}, deleted (bank full too) {Pair(BotStat.ItemsDeleted)}; no forge in range {Pair(BotStat.NoForgeInRange)}"
        );

        lines.Add(
            $"Outfits: {(BotConfig.Outfits ? "on" : "off")}, waiting for their pass {BotOutfits.Pending}; dressed {Pair(BotStat.OutfitDressed)}, levels re-rolled {Pair(BotStat.OutfitRerolled)}, pieces given {Pair(BotStat.OutfitPieceGiven)}; upgrades: pieces wanted {Pair(BotStat.OutfitUpgradeWanted)}, bought {Pair(BotStat.OutfitPieceBought)}, too poor {Pair(BotStat.OutfitTooPoor)}, no shop {Pair(BotStat.OutfitNoVendor)}"
        );

        BotOutfits.CountWorn(out var bodies, out var worn, out var outfit);
        lines.Add($"Worn by bots: {worn} items on {bodies} bodies ({outfit} outfit items); items in the world {World.Items.Count}");

        AddCrafterLines(lines);
        AddRequestLines(lines);

        if (BotConfig.Rumours)
        {
            lines.Add(BotRumours.StatsLine());
        }

        foreach (var addon in BotAddons.All)
        {
            addon.AddStatsLines(lines);
        }

        BotManager.ThinkLastMinute(out var calls, out var totalUs, out var worstSecondUs, out var worstCallUs, out var slowest);
        lines.Add(
            $"Think, last minute: {BotManager.BotCount} brains, {calls} calls, {totalUs / 1000.0:F1} ms, avg {(calls > 0 ? (double)totalUs / calls : 0):F1} us, busiest second {worstSecondUs / 1000.0:F1} ms, slowest call {worstCallUs / 1000.0:F1} ms"
        );

        if (slowest.Name != null)
        {
            lines.Add($"  slowest: {slowest.Name} ({slowest.Job}), '{slowest.StepBefore}' -> '{slowest.StepAfter}'");
        }

        if (BotSaveCheck.Current is { } check)
        {
            lines.Add(check.Text);

            if (check.Detail != null)
            {
                lines.Add(check.Detail);
            }
        }

        var saves = _saves;

        if (saves.Length == 0)
        {
            lines.Add("bots.json: not written by a world save yet");
        }

        foreach (var s in saves)
        {
            lines.Add(
                $"bots.json at {s.At:HH:mm:ss}: {s.Profiles} profiles, copy {s.LoopMs:F1} ms on the loop, serialize+write {s.WriterMs:F1} ms off it{(s.Written ? "" : " (NOT written, see log)")}"
            );
        }

        var dirtySince = BotManager.ProfilesDirtySince;

        if (dirtySince != null)
        {
            lines.Add($"Bot changes since {dirtySince:HH:mm:ss} wait for the next world save");
        }

        return lines;
    }

    /// <summary>The gold every bot holds (pack and bank, logged-out and dormant ones too). Counted only for a report.</summary>
    internal static string GoldHeldLine()
    {
        var jobs = new SortedDictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
        long total = 0;

        foreach (var profile in BotManager.AllBotProfiles)
        {
            if (World.FindMobile((Serial)profile.Serial) is not PlayerMobile { Deleted: false } bot)
            {
                continue;
            }

            var gold = (long)BotEconomy.PackGold(bot) + Banker.GetBalance(bot);
            var job = profile.Job ?? "no job";
            total += gold;

            if (!jobs.TryGetValue(job, out var held))
            {
                jobs[job] = held = [];
            }

            held.Add(gold);
        }

        var parts = new List<string>(jobs.Count);

        foreach (var (job, held) in jobs)
        {
            long sum = 0;

            foreach (var gold in held)
            {
                sum += gold;
            }

            held.Sort();
            parts.Add($"{job} {sum / held.Count}/{held[held.Count / 2]}");
        }

        return $"Gold held by bots: {total}; average/median per job: {(parts.Count > 0 ? string.Join(", ", parts) : "none")}";
    }

    /// <summary>Fights, hunts, loot and danger: short lines, so a client shows each whole.</summary>
    private static void AddFightLines(List<string> lines)
    {
        lines.Add(
            $"Fights (self-defence {(BotConfig.SelfDefence ? "on" : "off")}): fought back {Pair(BotStat.FightBack)}, won {Pair(BotStat.DefendKill)}, fled {Pair(BotStat.Fled)} (from too strong {Pair(BotStat.FledTooStrong)}), guards called {Pair(BotStat.GuardCall)}, bandages {Pair(BotStat.Bandaged)}"
        );
        lines.Add(
            $"Hunts (watched hunting {(BotConfig.WatchedHunting ? "on" : "off")}): started {Pair(BotStat.HuntStarted)}, kills {Pair(BotStat.HuntKill)}; watched dungeon cycles without simulated loot {Pair(BotStat.WatchedCycleNoLoot)}"
        );
        lines.Add($"Loot from kills: corpses {Pair(BotStat.LootCorpses)}, gold {Pair(BotStat.LootGold)}, gems {Pair(BotStat.LootGems)}");
        lines.Add($"Waypoints marked dangerous: {Pair(BotStat.DangerMarked)}");
        BotDanger.AddStatsLines(lines);
        BotDungeons.AddStatsLines(lines);
    }

    private static void LogSummary()
    {
        BotManager.ThinkLastMinute(out var calls, out var totalUs, out var worstSecondUs, out var worstCallUs, out _);
        var saves = _saves;

        logger.Information(
            "Shardfolk stats (last 60 min): {Bots} bots, {Players} players; walks {Walks} started, {GiveUps} give-ups, {Rescues} rescues; " +
            "fast travel {Fast}; chat {Heard} heard, {Answered} answered, LLM {LlmOk} ok/{LlmTimeout} timeout; deaths {Deaths}; " +
            "gold in {GoldIn}, out {GoldOut}; items banked from afar {Banked}, deleted {Deleted}; " +
            "think last minute {Calls} calls, {ThinkMs:F1} ms, busiest second {WorstSecond:F1} ms, slowest {WorstCall:F1} ms; " +
            "last bots.json save {SaveLoop:F1} ms loop / {SaveWriter:F1} ms writer; stacked {Stacked} tiles (watched {StackedWatched}); " +
            "spots {Claims} claimed, picked {Picked}, ring full {RingFull}, moved {Nudged}, next hangout {NextHangout}, strolled {Strolled}; " +
            "dungeon exits first {ExitFirst}, gate-timed trips {GateTravel}, no known gate {NoExit}",
            BotManager.BotCount, BotManager.PlayersOnline, LastHour(BotStat.WalkStarted), LastHour(BotStat.WalkGiveUp),
            LastHour(BotStat.RescueDone), LastHour(BotStat.FastTravel), LastHour(BotStat.ChatHeard), LastHour(BotStat.ChatAnswered),
            LastHour(BotStat.LlmOk), LastHour(BotStat.LlmTimeout), LastHour(BotStat.Death),
            LastHour(BotStat.GoldLoot) + LastHour(BotStat.GoldNpcSales),
            LastHour(BotStat.GoldNpcBuys) + LastHour(BotStat.GoldPlayerVendors) + LastHour(BotStat.GoldReviveFees) + LastHour(BotStat.GoldDeeds) +
            LastHour(BotStat.GoldLessons) + LastHour(BotStat.GoldLivingCosts) + LastHour(BotStat.GoldShopFees),
            LastHour(BotStat.ItemsBankedFromAfar), LastHour(BotStat.ItemsDeleted),
            calls, totalUs / 1000.0, worstSecondUs / 1000.0, worstCallUs / 1000.0,
            saves.Length > 0 ? saves[0].LoopMs : 0, saves.Length > 0 ? saves[0].WriterMs : 0, Stacked, StackedWatched,
            BotSpots.ClaimCount, LastHour(BotStat.SpotPicked), LastHour(BotStat.SpotRingFull), LastHour(BotStat.SpotNudged),
            LastHour(BotStat.SpotNextHangout), LastHour(BotStat.SpotStrollInstead),
            LastHour(BotStat.DungeonExitFirst), LastHour(BotStat.GateTravel), LastHour(BotStat.DungeonNoExit)
        );
    }

    // ---- [BotWatch -----------------------------------------------------------------

    private static BotBrain _watched;

    [Usage("BotWatch [<name> | off]")]
    [Description("Keeps the last 20 decisions of one bot, and shows its memory notes and the waypoints it avoids. With no argument, shows them.")]
    private static void BotWatch_OnCommand(CommandEventArgs e)
    {
        var m = e.Mobile;

        if (e.Length == 0)
        {
            if (_watched?.Watch == null)
            {
                BotReply.Send(m, "No bot is watched. Use [BotWatch <name>.");
                return;
            }

            BotReply.Send(m, $"{_watched.Profile.Name} ({_watched.Profile.Job}), now '{_watched.Activity}'");
            BotReply.Send(m, BotSpots.Describe(_watched.Profile.Serial));
            BotReply.Send(m, "Last decisions:");
            _watched.Watch.SendTo(m);
            SendNotes(m, _watched);
            return;
        }

        var arg = e.ArgString.Trim();

        if (arg.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            StopWatching();
            BotReply.Send(m, "Watch off.");
            return;
        }

        var brain = BotManager.FindBrainByName(arg);

        if (brain == null)
        {
            BotReply.Send(m, $"No bot named '{arg}'.");
            return;
        }

        Watch(brain);
        BotReply.Send(m, $"Watching {brain.Profile.Name}. Use [BotWatch to see its last 20 decisions, [BotWatch off to stop.");
        SendNotes(m, brain);
    }

    /// <summary>The bot's memory notes (newest last) and the waypoints it avoids after dying there.</summary>
    private static void SendNotes(Mobile m, BotBrain brain)
    {
        var p = brain.Profile;
        BotReply.Send(
            m,
            $"Rhythm: {(p.Online ? brain.LogoutPending ? "online, logging out after this step" : "online" : "offline")}, play style {p.PlayStyle ?? BotRhythm.StyleFor(p.Serial)}, next: {BotRhythm.NextChange(brain)}"
        );

        var memory = brain.Profile.Memory;

        if (memory.Count == 0)
        {
            BotReply.Send(m, "Memory: none");
        }
        else
        {
            BotReply.Send(m, $"Memory ({memory.Count}, newest last):");

            foreach (var note in memory)
            {
                BotReply.Send(m, $"  {note}");
            }
        }

        if (brain.PendingDeathNote is { } pending)
        {
            BotReply.Send(m, $"  (once revived) {pending}");
        }

        BotReply.Send(m, $"Avoids: {BotDanger.DescribeOwn(brain.Profile)}");
        BotReply.Send(m, BotSpots.Describe(brain.Profile.Serial));

        if (brain.Request is { } request)
        {
            var to = request.Place is { } place ? $" to {place.Name} {place.Location}" : "";
            BotReply.Send(
                m,
                $"Request: {request.Kind}{to} for {request.Player.Name}, {request.SecondsLeft} s left{(request.Lagging ? ", waiting for them to catch up" : "")}"
            );
        }

        if (brain.DungeonNote is { } dungeon)
        {
            BotReply.Send(m, $"Last dungeon: {dungeon}");
        }

        if (BotLivingCosts.WatchLine(brain) is { } costs)
        {
            BotReply.Send(m, costs);
        }

        var lines = new List<string>();

        foreach (var addon in BotAddons.All)
        {
            addon.WatchLines(brain, lines);
        }

        foreach (var line in lines)
        {
            BotReply.Send(m, line);
        }

        if (BotAddons.StandingOf(brain, m) is { } standing)
        {
            BotReply.Send(m, $"Your standing with it: {BotStanding.Describe(standing)}");
        }
    }

    /// <summary>Starts recording <paramref name="brain"/>'s decisions, ending any other watch ([BotWatch, [Bots).</summary>
    internal static void Watch(BotBrain brain)
    {
        StopWatching();
        _watched = brain;
        brain.Watch = new BotWatchLog();

        // Decisions made before the watch started are not kept: say what the bot is doing now.
        brain.Watch.Add($"watch started: '{brain.Activity}'; {BotSpots.Describe(brain.Profile.Serial)}");
    }

    /// <summary>The bot [BotWatch records, or null.</summary>
    internal static BotBrain Watched => _watched;

    private static void StopWatching()
    {
        if (_watched != null)
        {
            _watched.Watch = null;
            _watched = null;
        }
    }

    /// <summary>The watched brain is gone (deleted bot): stop watching it.</summary>
    internal static void OnBrainStopped(BotBrain brain)
    {
        if (_watched == brain)
        {
            StopWatching();
        }
    }

    // ---- Crafters, per speciality ([BotStats section "Crafters") --------------------

    /// <summary>What is counted per crafter speciality.</summary>
    public enum CrafterStat
    {
        Made,
        Exceptional,
        Failed,
        Refused,
        ToolsBought,
        GoldIn,
        GoldOut,

        /// <summary>The part of GoldOut for materials to earn with; what is neither this nor GoldPractice went on tools.</summary>
        GoldMaterials,
        GoldPractice,

        /// <summary>Times it stood at a shop to buy material, and times it got none.</summary>
        BuyTrips,
        EmptyTrips,
    }

    private static readonly int CrafterStatCount = Enum.GetValues<CrafterStat>().Length;
    private static readonly int SpecCount = Enum.GetValues<CrafterSpeciality>().Length;
    private static readonly long[] _crafterTotal = new long[SpecCount * CrafterStatCount];
    private static readonly long[,] _crafterMinutes = new long[WindowMinutes, SpecCount * CrafterStatCount];
    private static readonly long[] _crafterMinuteOf = NewMinuteRows();

    /// <summary>Counts <paramref name="n"/> of <paramref name="stat"/> for a speciality. Game thread.</summary>
    public static void AddCrafter(CrafterSpeciality spec, CrafterStat stat, long n = 1)
    {
        if (n == 0)
        {
            return;
        }

        var minute = Core.TickCount / 60000;
        var row = (int)((minute % WindowMinutes + WindowMinutes) % WindowMinutes);

        if (_crafterMinuteOf[row] != minute)
        {
            _crafterMinuteOf[row] = minute;

            for (var s = 0; s < _crafterTotal.Length; s++)
            {
                _crafterMinutes[row, s] = 0;
            }
        }

        var i = (int)spec * CrafterStatCount + (int)stat;
        _crafterMinutes[row, i] += n;
        _crafterTotal[i] += n;
    }

    /// <summary>Counts what one craft did.</summary>
    public static void AddCrafter(CrafterSpeciality spec, BotCrafting.CraftOutcome outcome)
    {
        switch (outcome)
        {
            case BotCrafting.CraftOutcome.Made:
                {
                    AddCrafter(spec, CrafterStat.Made);
                    break;
                }
            case BotCrafting.CraftOutcome.Exceptional:
                {
                    AddCrafter(spec, CrafterStat.Made);
                    AddCrafter(spec, CrafterStat.Exceptional);
                    break;
                }
            case BotCrafting.CraftOutcome.Failed:
                {
                    AddCrafter(spec, CrafterStat.Failed);
                    break;
                }
            case BotCrafting.CraftOutcome.Refused or BotCrafting.CraftOutcome.NoTool:
                {
                    AddCrafter(spec, CrafterStat.Refused);
                    break;
                }
        }
    }

    private static long CrafterLastHour(CrafterSpeciality spec, CrafterStat stat)
    {
        var now = Core.TickCount / 60000;
        var i = (int)spec * CrafterStatCount + (int)stat;
        long sum = 0;

        for (var row = 0; row < WindowMinutes; row++)
        {
            var minute = _crafterMinuteOf[row];

            if (minute != long.MinValue && now - minute >= 0 && now - minute < WindowMinutes)
            {
                sum += _crafterMinutes[row, i];
            }
        }

        return sum;
    }

    private static string CrafterPair(CrafterSpeciality spec, CrafterStat stat) =>
        $"{CrafterLastHour(spec, stat)}/{_crafterTotal[(int)spec * CrafterStatCount + (int)stat]}";

    /// <summary>A crafter count since start (tests).</summary>
    internal static long CrafterTotal(CrafterSpeciality spec, CrafterStat stat) =>
        _crafterTotal[(int)spec * CrafterStatCount + (int)stat];

    private static void ResetCrafters()
    {
        Array.Clear(_crafterTotal);
        Array.Clear(_crafterMinutes);
        Array.Fill(_crafterMinuteOf, long.MinValue);
    }

    /// <summary>The "Crafters" section: per speciality, how many, what they made, and gold in and out.</summary>
    private static void AddCrafterLines(List<string> lines)
    {
        var count = new int[SpecCount];
        var waiting = 0;

        foreach (var p in BotManager.AllProfiles)
        {
            if (!BotCrafting.IsCrafter(p))
            {
                continue;
            }

            if (BotCrafting.Find(p.Speciality) is { } s)
            {
                count[(int)s.Id]++;
            }
            else
            {
                waiting++;
            }
        }

        var noBuyer = new int[SpecCount];

        foreach (var brain in BotManager.AllBrains)
        {
            if (brain.Crafter is { PaysKnown: true, NoBuyer: true } && BotCrafting.IsCrafter(brain.Profile) &&
                BotCrafting.Find(brain.Profile.Speciality) is { } s)
            {
                noBuyer[(int)s.Id]++;
            }
        }

        lines.Add(
            $"Crafters (specialities {(BotConfig.CrafterSpecialities ? "on" : "off")}): {(waiting > 0 ? $"{waiting} without a speciality (work as blacksmiths){(BotConfig.CrafterSpecialities ? ", waiting for their upgrade" : "")}" : "all have a speciality")}"
        );

        foreach (var spec in BotCrafting.Specs)
        {
            var id = spec.Id;
            lines.Add(
                $"  {spec.Name} {count[(int)id]}: made {CrafterPair(id, CrafterStat.Made)} (exceptional {CrafterPair(id, CrafterStat.Exceptional)}), failed {CrafterPair(id, CrafterStat.Failed)}, refused {CrafterPair(id, CrafterStat.Refused)}, tools bought {CrafterPair(id, CrafterStat.ToolsBought)}; gold in {CrafterPair(id, CrafterStat.GoldIn)}, out {CrafterPair(id, CrafterStat.GoldOut)}, net last 60 min {CrafterLastHour(id, CrafterStat.GoldIn) - CrafterLastHour(id, CrafterStat.GoldOut)}"
            );
            lines.Add(
                $"    gold out on materials {CrafterPair(id, CrafterStat.GoldMaterials)}, practice {CrafterPair(id, CrafterStat.GoldPractice)}, the rest on tools; trips to buy material {CrafterPair(id, CrafterStat.BuyTrips)}, came back empty {CrafterPair(id, CrafterStat.EmptyTrips)}; with no NPC in reach buying what they make {noBuyer[(int)id]}"
            );
        }

        AddSmithForgeLines(lines);
    }

    // Smiths that cannot work for want of a forge (BotForges.ReachFrom), per facet, with what to do.
    private static void AddSmithForgeLines(List<string> lines)
    {
        var none = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int smiths = 0, far = 0, stuck = 0;

        foreach (var p in BotManager.AllProfiles)
        {
            if (!BotCrafting.IsCrafter(p) || BotCrafting.Find(p.Speciality)?.Id != CrafterSpeciality.Blacksmith)
            {
                continue;
            }

            smiths++;
            var map = BotCrafting.HomeMapOf(p);

            switch (BotForges.ReachFrom(map, BotCrafting.HomeOf(p), World.FindMobile((Serial)p.Serial)))
            {
                case ForgeReach.Far:
                    {
                        far++;
                        break;
                    }
                case ForgeReach.None:
                    {
                        stuck++;
                        none[map.Name] = none.GetValueOrDefault(map.Name) + 1;
                        break;
                    }
            }
        }

        if (smiths == 0)
        {
            return;
        }

        lines.Add(
            $"  smiths with no forge in reach {stuck} of {smiths}, with only a far forge (up to {BotConfig.MaxWorkDistance * BotForges.FarForgeFactor} tiles by road) {far}"
        );

        foreach (var (facet, n) in none)
        {
            lines.Add(
                $"  warning: {n} smiths on {facet} have no Forge waypoint with an anvil they can reach: run [BotAutoWaypoints, or place a forge and anvil and [BotAddWaypoint Forge; [BotOutfit smiths lists them"
            );
        }
    }
}

/// <summary>The last 20 decisions of a watched bot. Only exists while it is watched.</summary>
public sealed class BotWatchLog
{
    private const int Size = 20;
    private readonly string[] _lines = new string[Size];
    private int _next;
    private int _count;

    public void Add(string line)
    {
        _lines[_next] = $"{DateTime.Now:HH:mm:ss} {line}";
        _next = (_next + 1) % Size;
        _count = Math.Min(_count + 1, Size);
    }

    public void SendTo(Mobile m)
    {
        if (_count == 0)
        {
            BotReply.Send(m, "  (nothing yet)");
            return;
        }

        for (var i = 0; i < _count; i++)
        {
            BotReply.Send(m, $"  {Line(i)}");
        }
    }

    /// <summary>How many decisions are kept (at most 20).</summary>
    public int Count => _count;

    /// <summary>The <paramref name="i"/>th kept decision, oldest first ([BotWatch, [Bots).</summary>
    public string Line(int i) => _lines[(_next - _count + i + Size) % Size];
}
