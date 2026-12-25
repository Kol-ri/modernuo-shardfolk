// =====================================================================================
//  Shardfolk / BotWaypoints.cs
//
//  Waypoints are the places bots go to work: mines, forges, trees, dungeon entrances and
//  hangouts (taverns, bank steps). You create them in game by standing at the spot:
//
//    [BotAddWaypoint Mine "Minoc mine"       Stand next to a good ore vein
//    [BotAddWaypoint Forge "Britain forge"   Stand next to a forge (crafters smelt/craft here)
//    [BotAddWaypoint Dungeon "Despise"       Stand at the entrance (adventurers "hunt" here)
//    [BotAddWaypoint Hangout "Britain bank"  Socialites and merchants idle here
//    [BotAddWaypoint Tree "Yew forest"       (not used yet - ready for a lumberjack job)
//    [BotAddWaypoint BuildSite "Plot 1"      Stand where a builder bot should click its house
//                                            deed. Each plot is used once, then removed. Always
//                                            for your current facet only.
//    [BotListWaypoints
//    [BotRemoveWaypoint <number>             Number as shown by [BotListWaypoints
//    [BotCheckWaypoints [fix]                Tests every waypoint on each facet it applies to;
//                                            'fix' removes unusable ones (inside rock, no forge)
//
//  Add "this" as a third word to limit the waypoint to your current facet. Otherwise a
//  waypoint added on Felucca or Trammel is stored as "Both" and works on both, because mines
//  and towns are at the same coordinates there. On any other facet it is stored for that
//  facet only.
//
//  Stored in Data/Shardfolk/waypoints.json - you can also edit that file by hand
//  (while the server is stopped).
// =====================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Server.Commands;
using Server.Engines.Harvest;
using Server.Logging;
using Server.Regions;

namespace Server.Shardfolk;

public class Waypoint
{
    public string Kind { get; set; } = "Mine";   // Mine, Forge, Tree, Dungeon, Hangout
    public string Map { get; set; } = "Both";    // "Both" (Felucca and Trammel), or a facet name
    public int X { get; set; }
    public int Y { get; set; }
    public int Z { get; set; }
    public string Label { get; set; } = "";

    public Point3D Location => new(X, Y, Z);

    public bool AppliesTo(Map map) => map != null && BotConfig.AppliesOn(Map, map.Name);
}

public static class BotWaypoints
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotWaypoints));

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static readonly string[] Kinds = { "Mine", "Forge", "Tree", "Dungeon", "Hangout", "BuildSite" };

    /// <summary>True if <paramref name="kind"/> is one of <see cref="Kinds"/> (any case).</summary>
    public static bool IsKind(string kind)
    {
        foreach (var k in Kinds)
        {
            if (k.Equals(kind, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Claims a free house plot for a builder bot (serial <paramref name="bot"/>): no other bot is offered
    /// it, and the bot gets the same one again until its house stands (<see cref="BuildSiteUsed"/>, which
    /// removes the plot), the plot is refused, or it has set out <see cref="MaxBuildTrips"/> times without
    /// getting there. Claims are kept in memory only.
    /// <para>
    /// A bot walks to its plot at walking speed, which across the map takes over ten minutes. So it gets
    /// the free plot nearest to it, and leaves one for a builder nearer to that (from
    /// <paramref name="ready"/>, called only when there is a free plot) for up to <see cref="LeaveForNearerMs"/>.
    /// It takes no plot farther away than <see cref="BotConfig.BuildSiteMaxTiles"/>.
    /// </para>
    /// </summary>
    public static bool ClaimBuildSite(
        uint bot, string name, Map map, Point3D from, Func<List<(uint Bot, Map Map, Point3D At)>> ready, out Point3D site
    )
    {
        if (_buildClaims.TryGetValue(bot, out var claim))
        {
            if (claim.Trips < MaxBuildTrips && claim.Site.AppliesTo(map) && All.Contains(claim.Site) && !_refusedSites.Contains(claim.Site))
            {
                _buildClaims[bot] = (claim.Site, claim.Trips + 1);
                site = claim.Site.Location;
                return true;
            }

            if (claim.Trips >= MaxBuildTrips)
            {
                _unreachedSites[(bot, claim.Site)] = Core.TickCount;
            }

            _buildClaims.Remove(bot);
        }

        Waypoint nearest = null;
        var tiles = int.MaxValue;
        List<(uint Bot, Map Map, Point3D At)> others = null;

        foreach (var wp in All)
        {
            if (!IsBuildSite(wp) || !wp.AppliesTo(map) || _refusedSites.Contains(wp) ||
                IsUnreached(bot, wp) || IsClaimed(wp))
            {
                continue;
            }

            var dist = BotEconomy.Distance(from, wp.Location);

            if (dist < tiles && InReach(dist, BotConfig.BuildSiteMaxTiles) && !LeftForNearer(wp, bot, dist, others ??= ready()))
            {
                nearest = wp;
                tiles = dist;
            }
        }

        if (nearest == null)
        {
            site = default;
            return false;
        }

        _buildClaims[bot] = (nearest, 1);
        _leftSince.Remove(nearest);
        site = nearest.Location;

        logger.Information(
            "Shardfolk: {Name} sets out for build site '{Label}' ({Site}, {Map}), {Tiles} tiles away: about {Minutes} min",
            name, nearest.Label, site, map, tiles, Math.Max(1, (long)tiles * BotConfig.FarTravelMsPerTile / 60000)
        );
        return true;
    }

    /// <summary>Would a builder this far from a plot go there? <paramref name="max"/> 0 = from anywhere.</summary>
    internal static bool InReach(int tiles, int max) => max <= 0 || tiles <= max;

    // A nearer builder may be busy and not ask for a while; after this any builder may have the plot.
    internal const long LeaveForNearerMs = 3 * 60 * 1000L;

    private static readonly Dictionary<Waypoint, long> _leftSince = new();

    private static bool IsBuildSite(Waypoint wp) => wp.Kind.Equals("BuildSite", StringComparison.OrdinalIgnoreCase);

    private static bool LeftForNearer(Waypoint wp, uint bot, int dist, List<(uint Bot, Map Map, Point3D At)> others)
    {
        var nearer = false;

        foreach (var (other, map, at) in others)
        {
            if (other != bot && wp.AppliesTo(map) && BotEconomy.Distance(at, wp.Location) < dist &&
                !_buildClaims.ContainsKey(other) && !IsUnreached(other, wp))
            {
                nearer = true;
                break;
            }
        }

        if (!nearer)
        {
            return false;
        }

        if (!_leftSince.TryGetValue(wp, out var since))
        {
            _leftSince[wp] = Core.TickCount;
            return true;
        }

        return Core.TickCount - since < LeaveForNearerMs;
    }

    internal static void AgeLeftPlotsForTests(long ms)
    {
        foreach (var wp in new List<Waypoint>(_leftSince.Keys))
        {
            _leftSince[wp] -= ms;
        }
    }

    // Trips to one plot that never arrive before the bot gives up on it.
    private const int MaxBuildTrips = 3;

    private static readonly Dictionary<uint, (Waypoint Site, int Trips)> _buildClaims = new();

    // Plots the placement rules refused: skipped until restart, as what is in the way may be gone by then.
    private static readonly HashSet<Waypoint> _refusedSites = new();

    // Plots a bot failed to reach, and when it gave up. What was in its way may be gone after a while.
    private static readonly Dictionary<(uint Bot, Waypoint Site), long> _unreachedSites = new();
    internal const long UnreachedMs = 30 * 60 * 1000L;

    private static bool IsUnreached(uint bot, Waypoint wp)
    {
        if (!_unreachedSites.TryGetValue((bot, wp), out var since))
        {
            return false;
        }

        if (Core.TickCount - since < UnreachedMs)
        {
            return true;
        }

        _unreachedSites.Remove((bot, wp));
        return false;
    }

    internal static void AgeUnreachedPlotsForTests(long ms)
    {
        foreach (var key in new List<(uint, Waypoint)>(_unreachedSites.Keys))
        {
            _unreachedSites[key] -= ms;
        }
    }

    /// <summary>The plot a builder has claimed, or null.</summary>
    internal static Point3D? ClaimedBuildSite(uint bot) => _buildClaims.TryGetValue(bot, out var claim) ? claim.Site.Location : null;

    private static bool IsClaimed(Waypoint wp)
    {
        foreach (var (site, _) in _buildClaims.Values)
        {
            if (site == wp)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The bot's house stands on its claimed plot: the plot is used up.</summary>
    public static void BuildSiteUsed(uint bot, string name)
    {
        if (_buildClaims.Remove(bot, out var claim) && All.Remove(claim.Site))
        {
            logger.Information(
                "Shardfolk: {Name} built a house at build site '{Label}' ({Site}, {Map}); the plot is used up",
                name, claim.Site.Label, claim.Site.Location, claim.Site.Map
            );
            Save();
        }
    }

    /// <summary>The house could not be placed on the bot's claimed plot: it stays in the list, but no bot tries it again until a restart.</summary>
    public static void BuildSiteRefused(uint bot, string name)
    {
        if (_buildClaims.Remove(bot, out var claim) && _refusedSites.Add(claim.Site))
        {
            logger.Warning(
                "Shardfolk: {Name} could not place a house at build site '{Label}' ({Site}, {Map}): blocked, or not allowed there. No bot tries it again until a restart",
                name, claim.Site.Label, claim.Site.Location, claim.Site.Map
            );
        }
    }

    /// <summary>The bot stopped or no longer wants its plot: another may have it.</summary>
    public static void ReleaseBuildSite(uint bot) => _buildClaims.Remove(bot);

    internal static void ClearBuildClaimsForTests()
    {
        _buildClaims.Clear();
        _refusedSites.Clear();
        _unreachedSites.Clear();
        _leftSince.Clear();
    }

    // For the lists staff see: who is on the way to a plot, or that it was refused.
    private static string BuildSiteState(Waypoint wp)
    {
        if (!IsBuildSite(wp))
        {
            return "";
        }

        if (_refusedSites.Contains(wp))
        {
            return " - refused (blocked or not allowed), skipped until a restart";
        }

        foreach (var (bot, claim) in _buildClaims)
        {
            if (claim.Site == wp)
            {
                return $" - {World.FindMobile((Serial)bot)?.Name ?? "a builder"} is on the way";
            }
        }

        return FreeState(wp, BotManager.BuildersReady());
    }

    // A plot no ready builder is near enough to may wait for good: the list says so.
    internal static string FreeState(Waypoint wp, List<(uint Bot, Map Map, Point3D At)> ready)
    {
        var nearest = 0u;
        var tiles = int.MaxValue;

        foreach (var (bot, map, at) in ready)
        {
            var dist = BotEconomy.Distance(at, wp.Location);

            if (dist < tiles && wp.AppliesTo(map) && !_buildClaims.ContainsKey(bot) && !IsUnreached(bot, wp))
            {
                nearest = bot;
                tiles = dist;
            }
        }

        if (tiles == int.MaxValue)
        {
            return " - free, waiting: no free builder with a deed on this facet";
        }

        return InReach(tiles, BotConfig.BuildSiteMaxTiles)
            ? " - free"
            : $" - free, waiting: the nearest builder with a deed, {World.FindMobile((Serial)nearest)?.Name ?? "a builder"}, is {tiles} tiles away (limit {BotConfig.BuildSiteMaxTiles})";
    }

    /// <summary>True if a waypoint of any kind is within <paramref name="range"/> tiles of <paramref name="p"/> on this facet.</summary>
    internal static bool AnyNear(Map map, Point3D p, int range)
    {
        foreach (var wp in All)
        {
            if (wp.AppliesTo(map) && BotEconomy.Distance(wp.Location, p) <= range)
            {
                return true;
            }
        }

        return false;
    }

    private static List<Waypoint> _all;

    private static string FilePath => Path.Combine(ShardfolkPaths.DataDir, "waypoints.json");

    public static List<Waypoint> All
    {
        get
        {
            if (_all != null)
            {
                return _all;
            }

            try
            {
                if (File.Exists(FilePath))
                {
                    _all = JsonSerializer.Deserialize<List<Waypoint>>(File.ReadAllText(FilePath), JsonOptions);
                }
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Could not read {Path}", FilePath);
            }

            return _all ??= new List<Waypoint>();
        }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(All, JsonOptions));
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Could not write {Path}", FilePath);
        }
    }

    /// <summary>
    /// Adds a waypoint unless one of the same kind already exists within <paramref name="minGap"/>
    /// tiles on that facet. Does not save - call SaveNow() after a batch. Used by [BotAutoWaypoints.
    /// </summary>
    /// <summary>Whether a waypoint of <paramref name="kind"/> on this facet is within <paramref name="minGap"/> of <paramref name="p"/>.</summary>
    internal static bool HasNear(string kind, Map map, Point3D p, int minGap)
    {
        foreach (var wp in All)
        {
            if (wp.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase) && wp.AppliesTo(map) &&
                BotEconomy.Distance(wp.Location, p) <= minGap)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool AddIfNew(string kind, Map map, Point3D p, string label, int minGap)
    {
        if (HasNear(kind, map, p, minGap))
        {
            return false;
        }

        All.Add(new Waypoint { Kind = kind, Map = map.Name, X = p.X, Y = p.Y, Z = p.Z, Label = label });
        return true;
    }

    internal static void SaveNow() => Save();

    // ---- Lookup -------------------------------------------------------------------

    /// <summary>
    /// Picks a waypoint of this kind on this map, near <paramref name="near"/>. It chooses
    /// randomly among the 3 closest so 20 miners don't all stand on the same tile.
    /// Returns false if the shard has no waypoint of that kind within range.
    /// </summary>
    public static bool TryFind(string kind, Map map, Point3D near, out Point3D point) =>
        TryFind(kind, map, near, null, out point);

    /// <summary>
    /// As <see cref="TryFind(string, Map, Point3D, out Point3D)"/>, but skips waypoints whose
    /// location <paramref name="exclude"/> matches (e.g. goals a bot recently failed to reach).
    /// </summary>
    public static bool TryFind(string kind, Map map, Point3D near, Predicate<Point3D> exclude, out Point3D point) =>
        TryFind(kind, map, near, exclude, null, out point);

    /// <summary>
    /// As above; waypoints <paramref name="unusable"/> matches (ones this bot can never use, such
    /// as a forge with no anvil for a smith) count as missing. Unlike excluded ones they do not
    /// hold the town's place, so a usable waypoint a little further away is still chosen.
    /// <paramref name="exact"/>: the waypoint itself, not a free tile near it (the walk picks a
    /// spot around it, BotSpots). <paramref name="maxDistance"/>: how far from
    /// <paramref name="near"/> it may be; 0 = maxWorkDistance.
    /// </summary>
    public static bool TryFind(
        string kind, Map map, Point3D near, Predicate<Point3D> exclude, Predicate<Point3D> unusable, out Point3D point,
        bool exact = false, int maxDistance = 0
    )
    {
        var candidates = Candidates(kind, map, near, exclude, unusable, out var pickFromAll, maxDistance);

        if (candidates == null)
        {
            point = default;
            return false;
        }

        if (pickFromAll)
        {
            // Leave out spots that are already busy, unless every one is.
            var quiet = candidates.FindAll(c => BotEconomy.CrowdAt(map, c.Wp.Location) < BotEconomy.CrowdedAt);
            if (quiet.Count > 0)
            {
                candidates = quiet;
            }
        }

        var pool = pickFromAll ? candidates.Count : Math.Min(3, candidates.Count);

        var pick = candidates[Utility.Random(pool)].Wp;

        // Spread bots out a little around the waypoint. Not at a forge: its waypoint is within
        // BotForges.WaypointRange of the forge and the walk ends within that of the waypoint, so
        // any spread could leave the bot out of reach (the walk range spreads them instead).
        if (exact || kind.Equals("Forge", StringComparison.OrdinalIgnoreCase) ||
            !BotPopulator.TryFindSpot(map, pick.X, pick.Y, pick.Z, 2, out point))
        {
            point = pick.Location;
        }

        return true;
    }

    /// <summary>The waypoints <see cref="TryFind(string, Map, Point3D, Predicate{Point3D}, Predicate{Point3D}, out Point3D, bool, int)"/>
    /// would pick one of at random; empty if there is none.</summary>
    internal static List<Point3D> Picks(string kind, Map map, Point3D near, Predicate<Point3D> exclude, Predicate<Point3D> unusable)
    {
        var candidates = Candidates(kind, map, near, exclude, unusable, out var pickFromAll);
        var pool = candidates == null ? 0 : pickFromAll ? candidates.Count : Math.Min(3, candidates.Count);
        var list = new List<Point3D>(pool);

        for (var i = 0; i < pool; i++)
        {
            list.Add(candidates[i].Wp.Location);
        }

        return list;
    }

    /// <summary>
    /// Every waypoint of <paramref name="kind"/> TryFind would choose from (the same range and
    /// exclusions), nearest first counting crowds, except <paramref name="skip"/>: the next
    /// hangouts to try when one is full.
    /// </summary>
    internal static List<Point3D> Nearby(
        string kind, Map map, Point3D near, Predicate<Point3D> exclude, Point3D skip
    )
    {
        var candidates = Candidates(kind, map, near, exclude, null, out _);
        var list = new List<Point3D>(candidates?.Count ?? 0);

        if (candidates != null)
        {
            foreach (var c in candidates)
            {
                if (c.Wp.Location != skip)
                {
                    list.Add(c.Wp.Location);
                }
            }
        }

        return list;
    }

    /// <summary>The label of the waypoint at <paramref name="p"/>, else its kind, else <paramref name="fallback"/>.</summary>
    internal static string LabelAt(Map map, Point3D p, string fallback)
    {
        foreach (var wp in All)
        {
            if (wp.Location == p && wp.AppliesTo(map))
            {
                return string.IsNullOrWhiteSpace(wp.Label) ? wp.Kind : wp.Label;
            }
        }

        return fallback;
    }

    // The waypoints TryFind picks from, nearest first counting crowds; null if there are none.
    private static List<(int Dist, int Raw, Waypoint Wp)> Candidates(
        string kind, Map map, Point3D near, Predicate<Point3D> exclude, Predicate<Point3D> unusable, out bool pickFromAll,
        int maxDistance = 0
    )
    {
        var candidates = new List<(int Dist, int Raw, Waypoint Wp)>();
        var range = maxDistance > 0 ? maxDistance : BotConfig.MaxWorkDistance;

        // The nearest usable waypoint of this kind, excluded ones included: when the town's own
        // are excluded (blocked for this bot), the next town's must not take their place.
        var nearest = int.MaxValue;

        foreach (var wp in All)
        {
            if (!wp.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase) || !wp.AppliesTo(map) ||
                unusable?.Invoke(wp.Location) == true)
            {
                continue;
            }

            var dist = BotEconomy.Distance(near, wp.Location);
            nearest = Math.Min(nearest, dist);

            if (exclude?.Invoke(wp.Location) == true)
            {
                continue;
            }

            if (dist <= range)
            {
                // Busy spots count as farther away, so bots spread over several.
                candidates.Add((dist + BotEconomy.CrowdAt(map, wp.Location) * BotEconomy.CrowdPenaltyTiles, dist, wp));
            }
        }

        if (candidates.Count == 0)
        {
            pickFromAll = false;
            return null;
        }

        candidates.Sort((a, b) => a.Dist.CompareTo(b.Dist));

        // Kinds listed in BotConfig.PickFromAllWaypoints (Mine by default) choose from every
        // waypoint in range; other kinds (forges, hangouts...) stick to the 3 nearest so bots
        // don't cross the map just to stand at a bank.
        pickFromAll = Array.Exists(BotConfig.PickFromAllWaypoints, k => k.Equals(kind, StringComparison.OrdinalIgnoreCase));

        if (!pickFromAll && BotConfig.WaypointSpreadTiles >= 0)
        {
            // Only waypoints about as near as the nearest: the 3 nearest of a town with one
            // hangout would otherwise include the next town's.
            candidates.RemoveAll(c => c.Raw > nearest + BotConfig.WaypointSpreadTiles);

            if (candidates.Count == 0)
            {
                return null;
            }
        }

        return candidates;
    }

    // ---- Commands -----------------------------------------------------------------

    public static void Configure()
    {
        CommandSystem.Register("BotAddWaypoint", AccessLevel.GameMaster, BotAddWaypoint_OnCommand);
        CommandSystem.Register("BotListWaypoints", AccessLevel.GameMaster, BotListWaypoints_OnCommand);
        CommandSystem.Register("BotRemoveWaypoint", AccessLevel.GameMaster, BotRemoveWaypoint_OnCommand);
        CommandSystem.Register("BotClearWaypoints", AccessLevel.GameMaster, BotClearWaypoints_OnCommand);
        CommandSystem.Register("BotCheckWaypoints", AccessLevel.GameMaster, BotCheckWaypoints_OnCommand);
    }

    [Usage("BotCheckWaypoints [fix]")]
    [Description("Tests every waypoint on each facet it applies to (somewhere to stand; rock in reach for mines). 'fix' removes or narrows the bad ones.")]
    private static void BotCheckWaypoints_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;
        var fix = e.Length > 0 && e.GetString(0).Equals("fix", StringComparison.OrdinalIgnoreCase);

        var unusable = FindUnusable(from);
        var toRemove = new List<Waypoint>();
        var narrowed = 0;

        foreach (var (index, w, good, failed) in unusable)
        {
            var verdict = good.Count == 0 ? "remove" : $"keep on {good[0].Name} only";
            BotReply.Send(from, 33, $"{index}: {w.Kind} '{w.Label}' ({w.X},{w.Y},{w.Z}) [{w.Map}] unusable on {failed} -> {verdict}");

            if (!fix)
            {
                continue;
            }

            if (good.Count == 0)
            {
                toRemove.Add(w);
            }
            else if (good.Count == 1)
            {
                w.Map = good[0].Name;
                narrowed++;
            }
        }

        var bad = unusable.Count;

        if (bad == 0)
        {
            BotReply.Send(from, 66, $"All {All.Count} waypoints are usable.");
            return;
        }

        if (!fix)
        {
            BotReply.Send(from, $"{bad} of {All.Count} waypoints have a problem. Run [BotCheckWaypoints fix to remove/narrow them.");
            return;
        }

        foreach (var w in toRemove)
        {
            All.Remove(w);
        }

        Save();
        BotSpots.ClearCache();
        BotReply.Send(from, 66, $"Removed {toRemove.Count} waypoints and limited {narrowed} to the facet where they work. {All.Count} left.");
    }

    /// <summary>
    /// The waypoints that fail <see cref="Problem"/> on at least one listed facet they apply to:
    /// their number, the facets where they work, and the failures ("Felucca (reason), ...").
    /// [BotCheckWaypoints and the [Bots panel's fix count. <paramref name="walker"/> stands in for a bot.
    /// </summary>
    internal static List<(int Index, Waypoint W, List<Map> Good, string Failed)> FindUnusable(Mobile walker)
    {
        var facets = new List<Map>();
        foreach (var name in BotConfig.Facets)
        {
            try
            {
                facets.Add(Map.Parse(name));
            }
            catch
            {
                // Unknown facet names are reported by [BotAutoWaypoints; skip here.
            }
        }

        var result = new List<(int, Waypoint, List<Map>, string)>();

        for (var i = 0; i < All.Count; i++)
        {
            var w = All[i];
            var good = new List<Map>();
            var failed = new List<string>();

            foreach (var map in facets)
            {
                if (!w.AppliesTo(map))
                {
                    continue;
                }

                var problem = Problem(w.Kind, map, w.Location, walker);

                if (problem == null)
                {
                    good.Add(map);
                }
                else
                {
                    failed.Add($"{map.Name} ({problem})");
                }
            }

            if (failed.Count > 0)
            {
                result.Add((i, w, good, string.Join(", ", failed)));
            }
        }

        return result;
    }

    /// <summary>How far from a guarded town a Tree waypoint may be (trees stand outside town walls).</summary>
    internal const int TreeGuardTiles = 15;

    /// <summary>
    /// True if <paramref name="p"/> is in a guarded region (guards on), or one is within
    /// <see cref="TreeGuardTiles"/> (sampled every 5 tiles); <paramref name="town"/> is that point.
    /// </summary>
    internal static bool NearGuards(Map map, Point3D p, out Point3D town)
    {
        for (var r = 0; r <= TreeGuardTiles; r += 5)
        {
            for (var dx = -r; dx <= r; dx += 5)
            {
                for (var dy = -r; dy <= r; dy += 5)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                    {
                        continue; // Only the ring at r: nearer ones came first.
                    }

                    var q = new Point3D(p.X + dx, p.Y + dy, p.Z);

                    if (Region.Find(q, map).GetRegion<GuardedRegion>() is { } g && !g.IsDisabled())
                    {
                        town = q;
                        return true;
                    }
                }
            }
        }

        town = p;
        return false;
    }

    /// <summary>
    /// Why a waypoint of <paramref name="kind"/> at <paramref name="p"/> does not work on a facet,
    /// or null if it does: a bot must be able to stand at it (within 2 tiles), on its level (not
    /// a roof), and walk away from there (<paramref name="walker"/> stands in for the bot); a mine
    /// needs rock in reach, a tree spot a tree within 2 tiles and a guarded town within
    /// <see cref="TreeGuardTiles"/> joined to it by road, and a forge a workable forge
    /// (BotForges.HasWorkableForge: in sight, and a walk of at most 3 steps away, not behind a
    /// wall) within <see cref="BotForges.WaypointRange"/>, so a bot arriving within its walk range
    /// can smelt there. It judges the place, not this moment: players, bots and NPCs standing
    /// there do not count. [BotCheckWaypoints and [BotAutoWaypoints both use it, so one never
    /// adds what the other removes.
    /// </summary>
    internal static string Problem(string kind, Map map, Point3D p, Mobile walker)
    {
        if (!BotPopulator.TryFindNearestSpot(map, p, 2, out _, walker, true))
        {
            return "nowhere to stand";
        }

        if (kind.Equals("Mine", StringComparison.OrdinalIgnoreCase) &&
            BotAutoWaypoints.CountMineable(map, Mining.System.OreAndStone, p.X, p.Y, 2) == 0)
        {
            return "no mineable ground";
        }

        if (kind.Equals("Tree", StringComparison.OrdinalIgnoreCase) &&
            BotAutoWaypoints.CountTrees(map, Lumberjacking.System.Definitions[0], p.X, p.Y, 2) == 0)
        {
            return "no tree within chopping reach";
        }

        // Bots chop with no thought of monsters: only where the guards are near, and only where the
        // road network joins the spot to that town.
        if (kind.Equals("Tree", StringComparison.OrdinalIgnoreCase))
        {
            if (!NearGuards(map, p, out var town))
            {
                return $"out in the wild: no guarded town within {TreeGuardTiles} tiles";
            }

            if (!BotRoads.Joined(map, town, p))
            {
                return "no road route from the guarded town next to it";
            }
        }

        if (kind.Equals("Forge", StringComparison.OrdinalIgnoreCase) &&
            !BotForges.HasWorkableForge(map, p, BotForges.WaypointRange))
        {
            return $"no forge within {BotForges.WaypointRange} tile on this side of a wall";
        }

        return null;
    }

    [Usage("BotClearWaypoints <Mine|Forge|Tree|Dungeon|Hangout|BuildSite>")]
    [Description("Removes every waypoint of one kind, e.g. to redo auto-generated mines.")]
    private static void BotClearWaypoints_OnCommand(CommandEventArgs e)
    {
        if (e.Length < 1)
        {
            BotReply.Send(e.Mobile, "Usage: [BotClearWaypoints <Mine|Forge|Tree|Dungeon|Hangout|BuildSite>");
            return;
        }

        var kind = e.GetString(0);

        if (!IsKind(kind))
        {
            BotReply.Send(e.Mobile, $"Unknown kind '{kind}'. Use one of: {string.Join(", ", Kinds)}");
            return;
        }

        var removed = All.RemoveAll(w => w.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase));

        Save();
        BotReply.Send(e.Mobile, $"Removed {removed} {kind} waypoint(s). {All.Count} left.");
    }

    [Usage("BotAddWaypoint <Mine|Forge|Tree|Dungeon|Hangout|BuildSite> [label] [this]")]
    [Description("Adds your current location as a bot waypoint. Add 'this' to limit it to your current facet.")]
    private static void BotAddWaypoint_OnCommand(CommandEventArgs e)
    {
        var gm = e.Mobile;

        if (e.Length < 1)
        {
            BotReply.Send(gm, "Usage: [BotAddWaypoint <Mine|Forge|Tree|Dungeon|Hangout|BuildSite> [label] [this]");
            return;
        }

        string kind = null;

        foreach (var k in Kinds)
        {
            if (k.Equals(e.GetString(0), StringComparison.OrdinalIgnoreCase))
            {
                kind = k;
                break;
            }
        }

        if (kind == null)
        {
            BotReply.Send(gm, $"Unknown kind. Use one of: {string.Join(", ", Kinds)}");
            return;
        }

        if (kind == "Forge" && !BotForges.HasWorkableForge(gm.Map, gm.Location, BotForges.WaypointRange))
        {
            BotReply.Send(gm, 33, $"No forge within {BotForges.WaypointRange} tile of you on your side of any wall: bots could not smelt here. Stand next to a forge (and an anvil, for smiths).");
            return;
        }

        var label = e.Length > 1 ? e.GetString(1) : "";
        // A plot holds one house, on one facet: stored for both, a builder on the other could use it up.
        var thisFacetOnly = kind == "BuildSite" || e.Length > 2 && e.GetString(2).Equals("this", StringComparison.OrdinalIgnoreCase);
        var stored = thisFacetOnly || !BotConfig.IsBothFacet(gm.Map.Name) ? gm.Map.Name : "Both";

        All.Add(new Waypoint
        {
            Kind = kind,
            Map = stored,
            X = gm.X,
            Y = gm.Y,
            Z = gm.Z,
            Label = label
        });

        Save();
        BotReply.Send(gm, $"Added {kind} waypoint '{label}' at {gm.Location} ({stored}). {All.Count} total.");
    }

    [Usage("BotListWaypoints")]
    [Description("Lists all bot waypoints.")]
    private static void BotListWaypoints_OnCommand(CommandEventArgs e)
    {
        if (All.Count == 0)
        {
            BotReply.Send(e.Mobile, "No waypoints yet. Use [BotAddWaypoint.");
            return;
        }

        for (var i = 0; i < All.Count; i++)
        {
            BotReply.Send(e.Mobile, Describe(i));
        }
    }

    /// <summary>One [BotListWaypoints line: number (for [BotRemoveWaypoint), kind, label, location, facet.</summary>
    internal static string Describe(int index)
    {
        var w = All[index];
        return $"{index}: {w.Kind} '{w.Label}' ({w.X},{w.Y},{w.Z}) {w.Map}{BuildSiteState(w)}";
    }

    [Usage("BotRemoveWaypoint <number>")]
    [Description("Removes a waypoint by its number from [BotListWaypoints.")]
    private static void BotRemoveWaypoint_OnCommand(CommandEventArgs e)
    {
        var index = e.GetInt32(0);

        if (e.Length < 1 || index < 0 || index >= All.Count)
        {
            BotReply.Send(e.Mobile, "Usage: [BotRemoveWaypoint <number> (see [BotListWaypoints)");
            return;
        }

        All.RemoveAt(index);
        Save();
        BotReply.Send(e.Mobile, "Removed.");
    }
}
