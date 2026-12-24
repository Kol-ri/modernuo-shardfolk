// =====================================================================================
//  BotWhere.cs
// -------------------------------------------------------------------------------------
//  Where-answers (shardfolk.whereAnswers): "where is Minoc bank?" or "how do I get to
//  Despise" naming a place the bot knows on the speaker's facet (a waypoint label, a town or
//  another named region) gets an instant canned line with the direction and a rough
//  distance from the speaker, no LLM call: "Minoc bank? North-east, a fair walk, about 300
//  paces." A waypoint marked dangerous (BotDanger) adds a warning. Anything else falls
//  through to the normal reply.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Regions;

namespace Server.Shardfolk;

public static class BotWhere
{
    private static readonly string[] AskPhrases =
    {
        "where", "how do i get to", "how do i find", "how to get to", "way to", "directions to"
    };

    private readonly record struct Place(string Name, Point3D Location, bool IsWaypoint, bool InDungeon = false);

    private static readonly Dictionary<Map, List<Place>> _places = new();
    private static int _waypointsSeen = -1;
    private static long _builtAt;
    private const long RebuildMs = 5 * 60 * 1000L;

    /// <summary>True if the line asks for a way: "where", "how do I get to", ... as whole words.</summary>
    public static bool IsWhereQuestion(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (var phrase in AskPhrases)
        {
            if (BotChat.ContainsWord(text, phrase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The longest of <paramref name="names"/> in <paramref name="text"/> as whole words, or -1.</summary>
    public static int FindName(string text, IReadOnlyList<string> names)
    {
        var best = -1;

        for (var i = 0; i < names.Count; i++)
        {
            var n = names[i];

            if (n.Length >= 3 && (best < 0 || n.Length > names[best].Length) && BotChat.ContainsWord(text, n))
            {
                best = i;
            }
        }

        return best;
    }

    /// <summary>The compass direction from <paramref name="from"/> to <paramref name="to"/> (UO: north is -Y).</summary>
    public static string Direction(Point3D from, Point3D to)
    {
        var dx = to.X - from.X;
        var dy = to.Y - from.Y;

        if (dx == 0 && dy == 0)
        {
            return "right here";
        }

        var degrees = Math.Atan2(dx, -dy) * 180 / Math.PI;
        var sector = (int)Math.Round(((degrees % 360) + 360) % 360 / 45.0) % 8;

        return sector switch
        {
            0 => "north",
            1 => "north-east",
            2 => "east",
            3 => "south-east",
            4 => "south",
            5 => "south-west",
            6 => "west",
            _ => "north-west"
        };
    }

    public static string DistanceWords(int tiles) => tiles switch
    {
        <= 15  => "close by",
        <= 60  => "a short walk",
        <= 400 => "a fair walk",
        <= 900 => "a long walk",
        _      => "a very long way, better by moongate or recall"
    };

    /// <summary>Tiles as rough paces: to 10 below 100, to 50 above.</summary>
    public static int Paces(int tiles) =>
        tiles < 100 ? Math.Max(10, (tiles + 5) / 10 * 10) : (tiles + 25) / 50 * 50;

    /// <summary>The canned answer: "Minoc bank? North-east, a fair walk, about 300 paces."</summary>
    public static string Answer(string place, Point3D from, Point3D to, bool dangerous)
    {
        var tiles = BotEconomy.Distance(from, to);
        var warning = dangerous ? " Careful, folk have died there lately." : "";

        if (tiles <= 15)
        {
            return $"{place}? Right around here, {Direction(from, to)}.{warning}";
        }

        var dir = Direction(from, to);
        return $"{place}? {char.ToUpperInvariant(dir[0])}{dir[1..]}, {DistanceWords(tiles)}, about {Paces(tiles)} paces.{warning}";
    }

    /// <summary>
    /// The where-answer to <paramref name="text"/> from <paramref name="speaker"/>, if it is a
    /// where-question naming a place known on the speaker's facet. Game thread.
    /// </summary>
    public static bool TryAnswer(Mobile speaker, string text, out string line)
    {
        line = null;
        var map = speaker?.Map;

        if (!BotConfig.WhereAnswers || map == null || map == Map.Internal || !IsWhereQuestion(text))
        {
            return false;
        }

        var places = PlacesOn(map);
        var names = new string[places.Count];

        for (var i = 0; i < names.Length; i++)
        {
            names[i] = places[i].Name;
        }

        var found = FindName(text, names);

        if (found < 0)
        {
            return false;
        }

        var place = places[found];
        line = Answer(place.Name, speaker.Location, place.Location, place.IsWaypoint && BotDanger.IsMarked(map, place.Location) || BotNews.MurderNear(map, place.Location, 40));
        return true;
    }

    /// <summary>
    /// The longest-named place on this facet that <paramref name="text"/> names. <paramref name="inDungeon"/>: it is a
    /// dungeon's region, so its location is inside. Game loop.
    /// </summary>
    internal static bool TryFindPlace(Map map, string text, out string name, out Point3D at, out bool inDungeon)
    {
        Place? best = null;

        foreach (var place in PlacesOn(map))
        {
            if (place.Name.Length >= 3 && (best is not { } b || place.Name.Length > b.Name.Length) && BotChat.ContainsWord(text, place.Name))
            {
                best = place;
            }
        }

        name = best?.Name;
        at = best?.Location ?? Point3D.Zero;
        inDungeon = best?.InDungeon == true;
        return best != null;
    }

    /// <summary>Every named place on this facet a player can see from the road: waypoints and towns, not the insides of dungeons.</summary>
    internal static IEnumerable<(string Name, Point3D At)> Landmarks(Map map)
    {
        foreach (var place in PlacesOn(map))
        {
            if (!place.InDungeon)
            {
                yield return (place.Name, place.Location);
            }
        }
    }

    // Waypoint labels and named regions on a facet, cached; rebuilt when the waypoint count
    // changes or after five minutes.
    private static List<Place> PlacesOn(Map map)
    {
        var count = BotWaypoints.All.Count;

        if (count != _waypointsSeen || Core.TickCount - _builtAt > RebuildMs)
        {
            _places.Clear();
            _waypointsSeen = count;
            _builtAt = Core.TickCount;
        }

        if (_places.TryGetValue(map, out var list))
        {
            return list;
        }

        list = new List<Place>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var w in BotWaypoints.All)
        {
            if (!string.IsNullOrWhiteSpace(w.Label) && w.AppliesTo(map) && seen.Add(w.Label.Trim()))
            {
                list.Add(new Place(w.Label.Trim(), w.Location, true));
            }
        }

        foreach (var region in Region.Regions)
        {
            if (region.Map != map || string.IsNullOrWhiteSpace(region.Name) || region is not (TownRegion or DungeonRegion))
            {
                continue;
            }

            var name = region.Name.Trim();

            if (name.StartsWith("the ", StringComparison.OrdinalIgnoreCase))
            {
                name = name[4..];
            }

            var at = region.GoLocation != Point3D.Zero ? region.GoLocation : Center(region);

            if (seen.Add(name))
            {
                list.Add(new Place(name, at, false, region is DungeonRegion));
            }
        }

        _places[map] = list;
        return list;
    }

    private static Point3D Center(Region region)
    {
        if (region.Area.Length == 0)
        {
            return Point3D.Zero;
        }

        var a = region.Area[0];
        return new Point3D(a.Start.X + a.Width / 2, a.Start.Y + a.Height / 2, a.Start.Z);
    }
}
