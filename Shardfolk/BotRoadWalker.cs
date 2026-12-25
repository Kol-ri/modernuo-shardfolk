// =====================================================================================
//  Shardfolk / BotRoadWalker.cs
//
//  Finds the walks a road graph is built from ([BotRoads build). It judges the place, not the
//  moment: walls, furniture and closed doors block, players, bots, NPCs and creatures don't,
//  so a crowd at a bank never leaves the bank out of the graph.
//
//  ModernUO's pathfinder treats every mobile as a wall unless the walker is dead, and a dead
//  walker also passes closed doors. So a ghost looks for the way, and a way that passes a door
//  is walked again by a living stand-in with ModernUO's movement rules, which stop at doors and
//  know no mobiles. Bots walking about are not touched by any of this.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Mobiles;
using Server.PathAlgorithms;

namespace Server.Shardfolk;

/// <summary>Two stand-ins that exist while this does. Dispose it within the timer tick, or a world save could meet them.</summary>
internal sealed class BotRoadWalker : IDisposable
{
    private const int GhostBody = 402;

    // The pathfinder's search area and the height of its storeys (BitmapAStarAlgorithm).
    private const int AreaTiles = 38;
    private const int StoreyZ = 20;

    private readonly PlayerMobile _living = new();

    // Dead needs the Player flag, and a player below GameMaster may not cut the corners a bot may.
    private readonly PlayerMobile _ghost = new() { Body = GhostBody, AccessLevel = AccessLevel.GameMaster, Player = true };

    // Reused by every search: all on the world thread.
    private static readonly Dictionary<(int X, int Y, int Storey), Reached> _reached = new();
    private static readonly PriorityQueue<Point3D, int> _open = new();

    private struct Reached
    {
        public Point3D From;
        public Direction Step;
        public int Cost;
        public bool Closed;
    }

    public void Dispose()
    {
        _living.Delete();
        _ghost.Delete();
    }

    /// <summary>
    /// The way from <paramref name="from"/> to <paramref name="to"/>, or null. With <paramref name="openDoors"/>,
    /// one through closed doors counts if there is no other and a bot owning no house may open them all.
    /// </summary>
    public Direction[] Find(Map map, Point3D from, Point3D to, bool openDoors = false)
    {
        var alg = BitmapAStarAlgorithm.Instance;

        if (!alg.CheckCondition(_ghost, map, from, to))
        {
            return null;
        }

        if (alg.Find(_ghost, map, from, to) is not { Length: > 0 } path)
        {
            // The ghost looks into every house on the way and may run out of steps before it finds the way past them.
            return AnyDoor(map, Area(from, to)) ? FindRound(map, from, to) : null;
        }

        if (!MeetsDoor(map, path, from) || LivingWalks(map, path, from))
        {
            return path;
        }

        return FindRound(map, from, to) ?? (openDoors && BotDoors.Openable(_living, map, path, from, to) ? path : null);
    }

    public bool WalksBothWays(Map map, Point3D a, Point3D b) => Find(map, a, b) != null && Find(map, b, a) != null;

    // Whether the path passes something a ghost walks through, or a corner beside it.
    private static bool MeetsDoor(Map map, Direction[] path, Point3D from)
    {
        var x = from.X;
        var y = from.Y;

        foreach (var step in path)
        {
            var px = x;
            var py = y;
            Movement.Movement.Offset(step & Direction.Mask, ref x, ref y);

            if (DoorAt(map, x, y) || px != x && py != y && (DoorAt(map, px, y) || DoorAt(map, x, py)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool DoorAt(Map map, int x, int y)
    {
        foreach (var item in map.GetItemsAt(x, y))
        {
            if (LetsGhostsThrough(item))
            {
                return true;
            }
        }

        return false;
    }

    private static bool AnyDoor(Map map, Rectangle2D area)
    {
        foreach (var item in map.GetItemsInBounds(area))
        {
            if (LetsGhostsThrough(item))
            {
                return true;
            }
        }

        return false;
    }

    // The ids are the pathfinder's own exceptions for the dead.
    private static bool LetsGhostsThrough(Item item) =>
        item.ItemData.Door || item.ItemID is 0x692 or 0x846 or 0x873 or 0x6F5 or 0x6F6;

    // The square between two spots that the pathfinder searches.
    private static Rectangle2D Area(Point3D from, Point3D to) =>
        new((from.X + to.X - AreaTiles) / 2, (from.Y + to.Y - AreaTiles) / 2, AreaTiles, AreaTiles);

    private bool LivingWalks(Map map, Direction[] path, Point3D from)
    {
        var at = from;

        foreach (var step in path)
        {
            if (!TryStep(map, at, step & Direction.Mask, out at))
            {
                return false;
            }
        }

        return true;
    }

    // ModernUO's movement rules check mobiles only for creatures: a player is stopped by them as it steps, not here.
    private bool TryStep(Map map, Point3D at, Direction d, out Point3D next)
    {
        var x = at.X;
        var y = at.Y;
        Movement.Movement.Offset(d, ref x, ref y);
        var ok = Movement.Movement.CheckMovement(_living, map, at, d, out var z);
        next = new Point3D(x, y, z);
        return ok;
    }

    /// <summary>
    /// The way round when the ghost's goes through a door: a search of the pathfinder's area, nearest the goal
    /// first as there, with the living stand-in's steps. Its only limit is the area.
    /// </summary>
    private Direction[] FindRound(Map map, Point3D from, Point3D to)
    {
        var area = Area(from, to);
        var goal = Key(to);

        _reached.Clear();
        _open.Clear();
        _reached[Key(from)] = new Reached { From = from };
        _open.Enqueue(from, 0);

        while (_open.TryDequeue(out var at, out _))
        {
            var key = Key(at);
            var here = _reached[key];

            if (here.Closed)
            {
                continue;
            }

            here.Closed = true;
            _reached[key] = here;

            for (var i = 0; i < 8; i++)
            {
                var d = (Direction)i;

                if (!TryStep(map, at, d, out var next) || !area.Contains(next))
                {
                    continue;
                }

                var nextKey = Key(next);
                var cost = here.Cost + (i % 2 == 1 ? 14 : 10);

                if (_reached.TryGetValue(nextKey, out var old) && (old.Closed || cost >= old.Cost))
                {
                    continue;
                }

                _reached[nextKey] = new Reached { From = at, Step = d, Cost = cost };

                if (nextKey == goal)
                {
                    return WayTo(next, from);
                }

                var dx = (next.X - to.X) * 11;
                var dy = (next.Y - to.Y) * 11;
                var dz = next.Z - to.Z;
                _open.Enqueue(next, cost + dx * dx + dy * dy + dz * dz);
            }
        }

        return null;
    }

    private static Direction[] WayTo(Point3D end, Point3D from)
    {
        var way = new List<Direction>();
        var start = Key(from);

        for (var at = end; Key(at) != start;)
        {
            var reached = _reached[Key(at)];
            way.Add(reached.Step);
            at = reached.From;
        }

        way.Reverse();
        return way.ToArray();
    }

    private static (int, int, int) Key(Point3D p) => (p.X, p.Y, (p.Z - sbyte.MinValue) / StoreyZ);
}
