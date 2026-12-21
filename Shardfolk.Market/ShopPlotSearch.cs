// =====================================================================================
//  Shardfolk.Market / ShopPlotSearch.cs
//
//  Looks for a plot for a small house near a bot's home, by ModernUO's own placement rules:
//  square rings of spots every 4 tiles, nearest ring first. A whole search is up to 3,712 spots
//  and can take tens of milliseconds, so it stops after a given number and goes on from there
//  the next time it is asked.
// =====================================================================================

using System;
using Server.Mobiles;
using Server.Multis;
using Server.Multis.Deeds;

namespace Server.Shardfolk;

internal sealed class ShopPlotSearch(Map map, Point3D home)
{
    /// <summary>How far from home a plot may be, in tiles.</summary>
    public const int Range = 120;

    private const int FirstRing = 8;
    private const int Step = 4;

    // No house this close to a waypoint: it would stand on a place bots work at or meet.
    private const int WaypointGap = 10;

    private int _ring = FirstRing;
    private int _index;

    /// <summary>Every spot has been tried.</summary>
    public bool Done => _ring > Range;

    /// <summary>The bot's kind of 7x7 house, the smallest size there is; a vendor fits inside each kind.</summary>
    public static HouseDeed NewDeed(PlayerMobile bot) => BotEconomy.NewSmallHouseDeed(bot.Serial.Value);

    /// <summary>
    /// The next plot that will do, trying at most <paramref name="checks"/> spots. False: none among those
    /// (or <see cref="Done"/>). <paramref name="site"/> is the tile a player would target with the deed.
    /// </summary>
    public bool Next(PlayerMobile bot, int checks, out Point3D site)
    {
        var deed = NewDeed(bot);

        try
        {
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

                if (Allowed(bot, deed, site) && !BotWaypoints.AnyNear(map, site, WaypointGap) && BotRoads.Connected(map, home, site))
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
