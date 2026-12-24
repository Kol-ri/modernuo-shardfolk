// =====================================================================================
//  Shardfolk.Market / ShopPlotSearch.cs
//
//  Looks for a plot for a shop house near a bot's home, by ModernUO's own placement rules:
//  square rings of spots every 4 tiles, nearest ring first. A whole search is up to 3,712 spots
//  and can take tens of milliseconds, so it stops after a given number and goes on from there
//  the next time it is asked.
// =====================================================================================

using System;
using Server.Mobiles;
using Server.Multis;
using Server.Multis.Deeds;

namespace Server.Shardfolk;

/// <param name="map">The facet to look on.</param>
/// <param name="home">Where the rings start.</param>
/// <param name="house">The size of house to fit; null = a small one.</param>
internal sealed class ShopPlotSearch(Map map, Point3D home, ShopHouse house = null)
{
    /// <summary>How far from home a plot may be, in tiles.</summary>
    public const int Range = 120;

    private const int FirstRing = 8;
    private const int Step = 4;

    // No house wall this close to a waypoint: it would stand on a place bots work at or meet.
    private const int WaypointGap = 3;

    private readonly ShopHouse _house = house ?? ShopHouse.Small;
    private int _ring = FirstRing;
    private int _index;

    /// <summary>Every spot has been tried.</summary>
    public bool Done => _ring > Range;

    /// <summary>
    /// The next plot that will do, trying at most <paramref name="checks"/> spots. False: none among those
    /// (or <see cref="Done"/>). <paramref name="site"/> is the tile a player would target with the deed.
    /// </summary>
    public bool Next(PlayerMobile bot, int checks, out Point3D site)
    {
        // The home must be walked from first and another was a moment ago: no spot is tried yet.
        if (!BotRoads.HomeReady(map, home))
        {
            site = default;
            return false;
        }

        var deed = _house.NewDeed(bot.Serial.Value);

        try
        {
            var gap = Reach(deed) + WaypointGap;

            while (checks-- > 0 && !Done)
            {
                var (dx, dy) = Offset(_ring, _index);

                if (++_index >= Count(_ring))
                {
                    _index = 0;
                    _ring += Step;
                }

                var x = home.X + dx;
                var y = home.Y + dy;

                if (x < 0 || y < 0 || x >= map.Width || y >= map.Height)
                {
                    continue;
                }

                site = new Point3D(x, y, map.GetAverageZ(x, y));

                if (Allowed(bot, deed, site) && !BotWaypoints.AnyNear(map, site, gap) && BotRoads.Joined(map, home, site))
                {
                    return true;
                }
            }
        }
        finally
        {
            deed.Delete();
        }

        site = default;
        return false;
    }

    private static bool Allowed(PlayerMobile bot, HouseDeed deed, Point3D site)
    {
        var center = new Point3D(site.X - deed.Offset.X, site.Y - deed.Offset.Y, site.Z - deed.Offset.Z);
        return HousePlacement.Check(bot, deed.MultiID, center, out _, deed.HouseDirection) == HousePlacementResult.Valid;
    }

    /// <summary>How far the house reaches from the tile the deed is used on, in tiles (7 for a 7x7 house: that tile is its doorstep).</summary>
    internal static int Reach(HouseDeed deed)
    {
        var reach = 0;

        foreach (var r in deed.Area)
        {
            reach = Math.Max(reach, Math.Max(Math.Abs(r.X - deed.Offset.X), Math.Abs(r.X + r.Width - 1 - deed.Offset.X)));
            reach = Math.Max(reach, Math.Max(Math.Abs(r.Y - deed.Offset.Y), Math.Abs(r.Y + r.Height - 1 - deed.Offset.Y)));
        }

        return reach;
    }

    /// <summary>Spots on the square ring <paramref name="ring"/> tiles out.</summary>
    internal static int Count(int ring) => 8 * ring / Step;

    /// <summary>Spot <paramref name="index"/> of a ring, going round its four sides.</summary>
    internal static (int X, int Y) Offset(int ring, int index)
    {
        var (side, along) = Math.DivRem(index, 2 * ring / Step);
        var d = along * Step - ring;

        return side switch
        {
            0 => (d, -ring),
            1 => (ring, d),
            2 => (-d, ring),
            _ => (-ring, -d)
        };
    }
}
