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
//             (within ForgeSearchRadius; a smith with no forge nearby adds none)
//    Mine     the nearest mineable mountain/cave tile to each banker and Miner NPC
//    Dungeon  the entrance of every dungeon region that has one defined
//
//  It needs a populated world (NPC vendors spawned). It never adds a duplicate close to
//  an existing waypoint of the same kind, so it is safe to run again after you add towns,
//  and it leaves your hand-made waypoints alone. BuildSite plots are NOT automatic: where
//  houses go is your call ([BotAddWaypoint BuildSite <label> this).
//
//  Run it once, check the result with [BotListWaypoints, and remove any you dislike with
//  [BotRemoveWaypoint. It scans every mobile once, so expect a brief pause on a big shard.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Commands;
using Server.Engines.Harvest;
using Server.Mobiles;
using Server.Regions;

namespace Server.Shardfolk;

public static class BotAutoWaypoints
{
    private const int MineSearchRadius = 120; // How far from a town to look for mountains

    // How far from a smith to look for its forge: a smithy, not the next town.
    private const int ForgeSearchRadius = 30;

    // Of the 49 tiles in a 7x7 square, how many must be mineable to count as a mountainside.
    private const int MinMineableCluster = 20;

    // Don't place mines inside towns' guarded regions.
    private static readonly bool SkipTownRegions = true;

    public static void Configure()
    {
        CommandSystem.Register("BotAutoWaypoints", AccessLevel.Administrator, BotAutoWaypoints_OnCommand);
    }

    [Usage("BotAutoWaypoints")]
    [Description("Creates Hangout, Forge, Mine and Dungeon waypoints from the NPCs and regions in the world.")]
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
                from.SendMessage($"Unknown facet '{name}' in BotConfig.Facets - skipped.");
            }
        }

        var skipped = new List<string>();
        from.SendMessage(Generate(facets, from, skipped));

        foreach (var line in skipped)
        {
            from.SendMessage(33, line);
        }

        from.SendMessage("Check them with [BotListWaypoints. Build sites are not automatic.");
    }

    /// <summary>
    /// Adds Hangout, Forge, Mine and Dungeon waypoints on the given facets. Returns a summary.
    /// A spot [BotCheckWaypoints would reject is not added but listed in <paramref name="skipped"/>;
    /// <paramref name="walker"/> stands in for a bot in that check, as in [BotCheckWaypoints.
    /// </summary>
    internal static string Generate(List<Map> facets, Mobile walker, List<string> skipped)
    {
        int hangouts = 0, forges = 0, mines = 0, dungeons = 0;
        var skippedBefore = skipped.Count;
        var mineSeeds = new List<(Map Map, Point3D Loc, string Label)>();

        // One pass over all mobiles. Fine for a one-off admin command; never do this per tick.
        foreach (var m in World.Mobiles.Values)
        {
            if (m.Deleted || m.Map == null || !facets.Contains(m.Map))
            {
                continue;
            }

            var town = m.Region?.Name ?? "town";

            switch (m)
            {
                case Banker:
                    {
                        if (TryAddNear("Hangout", m.Map, m.Location, $"{town} bank", 15, walker, skipped))
                        {
                            hangouts++;
                        }

                        mineSeeds.Add((m.Map, m.Location, town));
                        break;
                    }
                case Blacksmith or Weaponsmith:
                    {
                        if (BotForges.TryFindForgeSpot(m.Map, m.Location, ForgeSearchRadius, out var forgeSpot) &&
                            TryAdd("Forge", m.Map, forgeSpot, $"{town} smithy", 15, walker, skipped))
                        {
                            forges++;
                        }

                        break;
                    }
                case Miner:
                    {
                        mineSeeds.Add((m.Map, m.Location, town));
                        break;
                    }
            }
        }

        foreach (var (map, loc, label) in mineSeeds)
        {
            if (TryFindMine(map, loc, out var spot) && TryAdd("Mine", map, spot, $"Mine near {label}", 30, walker, skipped))
            {
                mines++;
            }
        }

        foreach (var region in Region.Regions)
        {
            if (region is DungeonRegion d && d.Entrance != Point3D.Zero && facets.Contains(d.Map) &&
                TryAddNear("Dungeon", d.Map, d.Entrance, d.Name ?? "Dungeon", 20, walker, skipped))
            {
                dungeons++;
            }
        }

        BotWaypoints.SaveNow();

        var skips = skipped.Count - skippedBefore;
        return skips > 0
            ? $"Added {hangouts} hangouts, {forges} forges, {mines} mines, {dungeons} dungeons. Skipped {skips} spots [BotCheckWaypoints would reject:"
            : $"Added {hangouts} hangouts, {forges} forges, {mines} mines, {dungeons} dungeons.";
    }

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
    /// Searches outward from a town for the nearest land tile the real Mining system accepts
    /// (mountain / cave), and returns a standable tile next to it. Uses the same tile list as
    /// player mining, so if you change what is mineable this follows automatically.
    /// </summary>
    private static bool TryFindMine(Map map, Point3D from, out Point3D spot)
    {
        var ore = Mining.System.OreAndStone;

        for (var r = 6; r <= MineSearchRadius; r += 3)
        {
            // Walk the edge of a square of "radius" r around the town.
            for (var i = -r; i <= r; i += 3)
            {
                if (IsMine(map, ore, from.X + i, from.Y - r, out spot) ||
                    IsMine(map, ore, from.X + i, from.Y + r, out spot) ||
                    IsMine(map, ore, from.X - r, from.Y + i, out spot) ||
                    IsMine(map, ore, from.X + r, from.Y + i, out spot))
                {
                    return true;
                }
            }
        }

        spot = default;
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
}
