// =====================================================================================
//  Shardfolk / BotRoads.cs
//
//  The road graph: a coarse walking graph per facet that tells a watched bot which way to
//  go round lakes, mountains and town walls. Nodes are standable spots about every
//  roadGridTiles tiles (plus one per waypoint); an edge joins two nodes ModernUO's own
//  pathfinder can walk between both ways, costing the path's steps, cheaper on road tiles.
//
//  [BotRoads build [facet]  (Administrator) builds Data/Shardfolk/roads-<facet>.bin; see
//  BotRoadsBuild. Start-up loads the files of the facets in shardfolk.facets. A facet with
//  no file walks exactly as before (BotBrain's legs). The graph only chooses where a bot's
//  next leg points; legs, the stuck check, sidesteps and doors stay as they are.
//
//  [BotRoads info / route / tile  (GameMaster): what is loaded, a route drawn from you to a
//  target, the land tile under you.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using ModernUO.Serialization;
using Server.Commands;
using Server.Logging;
using Server.Mobiles;
using Server.PathAlgorithms;
using Server.Targeting;

namespace Server.Shardfolk;

/// <summary>One facet's road graph. Immutable once built or loaded, apart from its penalties.</summary>
public sealed class RoadGraph
{
    public const int SectorTiles = 64;

    // Node flags.
    public const byte WaypointNode = 1;

    public Map Map { get; }
    public int Width { get; }
    public int Height { get; }
    public int Grid { get; }

    // Nodes.
    public short[] X { get; }
    public short[] Y { get; }
    public sbyte[] Z { get; }
    public byte[] Flags { get; }

    // Edges in compressed rows: node i's edges are EdgeTo/EdgeCost/EdgeSteps[EdgeStart[i] .. EdgeStart[i + 1]).
    // Costs are in tenths of a step (road steps cheaper); steps are the path's real steps.
    public int[] EdgeStart { get; }
    public int[] EdgeTo { get; }
    public ushort[] EdgeCost { get; }
    public ushort[] EdgeSteps { get; }

    // Worked out at load.
    public int[] Piece { get; }
    /// <summary>Nodes in each piece.</summary>
    public int[] PieceSize { get; }
    public int PieceCount { get; }
    public int LargestPiece { get; }

    /// <summary>Waypoint nodes with no edge: walks to those waypoints get no route.</summary>
    public int UnlinkedWaypoints { get; }

    public DateTime BuiltAt { get; }
    public long FileBytes { get; internal set; }

    private readonly int _sectorsX;
    private readonly int _sectorsY;
    private readonly int[] _sectorStart;
    private readonly int[] _sectorNodes;

    // Shared edge penalties after bots gave up on them, keyed by the node pair (lower first).
    private readonly Dictionary<long, (int Factor, long Until)> _penalties = new();

    public int NodeCount => X.Length;
    public int EdgeCount => EdgeTo.Length;

    public RoadGraph(
        Map map, int width, int height, int grid, short[] x, short[] y, sbyte[] z, byte[] flags,
        int[] edgeStart, int[] edgeTo, ushort[] edgeCost, ushort[] edgeSteps, DateTime builtAt
    )
    {
        Map = map;
        Width = width;
        Height = height;
        Grid = grid;
        X = x;
        Y = y;
        Z = z;
        Flags = flags;
        EdgeStart = edgeStart;
        EdgeTo = edgeTo;
        EdgeCost = edgeCost;
        EdgeSteps = edgeSteps;
        BuiltAt = builtAt;

        // Pieces: nodes joined by edges. Edges are only made when both directions walk, so a
        // breadth-first pass over the forward edges finds them.
        var n = x.Length;
        Piece = new int[n];
        Array.Fill(Piece, -1);
        var queue = new int[n];
        var sizes = new List<int>();
        var largest = 0;

        for (var s = 0; s < n; s++)
        {
            if (Piece[s] >= 0)
            {
                continue;
            }

            var head = 0;
            var tail = 0;
            queue[tail++] = s;
            Piece[s] = sizes.Count;

            while (head < tail)
            {
                var a = queue[head++];

                for (var e = edgeStart[a]; e < edgeStart[a + 1]; e++)
                {
                    var b = edgeTo[e];

                    if (Piece[b] < 0)
                    {
                        Piece[b] = sizes.Count;
                        queue[tail++] = b;
                    }
                }
            }

            largest = Math.Max(largest, tail);
            sizes.Add(tail);
        }

        PieceSize = sizes.ToArray();
        PieceCount = sizes.Count;
        LargestPiece = largest;

        for (var i = 0; i < n; i++)
        {
            if ((flags[i] & WaypointNode) != 0 && edgeStart[i + 1] == edgeStart[i])
            {
                UnlinkedWaypoints++;
            }
        }

        // Sector index for nearest-node lookups.
        _sectorsX = (width + SectorTiles - 1) / SectorTiles;
        _sectorsY = (height + SectorTiles - 1) / SectorTiles;
        _sectorStart = new int[_sectorsX * _sectorsY + 1];

        for (var i = 0; i < n; i++)
        {
            _sectorStart[SectorOf(x[i], y[i]) + 1]++;
        }

        for (var i = 0; i < _sectorsX * _sectorsY; i++)
        {
            _sectorStart[i + 1] += _sectorStart[i];
        }

        _sectorNodes = new int[n];
        var fill = new int[_sectorsX * _sectorsY];

        for (var i = 0; i < n; i++)
        {
            var sec = SectorOf(x[i], y[i]);
            _sectorNodes[_sectorStart[sec] + fill[sec]++] = i;
        }
    }

    private int SectorOf(int x, int y) =>
        Math.Clamp(y / SectorTiles, 0, _sectorsY - 1) * _sectorsX + Math.Clamp(x / SectorTiles, 0, _sectorsX - 1);

    public Point3D Point(int node) => new(X[node], Y[node], Z[node]);

    /// <summary>Rough memory held by this graph's arrays (bytes).</summary>
    public long MemoryBytes =>
        NodeCount * (2L + 2 + 1 + 1 + 4 + 4 + 4) + 4L + EdgeCount * (4L + 2 + 2) + _sectorStart.Length * 4L;

    /// <summary>
    /// Up to <paramref name="max"/> nodes within <paramref name="range"/> tiles of p, nearest
    /// first; nodes in <paramref name="preferPiece"/> (when not -1) come before all others.
    /// </summary>
    public int Nearest(Point3D p, int range, int preferPiece, Span<int> result, int max)
    {
        Span<int> dists = stackalloc int[max];
        var count = 0;

        var sx0 = Math.Max(0, (p.X - range) / SectorTiles);
        var sx1 = Math.Min(_sectorsX - 1, (p.X + range) / SectorTiles);
        var sy0 = Math.Max(0, (p.Y - range) / SectorTiles);
        var sy1 = Math.Min(_sectorsY - 1, (p.Y + range) / SectorTiles);

        for (var sy = sy0; sy <= sy1; sy++)
        {
            for (var sx = sx0; sx <= sx1; sx++)
            {
                var sec = sy * _sectorsX + sx;

                for (var k = _sectorStart[sec]; k < _sectorStart[sec + 1]; k++)
                {
                    var i = _sectorNodes[k];
                    var d = Math.Max(Math.Abs(X[i] - p.X), Math.Abs(Y[i] - p.Y));

                    if (d > range)
                    {
                        continue;
                    }

                    // Sort key: other pieces rank after every node of the preferred one.
                    if (preferPiece >= 0 && Piece[i] != preferPiece)
                    {
                        d += 1 << 20;
                    }

                    if (count == max && d >= dists[count - 1])
                    {
                        continue;
                    }

                    var at = count < max ? count++ : count - 1;

                    while (at > 0 && dists[at - 1] > d)
                    {
                        dists[at] = dists[at - 1];
                        result[at] = result[at - 1];
                        at--;
                    }

                    dists[at] = d;
                    result[at] = i;
                }
            }
        }

        return count;
    }

    private static long PairKey(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

    /// <summary>A bot gave up on the edge a-b: it costs x4 for a while, doubling while it repeats.</summary>
    public int Penalize(int a, int b)
    {
        var key = PairKey(a, b);
        var now = Core.TickCount;
        var factor = 4;

        if (_penalties.TryGetValue(key, out var old) && now - old.Until < 0)
        {
            factor = Math.Min(1 << 12, old.Factor * 2);
        }

        _penalties[key] = (factor, now + Math.Max(1, BotConfig.RoadPenaltyMinutes) * 60000L);
        return factor;
    }

    public int ActivePenalties
    {
        get
        {
            var now = Core.TickCount;
            var count = 0;

            foreach (var p in _penalties.Values)
            {
                if (now - p.Until < 0)
                {
                    count++;
                }
            }

            return count;
        }
    }

    // ---- Route search ---------------------------------------------------------------
    // One set of buffers per graph, reused by every search (all on the world thread). A node's
    // entries are valid only when its stamp is the current search's.
    private int[] _stamp;
    private int[] _cost;
    private int[] _parent;
    private int[] _parentEdge;
    private bool[] _closed;
    private int _search;
    private readonly PriorityQueue<int, int> _open = new();

    /// <summary>
    /// A* from <paramref name="start"/> to <paramref name="end"/>: edge cost x penalty, and as
    /// heuristic the step distance (max of |dx|, |dy|) x roadCostFactor, which never
    /// overestimates since a road step is the cheapest a step gets. Stops after maxExpand
    /// expanded nodes. Returns the nodes from start to end, or null; <paramref name="steps"/> is
    /// the route's real steps (start node to end node).
    /// </summary>
    public int[] FindRoute(int start, int end, int maxExpand, out int expanded, out int cost, out int steps)
    {
        expanded = 0;
        cost = 0;
        steps = 0;

        if (start == end)
        {
            return new[] { start };
        }

        var n = NodeCount;

        if (_stamp == null)
        {
            _stamp = new int[n];
            _cost = new int[n];
            _parent = new int[n];
            _parentEdge = new int[n];
            _closed = new bool[n];
        }

        if (++_search == int.MaxValue)
        {
            Array.Clear(_stamp);
            _search = 1;
        }

        var factor10 = BotRoads.CostFactor * 10.0;
        var ex = X[end];
        var ey = Y[end];
        var penalties = _penalties.Count > 0;
        var now = Core.TickCount;

        _open.Clear();
        Touch(start, 0, -1, -1);
        _open.Enqueue(start, Heuristic(start));

        while (_open.TryDequeue(out var a, out _))
        {
            if (_closed[a])
            {
                continue;
            }

            _closed[a] = true;

            if (a == end)
            {
                cost = _cost[a];
                var length = 1;

                for (int p = _parent[a], q = a; p >= 0; q = p, p = _parent[p])
                {
                    length++;
                    steps += EdgeSteps[_parentEdge[q]];
                }

                var route = new int[length];

                for (int p = a, i = length - 1; p >= 0; p = _parent[p], i--)
                {
                    route[i] = p;
                }

                _open.Clear();
                return route;
            }

            if (++expanded > maxExpand)
            {
                break;
            }

            for (var e = EdgeStart[a]; e < EdgeStart[a + 1]; e++)
            {
                var b = EdgeTo[e];

                if (_stamp[b] == _search && _closed[b])
                {
                    continue;
                }

                var step = (int)EdgeCost[e];

                if (penalties && _penalties.TryGetValue(PairKey(a, b), out var pen) && now - pen.Until < 0)
                {
                    step *= pen.Factor;
                }

                var c = _cost[a] + step;

                if (_stamp[b] != _search || c < _cost[b])
                {
                    Touch(b, c, a, e);
                    _open.Enqueue(b, c + Heuristic(b));
                }
            }
        }

        _open.Clear();
        return null;

        int Heuristic(int i) => (int)(Math.Max(Math.Abs(X[i] - ex), Math.Abs(Y[i] - ey)) * factor10);
    }

    private void Touch(int i, int cost, int parent, int edge)
    {
        if (_stamp[i] != _search)
        {
            _stamp[i] = _search;
            _closed[i] = false;
        }

        _cost[i] = cost;
        _parent[i] = parent;
        _parentEdge[i] = edge;
    }
}

/// <summary>Where a route search ended up, for walkLog and [BotRoads route.</summary>
public enum RouteOutcome
{
    Found,
    NoGraph,
    NoStartNode,
    NoEndNode,
    DifferentPieces,
    NotFound
}

public readonly record struct RoutePlan(RouteOutcome Outcome, int[] Nodes, int Expanded, int Cost, int Steps, int StartNode, int EndNode);

public static class BotRoads
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotRoads));

    private const int FileMagic = 0x44524653; // "SFRD"
    private const int FileVersion = 2;

    // How far from a point to look for its start/end node, and how many nodes to try.
    private const int NodeSearchTiles = 24;
    private const int NodeCandidates = 3;

    private static readonly Dictionary<Map, RoadGraph> _graphs = new();

    // The roadSearchesPerTick budget: the tick it counts and searches used in it.
    private static long _budgetTick;
    private static int _budgetUsed;

    // Running totals for [BotRoads info.
    private static int _searches;
    private static long _searchExpanded;

    public static double CostFactor { get; } = Math.Clamp(BotConfig.RoadCostFactor, 0.05, 1.0);

    /// <summary>Land tile ids counted as road: the built-in list plus shardfolk.roadTileIds.</summary>
    public static bool[] RoadTiles => _roadTiles ??= BuildRoadTiles();

    private static bool[] _roadTiles;

    // Dirt roads (and their edges against grass), cobblestones, flagstone and stone paver.
    private static readonly (int From, int To)[] _defaultRoadTiles =
    {
        (0x071, 0x07C), (0x082, 0x083), (0x085, 0x0A7),
        (0x3E9, 0x3EC), (0x685, 0x688), (0x68D, 0x694), (0x69D, 0x6A0),
        (0x201, 0x204), (0x4EB, 0x4EE),
        (0x563, 0x563)
    };

    private static bool[] BuildRoadTiles()
    {
        var tiles = new bool[0x4000];

        foreach (var (from, to) in _defaultRoadTiles)
        {
            for (var i = from; i <= to; i++)
            {
                tiles[i] = true;
            }
        }

        foreach (var part in (BotConfig.RoadTileIds ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var dash = part.IndexOf('-');
            var ok = dash < 0
                ? TryParseId(part, out var a) && Mark(tiles, a, a)
                : TryParseId(part[..dash], out var lo) && TryParseId(part[(dash + 1)..], out var hi) && Mark(tiles, lo, hi);

            if (!ok)
            {
                logger.Warning("Shardfolk: roadTileIds entry '{Entry}' is not a land id or range (e.g. 0x547-0x556); ignored", part);
            }
        }

        return tiles;
    }

    private static bool Mark(bool[] tiles, int from, int to)
    {
        if (from < 0 || to >= tiles.Length || from > to)
        {
            return false;
        }

        for (var i = from; i <= to; i++)
        {
            tiles[i] = true;
        }

        return true;
    }

    private static bool TryParseId(string s, out int id)
    {
        s = s.Trim();

        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return int.TryParse(s.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out id);
        }

        return int.TryParse(s, out id);
    }

    public static bool IsRoad(int landId) => RoadTiles[landId & 0x3FFF];

    public static RoadGraph For(Map map) =>
        BotConfig.RoadGraph && map != null && _graphs.TryGetValue(map, out var g) ? g : null;

    internal static IEnumerable<RoadGraph> Loaded => _graphs.Values;

    internal static void Install(RoadGraph graph)
    {
        _graphs[graph.Map] = graph;
        ForgetPieces();
        BotSpots.ClearCache();
    }

    internal static void Uninstall(Map map)
    {
        _graphs.Remove(map);
        ForgetPieces();
    }

    /// <summary>
    /// False only if the nearest nodes of <paramref name="a"/> and <paramref name="b"/> lie in different
    /// pieces. With no graph, or no node near either point, nothing is known and it is true. Two lookups and
    /// no walk, so a node inside a shop or on a roof beside a, joined to nothing, makes this wrong: ask
    /// <see cref="Joined"/> for a bot's home.
    /// </summary>
    public static bool Connected(Map map, Point3D a, Point3D b)
    {
        var graph = For(map);

        if (graph == null)
        {
            return true;
        }

        Span<int> one = stackalloc int[1];

        if (graph.Nearest(a, NodeSearchTiles, -1, one, 1) == 0)
        {
            return true;
        }

        var piece = graph.Piece[one[0]];

        // Nodes of a's piece first: any one near b means a route exists.
        return graph.Nearest(b, NodeSearchTiles, piece, one, 1) == 0 || graph.Piece[one[0]] == piece;
    }

    // ---- Which places a home is joined to by road -----------------------------------------

    // Nodes looked at around a home: all within NodeSearchTiles at any roadGridTiles in use.
    private const int NodesAroundHome = 64;

    // A node this much higher or lower than a shop is on another floor or a roof, not where the shop stands.
    private const int SameFloorZ = 16;

    // The piece each home was found on, and whether the node beside a shop can walk to a piece it has no edge
    // to. Kept until a graph is replaced; homes and nodes are few.
    private static readonly Dictionary<(Map Map, Point3D Home), int> _homePieces = new();
    private static readonly Dictionary<(Map Map, int Node, int Piece), bool> _links = new();

    // After a restart every crafter asks at once: at most one home is walked from per this many ms.
    private const int HomeWalkEveryMs = 100;
    private static long _homeWalkAfter;
    private static bool _homeWalked;

    // Running totals for [BotRoads info.
    private static int _walkTests;
    private static double _walkMs;
    private static double _walkMsMost;

    private static void ForgetPieces()
    {
        _homePieces.Clear();
        _links.Clear();
        _homeWalked = false;
    }

    /// <summary>
    /// Can a bot living at <paramref name="home"/> get to <paramref name="p"/> by road? The one rule for the
    /// shops, forges and trees a bot uses. True where nothing is known: no graph, or no node near either.
    /// False if no node of home's piece (<see cref="PieceOf"/>) is near p, or if p stands on a piece of its
    /// own that no walk joins to it: an island close to the shore.
    /// </summary>
    public static bool Joined(Map map, Point3D home, Point3D p)
    {
        var graph = For(map);

        if (graph == null)
        {
            return true;
        }

        var piece = PieceOf(map, home);
        Span<int> one = stackalloc int[1];

        if (piece < 0 || graph.Nearest(p, NodeSearchTiles, -1, one, 1) == 0)
        {
            return true;
        }

        var nearest = one[0];

        if (graph.Piece[nearest] == piece)
        {
            return true;
        }

        graph.Nearest(p, NodeSearchTiles, piece, one, 1);

        if (graph.Piece[one[0]] != piece)
        {
            return false;
        }

        // A single node with no edge is a room, a roof or a yard, and says nothing about where p stands.
        return graph.EdgeStart[nearest + 1] == graph.EdgeStart[nearest] ||
               Math.Abs(graph.Z[nearest] - p.Z) > SameFloorZ || Linked(graph, nearest, piece);
    }

    /// <summary>
    /// The road piece a home is on: the largest one with a node within NodeSearchTiles that a bot can walk to
    /// from there, through doors it may open; the nearest node's if it can walk to none. -1: no graph, or no
    /// node near. Remembered. Only a home with nodes of more than one piece around it is walked from.
    /// </summary>
    internal static int PieceOf(Map map, Point3D home)
    {
        var graph = For(map);

        if (graph == null)
        {
            return -1;
        }

        if (_homePieces.TryGetValue((map, home), out var known))
        {
            return known;
        }

        Span<int> buffer = stackalloc int[NodesAroundHome];
        var near = buffer[..graph.Nearest(home, NodeSearchTiles, -1, buffer, NodesAroundHome)];
        var piece = near.Length == 0 ? -1 : graph.Piece[near[0]];

        if (PiecesDiffer(graph, near))
        {
            var from = Stopwatch.GetTimestamp();
            piece = LargestWalkable(graph, home, near);
            CountWalkTime(from);
            _homeWalked = true;
            _homeWalkAfter = Core.TickCount + HomeWalkEveryMs;
        }

        return _homePieces[(map, home)] = piece;
    }

    /// <summary>
    /// Whether <see cref="Joined"/> can answer for this home now. False if the home must be walked from first
    /// and another was a moment ago: ask again in a few seconds.
    /// </summary>
    internal static bool HomeReady(Map map, Point3D home)
    {
        var graph = For(map);

        if (graph == null || _homePieces.ContainsKey((map, home)))
        {
            return true;
        }

        if (_homeWalked && Core.TickCount - _homeWalkAfter < 0)
        {
            Span<int> near = stackalloc int[NodesAroundHome];

            if (PiecesDiffer(graph, near[..graph.Nearest(home, NodeSearchTiles, -1, near, NodesAroundHome)]))
            {
                return false;
            }
        }

        PieceOf(map, home);
        return true;
    }

    private static bool PiecesDiffer(RoadGraph graph, ReadOnlySpan<int> nodes)
    {
        for (var i = 1; i < nodes.Length; i++)
        {
            if (graph.Piece[nodes[i]] != graph.Piece[nodes[0]])
            {
                return true;
            }
        }

        return false;
    }

    // near: the nodes around home, nearest first.
    private static int LargestWalkable(RoadGraph graph, Point3D home, ReadOnlySpan<int> near)
    {
        var tried = new List<int>();

        while (true)
        {
            var piece = -1;

            foreach (var node in near)
            {
                var p = graph.Piece[node];

                if (!tried.Contains(p) && (piece < 0 || graph.PieceSize[p] > graph.PieceSize[piece]))
                {
                    piece = p;
                }
            }

            if (piece < 0)
            {
                return graph.Piece[near[0]];
            }

            if (WalksToAny(graph, home, near, piece))
            {
                return piece;
            }

            tried.Add(piece);
        }
    }

    // Can the node beside a shop be walked to from a piece it shares no edge with (the graph links no grid
    // nodes through closed doors)? Remembered per node.
    private static bool Linked(RoadGraph graph, int node, int piece)
    {
        if (_links.TryGetValue((graph.Map, node, piece), out var known))
        {
            return known;
        }

        var from = Stopwatch.GetTimestamp();
        var at = graph.Point(node);
        Span<int> buffer = stackalloc int[NodeCandidates];
        var linked = WalksToAny(graph, at, buffer[..graph.Nearest(at, NodeSearchTiles, piece, buffer, NodeCandidates)], piece);
        CountWalkTime(from);

        return _links[(graph.Map, node, piece)] = linked;
    }

    // Tries the first NodeCandidates nodes of the piece.
    private static bool WalksToAny(RoadGraph graph, Point3D from, ReadOnlySpan<int> nodes, int piece)
    {
        var walker = new PlayerMobile();
        var doorWalker = new PlayerMobile { Body = BotDoors.PlanningBody };

        try
        {
            var tries = 0;

            foreach (var node in nodes)
            {
                if (graph.Piece[node] != piece)
                {
                    continue;
                }

                var to = graph.Point(node);

                if (BotEconomy.Distance(from, to) <= 1 && Math.Abs(from.Z - to.Z) <= SameFloorZ ||
                    BotDoors.FindPath(walker, doorWalker, graph.Map, from, to) != null)
                {
                    return true;
                }

                if (++tries >= NodeCandidates)
                {
                    break;
                }
            }

            return false;
        }
        finally
        {
            walker.Delete();
            doorWalker.Delete();
        }
    }

    private static void CountWalkTime(long from)
    {
        var ms = Stopwatch.GetElapsedTime(from).TotalMilliseconds;
        _walkTests++;
        _walkMs += ms;
        _walkMsMost = Math.Max(_walkMsMost, ms);
    }

    public static string FilePath(Map map) => Path.Combine(ShardfolkPaths.DataDir, $"roads-{map.Name}.bin");

    /// <summary>Takes one of this tick's roadSearchesPerTick route searches, if any are left.</summary>
    public static bool TryTakeSearch()
    {
        var now = Core.TickCount;

        if (now != _budgetTick)
        {
            _budgetTick = now;
            _budgetUsed = 0;
        }

        if (_budgetUsed >= Math.Max(1, BotConfig.RoadSearchesPerTick))
        {
            return false;
        }

        _budgetUsed++;
        return true;
    }

    /// <summary>
    /// Plans a route for <paramref name="walker"/> from <paramref name="from"/> to
    /// <paramref name="goal"/>. Start node: the first of the nearest nodes the walker can walk
    /// to (the pathfinder, from <paramref name="from"/>); end node: the first from which the
    /// goal can be walked to. Nodes in the other end's piece are tried first; if none is
    /// reached, the nearest is used and the walk's own legs (and doors) do the rest. Up to
    /// 2 x NodeCandidates pathfinder runs and one graph search.
    /// </summary>
    public static RoutePlan Plan(Mobile walker, Map map, Point3D from, Point3D goal)
    {
        var graph = For(map);

        if (graph == null)
        {
            return new RoutePlan(RouteOutcome.NoGraph, null, 0, 0, 0, -1, -1);
        }

        Span<int> starts = stackalloc int[NodeCandidates];
        Span<int> ends = stackalloc int[NodeCandidates];

        // The goal's nearest node decides which piece the start should prefer, and back.
        Span<int> one = stackalloc int[1];
        var goalPiece = graph.Nearest(goal, NodeSearchTiles, -1, one, 1) > 0 ? graph.Piece[one[0]] : -1;

        var startCount = graph.Nearest(from, NodeSearchTiles, goalPiece, starts, NodeCandidates);

        if (startCount == 0)
        {
            return new RoutePlan(RouteOutcome.NoStartNode, null, 0, 0, 0, -1, -1);
        }

        var start = PickReachable(walker, map, graph, starts[..startCount], from, true);
        var endCount = graph.Nearest(goal, NodeSearchTiles, graph.Piece[start], ends, NodeCandidates);

        if (endCount == 0)
        {
            return new RoutePlan(RouteOutcome.NoEndNode, null, 0, 0, 0, start, -1);
        }

        var end = PickReachable(walker, map, graph, ends[..endCount], goal, false);

        if (graph.Piece[start] != graph.Piece[end])
        {
            return new RoutePlan(RouteOutcome.DifferentPieces, null, 0, 0, 0, start, end);
        }

        var route = graph.FindRoute(start, end, Math.Max(1, BotConfig.RoadMaxExpand), out var expanded, out var cost, out var steps);
        _searches++;
        _searchExpanded += expanded;

        return route == null
            ? new RoutePlan(RouteOutcome.NotFound, null, expanded, 0, 0, start, end)
            : new RoutePlan(RouteOutcome.Found, route, expanded, cost, steps, start, end);
    }

    /// <summary>
    /// The first candidate (in the given order) the pathfinder can walk between with
    /// <paramref name="p"/>: p to the node for a start, the node to p for an end. If none, the
    /// first candidate.
    /// </summary>
    private static int PickReachable(Mobile walker, Map map, RoadGraph graph, ReadOnlySpan<int> nodes, Point3D p, bool fromP)
    {
        var alg = BitmapAStarAlgorithm.Instance;

        for (var i = 0; i < nodes.Length; i++)
        {
            var node = graph.Point(nodes[i]);
            var a = fromP ? p : node;
            var b = fromP ? node : p;

            if (BotEconomy.Distance(a, b) <= 1 || alg.CheckCondition(walker, map, a, b) && alg.Find(walker, map, a, b)?.Length > 0)
            {
                return nodes[i];
            }
        }

        return nodes[0];
    }

    // ---- File -----------------------------------------------------------------------

    internal static long Save(RoadGraph g, double costFactor)
    {
        var path = FilePath(g.Map);
        var tmp = path + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        using (var w = new BinaryWriter(fs))
        {
            w.Write(FileMagic);
            w.Write(FileVersion);
            w.Write(g.Width);
            w.Write(g.Height);
            w.Write(g.Grid);
            w.Write(costFactor);
            w.Write(g.BuiltAt.ToBinary());
            w.Write(g.NodeCount);
            w.Write(g.EdgeCount);

            for (var i = 0; i < g.NodeCount; i++)
            {
                w.Write(g.X[i]);
                w.Write(g.Y[i]);
                w.Write(g.Z[i]);
                w.Write(g.Flags[i]);
            }

            for (var i = 0; i <= g.NodeCount; i++)
            {
                w.Write(g.EdgeStart[i]);
            }

            for (var i = 0; i < g.EdgeCount; i++)
            {
                w.Write(g.EdgeTo[i]);
                w.Write(g.EdgeCost[i]);
                w.Write(g.EdgeSteps[i]);
            }
        }

        File.Move(tmp, path, true);
        return new FileInfo(path).Length;
    }

    private static RoadGraph Load(Map map, out string problem)
    {
        problem = null;
        var path = FilePath(map);

        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var bytes = new FileInfo(path).Length;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read);
            using var r = new BinaryReader(fs);

            if (r.ReadInt32() != FileMagic)
            {
                problem = "not a road graph file";
                return null;
            }

            var version = r.ReadInt32();

            if (version != FileVersion)
            {
                problem = $"file version {version}, this Shardfolk reads {FileVersion}";
                return null;
            }

            var width = r.ReadInt32();
            var height = r.ReadInt32();
            var grid = r.ReadInt32();
            var factor = r.ReadDouble();
            var builtAt = DateTime.FromBinary(r.ReadInt64());

            if (width != map.Width || height != map.Height)
            {
                problem = $"built for a {width}x{height} map, {map.Name} is {map.Width}x{map.Height}";
                return null;
            }

            if (grid != BotConfig.RoadGridTiles)
            {
                problem = $"built with roadGridTiles {grid}, the setting is {BotConfig.RoadGridTiles}";
                return null;
            }

            if (Math.Abs(factor - CostFactor) > 0.0001)
            {
                logger.Warning(
                    "Shardfolk: {File} was built with roadCostFactor {Built}, the setting is {Now}; routes use the old costs until [BotRoads build is run again",
                    path, factor, CostFactor
                );
            }

            var n = r.ReadInt32();
            var m = r.ReadInt32();

            if (n < 0 || m < 0 || n > 1 << 22 || m > 1 << 25)
            {
                problem = "bad node or edge count";
                return null;
            }

            var x = new short[n];
            var y = new short[n];
            var z = new sbyte[n];
            var flags = new byte[n];

            for (var i = 0; i < n; i++)
            {
                x[i] = r.ReadInt16();
                y[i] = r.ReadInt16();
                z[i] = r.ReadSByte();
                flags[i] = r.ReadByte();
            }

            var start = new int[n + 1];

            for (var i = 0; i <= n; i++)
            {
                start[i] = r.ReadInt32();
            }

            var to = new int[m];
            var cost = new ushort[m];
            var steps = new ushort[m];

            for (var i = 0; i < m; i++)
            {
                to[i] = r.ReadInt32();
                cost[i] = r.ReadUInt16();
                steps[i] = r.ReadUInt16();

                if ((uint)to[i] >= (uint)n)
                {
                    problem = "edge to a node that does not exist";
                    return null;
                }
            }

            if (start[0] != 0 || start[n] != m)
            {
                problem = "edge index does not match the edge count";
                return null;
            }

            return new RoadGraph(map, width, height, grid, x, y, z, flags, start, to, cost, steps, builtAt) { FileBytes = bytes };
        }
        catch (Exception ex)
        {
            problem = $"{ex.GetType().Name}: {ex.Message}";
            return null;
        }
    }

    // ---- Start-up and commands ------------------------------------------------------

    public static void Configure()
    {
        CommandSystem.Register("BotRoads", AccessLevel.GameMaster, BotRoads_OnCommand);
    }

    public static void Initialize()
    {
        if (!BotConfig.Enabled || !BotConfig.RoadGraph)
        {
            return;
        }

        var missing = new List<string>();

        foreach (var name in BotConfig.Facets)
        {
            if (!Map.TryParse(name, null, out var map) || map == null || map == Map.Internal)
            {
                continue;
            }

            var graph = Load(map, out var problem);

            if (graph != null)
            {
                _graphs[map] = graph;
                logger.Information(
                    "Shardfolk: road graph for {Map} loaded: {Nodes} nodes, {Edges} edges, {Pieces} pieces",
                    map.Name, graph.NodeCount, graph.EdgeCount, graph.PieceCount
                );
            }
            else if (problem != null)
            {
                logger.Warning("Shardfolk: road graph {File} not loaded ({Problem}); run [BotRoads build {Map}", FilePath(map), problem, map.Name);
            }
            else
            {
                missing.Add(map.Name);
            }
        }

        if (missing.Count > 0)
        {
            logger.Information(
                "Shardfolk: no road graph for {Maps}; bots there walk without one. [BotRoads build makes one",
                string.Join(", ", missing)
            );
        }
    }

    [Usage("BotRoads build [facet] | info | route | tile")]
    [Description("Road graph for bot walks: build (Administrator) it, show what is loaded, draw a route from you to a target, or show the land tile under you.")]
    private static void BotRoads_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;
        var sub = e.Length > 0 ? e.GetString(0).ToLowerInvariant() : "";

        switch (sub)
        {
            case "build":
                {
                    if (from.AccessLevel < AccessLevel.Administrator)
                    {
                        BotReply.Send(from, "[BotRoads build needs Administrator access.");
                        return;
                    }

                    var maps = new List<Map>();
                    List<string> skipped = null;

                    if (e.Length > 1)
                    {
                        if (!Map.TryParse(e.GetString(1), null, out var map) || map == null || map == Map.Internal)
                        {
                            BotReply.Send(from, $"Unknown facet '{e.GetString(1)}'.");
                            return;
                        }

                        maps.Add(map);
                    }
                    else
                    {
                        foreach (var name in BotConfig.Facets)
                        {
                            if (Map.TryParse(name, null, out var map) && map != null && map != Map.Internal)
                            {
                                maps.Add(map);
                            }
                            else
                            {
                                (skipped ??= new List<string>()).Add(name);
                            }
                        }
                    }

                    BotRoadsBuild.Start(from, maps, skipped);
                    break;
                }
            case "info":
                {
                    Info(from);
                    break;
                }
            case "route":
                {
                    BotReply.Send(from, "Target the spot to route to.");
                    from.Target = new RouteTarget();
                    break;
                }
            case "tile":
                {
                    Tile(from);
                    break;
                }
            default:
                {
                    BotReply.Send(from, "Usage: [BotRoads build [facet] | info | route | tile");
                    break;
                }
        }
    }

    private static void Info(Mobile from)
    {
        BotReply.Send(from, $"Road graph: {(BotConfig.RoadGraph ? "on" : "off (roadGraph false)")}, grid {BotConfig.RoadGridTiles}, road cost x{CostFactor:0.##}.");

        var any = false;

        foreach (var g in _graphs.Values)
        {
            any = true;
            var share = g.NodeCount == 0 ? 0 : 100.0 * g.LargestPiece / g.NodeCount;
            BotReply.Send(from, $"{g.Map.Name}: {g.NodeCount} nodes, {g.EdgeCount} edges, {g.PieceCount} pieces (largest {g.LargestPiece}, {share:0.#}%), {g.UnlinkedWaypoints} unlinked waypoints.");
            BotReply.Send(
                from,
                $"  {g.FileBytes / 1024} KB file, ~{g.MemoryBytes / 1024} KB memory, built {g.BuiltAt:yyyy-MM-dd HH:mm} UTC, {g.ActivePenalties} penalised edges."
            );
        }

        if (!any)
        {
            BotReply.Send(from, "No road graph loaded. [BotRoads build makes one.");
        }

        var avg = _searches == 0 ? 0 : _searchExpanded / _searches;
        BotReply.Send(from, $"Route searches since start-up: {_searches}, {avg} nodes expanded on average.");
        BotReply.Send(from, $"Walks tested from homes and shops beside loose pieces: {_walkTests}, {_walkMs:0.0} ms in all, the longest {_walkMsMost:0.0} ms.");

        if (BotRoadsBuild.Status is { } status)
        {
            BotReply.Send(from, status);
        }
    }

    private static void Tile(Mobile from)
    {
        var map = from.Map;

        if (map == null || map == Map.Internal)
        {
            return;
        }

        var land = map.Tiles.GetLandTile(from.X, from.Y);
        var id = land.ID & 0x3FFF;
        var name = TileData.LandTable[id].Name;
        BotReply.Send(from, $"Land 0x{id:X4} '{name}', z {land.Z}: {(IsRoad(id) ? "road" : "not road")}.");

        if (For(map) is { } g)
        {
            Span<int> near = stackalloc int[1];

            if (g.Nearest(from.Location, 64, -1, near, 1) > 0)
            {
                var i = near[0];
                BotReply.Send(
                    from,
                    $"Nearest node #{i} at {g.Point(i)}, {g.EdgeStart[i + 1] - g.EdgeStart[i]} edges, piece {g.Piece[i]}."
                );
            }
        }
    }

    private class RouteTarget : Target
    {
        public RouteTarget() : base(-1, true, TargetFlags.None)
        {
        }

        protected override void OnTarget(Mobile from, object targeted)
        {
            if (targeted is not IPoint3D p)
            {
                return;
            }

            var map = from.Map;
            var goal = new Point3D(p);

            if (For(map) == null)
            {
                BotReply.Send(from, "No road graph is loaded for this facet.");
                return;
            }

            // A stand-in player so reachability follows player movement rules, not a GM's.
            var walker = new PlayerMobile();
            RoutePlan plan;
            var watch = System.Diagnostics.Stopwatch.StartNew();

            try
            {
                plan = Plan(walker, map, from.Location, goal);
            }
            finally
            {
                walker.Delete();
            }

            watch.Stop();
            var g = For(map);

            if (plan.Outcome != RouteOutcome.Found)
            {
                BotReply.Send(from, $"No route: {plan.Outcome} (start node {plan.StartNode}, end node {plan.EndNode}), {plan.Expanded} expanded, {watch.Elapsed.TotalMilliseconds:0.0} ms.");
                return;
            }

            for (var i = 0; i < plan.Nodes.Length; i++)
            {
                var node = plan.Nodes[i];
                var hue = i == 0 ? 0x44 : i == plan.Nodes.Length - 1 ? 0x26 : (g.Flags[node] & RoadGraph.WaypointNode) != 0 ? 0x35 : 0x59;
                new RoadMarker(hue).MoveToWorld(g.Point(node), map);
            }

            BotReply.Send(
                from,
                $"Route: {plan.Nodes.Length} nodes, {plan.Steps} steps (cost {plan.Cost / 10.0:0.0}), {plan.Expanded} expanded, {watch.Elapsed.TotalMilliseconds:0.0} ms."
            );
            BotReply.Send(from, $"Start node {g.Point(plan.StartNode)}, end node {g.Point(plan.EndNode)}. Markers go in 60 s.");
        }
    }
}

/// <summary>
/// A [BotRoads route marker. Deletes itself after 60 s, and on world load. The only Shardfolk
/// type that can reach a world save, so every live one is tracked for [BotUninstall.
/// </summary>
[SerializationGenerator(0)]
public partial class RoadMarker : Item
{
    private static readonly HashSet<RoadMarker> _live = new();

    /// <summary>Markers that exist now.</summary>
    public static int Count => _live.Count;

    /// <summary>Deletes every marker; returns how many.</summary>
    public static int DeleteAll()
    {
        var markers = new RoadMarker[_live.Count];
        _live.CopyTo(markers);

        foreach (var marker in markers)
        {
            marker.Delete();
        }

        return markers.Length;
    }

    [Constructible]
    public RoadMarker(int hue) : base(0x1F14)
    {
        Movable = false;
        Hue = hue;
        Name = "road graph node";
        _live.Add(this);
        Timer.StartTimer(TimeSpan.FromSeconds(60), Delete);
    }

    [AfterDeserialization]
    private void AfterDeserialization()
    {
        _live.Add(this);
        Timer.DelayCall(Delete);
    }

    public override void OnAfterDelete()
    {
        base.OnAfterDelete();
        _live.Remove(this);
    }
}
