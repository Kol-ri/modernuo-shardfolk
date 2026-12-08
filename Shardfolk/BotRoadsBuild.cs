// =====================================================================================
//  Shardfolk / BotRoadsBuild.cs
//
//  [BotRoads build [facet]: builds a facet's road graph on the world thread, in slices of
//  about SliceMs, leaving a timer tick free between slices so the shard keeps running.
//
//    1. Nodes: one per roadGridTiles cell, the first standable spot (no water, not inside a
//       multi) on a fixed spiral of radius 4 round the cell's centre.
//    2. Waypoints on the facet become extra nodes.
//    3. Edges: each node to its 8 grid neighbours, kept only when ModernUO's pathfinder
//       (BitmapAStarAlgorithm, a 38-tile box) walks there and back. Each waypoint to each of
//       its 8 nearest nodes within 30 tiles it can walk to and back from, through closed doors
//       a bot may open (shardfolk.openDoors). Cost: the path's steps, a step on a road land
//       tile counting roadCostFactor; the steps themselves are kept too.
//    4. Saved to Data/Shardfolk/roads-<facet>.bin and used at once.
//
//  The pathfinder needs a mobile: each slice makes one stand-in PlayerMobile and deletes it
//  before the slice ends, so none is ever in a world save. The build touches every pathfinder
//  cache chunk of the map, so each slice trims that cache back to its cap
//  (pathfinding.maxResidentChunks) instead of leaving it to the engine's 2-minute timer.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using Server.Engines.Pathing.Cache;
using Server.Logging;
using Server.Mobiles;
using Server.PathAlgorithms;

namespace Server.Shardfolk;

public static class BotRoadsBuild
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotRoadsBuild));

    private const double SliceMs = 20;
    private const double LongSliceMs = 30;
    private const int SpotRadius = 4;
    // Waypoints link to each of their nearest grid nodes within this range that they can walk to.
    private const int WaypointCandidates = 8;
    private const int WaypointLinkTiles = 30;

    // A stand-in with the staff body: ModernUO's pathfinder lets it plan through closed doors
    // (as for a ghost). Its paths are then kept only if a bot may open every door on them.
    private const int DoorPlanningBody = 0x3DB;

    // The 8 grid neighbours; each pair is checked once, from the node with the lower cell.
    private static readonly (int Dx, int Dy)[] ForwardNeighbours = { (1, 0), (1, 1), (0, 1), (-1, 1) };

    // Spiral order of the spot search: ring by ring, a fixed order within each ring.
    private static readonly (int Dx, int Dy)[] Spiral = BuildSpiral();

    private static Build _current;
    private static readonly Queue<Map> _queue = new();
    private static Mobile _staff;

    internal static string Status => _current?.Progress;

    // One line per facet of the run in progress: done, failed (with the reason) or skipped.
    private static List<(bool Failed, string Text)> _run = new();

    /// <summary>The per-facet lines of the last finished run (one facet or "build all"), oldest first.</summary>
    internal static (bool Failed, string Text)[] LastSummary { get; private set; } = [];

    /// <summary>When the last run finished (local time).</summary>
    internal static DateTime LastSummaryAt { get; private set; }

    private static (int, int)[] BuildSpiral()
    {
        var list = new List<(int, int)> { (0, 0) };

        for (var r = 1; r <= SpotRadius; r++)
        {
            for (var d = -r; d <= r; d++)
            {
                list.Add((d, -r));
                list.Add((d, r));
            }

            for (var d = -r + 1; d <= r - 1; d++)
            {
                list.Add((-r, d));
                list.Add((r, d));
            }
        }

        return list.ToArray();
    }

    /// <summary>
    /// Builds the road graphs of <paramref name="maps"/> one after the other. <paramref name="skipped"/>
    /// (optional) names facets asked for that are not maps on this server; they are listed in the
    /// run's summary as skipped.
    /// </summary>
    public static void Start(Mobile staff, List<Map> maps, List<string> skipped = null)
    {
        if (maps.Count == 0)
        {
            if (staff != null)
            {
                BotReply.Send(staff, "No facet to build.");
            }

            return;
        }

        if (_current != null)
        {
            if (staff != null)
            {
                BotReply.Send(staff, $"A road graph build is already running: {_current.Progress}");
            }

            return;
        }

        _staff = staff;
        _run = new List<(bool, string)>();

        if (skipped != null)
        {
            foreach (var name in skipped)
            {
                _run.Add((true, $"{name}: skipped, not a facet on this server"));
            }
        }

        foreach (var map in maps)
        {
            _queue.Enqueue(map);
        }

        Next();
    }

    private static void Next()
    {
        if (!_queue.TryDequeue(out var map))
        {
            _current = null;
            FinishRun();
            _staff = null;
            return;
        }

        _current = new Build(map);
        Tell($"Building the road graph for {map.Name} (grid {BotConfig.RoadGridTiles})...");
        Timer.DelayCall(TimeSpan.Zero, RunSlice);
    }

    /// <summary>End of a run: keep its per-facet lines for the panel and send them to the staff member and the log.</summary>
    private static void FinishRun()
    {
        LastSummary = _run.ToArray();
        LastSummaryAt = DateTime.Now;

        var staff = _staff is { Deleted: false, NetState: not null } ? _staff : null;

        if (staff != null)
        {
            BotReply.Send(staff, $"Road graph build finished ({LastSummary.Length} facets):");
        }

        BotDungeons.Reset();

        foreach (var (failed, text) in LastSummary)
        {
            if (failed)
            {
                logger.Warning("Shardfolk: road graph {Text}", text);
            }
            else
            {
                logger.Information("Shardfolk: road graph {Text}", text);
            }

            if (staff != null)
            {
                BotReply.Send(staff, failed ? 33 : 66, text);
            }
        }
    }

    private static void Tell(string text)
    {
        logger.Information("Shardfolk: {Text}", text);

        if (_staff is { Deleted: false, NetState: not null })
        {
            BotReply.Send(_staff, text);
        }
    }

    private static void RunSlice()
    {
        var build = _current;

        if (build == null)
        {
            return;
        }

        bool done;

        try
        {
            done = build.Slice();
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk: road graph build for {Map} failed", build.Map.Name);
            Tell($"Road graph build for {build.Map.Name} failed: {ex.Message}");
            _run.Add((true, $"{build.Map.Name}: failed, {ex.Message}"));

            while (_queue.TryDequeue(out var rest))
            {
                _run.Add((true, $"{rest.Name}: skipped, the build of {build.Map.Name} failed"));
            }

            Next();
            return;
        }

        if (build.Message != null)
        {
            Tell(build.Message);
            build.Message = null;
        }

        if (done)
        {
            _run.Add((build.Failed, build.Summary));
            Next();
            return;
        }

        // One timer tick free for the rest of the shard before the next slice.
        Timer.DelayCall(TimeSpan.FromMilliseconds(Timer.TickRate), RunSlice);
    }

    private sealed class Build
    {
        public Map Map { get; }
        public string Message { get; set; }

        /// <summary>The run summary line, set when the build ends; Failed if the graph could not be saved.</summary>
        public string Summary { get; private set; }
        public bool Failed { get; private set; }

        private enum Phase { Nodes, Waypoints, Edges, WaypointEdges, Finish }

        private Phase _phase = Phase.Nodes;
        private readonly int _grid;
        private readonly int _cellsX;
        private readonly int _cellsY;
        private readonly int[] _cellNode;
        private int _cursor;
        private int _lastTenth = -1;

        private readonly List<short> _x = new();
        private readonly List<short> _y = new();
        private readonly List<sbyte> _z = new();
        private readonly List<byte> _flags = new();
        private int _gridNodes;
        private int _waypointNodes;

        // Edges as found (both directions of a pair).
        private readonly List<(int From, int To, ushort Cost, ushort Steps)> _edges = new();
        private readonly List<string> _unlinked = new();

        private List<Waypoint> _waypoints;

        // Measurements.
        private readonly long _startedAt = Stopwatch.GetTimestamp();
        private double _busyMs;
        private double _longestSliceMs;
        private int _slices;
        private int _longSlices;
        private readonly int _gen2Before = GC.CollectionCount(2);
        private int _pathRuns;
        private int _pathFailures;

        public string Progress { get; private set; }

        public Build(Map map)
        {
            Map = map;
            _grid = Math.Max(4, BotConfig.RoadGridTiles);
            _cellsX = (map.Width + _grid - 1) / _grid;
            _cellsY = (map.Height + _grid - 1) / _grid;
            _cellNode = new int[_cellsX * _cellsY];
            Array.Fill(_cellNode, -1);
            Progress = $"{map.Name}: starting";
        }

        /// <summary>Runs up to SliceMs of work. True when the build is over.</summary>
        public bool Slice()
        {
            var t0 = Stopwatch.GetTimestamp();
            var walker = new PlayerMobile();
            PlayerMobile doorWalker = null;

            try
            {
                while (Stopwatch.GetElapsedTime(t0).TotalMilliseconds < SliceMs)
                {
                    if (_phase == Phase.WaypointEdges && BotConfig.OpenDoors && doorWalker == null)
                    {
                        doorWalker = new PlayerMobile { Body = DoorPlanningBody };
                    }

                    if (Step(walker, doorWalker))
                    {
                        break;
                    }
                }
            }
            finally
            {
                walker.Delete();
                doorWalker?.Delete();
            }

            StepCache.Instance.EnforceLruCap();

            var ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            _busyMs += ms;
            _longestSliceMs = Math.Max(_longestSliceMs, ms);

            if (ms > LongSliceMs)
            {
                _longSlices++;
            }

            _slices++;

            if (_phase == Phase.Finish)
            {
                Finish();
                return true;
            }

            return false;
        }

        /// <summary>One unit of work. True at the end of a phase (ends the slice).</summary>
        private bool Step(Mobile walker, Mobile doorWalker)
        {
            switch (_phase)
            {
                case Phase.Nodes:
                    {
                        if (_cursor >= _cellNode.Length)
                        {
                            _gridNodes = _x.Count;
                            NextPhase(Phase.Waypoints, $"{Map.Name}: {_gridNodes} grid nodes, adding waypoints");
                            return true;
                        }

                        CellNode(_cursor++);
                        Report("nodes", _cursor, _cellNode.Length);
                        return false;
                    }
                case Phase.Waypoints:
                    {
                        AddWaypointNodes();
                        NextPhase(Phase.Edges, $"{Map.Name}: {_waypointNodes} waypoint nodes, linking nodes");
                        return true;
                    }
                case Phase.Edges:
                    {
                        if (_cursor >= _gridNodes)
                        {
                            NextPhase(Phase.WaypointEdges, null);
                            _cursor = _gridNodes;
                            return true;
                        }

                        LinkGridNode(walker, _cursor++);
                        Report("edges", _cursor, _gridNodes);
                        return false;
                    }
                case Phase.WaypointEdges:
                    {
                        if (_cursor >= _x.Count)
                        {
                            _phase = Phase.Finish;
                            return true;
                        }

                        LinkWaypoint(walker, doorWalker, _cursor++);
                        return false;
                    }
                default:
                    {
                        return true;
                    }
            }
        }

        private void NextPhase(Phase phase, string message)
        {
            _phase = phase;
            _cursor = 0;
            _lastTenth = -1;

            if (message != null)
            {
                Message = message;
            }
        }

        private void Report(string what, int done, int total)
        {
            var tenth = total == 0 ? 10 : done * 10 / total;
            Progress = $"{Map.Name}: {what} {done}/{total}";

            if (tenth != _lastTenth && tenth is > 0 and < 10)
            {
                _lastTenth = tenth;
                Message = $"{Map.Name}: {what} {tenth * 10}% ({_x.Count} nodes, {_edges.Count} edges)";
            }
        }

        // ---- Nodes ---------------------------------------------------------------------

        private void CellNode(int cell)
        {
            var cx = cell % _cellsX * _grid + _grid / 2;
            var cy = cell / _cellsX * _grid + _grid / 2;

            for (var i = 0; i < Spiral.Length; i++)
            {
                var x = cx + Spiral[i].Dx;
                var y = cy + Spiral[i].Dy;

                if (TrySpot(x, y, out var z))
                {
                    _cellNode[cell] = AddNode(x, y, z, 0);
                    return;
                }
            }
        }

        private bool TrySpot(int x, int y, out int z)
        {
            z = 0;

            if (x < 0 || y < 0 || x >= Map.Width || y >= Map.Height)
            {
                return false;
            }

            var land = Map.Tiles.GetLandTile(x, y);

            // Prefer the surface nearest the ground: a dungeon or cave floor where the land is void.
            if (!Map.CanSpawnMobile(x, y, sbyte.MinValue, sbyte.MaxValue, land.Z, false, false, out z))
            {
                return false;
            }

            foreach (var multi in Map.GetMultisInSector(new Point2D(x, y)))
            {
                if (multi.Contains(x, y))
                {
                    return false;
                }
            }

            return true;
        }

        private int AddNode(int x, int y, int z, byte flags)
        {
            _x.Add((short)x);
            _y.Add((short)y);
            _z.Add((sbyte)z);
            _flags.Add(flags);
            return _x.Count - 1;
        }

        private void AddWaypointNodes()
        {
            _waypoints = new List<Waypoint>();

            foreach (var wp in BotWaypoints.All)
            {
                if (!wp.AppliesTo(Map))
                {
                    continue;
                }

                var p = new Point3D(wp.X, wp.Y, wp.Z);

                // The place, not this moment: a crowd at a bank must not leave its node out of the graph.
                if (BotPopulator.TryFindNearestSpot(Map, p, 2, out var spot, null, true))
                {
                    AddNode(spot.X, spot.Y, spot.Z, RoadGraph.WaypointNode);
                    _waypoints.Add(wp);
                    _waypointNodes++;
                }
            }
        }

        // ---- Edges ---------------------------------------------------------------------

        private Point3D Node(int i) => new(_x[i], _y[i], _z[i]);

        private void LinkGridNode(Mobile walker, int node)
        {
            // Grid nodes were added in cell order, so the cell is found from the node's spot.
            var cell = _y[node] / _grid * _cellsX + _x[node] / _grid;

            if (_cellNode[cell] != node)
            {
                cell = FindCell(node);
            }

            var gx = cell % _cellsX;
            var gy = cell / _cellsX;

            for (var i = 0; i < ForwardNeighbours.Length; i++)
            {
                var nx = gx + ForwardNeighbours[i].Dx;
                var ny = gy + ForwardNeighbours[i].Dy;

                if (nx < 0 || ny < 0 || nx >= _cellsX || ny >= _cellsY)
                {
                    continue;
                }

                var other = _cellNode[ny * _cellsX + nx];

                if (other >= 0)
                {
                    TryLink(walker, node, other);
                }
            }
        }

        private int FindCell(int node)
        {
            // A spot near a cell edge can lie in the next cell; its own cell is within one.
            var gx = _x[node] / _grid;
            var gy = _y[node] / _grid;

            for (var dy = -1; dy <= 1; dy++)
            {
                for (var dx = -1; dx <= 1; dx++)
                {
                    var x = gx + dx;
                    var y = gy + dy;

                    if (x >= 0 && y >= 0 && x < _cellsX && y < _cellsY && _cellNode[y * _cellsX + x] == node)
                    {
                        return y * _cellsX + x;
                    }
                }
            }

            return gy * _cellsX + gx;
        }

        private bool TryLink(Mobile walker, int a, int b, Mobile doorWalker = null)
        {
            if (!TryCost(walker, doorWalker, Node(a), Node(b), out var there, out var thereSteps))
            {
                return false;
            }

            if (!TryCost(walker, doorWalker, Node(b), Node(a), out var back, out var backSteps))
            {
                return false;
            }

            _edges.Add((a, b, there, thereSteps));
            _edges.Add((b, a, back, backSteps));
            return true;
        }

        /// <summary>
        /// Walks <paramref name="from"/> to <paramref name="to"/> with the pathfinder. With a
        /// <paramref name="doorWalker"/>, a path through closed doors also counts, if every closed
        /// door on it is one a bot may open (BotDoors.MayOpen for a bot owning no house).
        /// </summary>
        private bool TryCost(Mobile walker, Mobile doorWalker, Point3D from, Point3D to, out ushort cost, out ushort steps)
        {
            cost = 0;
            steps = 0;
            var alg = BitmapAStarAlgorithm.Instance;

            if (!alg.CheckCondition(walker, Map, from, to))
            {
                return false;
            }

            _pathRuns++;
            var path = alg.Find(walker, Map, from, to);

            if ((path == null || path.Length == 0) && doorWalker != null)
            {
                _pathRuns++;
                path = alg.Find(doorWalker, Map, from, to);

                if (path?.Length > 0 && !DoorsOpenable(walker, path, from, to))
                {
                    path = null;
                }
            }

            if (path == null || path.Length == 0)
            {
                _pathFailures++;
                return false;
            }

            var x = from.X;
            var y = from.Y;
            var tenths = 0.0;
            var road = BotRoads.CostFactor * 10;

            for (var i = 0; i < path.Length; i++)
            {
                Movement.Movement.Offset(path[i] & Direction.Mask, ref x, ref y);
                tenths += BotRoads.IsRoad(Map.Tiles.GetLandTile(x, y).ID) ? road : 10;
            }

            cost = (ushort)Math.Clamp((int)Math.Round(tenths), 1, ushort.MaxValue);
            steps = (ushort)Math.Min(path.Length, ushort.MaxValue);
            return true;
        }

        private bool DoorsOpenable(Mobile walker, Direction[] path, Point3D from, Point3D to)
        {
            var x = from.X;
            var y = from.Y;

            for (var i = 0; i < path.Length; i++)
            {
                Movement.Movement.Offset(path[i] & Direction.Mask, ref x, ref y);
                var door = BotDoors.ClosedDoorAt(Map, x, y, from.Z) ?? BotDoors.ClosedDoorAt(Map, x, y, to.Z);

                if (door != null && !BotDoors.MayOpen(walker, door))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Links a waypoint node to each of the WaypointCandidates nearest grid nodes within
        /// WaypointLinkTiles that it can walk to and back from, through doors a bot may open.
        /// </summary>
        private void LinkWaypoint(Mobile walker, Mobile doorWalker, int node)
        {
            Span<int> near = stackalloc int[WaypointCandidates];
            Span<int> dists = stackalloc int[WaypointCandidates];
            var count = 0;
            var p = Node(node);
            var gx = p.X / _grid;
            var gy = p.Y / _grid;
            var cells = WaypointLinkTiles / _grid + 1;
            var nearest = int.MaxValue;

            for (var dy = -cells; dy <= cells; dy++)
            {
                for (var dx = -cells; dx <= cells; dx++)
                {
                    var x = gx + dx;
                    var y = gy + dy;

                    if (x < 0 || y < 0 || x >= _cellsX || y >= _cellsY)
                    {
                        continue;
                    }

                    var other = _cellNode[y * _cellsX + x];

                    if (other < 0)
                    {
                        continue;
                    }

                    var d = BotEconomy.Distance(p, Node(other));
                    nearest = Math.Min(nearest, d);

                    if (d > WaypointLinkTiles || count == WaypointCandidates && d >= dists[count - 1])
                    {
                        continue;
                    }

                    var at = count < WaypointCandidates ? count++ : count - 1;

                    while (at > 0 && dists[at - 1] > d)
                    {
                        dists[at] = dists[at - 1];
                        near[at] = near[at - 1];
                        at--;
                    }

                    dists[at] = d;
                    near[at] = other;
                }
            }

            var links = 0;

            for (var i = 0; i < count; i++)
            {
                if (TryLink(walker, node, near[i], doorWalker))
                {
                    links++;
                }
            }

            if (links == 0)
            {
                var wp = _waypoints[node - _gridNodes];
                _unlinked.Add($"{wp.Kind} '{wp.Label}' at {p}, nearest node {(nearest == int.MaxValue ? "none" : $"{nearest} tiles")}");
            }
        }

        // ---- Finish --------------------------------------------------------------------

        private void Finish()
        {
            var n = _x.Count;
            var start = new int[n + 1];

            foreach (var e in _edges)
            {
                start[e.From + 1]++;
            }

            for (var i = 0; i < n; i++)
            {
                start[i + 1] += start[i];
            }

            var to = new int[_edges.Count];
            var cost = new ushort[_edges.Count];
            var steps = new ushort[_edges.Count];
            var fill = new int[n];

            foreach (var e in _edges)
            {
                var at = start[e.From] + fill[e.From]++;
                to[at] = e.To;
                cost[at] = e.Cost;
                steps[at] = e.Steps;
            }

            var graph = new RoadGraph(
                Map, Map.Width, Map.Height, _grid, _x.ToArray(), _y.ToArray(), _z.ToArray(), _flags.ToArray(),
                start, to, cost, steps, DateTime.UtcNow
            );

            long bytes;
            string saveError = null;

            try
            {
                bytes = BotRoads.Save(graph, BotRoads.CostFactor);
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Shardfolk: could not save the road graph for {Map}", Map.Name);
                saveError = ex.Message;
                bytes = 0;
            }

            graph.FileBytes = bytes;
            BotRoads.Install(graph);

            var seconds = Stopwatch.GetElapsedTime(_startedAt).TotalSeconds;
            var share = n == 0 ? 0 : 100.0 * graph.LargestPiece / n;
            var failedShare = _pathRuns == 0 ? 0 : 100.0 * _pathFailures / _pathRuns;

            Message =
                $"{Map.Name} road graph done: {n} nodes ({_gridNodes} grid, {_waypointNodes} waypoint, {_unlinked.Count} unlinked), {graph.EdgeCount} edges, " +
                $"{graph.PieceCount} pieces, largest {graph.LargestPiece} ({share:0.#}%), {seconds:0.0} s " +
                $"(busy {_busyMs / 1000:0.0} s in {_slices} slices, longest {_longestSliceMs:0.0} ms, {_longSlices} over {LongSliceMs:0} ms, {GC.CollectionCount(2) - _gen2Before} full GCs), " +
                $"pathfinder runs {_pathRuns}, failed {_pathFailures} ({failedShare:0.#}%), file {bytes / 1024} KB, ~{graph.MemoryBytes / 1024} KB memory.";

            if (saveError != null)
            {
                Message += $" Saving the file failed ({saveError}): it is used until restart.";
                Failed = true;
                Summary = $"{Map.Name}: built, {n:N0} nodes, {seconds:0.0} s, but not saved ({saveError}); used until restart";
            }
            else
            {
                Summary = $"{Map.Name}: done, {n:N0} nodes, {seconds:0.0} s";
            }

            Progress = null;

            foreach (var line in _unlinked)
            {
                logger.Information("Shardfolk: {Map} unlinked waypoint: {Waypoint}", Map.Name, line);
            }
        }
    }
}
