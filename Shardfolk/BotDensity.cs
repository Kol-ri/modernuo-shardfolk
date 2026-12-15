// =====================================================================================
//  Shardfolk / BotDensity.cs
//
//  Crowds for [BotStats: the busiest small areas (AreaTiles x AreaTiles) per facet, with
//  the bot count, the nearest waypoint and what the bots there are doing. "Stacked" counts
//  only tiles two bots share; a packed block of neighbouring tiles shows up here instead.
//
//  Worked out only when the report is asked for: one pass over the brains into a grid of
//  CellTiles cells, an AreaTiles window slid over the cells in CellTiles steps (so a crowd
//  on a cell edge is still one area), and a second pass over the bots of the chosen areas.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Text;

namespace Server.Shardfolk;

public static class BotDensity
{
    /// <summary>The side of a reported area, in tiles.</summary>
    public const int AreaTiles = 8;

    private const int CellTiles = AreaTiles / 2;

    /// <summary>A busy area: its north-west tile, side <see cref="AreaTiles"/>, and the bots in it.</summary>
    public readonly record struct Area(int X, int Y, int Bots)
    {
        public bool Contains(int x, int y) => x >= X && x < X + AreaTiles && y >= Y && y < Y + AreaTiles;

        public bool Overlaps(Area other) =>
            other.X < X + AreaTiles && X < other.X + AreaTiles && other.Y < Y + AreaTiles && Y < other.Y + AreaTiles;
    }

    /// <summary>
    /// The <paramref name="count"/> busiest areas holding <paramref name="minBots"/> or more of
    /// <paramref name="points"/>, busiest first, none overlapping another.
    /// </summary>
    public static List<Area> Busiest(IReadOnlyList<Point2D> points, int count, int minBots = 2)
    {
        var cells = new Dictionary<(int X, int Y), int>();

        foreach (var p in points)
        {
            var key = (p.X / CellTiles, p.Y / CellTiles);
            cells.TryGetValue(key, out var n);
            cells[key] = n + 1;
        }

        // Each window is 2x2 cells; every occupied cell is in the four windows that start at it
        // or one cell west/north of it.
        var windows = new Dictionary<(int X, int Y), int>();

        foreach (var ((cx, cy), _) in cells)
        {
            for (var dx = -1; dx <= 0; dx++)
            {
                for (var dy = -1; dy <= 0; dy++)
                {
                    var wx = cx + dx;
                    var wy = cy + dy;

                    if (windows.ContainsKey((wx, wy)))
                    {
                        continue;
                    }

                    var n = 0;

                    for (var ix = 0; ix < 2; ix++)
                    {
                        for (var iy = 0; iy < 2; iy++)
                        {
                            if (cells.TryGetValue((wx + ix, wy + iy), out var c))
                            {
                                n += c;
                            }
                        }
                    }

                    windows[(wx, wy)] = n;
                }
            }
        }

        var ranked = new List<Area>(windows.Count);

        foreach (var ((wx, wy), n) in windows)
        {
            if (n >= minBots)
            {
                ranked.Add(new Area(wx * CellTiles, wy * CellTiles, n));
            }
        }

        ranked.Sort((a, b) => b.Bots != a.Bots ? b.Bots.CompareTo(a.Bots) : a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));

        var chosen = new List<Area>(count);

        foreach (var area in ranked)
        {
            if (chosen.Count >= count)
            {
                break;
            }

            var free = true;

            foreach (var c in chosen)
            {
                if (c.Overlaps(area))
                {
                    free = false;
                    break;
                }
            }

            if (free)
            {
                chosen.Add(area);
            }
        }

        return chosen;
    }

    /// <summary>"a 9, b 3, c 1": the labels by count, most first, at most <paramref name="max"/> then "other N".</summary>
    public static string Tally(IEnumerable<string> labels, int max = 4)
    {
        var counts = new Dictionary<string, int>();

        foreach (var label in labels)
        {
            counts.TryGetValue(label, out var n);
            counts[label] = n + 1;
        }

        var list = new List<KeyValuePair<string, int>>(counts);
        list.Sort((a, b) => b.Value != a.Value ? b.Value.CompareTo(a.Value) : string.CompareOrdinal(a.Key, b.Key));

        using var sb = ValueStringBuilder.Create();
        var other = 0;

        for (var i = 0; i < list.Count; i++)
        {
            if (i >= max)
            {
                other += list[i].Value;
                continue;
            }

            if (i > 0)
            {
                sb.Append(", ");
            }

            sb.Append($"{list[i].Key} {list[i].Value}");
        }

        if (other > 0)
        {
            sb.Append($", other {other}");
        }

        return sb.ToString();
    }

    /// <summary>The [BotStats crowd lines: the <paramref name="count"/> busiest areas on each facet with bots.</summary>
    internal static void AddReportLines(List<string> lines, int count = 5)
    {
        var byMap = new Dictionary<Map, List<(Point2D At, BotBrain Brain)>>();

        foreach (var brain in BotManager.AllBrains)
        {
            if (brain.Body is not { Deleted: false } bot || bot.Map == null || bot.Map == Map.Internal)
            {
                continue;
            }

            if (!byMap.TryGetValue(bot.Map, out var list))
            {
                byMap[bot.Map] = list = new List<(Point2D, BotBrain)>();
            }

            list.Add((new Point2D(bot.X, bot.Y), brain));
        }

        if (byMap.Count == 0)
        {
            lines.Add($"Crowds ({AreaTiles}x{AreaTiles} tiles): no bots in the world");
            return;
        }

        foreach (var (map, bots) in byMap)
        {
            var points = new List<Point2D>(bots.Count);

            foreach (var (at, _) in bots)
            {
                points.Add(at);
            }

            var areas = Busiest(points, count);

            if (areas.Count == 0)
            {
                lines.Add($"Crowds on {map.Name} ({AreaTiles}x{AreaTiles} tiles): no two bots near each other");
                continue;
            }

            lines.Add($"Crowds on {map.Name} ({AreaTiles}x{AreaTiles} tiles, {bots.Count} bots on the facet):");

            foreach (var area in areas)
            {
                var doing = new List<string>(area.Bots);
                var spots = new List<string>(area.Bots);

                foreach (var (at, brain) in bots)
                {
                    if (!area.Contains(at.X, at.Y))
                    {
                        continue;
                    }

                    doing.Add(Label(brain));
                    spots.Add(
                        BotSpots.TryGetHeld(brain.Profile.Serial, out var held) ? held.Kind.ToString() : "no spot"
                    );
                }

                lines.Add(
                    $"  {area.Bots} bots at {area.X + AreaTiles / 2},{area.Y + AreaTiles / 2} near {NearestWaypoint(map, area)}: {Tally(doing)}; spots: {Tally(spots)}"
                );
            }
        }
    }

    // The activity text, or the brain state when it says nothing more ("standing around" while paused).
    private static string Label(BotBrain brain)
    {
        return brain.CurrentActivity switch
        {
            BotActivity.Dead         => "dead",
            BotActivity.Paused       => "paused",
            BotActivity.Offline      => "offline",
            BotActivity.AddonControl => "add-on control",
            _                        => brain.Activity
        };
    }

    private static string NearestWaypoint(Map map, Area area)
    {
        var cx = area.X + AreaTiles / 2;
        var cy = area.Y + AreaTiles / 2;
        Waypoint best = null;
        var bestDist = int.MaxValue;

        foreach (var wp in BotWaypoints.All)
        {
            if (!wp.AppliesTo(map))
            {
                continue;
            }

            var d = Math.Max(Math.Abs(wp.X - cx), Math.Abs(wp.Y - cy));

            if (d < bestDist)
            {
                bestDist = d;
                best = wp;
            }
        }

        return best == null ? "no waypoint" : $"{best.Kind} '{best.Label}' ({bestDist} tiles)";
    }
}
