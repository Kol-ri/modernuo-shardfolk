// =====================================================================================
//  Shardfolk / BotDungeons.cs
//
//  How dangerous each Dungeon waypoint is: the typical threat (BotCombat.Threat) of the
//  hostile creatures the spawners within SpawnRange tiles of it make, averaged over their
//  spawn counts. Rated once per waypoint and facet at start-up (and again after [BotRoads
//  build or [BotAutoWaypoints), then read from the cache: never per think.
//
//  An adventurer or mage picks only dungeons whose typical spawn rates below huntMaxDanger
//  for its own power (BotCombat.Power); with none in range, the least dangerous one.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Engines.Spawners;
using Server.Logging;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class BotDungeons
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotDungeons));

    /// <summary>Spawners this near a Dungeon waypoint count as its spawn.</summary>
    public const int SpawnRange = 60;

    // The powers [BotStats shows ratings for: about a new adventurer's and a seasoned one's.
    private const double NovicePower = 25;
    private const double VeteranPower = 50;

    private static readonly Dictionary<(Map Map, Point3D Location), Rating> _ratings = new();

    // Threat per spawned name; NaN for a name that is not a hostile creature (a camp, an animal).
    private static readonly Dictionary<string, double> _threatByName = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A waypoint's spawn: typical threat (0 when there is none), spawner count, the commonest kinds.</summary>
    public sealed record Rating(double Threat, int Spawners, string Typical);

    public static void Initialize()
    {
        if (!BotConfig.Enabled)
        {
            return;
        }

        RateAll();
    }

    /// <summary>Rates every Dungeon waypoint again (spawners or waypoints changed).</summary>
    internal static void Reset()
    {
        _ratings.Clear();
        RateAll();
    }

    private static void RateAll()
    {
        var rated = 0;

        foreach (var wp in BotWaypoints.All)
        {
            if (!wp.Kind.Equals("Dungeon", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var map in Map.AllMaps)
            {
                if (map != null && map != Map.Internal && wp.AppliesTo(map))
                {
                    Get(map, wp.Location);
                    rated++;
                }
            }
        }

        logger.Information("Shardfolk: rated {Count} dungeon waypoints by their spawn", rated);
    }

    /// <summary>The rating of the Dungeon waypoint at <paramref name="p"/>, from the cache (rated on first use).</summary>
    public static Rating Get(Map map, Point3D p)
    {
        if (_ratings.TryGetValue((map, p), out var rating))
        {
            return rating;
        }

        rating = Rate(map, p);
        _ratings[(map, p)] = rating;
        return rating;
    }

    private static Rating Rate(Map map, Point3D p)
    {
        if (map == null || map == Map.Internal)
        {
            return new Rating(0, 0, "");
        }

        var sum = 0.0;
        var weight = 0;
        var spawners = 0;
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var spawner in map.GetItemsInRange<BaseSpawner>(p, SpawnRange))
        {
            spawners++;

            foreach (var entry in spawner.Entries)
            {
                var max = entry.SpawnedMaxCount;
                var threat = max > 0 && entry.Enabled ? ThreatOf(entry) : double.NaN;

                if (double.IsNaN(threat))
                {
                    continue;
                }

                sum += threat * max;
                weight += max;
                counts[entry.SpawnedName] = counts.TryGetValue(entry.SpawnedName, out var n) ? n + max : max;
            }
        }

        var kinds = new List<KeyValuePair<string, int>>(counts);
        kinds.Sort((a, b) => b.Value.CompareTo(a.Value));

        var typical = new List<string>(3);

        for (var i = 0; i < kinds.Count && i < 3; i++)
        {
            typical.Add(kinds[i].Key.ToLowerInvariant());
        }

        return new Rating(weight > 0 ? sum / weight : 0, spawners, string.Join(", ", typical));
    }

    /// <summary>The threat of what <paramref name="entry"/> spawns, or NaN if that is not a hostile creature.</summary>
    private static double ThreatOf(SpawnerEntry entry)
    {
        var name = entry.SpawnedName;

        if (string.IsNullOrEmpty(name))
        {
            return double.NaN;
        }

        if (_threatByName.TryGetValue(name, out var threat))
        {
            return threat;
        }

        threat = double.NaN;
        var found = false;

        // A live one first: no need to make one.
        foreach (var spawned in entry.Spawned)
        {
            if (spawned is BaseCreature { Deleted: false } bc)
            {
                threat = BotCombat.IsHostileMonster(bc) ? BotCombat.Threat(bc) : double.NaN;
                found = true;
                break;
            }
        }

        if (!found && AssemblyHandler.FindTypeByName(name) is { IsAbstract: false } type && typeof(BaseCreature).IsAssignableFrom(type))
        {
            BaseCreature made = null;

            try
            {
                made = Activator.CreateInstance(type) as BaseCreature;

                if (made != null)
                {
                    threat = BotCombat.IsHostileMonster(made) ? BotCombat.Threat(made) : double.NaN;
                }
            }
            catch (Exception ex)
            {
                logger.Debug(ex, "Shardfolk: could not make a {Name} to rate it", name);
            }
            finally
            {
                made?.Delete();
            }
        }

        _threatByName[name] = threat;
        return threat;
    }

    /// <summary>How dangerous the dungeon at <paramref name="p"/> is for <paramref name="bot"/> (threat / power).</summary>
    public static double RatioFor(PlayerMobile bot, Map map, Point3D p) =>
        Get(map, p).Threat / BotCombat.Power(bot, BotCombat.CastSkill);

    /// <summary>Matches Dungeon waypoints whose typical spawn rates at or above huntMaxDanger for this bot.</summary>
    internal static Predicate<Point3D> TooDangerousFor(PlayerMobile bot, Map map)
    {
        var power = BotCombat.Power(bot, BotCombat.CastSkill);
        return p => Get(map, p).Threat / power >= BotConfig.HuntMaxDanger;
    }

    /// <summary>
    /// The least dangerous Dungeon waypoint within the bot's work range that it has not recently
    /// failed to reach, with a little spread around it; false if there is none.
    /// </summary>
    internal static bool TryLeastDangerous(BotBrain brain, PlayerMobile bot, out Point3D point, out double ratio)
    {
        var map = bot.Map;
        Waypoint best = null;
        var bestThreat = double.MaxValue;

        foreach (var wp in BotWaypoints.All)
        {
            if (!wp.Kind.Equals("Dungeon", StringComparison.OrdinalIgnoreCase) || !wp.AppliesTo(map) ||
                BotEconomy.Distance(brain.Home, wp.Location) > BotConfig.MaxWorkDistance || brain.IsGoalBlocked(map, wp.Location))
            {
                continue;
            }

            var threat = Get(map, wp.Location).Threat;

            if (threat < bestThreat)
            {
                best = wp;
                bestThreat = threat;
            }
        }

        if (best == null)
        {
            point = default;
            ratio = 0;
            return false;
        }

        ratio = bestThreat / BotCombat.Power(bot, BotCombat.CastSkill);

        if (!BotPopulator.TryFindSpot(map, best.X, best.Y, best.Z, 2, out point))
        {
            point = best.Location;
        }

        return true;
    }

    /// <summary>[BotStats fights: every Dungeon waypoint's rating.</summary>
    internal static void AddStatsLines(List<string> lines)
    {
        lines.Add($"Dungeon ratings (typical spawn within {SpawnRange} tiles; danger for power {NovicePower:F0} / {VeteranPower:F0}):");

        foreach (var wp in BotWaypoints.All)
        {
            if (!wp.Kind.Equals("Dungeon", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var map in Map.AllMaps)
            {
                if (map == null || map == Map.Internal || !wp.AppliesTo(map))
                {
                    continue;
                }

                var r = Get(map, wp.Location);
                var label = string.IsNullOrWhiteSpace(wp.Label) ? "Dungeon" : wp.Label;

                lines.Add(
                    r.Threat <= 0
                        ? $"  {label} ({map.Name} {wp.X},{wp.Y}): no hostile spawn ({r.Spawners} spawners)"
                        : $"  {label} ({map.Name} {wp.X},{wp.Y}): threat {r.Threat:F1} ({r.Typical}; {r.Spawners} spawners), {r.Threat / NovicePower:F2} / {r.Threat / VeteranPower:F2}"
                );
            }
        }
    }
}
