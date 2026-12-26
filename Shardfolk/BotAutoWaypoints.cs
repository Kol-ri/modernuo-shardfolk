// =====================================================================================
//  Shardfolk / BotAutoWaypoints.cs
//
//  [BotAutoWaypoints      (Administrator)
//
//  Builds the waypoint list from what already exists in your world, so you don't have
//  to visit every town by hand. For each facet in BotConfig.Facets it adds, from that
//  facet's own world (entries are stored for that facet, never as "Both"):
//
//    Hangout  next to every Banker NPC
//    Forge    within 1 tile of the forge nearest to each Blacksmith / Weaponsmith NPC
//             (within ForgeSearchRadius; a smith with no forge nearby adds none), and by
//             every forge with an anvil a smith can work at in a guarded town or within
//             SmithyHangoutRadius of a Hangout, NPC or not
//    Mine     the nearest mountainside to each banker and Miner NPC where a bot can stand on or
//             next to mineable ground and walk there from the town (over the road graph, if
//             the facet has one); unusable spots are passed over quietly
//    Tree     the nearest stand of trees to each banker (several trees the real Lumberjacking
//             system accepts within a few tiles) where a bot can stand within chopping reach
//             and walk there from the town; unusable spots are passed over quietly
//    Dungeon  the entrance of every dungeon region that has one defined
//
//  [BotAutoWaypoints trees adds Tree waypoints only, for a shard that already has the rest;
//  [BotAutoWaypoints forges adds Forge waypoints only.
//
//  It needs a populated world (NPC vendors spawned). It never adds a duplicate close to
//  an existing waypoint of the same kind, so it is safe to run again after you add towns,
//  and it leaves your hand-made waypoints alone. BuildSite plots are NOT automatic: where
//  houses go is your call ([BotAddWaypoint BuildSite <label>).
//
//  Run it once, check the result with [BotListWaypoints, and remove any you dislike with
//  [BotRemoveWaypoint. It scans every mobile once, so expect a brief pause on a big shard.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Commands;
using Server.Engines.Harvest;
using Server.Mobiles;
using Server.PathAlgorithms;
using Server.Regions;

namespace Server.Shardfolk;

public static class BotAutoWaypoints
{
    private const int MineSearchRadius = 120; // How far from a town to look for mountains
    private const int TreeSearchRadius = 60;  // How far from a town to look for trees

    // Trees within 3 tiles of a candidate tree for it to count as a stand worth a waypoint. Low: near
    // towns trees stand apart, and a bot chops at one spot anyway.
    private const int MinTreeCluster = 2;

    // Tree candidates tested per town before giving up.
    private const int TreeCandidates = 40;

    // How far from a smith to look for its forge: a smithy, not the next town.
    private const int ForgeSearchRadius = 30;

    // Of the 49 tiles in a 7x7 square, how many must be mineable to count as a mountainside.
    private const int MinMineableCluster = 20;

    // Mine candidates tested per town before giving up (each runs the stand and walk checks).
    private const int MineCandidates = 40;

    // Reachability over the road graph: nodes within this many tiles, this many tried.
    private const int ReachSearchTiles = 24;
    private const int ReachNodes = 6;

    // Don't place mines inside towns' guarded regions.
    private static readonly bool SkipTownRegions = true;

    public static void Configure()
    {
        CommandSystem.Register("BotAutoWaypoints", AccessLevel.Administrator, BotAutoWaypoints_OnCommand);
    }

    [Usage("BotAutoWaypoints [trees | forges]")]
    [Description("Creates Hangout, Forge, Mine, Tree and Dungeon waypoints from the NPCs, trees and regions in the world; 'trees' adds Tree waypoints only, 'forges' Forge waypoints only. Never next to one of the same kind.")]
    private static void BotAutoWaypoints_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;
        var facets = new List<Map>();

        foreach (var name in BotConfig.Facets)
        {
            try
            {
                facets.Add(Map.Parse(name));
            }
            catch
            {
                BotReply.Send(from, $"Unknown facet '{name}' in BotConfig.Facets - skipped.");
            }
        }

        var treesOnly = e.Length > 0 && e.GetString(0).Equals("trees", StringComparison.OrdinalIgnoreCase);
        var forgesOnly = e.Length > 0 && e.GetString(0).Equals("forges", StringComparison.OrdinalIgnoreCase);
        var skipped = new List<string>();
        BotReply.Send(from, Generate(facets, from, skipped, treesOnly, forgesOnly));

        foreach (var line in skipped)
        {
            BotReply.Send(from, 33, line);
        }

        BotReply.Send(from, "Check them with [BotListWaypoints. Build sites are not automatic.");
    }

    /// <summary>
    /// Adds Hangout, Forge, Mine and Dungeon waypoints on the given facets. Returns a summary.
    /// A spot [BotCheckWaypoints would reject is not added but listed in <paramref name="skipped"/>;
    /// <paramref name="walker"/> stands in for a bot in that check, as in [BotCheckWaypoints.
    /// <paramref name="treesOnly"/>, <paramref name="forgesOnly"/>: only that kind.
    /// </summary>
    internal static string Generate(List<Map> facets, Mobile walker, List<string> skipped, bool treesOnly = false, bool forgesOnly = false)
    {
        int hangouts = 0, forges = 0, mines = 0, dungeons = 0;
        var skippedBefore = skipped.Count;
        var mineSeeds = new List<(Map Map, Point3D Loc, string Label)>();
        var treeSeeds = new List<(Map Map, Point3D Loc, string Label)>();
        var treesPerFacet = new Dictionary<Map, int>();

        // One pass over all mobiles. Fine for a one-off admin command; never do this per tick.
        foreach (var m in World.Mobiles.Values)
        {
            if (m.Deleted || m.Map == null || !facets.Contains(m.Map))
            {
                continue;
            }

            var town = BotPlaces.NameOf(m.Region) ?? "town";

            switch (m)
            {
                case Banker when !forgesOnly:
                    {
                        treeSeeds.Add((m.Map, m.Location, town));

                        if (treesOnly)
                        {
                            break;
                        }

                        if (TryAddNear("Hangout", m.Map, m.Location, $"{town} bank", 15, walker, skipped))
                        {
                            hangouts++;
                        }

                        mineSeeds.Add((m.Map, m.Location, town));
                        break;
                    }
                case Blacksmith or Weaponsmith when !treesOnly:
                    {
                        if (BotForges.TryFindForgeSpot(m.Map, m.Location, ForgeSearchRadius, out var forgeSpot) &&
                            TryAdd("Forge", m.Map, forgeSpot, $"{town} smithy", 15, walker, skipped))
                        {
                            forges++;
                        }

                        break;
                    }
                case Miner when !treesOnly && !forgesOnly:
                    {
                        mineSeeds.Add((m.Map, m.Location, town));
                        break;
                    }
            }
        }

        if (!treesOnly)
        {
            forges += AddTownSmithies(facets, walker, skipped);
        }

        foreach (var (map, loc, label) in treeSeeds)
        {
            if (TryFindTrees(map, loc, walker, out var spot) && TryAdd("Tree", map, spot, $"Trees near {label}", 30, walker, skipped))
            {
                treesPerFacet[map] = treesPerFacet.GetValueOrDefault(map) + 1;
            }
        }

        foreach (var (map, loc, label) in treesOnly ? new List<(Map, Point3D, string)>() : mineSeeds)
        {
            if (TryFindMine(map, loc, walker, out var spot) && TryAdd("Mine", map, spot, $"Mine near {label}", 30, walker, skipped))
            {
                mines++;
            }
        }

        foreach (var region in Region.Regions)
        {
            if (!treesOnly && !forgesOnly && region is DungeonRegion d && d.Entrance != Point3D.Zero && facets.Contains(d.Map) &&
                TryAddNear("Dungeon", d.Map, d.Entrance, d.Name ?? "Dungeon", 20, walker, skipped))
            {
                dungeons++;
            }
        }

        BotWaypoints.SaveNow();
        BotDungeons.Reset();

        var noGraph = new List<string>();

        foreach (var map in facets)
        {
            if (BotRoads.For(map) == null)
            {
                noGraph.Add(map.Name);
            }
        }

        var reach = noGraph.Count > 0
            ? $" No road graph on {string.Join(", ", noGraph)}: mines there are not checked for a walk from town ([BotRoads build first)."
            : "";

        var trees = 0;
        var perFacet = new List<string>();

        foreach (var map in facets)
        {
            var n = treesPerFacet.GetValueOrDefault(map);
            trees += n;
            perFacet.Add($"{map.Name} {n}");
        }

        var added = treesOnly ? $"Added {trees} tree waypoints ({string.Join(", ", perFacet)})." :
            forgesOnly ? $"Added {forges} forge waypoints." :
            $"Added {hangouts} hangouts, {forges} forges, {mines} mines, {trees} trees ({string.Join(", ", perFacet)}), {dungeons} dungeons.";

        var skips = skipped.Count - skippedBefore;
        return skips > 0 ? $"{added}{reach} Skipped {skips} spots [BotCheckWaypoints would reject:" : $"{added}{reach}";
    }

    /// <summary>
    /// A Forge waypoint at every forge with an anvil a smith can work at (BotForges.TryFindSmithSpotAt)
    /// inside a guarded town region, or within <see cref="SmithyHangoutRadius"/> of a Hangout: not
    /// every smithy has a smith NPC by it, and a town whose decoration was cleared may keep only the
    /// forges of its map. Only Forge waypoints a smith can use hold a smithy's place: one by a forge
    /// with no anvil in reach does not stop a smithy next to it. Returns how many were added.
    /// </summary>
    private static int AddTownSmithies(List<Map> facets, Mobile walker, List<string> skipped)
    {
        var areas = new List<(Map Map, Rectangle2D Rect, string Label)>();

        foreach (var region in Region.Regions)
        {
            if (region is GuardedRegion && region.Map != null && facets.Contains(region.Map) && !string.IsNullOrEmpty(region.Name))
            {
                foreach (var r in region.Area)
                {
                    areas.Add((region.Map, new Rectangle2D(r.Start.X, r.Start.Y, r.Width, r.Height), region.Name));
                }
            }
        }

        foreach (var map in facets)
        {
            foreach (var wp in BotWaypoints.All)
            {
                if (wp.Kind.Equals("Hangout", StringComparison.OrdinalIgnoreCase) && wp.AppliesTo(map))
                {
                    var town = wp.Label.EndsWith(" bank", StringComparison.OrdinalIgnoreCase) ? wp.Label[..^5] : wp.Label;
                    areas.Add((
                        map,
                        new Rectangle2D(wp.X - SmithyHangoutRadius, wp.Y - SmithyHangoutRadius, SmithyHangoutRadius * 2 + 1, SmithyHangoutRadius * 2 + 1),
                        town
                    ));
                }
            }
        }

        var added = 0;
        var smithies = new Dictionary<Map, List<Point3D>>();

        foreach (var (map, rect, label) in areas)
        {
            if (!smithies.TryGetValue(map, out var known))
            {
                smithies[map] = known = new List<Point3D>(BotForges.SmithForges(map));
            }

            for (var x = rect.Start.X; x < rect.End.X; x++)
            {
                for (var y = rect.Start.Y; y < rect.End.Y; y++)
                {
                    if (!BotForges.TryFindSmithSpotAt(map, x, y, out var spot) ||
                        known.Exists(p => BotEconomy.Distance(p, spot) <= SmithyGap))
                    {
                        continue;
                    }

                    // Once looked at, a smithy's other forge tiles are within the gap whatever the check says.
                    known.Add(spot);

                    var problem = BotWaypoints.Problem("Forge", map, spot, walker);

                    if (problem != null)
                    {
                        skipped.Add($"  Forge '{label} smithy' ({spot.X},{spot.Y},{spot.Z}) [{map.Name}]: {problem}");
                        continue;
                    }

                    if (BotWaypoints.AddIfNew("Forge", map, spot, $"{label} smithy", 0))
                    {
                        added++;
                    }
                }
            }
        }

        return added;
    }

    // Around a Hangout (a town's bank), how far to look for a smithy outside the town's region.
    private const int SmithyHangoutRadius = 30;

    // Smith forges closer than this are the same smithy.
    private const int SmithyGap = 15;

    /// <summary>Adds a waypoint on a free standing tile within a few steps of <paramref name="near"/>.</summary>
    private static bool TryAddNear(string kind, Map map, Point3D near, string label, int minGap, Mobile walker, List<string> skipped) =>
        BotPopulator.TryFindSpot(map, near.X, near.Y, near.Z, 3, out var spot) &&
        TryAdd(kind, map, spot, label, minGap, walker, skipped);

    /// <summary>
    /// Adds a waypoint unless one of its kind is within <paramref name="minGap"/>, or the shared
    /// usability check (<see cref="BotWaypoints.Problem"/>) rejects it; a rejected spot is listed
    /// in <paramref name="skipped"/> with the reason.
    /// </summary>
    private static bool TryAdd(string kind, Map map, Point3D p, string label, int minGap, Mobile walker, List<string> skipped)
    {
        if (BotWaypoints.HasNear(kind, map, p, minGap))
        {
            return false;
        }

        var problem = BotWaypoints.Problem(kind, map, p, walker);

        if (problem != null)
        {
            skipped.Add($"  {kind} '{label}' ({p.X},{p.Y},{p.Z}) [{map.Name}]: {problem}");
            return false;
        }

        return BotWaypoints.AddIfNew(kind, map, p, label, minGap);
    }

    /// <summary>
    /// Searches outward from a town for a Mine spot: next to a mountainside the real Mining
    /// system accepts (<see cref="IsMine"/>), with mineable ground on or next to the tile a bot
    /// stands on, passing the shared check (<see cref="BotWaypoints.Problem"/>), and reachable on
    /// foot from the town (<see cref="ReachableFromTown"/>). A candidate that fails is passed over
    /// without a report, so one bad mountainside neither blocks the town's mine nor shows up as a
    /// failure on every run. At most <see cref="MineCandidates"/> candidates are tested per town.
    /// </summary>
    private static bool TryFindMine(Map map, Point3D from, Mobile walker, out Point3D spot)
    {
        var ore = Mining.System.OreAndStone;
        var tested = 0;

        for (var r = 6; r <= MineSearchRadius; r += 3)
        {
            // Walk the edge of a square of "radius" r around the town.
            for (var i = -r; i <= r; i += 3)
            {
                if (TryMineAt(map, ore, from, walker, from.X + i, from.Y - r, ref tested, out spot) ||
                    TryMineAt(map, ore, from, walker, from.X + i, from.Y + r, ref tested, out spot) ||
                    TryMineAt(map, ore, from, walker, from.X - r, from.Y + i, ref tested, out spot) ||
                    TryMineAt(map, ore, from, walker, from.X + r, from.Y + i, ref tested, out spot))
                {
                    return true;
                }

                if (tested >= MineCandidates)
                {
                    spot = default;
                    return false;
                }
            }
        }

        spot = default;
        return false;
    }

    private static bool TryMineAt(
        Map map, HarvestDefinition ore, Point3D town, Mobile walker, int x, int y, ref int tested, out Point3D spot
    )
    {
        if (tested >= MineCandidates || !IsMine(map, ore, x, y, out spot))
        {
            spot = default;
            return false;
        }

        tested++;

        return CountMineable(map, ore, spot.X, spot.Y, 1) > 0 &&
               BotWaypoints.Problem("Mine", map, spot, walker) == null &&
               ReachableFromTown(walker, map, town, spot);
    }

    /// <summary>
    /// True if a bot could walk from <paramref name="town"/> to <paramref name="p"/>: each reaches a
    /// road graph node by a short pathfinder walk, and those nodes are in the same connected piece
    /// of the graph. True when the facet has no road graph (nothing to judge by; the summary says so).
    /// </summary>
    private static bool ReachableFromTown(Mobile walker, Map map, Point3D town, Point3D p)
    {
        var graph = BotRoads.For(map);

        if (graph == null)
        {
            return true;
        }

        Span<int> near = stackalloc int[ReachNodes];
        var alg = BitmapAStarAlgorithm.Instance;
        var count = graph.Nearest(town, ReachSearchTiles, -1, near, ReachNodes);
        Span<int> townPieces = stackalloc int[ReachNodes];
        var pieces = 0;

        for (var i = 0; i < count; i++)
        {
            var node = graph.Point(near[i]);

            if (BotEconomy.Distance(town, node) <= 1 || alg.CheckCondition(walker, map, town, node) && alg.Find(walker, map, town, node)?.Length > 0)
            {
                townPieces[pieces++] = graph.Piece[near[i]];
            }
        }

        if (pieces == 0)
        {
            return false;
        }

        count = graph.Nearest(p, ReachSearchTiles, -1, near, ReachNodes);

        for (var i = 0; i < count; i++)
        {
            if (!townPieces[..pieces].Contains(graph.Piece[near[i]]))
            {
                continue;
            }

            var node = graph.Point(near[i]);

            if (BotEconomy.Distance(node, p) <= 1 || alg.CheckCondition(walker, map, node, p) && alg.Find(walker, map, node, p)?.Length > 0)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsMine(Map map, HarvestDefinition ore, int x, int y, out Point3D spot)
    {
        spot = default;

        if (x < 0 || y < 0 || x >= map.Width || y >= map.Height)
        {
            return false;
        }

        var tile = map.Tiles.GetLandTile(x, y);

        if (!ore.Validate(tile.ID, true))
        {
            return false;
        }

        // A single "mineable" tile is not a mine: several rocky ground tiles also pass the
        // check, and some towns (Minoc!) are built on them. Require a real mountainside:
        // lots of mineable tiles packed around this one.
        if (CountMineable(map, ore, x, y, 3) < MinMineableCluster)
        {
            return false;
        }

        var p = new Point3D(x, y, tile.Z);

        // Never inside a town's guarded area - otherwise bots "mine" between the houses.
        // Set SkipTownRegions = false if your shard has mines inside guard zones you want used.
        if (SkipTownRegions && Region.Find(p, map).IsPartOf<TownRegion>())
        {
            return false;
        }

        // Somewhere to stand within mining reach (2 tiles).
        return BotPopulator.TryFindSpot(map, x, y, tile.Z, 2, out spot);
    }

    /// <summary>How many of the tiles within <paramref name="radius"/> of (x, y) are mineable land.</summary>
    internal static int CountMineable(Map map, HarvestDefinition ore, int x, int y, int radius)
    {
        var count = 0;

        for (var dx = -radius; dx <= radius; dx++)
        {
            for (var dy = -radius; dy <= radius; dy++)
            {
                var tx = x + dx;
                var ty = y + dy;

                if (tx >= 0 && ty >= 0 && tx < map.Width && ty < map.Height &&
                    ore.Validate(map.Tiles.GetLandTile(tx, ty).ID, true))
                {
                    count++;
                }
            }
        }

        return count;
    }

    /// <summary>
    /// Searches outward from a town for a Tree spot: a stand of trees the real Lumberjacking system
    /// accepts (at least <see cref="MinTreeCluster"/> within 3 tiles), with a tree within chopping
    /// reach (2 tiles) of where a bot stands, passing the shared check (<see cref="BotWaypoints.Problem"/>)
    /// and reachable on foot from the town. Like mines, at most <see cref="TreeCandidates"/> are tested.
    /// </summary>
    private static bool TryFindTrees(Map map, Point3D from, Mobile walker, out Point3D spot)
    {
        var wood = Lumberjacking.System.Definitions[0];
        var tested = 0;

        // Every tile, nearest ring first: a trunk is one tile, so sampling skips most trees.
        for (var r = 4; r <= TreeSearchRadius; r++)
        {
            for (var i = -r; i <= r; i++)
            {
                if (TryTreeAt(map, wood, from, walker, from.X + i, from.Y - r, ref tested, out spot) ||
                    TryTreeAt(map, wood, from, walker, from.X + i, from.Y + r, ref tested, out spot) ||
                    TryTreeAt(map, wood, from, walker, from.X - r, from.Y + i, ref tested, out spot) ||
                    TryTreeAt(map, wood, from, walker, from.X + r, from.Y + i, ref tested, out spot))
                {
                    return true;
                }

                if (tested >= TreeCandidates)
                {
                    spot = default;
                    return false;
                }
            }
        }

        spot = default;
        return false;
    }

    private static bool TryTreeAt(
        Map map, HarvestDefinition wood, Point3D town, Mobile walker, int x, int y, ref int tested, out Point3D spot
    )
    {
        spot = default;

        if (tested >= TreeCandidates || x < 0 || y < 0 || x >= map.Width || y >= map.Height || !IsTree(map, wood, x, y) ||
            CountTrees(map, wood, x, y, 3) < MinTreeCluster)
        {
            return false;
        }

        tested++;

        return BotPopulator.TryFindSpot(map, x, y, map.GetAverageZ(x, y), 2, out spot) &&
               CountTrees(map, wood, spot.X, spot.Y, 2) > 0 &&
               BotWaypoints.Problem("Tree", map, spot, walker) == null &&
               ReachableFromTown(walker, map, town, spot);
    }

    /// <summary>Does (x, y) hold a static the real Lumberjacking system chops?</summary>
    internal static bool IsTree(Map map, HarvestDefinition wood, int x, int y)
    {
        foreach (var tile in map.Tiles.GetStaticTiles(x, y))
        {
            if (wood.Validate(tile.ID, false))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>How many tiles within <paramref name="radius"/> of (x, y) hold a choppable tree.</summary>
    internal static int CountTrees(Map map, HarvestDefinition wood, int x, int y, int radius)
    {
        var count = 0;

        for (var dx = -radius; dx <= radius; dx++)
        {
            for (var dy = -radius; dy <= radius; dy++)
            {
                var tx = x + dx;
                var ty = y + dy;

                if (tx >= 0 && ty >= 0 && tx < map.Width && ty < map.Height && IsTree(map, wood, tx, ty))
                {
                    count++;
                }
            }
        }

        return count;
    }
}
