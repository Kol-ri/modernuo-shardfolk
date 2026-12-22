// =====================================================================================
//  Shardfolk / BotBrainArrival.cs
//
//  The last stretch of a walk made for a player (BotStep.OnFoot). The road graph ends at the
//  street and the pathfinder wants a way onto the very tile of the goal, which an NPC behind a
//  counter or a closed door does not have: a walk by those rules alone goes round the building
//  from door to door while the player watches. So near the goal the graph is dropped and the
//  bot heads for
//    1. a tile beside the goal, in sight of it, that the pathfinder reaches; else
//    2. the closed door nearest the goal that it can walk up to and may open. It opens it and
//       looks again; with no way on from there, being at that door is being there.
//  With neither, or when such a leg stalls, the ordinary leg rules carry on.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Items;
using Server.Mobiles;
using Server.PathAlgorithms;

namespace Server.Shardfolk;

public sealed partial class BotBrain
{
    // From where a route ends (AdvanceRoute), so there is no gap in which a leg heads for a goal without a path.
    private static int LastStretchTiles => Math.Clamp(BotConfig.WalkLegTiles, 15, DirectPathTiles);

    // How far along its route a bot looks for a node it can reach, when it cannot reach the next one.
    private const int MaxNodesSkipped = 4;

    // This near the goal, and in sight of it, is there.
    private const int BesideTiles = 2;

    // How far from the goal a door can be the one to its building.
    private const int LastDoorTiles = 12;

    // Pathfinder searches for one look around, and doors one walk may open on its last stretch.
    private const int MaxBesideChecks = 6;
    private const int MaxLastDoorChecks = 4;
    private const int MaxLastDoors = 3;

    // A look that found nothing is made again only once the bot has moved this far.
    private const int LookAgainTiles = 4;

    private bool _lastStretch;              // The leg is one of this file's
    private bool _lastStretchOff;           // A leg stalled: the ordinary rules finish this walk
    private BaseDoor _lastDoor;             // The door the leg leads to, or null
    private Point3D? _lookedFrom;           // Where the last look found nothing
    private readonly List<BaseDoor> _lastDoors = new();

    private void ResetLastStretch()
    {
        _lastStretch = false;
        _lastStretchOff = false;
        _lastDoor = null;
        _lookedFrom = null;
        _footChecks = 0;
        _lastDoors.Clear();
    }

    /// <summary>
    /// Part of WalkToward, before the ordinary legs: null while they are to go on, else how the last
    /// stretch stands. Costs a distance check until the bot is near.
    /// </summary>
    private WalkResult? WalkLastStretch(PlayerMobile bot, Point3D goal)
    {
        if (_current?.OnFoot != true || _lastStretchOff)
        {
            return null;
        }

        if (!_lastStretch)
        {
            if (BotEconomy.Distance(bot.Location, goal) > LastStretchTiles || _doorLeg != null ||
                _lookedFrom is { } looked && BotEconomy.Distance(bot.Location, looked) < LookAgainTiles || !TryLastLeg(bot, goal))
            {
                return null;
            }
        }

        if (!_path.Follow(_lastDoor == null ? 0 : 1))
        {
            var dist = BotEconomy.Distance(bot.Location, _legTarget);

            if (dist < _bestDist)
            {
                _bestDist = dist;
                _ticksSinceBest = 0;
            }
            else if (++_ticksSinceBest >= Math.Max(1, BotConfig.WalkStuckSeconds * 1000 / Math.Max(1, BotConfig.ThinkIntervalMs)))
            {
                LogWalk(bot, "last stretch stalled");
                _lastStretchOff = true;
                _lastStretch = false;
                _lastDoor = null;
                _path = null;
            }

            return WalkResult.Walking;
        }

        if (_lastDoor is not { } door)
        {
            return WalkResult.Arrived;
        }

        LogWalk(bot, door.Open || BotDoors.TryOpen(bot, door) ? "last stretch: opened the door" : "last stretch: the door stays shut");
        return TryLastLeg(bot, goal) ? WalkResult.Walking : WalkResult.Arrived;
    }

    // Ends of a detour round a corner the pathfinder cuts, and pathfinder searches one detour may cost.
    // Farther than 2 tiles: a leg counts as reached within that.
    private const int DetourMinTiles = 3;
    private const int DetourMaxTiles = 5;
    private const int MaxDetourSearches = 24;

    private enum Way
    {
        None,
        Refused, // The pathfinder has a path, but a step of it is one the bot may not take
        Open
    }

    /// <summary>
    /// The pathfinder's way from <paramref name="from"/> to <paramref name="to"/>, walked through by the
    /// rules a step has. The pathfinder looks at a diagonal step's two corner tiles without the items on
    /// them, so it cuts the corner at a lamp post, and a bot sent that way tries that step for ever.
    /// </summary>
    private static Way WayTo(PlayerMobile bot, Point3D from, Point3D to)
    {
        var dist = BotEconomy.Distance(from, to);

        // The pathfinder has no path to a tile next to the start (nothing to plan): a step does.
        if (dist <= 1)
        {
            return Math.Abs(to.Z - from.Z) <= ArriveZ ? Way.Open : Way.None;
        }

        if (dist > DirectPathTiles || BitmapAStarAlgorithm.Instance.Find(bot, bot.Map, from, to) is not { Length: > 0 } steps)
        {
            return Way.None;
        }

        var at = from;

        foreach (var d in steps)
        {
            if (!Movement.Movement.CheckMovement(bot, bot.Map, at, d, out var z))
            {
                return Way.Refused;
            }

            var x = at.X;
            var y = at.Y;
            Movement.Movement.Offset(d, ref x, ref y);
            at = new Point3D(x, y, z);
        }

        return Way.Open;
    }

    // Thinks with no headway (about 2 s) before a walk made for a player looks at its way again.
    private const int FootCheckTicks = 5;
    private const int MaxFootChecks = 6;

    private int _footChecks;

    /// <summary>
    /// Is a stalled route leg of a walk made for a player one the bot has no way along any more? The path
    /// is planned again on the way (someone stood on it), and the new one can cut a corner the first did not.
    /// </summary>
    private bool LostWay(PlayerMobile bot) =>
        _current?.OnFoot == true && _legOnRoute && _route != null && !_sidestepping && _footChecks < MaxFootChecks &&
        WayTo(bot, bot.Location, _legTarget) != Way.Open && ++_footChecks > 0;

    /// <summary>
    /// Before a route leg of a walk made for a player. A next node the bot has no way to (behind a rail,
    /// off a pier) would leave it pushing at the obstacle until the walk gives up on it: goes on to the
    /// first of the nodes after it that has one. If the only ways are refused ones, <paramref name="leg"/>
    /// is a tile close by from which a node can be reached.
    /// </summary>
    private bool TryPassRouteObstacle(PlayerMobile bot, out Point3D leg)
    {
        leg = default;

        if (_current?.OnFoot != true || _route == null)
        {
            return false;
        }

        var last = Math.Min(_route.Length - 1, _routeNext + MaxNodesSkipped);
        var refused = -1;

        for (var i = _routeNext; i <= last; i++)
        {
            var way = WayTo(bot, bot.Location, _routeGraph.Point(_route[i]));

            if (way == Way.Open)
            {
                if (i > _routeNext)
                {
                    LogWalk(bot, $"no way to {_routeGraph.Point(_route[_routeNext])}, on to {_routeGraph.Point(_route[i])}");
                    _routeNext = i;
                }

                return false;
            }

            if (way == Way.Refused && refused < 0)
            {
                refused = i;
            }
        }

        if (refused < 0)
        {
            return false; // Perhaps a shut door: the door rules see to that.
        }

        var node = _routeGraph.Point(_route[refused]);
        var from = bot.Location;
        var searches = 0;

        for (var ring = DetourMinTiles; ring <= DetourMaxTiles; ring++)
        {
            for (var i = 0; i < 8; i++)
            {
                var x = from.X;
                var y = from.Y;

                for (var n = 0; n < ring; n++)
                {
                    Movement.Movement.Offset((Direction)i, ref x, ref y);
                }

                if (!bot.Map.CanSpawnMobile(x, y, from.Z - ArriveZ, from.Z + ArriveZ, false, false, out var z))
                {
                    continue;
                }

                var tile = new Point3D(x, y, z);

                if (searches + 2 > MaxDetourSearches)
                {
                    return false;
                }

                searches += 2;

                if (WayTo(bot, from, tile) == Way.Open && WayTo(bot, tile, node) == Way.Open)
                {
                    LogWalk(bot, $"way to {node} refused, going round by {tile}");
                    leg = tile;
                    return true;
                }
            }
        }

        return false;
    }

    // Picks the leg: beside the goal, else to a door. False if there is neither.
    private bool TryLastLeg(PlayerMobile bot, Point3D goal)
    {
        _lastDoor = null;

        if (!TryFindBeside(bot, goal, out var leg) && !TryFindLastDoor(bot, goal, out leg, out _lastDoor))
        {
            _lookedFrom = bot.Location;
            _lastStretch = false;
            return false;
        }

        if (_lastDoor != null)
        {
            _lastDoors.Add(_lastDoor);
        }

        ClearRoute();
        _routeTried = true;
        _sidestepping = false;
        _lastStretch = true;
        SetLeg(bot, leg);
        LogWalk(bot, _lastDoor == null ? $"last stretch: to {leg}, beside the goal" : $"last stretch: to {leg}, by the door at {_lastDoor.Location}");
        return true;
    }

    /// <summary>A player led to the outside of the healer's back wall is near the healer, but not there.</summary>
    private static bool SeesGoal(PlayerMobile bot, Point3D goal) => SeesGoal(bot.Map, bot.Location, goal);

    // Eye height at both ends: a counter or a table does not hide the one behind it.
    private static bool SeesGoal(Map map, Point3D from, Point3D goal) =>
        from.X == goal.X && from.Y == goal.Y ||
        map.LineOfSight(new Point3D(from.X, from.Y, from.Z + 14), new Point3D(goal.X, goal.Y, goal.Z + 14));

    /// <summary>The tile nearest the goal within BesideTiles that is in sight of it and that the bot can walk to.</summary>
    private static bool TryFindBeside(PlayerMobile bot, Point3D goal, out Point3D spot)
    {
        var map = bot.Map;
        var from = bot.Location;
        var checks = 0;
        Span<Point3D> tiles = stackalloc Point3D[8 * BesideTiles];

        for (var ring = 0; ring <= BesideTiles; ring++)
        {
            var count = 0;

            for (var dx = -ring; dx <= ring; dx++)
            {
                for (var dy = -ring; dy <= ring; dy++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == ring &&
                        map.CanSpawnMobile(goal.X + dx, goal.Y + dy, goal.Z - ArriveZ, goal.Z + ArriveZ, false, false, out var z))
                    {
                        tiles[count++] = new Point3D(goal.X + dx, goal.Y + dy, z);
                    }
                }
            }

            tiles[..count].Sort((a, b) => BotEconomy.Distance(from, a).CompareTo(BotEconomy.Distance(from, b)));

            foreach (var tile in tiles[..count])
            {
                // A tile on the far side of a wall is near, but not there.
                if (!SeesGoal(map, tile, goal))
                {
                    continue;
                }

                if (WayTo(bot, from, tile) == Way.Open)
                {
                    spot = tile;
                    return true;
                }

                if (++checks >= MaxBesideChecks)
                {
                    spot = default;
                    return false;
                }
            }
        }

        spot = default;
        return false;
    }

    /// <summary>
    /// The closed door nearest the goal that this walk has not opened yet, and the tile beside it the bot
    /// can walk to. Nearest the goal, not the bot: the building's own door, not one on the way to nowhere.
    /// </summary>
    private bool TryFindLastDoor(PlayerMobile bot, Point3D goal, out Point3D leg, out BaseDoor door)
    {
        leg = default;
        door = null;

        if (_lastDoors.Count >= MaxLastDoors)
        {
            return false;
        }

        var map = bot.Map;
        var from = bot.Location;
        var doors = new List<(int Distance, BaseDoor Door)>();

        foreach (var d in map.GetItemsInRange<BaseDoor>(goal, LastDoorTiles))
        {
            var way = BotDoors.Doorway(d);

            if (!d.Open && Math.Abs(way.Z - goal.Z) <= ArriveZ && !_lastDoors.Contains(d) && BotDoors.MayOpen(bot, d))
            {
                doors.Add((BotEconomy.Distance(way, goal), d));
            }
        }

        doors.Sort((a, b) => a.Distance != b.Distance
            ? a.Distance.CompareTo(b.Distance)
            : BotEconomy.Distance(from, a.Door.Location).CompareTo(BotEconomy.Distance(from, b.Door.Location)));

        for (var i = 0; i < doors.Count && i < MaxLastDoorChecks; i++)
        {
            var d = doors[i].Door;
            var best = int.MaxValue;

            foreach (var side in DoorSides)
            {
                var x = d.X;
                var y = d.Y;
                Movement.Movement.Offset(side, ref x, ref y);

                if (!map.CanSpawnMobile(x, y, d.Z - ArriveZ, d.Z + 2, false, false, out var z))
                {
                    continue;
                }

                var tile = new Point3D(x, y, z);
                var dist = BotEconomy.Distance(from, tile);

                if (dist < best && WayTo(bot, from, tile) == Way.Open)
                {
                    best = dist;
                    leg = tile;
                    door = d;
                }
            }

            if (door != null)
            {
                return true;
            }
        }

        return false;
    }
}
