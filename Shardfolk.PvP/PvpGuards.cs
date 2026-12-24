// =====================================================================================
//  Shardfolk.PvP / PvpGuards.cs
//
//  Guard lines: no fight starts in or near a guarded region, a chase stops short of one, and a
//  criminal or murderer runs away from the guards, not to them. Whether guards let murderers in
//  is asked of the regions (GuardedRegion.AllowReds), not of the era.
// =====================================================================================

using System;
using Server.Mobiles;
using Server.Regions;

namespace Server.Shardfolk;

public static class PvpGuards
{
    /// <summary>No fight starts this close to a guarded region.</summary>
    public const int LineTiles = 8;

    // A guard dive: both traits at least this, the target at most this much of its health, this chance in percent.
    internal const int DiveTrait = 65;
    internal const int DiveHealthPercent = 15;
    private const int DiveChance = 10;
    private const int DiveEveryMs = 60 * 60 * 1000;

    // A run for an unguarded place goes no farther than this, and to a spot this far away at a time.
    private const int FleeTiles = 100;
    private const int RunTiles = 16;

    private static readonly int[] RunAngles = [0, 30, -30, 60, -60, 90, -90, 130, -130];

    public static bool IsGuarded(Map map, Point3D p) => BotPlaces.IsGuarded(map, p);

    /// <summary>In a guarded region, or within <see cref="LineTiles"/> of one.</summary>
    public static bool NearLine(Map map, Point3D p) => BotPlaces.NearGuarded(map, p, LineTiles);

    /// <summary>False for a murderer, or a criminal, where the guards would strike it down.</summary>
    internal static bool MayGo(Mobile bot, Map map, Point3D p) =>
        !IsGuarded(map, p) || !bot.Criminal &&
        (!bot.Murderer || Region.Find(p, map).GetRegion<GuardedRegion>() is not { AllowReds: false });

    /// <summary>True if every guarded region of the facet lets murderers in.</summary>
    public static bool RedsAllowed(Map map)
    {
        foreach (var region in Region.Regions)
        {
            if (region.Map == map && region is GuardedRegion { AllowReds: false } guarded && !guarded.IsDisabled())
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The rare exception: a very brave and very greedy killer follows a nearly dead target past the line. At most
    /// once an hour, and a small chance even then.
    /// </summary>
    internal static bool MayDive(PvpState state, BotTraits traits, Mobile foe)
    {
        var now = Core.TickCount;

        if (!PvpConfig.GuardDive || state.Role != PvpRole.Killer || traits.Nerve < DiveTrait || traits.Greed < DiveTrait ||
            foe.Hits * 100 > foe.HitsMax * DiveHealthPercent || state.Dived && now - state.DivedAt < DiveEveryMs ||
            PvpReactions.Roll(100) >= DiveChance)
        {
            return false;
        }

        state.Dived = true;
        state.DivedAt = now;
        return true;
    }

    /// <summary>
    /// Where a criminal or murderer bot flees to by the core's rules: the nearest unguarded Dungeon waypoint or spawn
    /// point in reach, else simply away from who is after it.
    /// </summary>
    internal static Point3D? FleeTo(PlayerMobile bot)
    {
        var map = bot.Map;

        // Out of a dungeon there is one way, and the core knows it.
        if (map == null || BotDungeons.SiteInside(map, bot.Location) != null)
        {
            return null;
        }

        Point3D? best = null;
        var bestDist = FleeTiles;

        foreach (var wp in BotWaypoints.All)
        {
            if (wp.Kind.InsensitiveEquals("Dungeon") && wp.AppliesTo(map))
            {
                Consider(map, bot.Location, wp.Location, ref best, ref bestDist);
            }
        }

        foreach (var sp in BotPopulator.SpawnPoints)
        {
            if (BotConfig.AppliesOn(sp.Map, map.Name))
            {
                Consider(map, bot.Location, new Point3D(sp.X, sp.Y, sp.Z), ref best, ref bestDist);
            }
        }

        return best ?? AwayFrom(bot, BotFight.CurrentAttacker(bot)?.Location ?? bot.Location);
    }

    private static void Consider(Map map, Point3D from, Point3D p, ref Point3D? best, ref int bestDist)
    {
        var d = BotEconomy.Distance(from, p);

        if (d > 2 && d < bestDist && !NearLine(map, p))
        {
            best = p;
            bestDist = d;
        }
    }

    /// <summary>A spot to run to next, away from <paramref name="from"/>, not guarded; or null if it is hemmed in. <paramref name="tried"/> skips that many ways.</summary>
    internal static Point3D? AwayFrom(PlayerMobile bot, Point3D from, int tried = 0)
    {
        var map = bot.Map;

        if (map == null || map == Map.Internal)
        {
            return null;
        }

        var away = from.X == bot.X && from.Y == bot.Y
            ? Utility.RandomDouble() * 2 * Math.PI
            : Math.Atan2(bot.Y - from.Y, bot.X - from.X);

        for (var i = 0; i < RunAngles.Length; i++)
        {
            var angle = away + RunAngles[(i + tried) % RunAngles.Length] * Math.PI / 180;
            var p = new Point3D(bot.X + (int)Math.Round(Math.Cos(angle) * RunTiles), bot.Y + (int)Math.Round(Math.Sin(angle) * RunTiles), bot.Z);

            if (BotPopulator.TryFindNearestSpot(map, p, 2, out var spot, bot) && !IsGuarded(map, spot))
            {
                return spot;
            }
        }

        return null;
    }
}
