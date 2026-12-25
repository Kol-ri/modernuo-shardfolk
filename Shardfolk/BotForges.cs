using System;
using System.Collections.Generic;
using Server.Engines.Craft;
using Server.Mobiles;

namespace Server.Shardfolk;

/// <summary>Where a smith's nearest usable forge is, seen from its home (<see cref="BotForges.ReachFrom"/>).</summary>
public enum ForgeReach
{
    None,
    Near, // Within maxWorkDistance, joined by road
    Far   // Only within FarForgeFactor times that, joined by road
}

/// <summary>What a Work step needs within reach, as a player would to do the same thing.</summary>
public enum BotStation
{
    None,
    Forge,          // Smelting ore
    ForgeAndAnvil   // Blacksmithing
}

/// <summary>
/// Forges and anvils as ModernUO's blacksmithing sees them. A bot smelts and smiths under the
/// player rule (<see cref="DefBlacksmithy.CheckAnvilAndForge"/>: 2 tiles, line of sight), and
/// on top of it the forge must be on the bot's side of any wall: a walk of at most
/// <see cref="MaxStepsToForge"/> steps reaches a tile next to it (<see cref="HasWorkableForge"/>).
/// Line of sight alone passes diagonally between two wall corners and over low walls and
/// counters. Forge waypoints, [BotAutoWaypoints, [BotCheckWaypoints, [BotAddWaypoint Forge and
/// the smelt and smith steps all use the same rule. A Forge waypoint is within
/// <see cref="WaypointRange"/> of a workable forge, and bots walk to within that of it.
/// </summary>
public static class BotForges
{
    /// <summary>Players smelt and smith within this many tiles of the forge and anvil.</summary>
    public const int UseRange = 2;

    /// <summary>A Forge waypoint is within this of a forge, and bots walk to within this of it.</summary>
    public const int WaypointRange = 1;

    /// <summary>The most steps from where a bot stands to a tile next to the forge it works.</summary>
    public const int MaxStepsToForge = 3;

    // Highest step up or down between two neighbouring tiles of the walk check (ramps, stairs).
    private const int MaxStepZ = 8;

    // Forges looked at per check; a smithy has a handful of forge tiles in reach.
    private const int MaxForges = 32;

    private const int Grid = 2 * MaxStepsToForge + 1;

    private static readonly Type _forgeAttribute = typeof(ForgeAttribute);
    private static readonly Type _anvilAttribute = typeof(AnvilAttribute);

    // The item IDs DefBlacksmithy.CheckAnvilAndForge accepts; keep the two in step.
    public static bool IsForgeId(int id) => id is 4017 or >= 6522 and <= 6569 or 11736;

    public static bool IsAnvilId(int id) => id is 4015 or 4016 or 11733 or 11734;

    /// <summary>Whether the bot could do work needing <paramref name="needs"/> where it stands.</summary>
    public static bool CanUseHere(PlayerMobile bot, BotStation needs)
    {
        if (needs == BotStation.None)
        {
            return true;
        }

        DefBlacksmithy.CheckAnvilAndForge(bot, UseRange, out var anvil, out var forge);

        return forge && (needs != BotStation.ForgeAndAnvil || anvil) &&
               HasWorkableForge(bot.Map, bot.Location, UseRange);
    }

    /// <summary>
    /// Whether someone standing at <paramref name="p"/> could work a forge within
    /// <paramref name="range"/>: in sight (within 16 of p's height), and on p's side of any wall,
    /// a walk of at most <see cref="MaxStepsToForge"/> steps reaching a tile next to it. Walls,
    /// closed doors and furniture block the walk; mobiles do not, so a crowd or the smith
    /// himself never makes a good forge look unusable.
    /// </summary>
    public static bool HasWorkableForge(Map map, Point3D p, int range)
    {
        if (map == null || map == Map.Internal)
        {
            return false;
        }

        Span<Point3D> forges = stackalloc Point3D[MaxForges];
        var count = FindForges(map, p, range, forges);

        return count > 0 && WalkReachesForge(map, p, forges[..count]);
    }

    /// <summary>Whether a workable forge (see HasWorkableForge) and an anvil in sight are both within <paramref name="range"/> of <paramref name="p"/>.</summary>
    public static bool HasForgeAndAnvilNear(Map map, Point3D p, int range) =>
        HasWorkableForge(map, p, range) && HasAnvilInSight(map, p, range);

    // ---- Forges a smith can reach from home ------------------------------------------

    /// <summary>
    /// How much further than maxWorkDistance a smith goes to a forge the road graph joins to its
    /// home, when none is nearer: as far as a crafter goes for materials (BotJobs.FindSupplier).
    /// </summary>
    public const int FarForgeFactor = 2;

    // Forge items come and go: the list is rebuilt after this long, or at once if the Forge
    // waypoints changed (commands, tests and the uninstall edit the waypoint list directly).
    private const long SmithForgesMs = 10 * 60 * 1000L;

    private static readonly Dictionary<Map, (long Built, int Print, List<Point3D> Points)> _smithForges = new();

    /// <summary>
    /// The Forge waypoints on <paramref name="map"/> a smith can work at: a workable forge and an
    /// anvil within <see cref="WaypointRange"/>, as BotJobs.PlanWorkplace requires. Cached per facet.
    /// </summary>
    public static List<Point3D> SmithForges(Map map)
    {
        var print = ForgePrint(map);

        if (_smithForges.TryGetValue(map, out var known) && known.Print == print &&
            Core.TickCount - known.Built < SmithForgesMs)
        {
            return known.Points;
        }

        var points = new List<Point3D>();

        foreach (var wp in BotWaypoints.All)
        {
            if (IsForgeWaypoint(wp, map) && HasForgeAndAnvilNear(map, wp.Location, WaypointRange))
            {
                points.Add(wp.Location);
            }
        }

        _smithForges[map] = (Core.TickCount, print, points);
        return points;
    }

    /// <summary>
    /// Whether a smith living at <paramref name="home"/> can work: <see cref="ForgeReach.Near"/> for a
    /// smith forge (<see cref="SmithForges"/>) within maxWorkDistance that the road graph joins to home,
    /// <see cref="ForgeReach.Far"/> for one only within <see cref="FarForgeFactor"/> times that.
    /// <paramref name="walker"/>: the smith, if it exists; without one, far forges do not count.
    /// </summary>
    public static ForgeReach ReachFrom(Map map, Point3D home, Mobile walker = null)
    {
        if (map == null || map == Map.Internal)
        {
            return ForgeReach.None;
        }

        var near = BotConfig.MaxWorkDistance;
        var far = near * FarForgeFactor;
        var forges = SmithForges(map);

        foreach (var p in forges)
        {
            if (BotEconomy.Distance(home, p) <= near && BotRoads.Joined(map, home, p))
            {
                return ForgeReach.Near;
            }
        }

        // A far forge is a long trip: good enough for a smith that is one already, no reason to become one.
        if (walker != null)
        {
            foreach (var p in forges)
            {
                var d = BotEconomy.Distance(home, p);

                if (d > near && d <= far && BotRoads.Joined(map, home, p))
                {
                    return ForgeReach.Far;
                }
            }
        }

        return ForgeReach.None;
    }

    /// <summary>Forgets the smith forge lists (tests that place forges and anvils).</summary>
    internal static void ResetSmithForges() => _smithForges.Clear();

    private static bool IsForgeWaypoint(Waypoint wp, Map map) =>
        wp.Kind.Equals("Forge", StringComparison.OrdinalIgnoreCase) && wp.AppliesTo(map);

    private static int ForgePrint(Map map)
    {
        var hash = new HashCode();

        foreach (var wp in BotWaypoints.All)
        {
            if (IsForgeWaypoint(wp, map))
            {
                hash.Add(wp.X);
                hash.Add(wp.Y);
                hash.Add(wp.Z);
            }
        }

        return hash.ToHashCode();
    }

    // Forges in sight of p within range, as the player check counts them: items and statics.
    internal static int FindForges(Map map, Point3D p, int range, Span<Point3D> into)
    {
        var count = 0;
        var eye = new Point3D(p.X, p.Y, p.Z + 14);

        foreach (var item in map.GetItemsInRange(p, range))
        {
            if (count < into.Length && IsForge(item) && Math.Abs(item.Z - p.Z) <= 16 &&
                map.LineOfSight(eye, item.Location))
            {
                into[count++] = item.Location;
            }
        }

        for (var x = -range; x <= range; x++)
        {
            for (var y = -range; y <= range; y++)
            {
                foreach (var tile in map.Tiles.GetStaticAndMultiTiles(p.X + x, p.Y + y))
                {
                    if (count < into.Length && IsForgeId(tile.ID) && Math.Abs(tile.Z - p.Z) <= 16 &&
                        map.LineOfSight(eye, new Point3D(p.X + x, p.Y + y, tile.Z + tile.Height / 2 + 1)))
                    {
                        into[count++] = new Point3D(p.X + x, p.Y + y, tile.Z);
                    }
                }
            }
        }

        return count;
    }

    internal static bool HasAnvilInSight(Map map, Point3D p, int range)
    {
        var eye = new Point3D(p.X, p.Y, p.Z + 14);

        foreach (var item in map.GetItemsInRange(p, range))
        {
            if ((IsAnvilId(item.ItemID) || item.GetType().IsDefined(_anvilAttribute, false)) &&
                Math.Abs(item.Z - p.Z) <= 16 && map.LineOfSight(eye, item.Location))
            {
                return true;
            }
        }

        for (var x = -range; x <= range; x++)
        {
            for (var y = -range; y <= range; y++)
            {
                foreach (var tile in map.Tiles.GetStaticAndMultiTiles(p.X + x, p.Y + y))
                {
                    if (IsAnvilId(tile.ID) && Math.Abs(tile.Z - p.Z) <= 16 &&
                        map.LineOfSight(eye, new Point3D(p.X + x, p.Y + y, tile.Z + tile.Height / 2 + 1)))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool IsForge(Item item) => IsForgeId(item.ItemID) || item.GetType().IsDefined(_forgeAttribute, false);

    // Breadth-first walk from p, at most MaxStepsToForge steps, until a tile next to one of the
    // forges. Diagonal steps need both side tiles open, as for players.
    private static bool WalkReachesForge(Map map, Point3D p, ReadOnlySpan<Point3D> forges)
    {
        Span<int> standZ = stackalloc int[Grid * Grid];
        standZ.Fill(int.MinValue);
        Span<Point3D> queue = stackalloc Point3D[Grid * Grid];
        Span<byte> steps = stackalloc byte[Grid * Grid];

        var head = 0;
        var tail = 0;
        queue[tail] = p;
        steps[tail++] = 0;
        standZ[Cell(p, p)] = p.Z;

        while (head < tail)
        {
            var at = queue[head];
            var taken = steps[head++];

            if (NextToForge(at, forges))
            {
                return true;
            }

            if (taken == MaxStepsToForge)
            {
                continue;
            }

            for (var dx = -1; dx <= 1; dx++)
            {
                for (var dy = -1; dy <= 1; dy++)
                {
                    if (dx == 0 && dy == 0)
                    {
                        continue;
                    }

                    var nx = at.X + dx;
                    var ny = at.Y + dy;

                    if (Math.Abs(nx - p.X) > MaxStepsToForge || Math.Abs(ny - p.Y) > MaxStepsToForge ||
                        standZ[Cell(p, nx, ny)] != int.MinValue ||
                        !TryStep(map, at.Z, nx, ny, out var nz) ||
                        (dx != 0 && dy != 0 &&
                         (!TryStep(map, at.Z, at.X + dx, at.Y, out _) || !TryStep(map, at.Z, at.X, at.Y + dy, out _))))
                    {
                        continue;
                    }

                    standZ[Cell(p, nx, ny)] = nz;
                    queue[tail] = new Point3D(nx, ny, nz);
                    steps[tail++] = (byte)(taken + 1);
                }
            }
        }

        return false;
    }

    private static int Cell(Point3D origin, Point3D p) => Cell(origin, p.X, p.Y);

    private static int Cell(Point3D origin, int x, int y) =>
        (x - origin.X + MaxStepsToForge) * Grid + (y - origin.Y + MaxStepsToForge);

    private static bool NextToForge(Point3D at, ReadOnlySpan<Point3D> forges)
    {
        foreach (var f in forges)
        {
            if (Math.Max(Math.Abs(f.X - at.X), Math.Abs(f.Y - at.Y)) <= 1 && Math.Abs(f.Z - at.Z) <= 16)
            {
                return true;
            }
        }

        return false;
    }

    // A tile one step from height z a person fits on: the ground or a static floor, within
    // MaxStepZ of z. Mobiles are ignored; impassable statics and items (walls, doors, counters,
    // the forge itself) are not.
    private static bool TryStep(Map map, int z, int x, int y, out int standZ)
    {
        standZ = 0;

        if (x < 0 || y < 0 || x >= map.Width || y >= map.Height)
        {
            return false;
        }

        var best = int.MaxValue;
        var land = map.GetAverageZ(x, y);

        if (Math.Abs(land - z) <= MaxStepZ && map.CanFit(x, y, land, 16, false, false))
        {
            best = land;
        }

        foreach (var tile in map.Tiles.GetStaticAndMultiTiles(x, y))
        {
            var top = tile.Z + TileData.ItemTable[tile.ID & TileData.MaxItemValue].CalcHeight;

            if (Math.Abs(top - z) < Math.Abs(best - z) && Math.Abs(top - z) <= MaxStepZ &&
                map.CanFit(x, y, top, 16, false, false))
            {
                best = top;
            }
        }

        if (best == int.MaxValue)
        {
            return false;
        }

        standZ = best;
        return true;
    }

    /// <summary>
    /// A standable tile within <see cref="WaypointRange"/> of the forge nearest to
    /// <paramref name="near"/> (searched up to <paramref name="radius"/>) from which that forge
    /// is workable, preferring one with an anvil in reach too, so smiths can work there as well
    /// as smelters. False if there is none.
    /// </summary>
    public static bool TryFindForgeSpot(Map map, Point3D near, int radius, out Point3D spot)
    {
        spot = default;

        if (map == null || map == Map.Internal)
        {
            return false;
        }

        for (var r = 0; r <= radius; r++)
        {
            for (var dx = -r; dx <= r; dx++)
            {
                for (var dy = -r; dy <= r; dy++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                    {
                        continue; // Only the ring at distance r
                    }

                    var x = near.X + dx;
                    var y = near.Y + dy;

                    if (x < 0 || y < 0 || x >= map.Width || y >= map.Height || !HasForgeTile(map, x, y, near.Z))
                    {
                        continue;
                    }

                    if (TryStandNextTo(map, x, y, near.Z, out spot))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    /// <summary>
    /// If (<paramref name="x"/>, <paramref name="y"/>) holds a forge (static, multi or item, any
    /// height): a standable tile next to it from which that forge is workable and an anvil is in
    /// sight, both within <see cref="WaypointRange"/>, where a smith can work. False if there is none.
    /// </summary>
    public static bool TryFindSmithSpotAt(Map map, int x, int y, out Point3D spot)
    {
        spot = default;

        if (map == null || map == Map.Internal || x < 0 || y < 0 || x >= map.Width || y >= map.Height)
        {
            return false;
        }

        foreach (var tile in map.Tiles.GetStaticAndMultiTiles(x, y))
        {
            if (IsForgeId(tile.ID) && TryStandNextTo(map, x, y, tile.Z, out spot) && HasAnvilInSight(map, spot, WaypointRange))
            {
                return true;
            }
        }

        foreach (var item in map.GetItemsAt(new Point2D(x, y)))
        {
            if (IsForge(item) && TryStandNextTo(map, x, y, item.Z, out spot) && HasAnvilInSight(map, spot, WaypointRange))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasForgeTile(Map map, int x, int y, int z)
    {
        foreach (var tile in map.Tiles.GetStaticAndMultiTiles(x, y))
        {
            if (IsForgeId(tile.ID) && Math.Abs(tile.Z - z) <= 30)
            {
                return true;
            }
        }

        foreach (var item in map.GetItemsAt(new Point2D(x, y)))
        {
            if (IsForge(item) && Math.Abs(item.Z - z) <= 30)
            {
                return true;
            }
        }

        return false;
    }

    // A standable tile next to the forge at (fx, fy) from which a forge is workable; one with
    // an anvil in reach too wins.
    private static bool TryStandNextTo(Map map, int fx, int fy, int z, out Point3D spot)
    {
        var found = false;
        spot = default;

        for (var dx = -WaypointRange; dx <= WaypointRange; dx++)
        {
            for (var dy = -WaypointRange; dy <= WaypointRange; dy++)
            {
                if ((dx == 0 && dy == 0) || !TryStandZ(map, fx + dx, fy + dy, z, out var sz))
                {
                    continue;
                }

                var p = new Point3D(fx + dx, fy + dy, sz);

                if (!HasWorkableForge(map, p, WaypointRange))
                {
                    continue;
                }

                if (HasAnvilInSight(map, p, WaypointRange))
                {
                    spot = p;
                    return true;
                }

                if (!found)
                {
                    spot = p;
                    found = true;
                }
            }
        }

        return found;
    }

    // The height nearest z, within 30, that a mobile fits at on (x, y): the ground or the top of a
    // static floor, the ground if both are as near. Under a smithy on stilts both fit.
    // Mobiles are ignored: the smith who stands at the forge must not hide the tile.
    private static bool TryStandZ(Map map, int x, int y, int z, out int standZ)
    {
        standZ = 0;

        if (x < 0 || y < 0 || x >= map.Width || y >= map.Height)
        {
            return false;
        }

        var nearest = 31;
        var land = map.GetAverageZ(x, y);

        if (Math.Abs(land - z) < nearest && map.CanFit(x, y, land, 16, false, false))
        {
            nearest = Math.Abs(land - z);
            standZ = land;
        }

        foreach (var tile in map.Tiles.GetStaticAndMultiTiles(x, y))
        {
            var top = tile.Z + TileData.ItemTable[tile.ID & TileData.MaxItemValue].CalcHeight;

            if (Math.Abs(top - z) < nearest && map.CanFit(x, y, top, 16, false, false))
            {
                nearest = Math.Abs(top - z);
                standZ = top;
            }
        }

        return nearest <= 30;
    }
}
