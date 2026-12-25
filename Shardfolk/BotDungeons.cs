// =====================================================================================
//  Shardfolk / BotDungeons.cs
//
//  How dangerous each Dungeon waypoint is: the typical threat (BotCombat.Threat) of the
//  hostile creatures the spawners within SpawnRange tiles of it make, averaged over their
//  spawn counts. Rated once per waypoint and facet at start-up (and again after [BotRoads
//  build or [BotAutoWaypoints), then read from the cache: never per think.
//
//  An adventurer or mage picks a dungeon whose typical spawn rates below huntMaxDanger for
//  its own power (BotCombat.Power); with none in range, one with no hostile spawn found (not
//  rated: unknown, not safe); with none of those, the least dangerous rated one.
//
//  Most dungeon waypoints stand at an entrance whose teleporter leads to the real dungeon
//  elsewhere on the map (Destard's to x 5240). The teleporter within GateRange of the
//  waypoint that leads more than 100 tiles away is its way in: the spawn around where it
//  lands counts too, and adventurers walk in through it (ModernUO's teleporters only take
//  mobiles with the Player flag, which bots lack, so Enter moves them through it) and come
//  back out by the teleporter inside that leads back, or straight out if there is none.
//
//  A bot whose walk starts inside such a dungeon and goes anywhere outside it leaves the same
//  way first (BotBrain.ExitFirst), whatever planned the walk: fast travel times the trip as
//  the walk to the gate plus the walk on from the entrance (TravelTiles), never the straight
//  line between the two areas, which are thousands of tiles apart. Town is measured from the
//  entrance too (MeasureFrom: vendors), and a death inside counts against the entrance
//  waypoint (BotDanger).
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Engines.Spawners;
using Server.Items;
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

    // A teleporter this near a Dungeon waypoint can be its entrance; one this near the place
    // it leads to can be the way back out.
    private const int GateRange = 15;
    private const int ExitRange = 25;

    // A teleporter leading at least this far (or to another facet) leads into a dungeon, not
    // across a room.
    private const int GateMinJump = 100;

    private static readonly Dictionary<(Map Map, Point3D Location), Rating> _ratings = new();

    // Threat per spawned name; NaN for a name that is not a hostile creature (a camp, an animal).
    private static readonly Dictionary<string, double> _threatByName = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A waypoint's spawn: typical threat (0 when there is none), spawner count, the commonest
    /// kinds; and its way in, if it has one: the entrance teleporter (<see cref="Gate"/>), where it
    /// lands (<see cref="Inside"/> on <see cref="InsideMap"/>) and the teleporter there leading
    /// back out (<see cref="ExitGate"/>, or Zero).
    /// </summary>
    public sealed record Rating(double Threat, int Spawners, string Typical)
    {
        public string Label { get; init; } = "";
        public Map Map { get; init; }
        public Point3D Waypoint { get; init; }
        public Point3D Gate { get; init; }
        public Map InsideMap { get; init; }
        public Point3D Inside { get; init; }
        public Point3D ExitGate { get; init; }

        public bool HasInside => InsideMap != null;
    }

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
                    Get(map, wp.Location, wp.Label);
                    rated++;
                }
            }
        }

        logger.Information("Shardfolk: rated {Count} dungeon waypoints by their spawn", rated);
    }

    /// <summary>The rating of the Dungeon waypoint at <paramref name="p"/>, from the cache (rated on first use).</summary>
    public static Rating Get(Map map, Point3D p, string label = null)
    {
        if (_ratings.TryGetValue((map, p), out var rating))
        {
            return rating;
        }

        rating = Rate(map, p, label ?? LabelOf(map, p));
        _ratings[(map, p)] = rating;
        return rating;
    }

    private static string LabelOf(Map map, Point3D p)
    {
        foreach (var wp in BotWaypoints.All)
        {
            if (wp.Location == p && wp.AppliesTo(map) && wp.Kind.Equals("Dungeon", StringComparison.OrdinalIgnoreCase))
            {
                return wp.Label;
            }
        }

        return "";
    }

    /// <summary>The rating of the nearest Dungeon waypoint within <paramref name="range"/> tiles of <paramref name="p"/> (by default: a spot picked near it), or null.</summary>
    internal static Rating SiteNear(Map map, Point3D p, int range = 8)
    {
        Waypoint best = null;
        var bestDist = range + 1;

        foreach (var wp in BotWaypoints.All)
        {
            if (!wp.Kind.Equals("Dungeon", StringComparison.OrdinalIgnoreCase) || !wp.AppliesTo(map))
            {
                continue;
            }

            var d = BotEconomy.Distance(wp.Location, p);

            if (d < bestDist)
            {
                best = wp;
                bestDist = d;
            }
        }

        return best == null ? null : Get(map, best.Location, best.Label);
    }

    /// <summary>The dungeon whose inside <paramref name="p"/> is in (within SpawnRange of where its entrance lands), or null.</summary>
    internal static Rating SiteInside(Map map, Point3D p)
    {
        foreach (var r in _ratings.Values)
        {
            if (r.InsideMap == map && BotEconomy.Distance(r.Inside, p) <= SpawnRange)
            {
                return r;
            }
        }

        return null;
    }

    /// <summary>Is <paramref name="p"/> on <paramref name="map"/> inside <paramref name="site"/> (as SiteInside counts it)?</summary>
    internal static bool IsInside(Rating site, Map map, Point3D p) =>
        site is { HasInside: true } && map == site.InsideMap && BotEconomy.Distance(site.Inside, p) <= SpawnRange;

    /// <summary>
    /// How many tiles a trip from <paramref name="from"/> to <paramref name="to"/> covers when one
    /// end is inside a dungeon reached by teleporter and the other is not: the walk to the gate
    /// plus the walk on the far side of it, never the straight line between the two areas (the
    /// inside of a dungeon sits thousands of tiles from its entrance). Within one area, the
    /// straight line. A leg on another facet than the other end counts nothing: no walk measures it.
    /// </summary>
    internal static int TravelTiles(Map fromMap, Point3D from, Map toMap, Point3D to)
    {
        var fromSite = SiteInside(fromMap, from);
        var toSite = SiteInside(toMap, to);

        if (fromSite == toSite)
        {
            return fromMap == toMap ? BotEconomy.Distance(from, to) : 0;
        }

        var tiles = 0;

        if (fromSite != null)
        {
            // Out by the exit teleporter, else straight out from where it stands (Leave).
            if (fromSite.ExitGate != Point3D.Zero)
            {
                tiles += BotEconomy.Distance(from, fromSite.ExitGate);
            }

            from = fromSite.Waypoint;
            fromMap = fromSite.Map;
        }

        if (toSite != null)
        {
            tiles += BotEconomy.Distance(toSite.Inside, to);
            to = toSite.Gate;
            toMap = toSite.Map;
        }

        return tiles + (fromMap == toMap ? BotEconomy.Distance(from, to) : 0);
    }

    /// <summary>
    /// Where distances to town are measured from for this bot: outside its dungeon's entrance
    /// when it is inside one (it leaves through the gate), else where it stands.
    /// </summary>
    internal static Point3D MeasureFrom(PlayerMobile bot) =>
        SiteInside(bot.Map, bot.Location) is { } site && site.Map == bot.Map ? site.Waypoint : bot.Location;

    /// <summary>Takes the bot through the entrance teleporter of <paramref name="site"/>, if it stands by it. True if it is inside.</summary>
    internal static bool Enter(PlayerMobile bot, Rating site)
    {
        if (site.HasInside && bot.Map == site.Map && bot.InRange(site.Gate, 3))
        {
            Teleport(bot, site.Map, site.Gate, site.InsideMap, site.Inside);
        }
        else if (bot.Map != site.InsideMap || !bot.InRange(site.Inside, SpawnRange))
        {
            return false;
        }

        BotManager.GetBrain(bot)?.GatePassed(site.Map, site.Gate);
        return true;
    }

    /// <summary>Takes the bot back out of <paramref name="site"/> to its waypoint, if it is inside.</summary>
    internal static void Leave(PlayerMobile bot, Rating site)
    {
        if (!site.HasInside || bot.Map != site.InsideMap || !bot.InRange(site.Inside, SpawnRange))
        {
            return;
        }

        var atGate = site.ExitGate != Point3D.Zero && bot.InRange(site.ExitGate, 3);

        // Through a gate it stands by, as a player would; never straight out from somewhere else.
        if (!atGate && BotManager.GetBrain(bot)?.MustStay == true)
        {
            return;
        }

        var exit = atGate ? site.ExitGate : bot.Location;

        if (!BotPopulator.TryFindNearestSpot(site.Map, site.Waypoint, 3, out var outside, bot))
        {
            outside = site.Waypoint;
        }

        Teleport(bot, site.InsideMap, exit, site.Map, outside);

        // An exit teleporter puts everyone on its one destination tile, where a bot then waits out
        // its fast travel to town: step off a tile another mobile stands on, to the nearest free one.
        if (BotSpots.MobileOn(bot.Map, bot.Location, bot) &&
            BotPopulator.TryFindNearestSpot(bot.Map, bot.Location, BotConfig.SpotDungeonRingTiles, out var free, bot))
        {
            bot.MoveToWorld(free, bot.Map);
        }
    }

    // Through the teleporter at gate when there is one (its effects and sound), else straight there.
    private static void Teleport(PlayerMobile bot, Map map, Point3D gate, Map toMap, Point3D to)
    {
        foreach (var t in map.GetItemsAt<Teleporter>(gate))
        {
            if (t.Active)
            {
                t.DoTeleport(bot);

                if (bot.Map == toMap && bot.InRange(to, SpawnRange))
                {
                    return;
                }

                break;
            }
        }

        bot.MoveToWorld(to, toMap);
    }

    // The entrance teleporter near p (the nearest that leads far away), and the teleporter where
    // it lands that leads back near p.
    private static bool FindGates(Map map, Point3D p, out Point3D gate, out Map insideMap, out Point3D inside, out Point3D exitGate)
    {
        gate = inside = exitGate = Point3D.Zero;
        insideMap = null;
        var bestDist = int.MaxValue;

        foreach (var t in map.GetItemsInRange<Teleporter>(p, GateRange))
        {
            var toMap = t.MapDest ?? map;
            var to = t.PointDest;

            if (!t.Active || to == Point3D.Zero || toMap == Map.Internal ||
                toMap == map && BotEconomy.Distance(t.Location, to) < GateMinJump)
            {
                continue;
            }

            var d = BotEconomy.Distance(p, t.Location);

            if (d < bestDist)
            {
                bestDist = d;
                gate = t.Location;
                insideMap = toMap;
                inside = to;
            }
        }

        if (insideMap == null)
        {
            return false;
        }

        bestDist = int.MaxValue;

        foreach (var t in insideMap.GetItemsInRange<Teleporter>(inside, ExitRange))
        {
            if (t.Active && (t.MapDest ?? insideMap) == map && BotEconomy.Distance(t.PointDest, p) <= GateRange + 5)
            {
                var d = BotEconomy.Distance(inside, t.Location);

                if (d < bestDist)
                {
                    bestDist = d;
                    exitGate = t.Location;
                }
            }
        }

        return true;
    }

    private static Rating Rate(Map map, Point3D p, string label)
    {
        if (map == null || map == Map.Internal)
        {
            return new Rating(0, 0, "") { Label = label, Map = map, Waypoint = p };
        }

        var sum = 0.0;
        var weight = 0;
        var spawners = 0;
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var hasInside = FindGates(map, p, out var gate, out var insideMap, out var inside, out var exitGate);

        var near = new List<BaseSpawner>();
        var seen = new HashSet<BaseSpawner>();

        foreach (var s in map.GetItemsInRange<BaseSpawner>(p, SpawnRange))
        {
            if (seen.Add(s))
            {
                near.Add(s);
            }
        }

        if (hasInside)
        {
            foreach (var s in insideMap.GetItemsInRange<BaseSpawner>(inside, SpawnRange))
            {
                if (seen.Add(s))
                {
                    near.Add(s);
                }
            }
        }

        foreach (var spawner in near)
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

        return new Rating(weight > 0 ? sum / weight : 0, spawners, string.Join(", ", typical))
        {
            Label = label, Map = map, Waypoint = p, Gate = gate,
            InsideMap = hasInside ? insideMap : null, Inside = inside, ExitGate = exitGate
        };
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

    /// <summary>
    /// A dungeon with no hostile spawn found near it or inside is not rated: its danger is
    /// unknown (spawners missing, or out of SpawnRange), not nil.
    /// </summary>
    public static bool IsRated(Rating r) => r.Threat > 0;

    /// <summary>Matches rated Dungeon waypoints.</summary>
    internal static Predicate<Point3D> IsRated(Map map) => p => IsRated(Get(map, p));

    /// <summary>Matches Dungeon waypoints that are not rated, or rate at or above huntMaxDanger for this bot.</summary>
    internal static Predicate<Point3D> NoFitFor(PlayerMobile bot, Map map)
    {
        var tooDangerous = TooDangerousFor(bot, map);
        return p => !IsRated(Get(map, p)) || tooDangerous(p);
    }

    /// <summary>Matches Dungeon waypoints whose typical spawn rates at or above huntMaxDanger for this bot.</summary>
    internal static Predicate<Point3D> TooDangerousFor(PlayerMobile bot, Map map)
    {
        var power = BotCombat.Power(bot, BotCombat.CastSkill);
        var limit = HuntLimit(bot);
        return p => Get(map, p).Threat / power >= limit;
    }

    /// <summary>Matches what <paramref name="unfit"/> (null = nothing) does, and every dungeon this bot recently could not get to or into.</summary>
    internal static Predicate<Point3D> OrBlocked(BotBrain brain, Map map, Predicate<Point3D> unfit) =>
        p => unfit?.Invoke(p) == true || brain.IsDungeonBlocked(map, p);

    /// <summary>This bot's huntMaxDanger, tuned by add-ons (IBotAddon.Tune). Read once per decision.</summary>
    internal static double HuntLimit(PlayerMobile bot) =>
        BotAddons.Tune(BotManager.GetBrain(bot), BotKnob.HuntMaxDanger, BotConfig.HuntMaxDanger);

    /// <summary>
    /// The least dangerous rated Dungeon waypoint within the bot's work range that it has not recently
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
                BotEconomy.Distance(brain.Home, wp.Location) > BotConfig.MaxWorkDistance || brain.IsDungeonBlocked(map, wp.Location))
            {
                continue;
            }

            var threat = Get(map, wp.Location).Threat;

            if (threat > 0 && threat < bestThreat)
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

    /// <summary>
    /// The mildest rated dungeon in the bot's work range that is harder than any it goes to by itself, and rated
    /// below <paramref name="limit"/> for it. One it cannot walk to, or avoids since a death, is left out. Null if
    /// there is none. A pass over the waypoints: ask when it chooses a goal, not at every plan.
    /// </summary>
    internal static Rating FindHarder(BotBrain brain, PlayerMobile bot, double limit)
    {
        var map = bot.Map;

        if (map == null || map == Map.Internal)
        {
            return null;
        }

        var avoid = BotDanger.AvoidFor(brain, map);
        var usual = UsualThreat(brain, bot, map);
        var power = BotCombat.Power(bot, BotCombat.CastSkill);
        Rating best = null;

        foreach (var wp in BotWaypoints.All)
        {
            if (!wp.Kind.Equals("Dungeon", StringComparison.OrdinalIgnoreCase) || !wp.AppliesTo(map) ||
                BotEconomy.Distance(brain.Home, wp.Location) > BotConfig.MaxWorkDistance || brain.IsDungeonBlocked(map, wp.Location) ||
                avoid?.Invoke(wp.Location) == true)
            {
                continue;
            }

            var rating = Get(map, wp.Location, wp.Label);

            if (rating.Threat > usual && rating.Threat / power < limit && (best == null || rating.Threat < best.Threat))
            {
                best = rating;
            }
        }

        return best;
    }

    /// <summary>
    /// Is there any rated dungeon in the bot's work range on this map, whether or not it can get there or avoids it?
    /// True as well for a bot that is on no map: nothing is known then.
    /// </summary>
    internal static bool AnyRatedInRange(BotBrain brain, Map map)
    {
        if (map == null || map == Map.Internal)
        {
            return true;
        }

        foreach (var wp in BotWaypoints.All)
        {
            if (wp.Kind.Equals("Dungeon", StringComparison.OrdinalIgnoreCase) && wp.AppliesTo(map) &&
                BotEconomy.Distance(brain.Home, wp.Location) <= BotConfig.MaxWorkDistance && Get(map, wp.Location, wp.Label).Threat > 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Is there (still) a Dungeon waypoint at this spot?</summary>
    internal static bool IsEntrance(Map map, Point3D p)
    {
        foreach (var wp in BotWaypoints.All)
        {
            if (wp.Location == p && wp.Kind.Equals("Dungeon", StringComparison.OrdinalIgnoreCase) && wp.AppliesTo(map))
            {
                return true;
            }
        }

        return false;
    }

    // The threat of the hardest dungeon BotJobs.PlanAdventurer would choose for this bot: among those that fit it, else
    // an unrated one (0: nothing is known of it), else the least dangerous.
    private static double UsualThreat(BotBrain brain, PlayerMobile bot, Map map)
    {
        var hardest = 0.0;
        var fits = BotWaypoints.Picks("Dungeon", map, brain.Home, null, OrBlocked(brain, map, NoFitFor(bot, map)));

        foreach (var p in fits)
        {
            hardest = Math.Max(hardest, Get(map, p).Threat);
        }

        if (fits.Count > 0 || BotWaypoints.Picks("Dungeon", map, brain.Home, null, OrBlocked(brain, map, IsRated(map))).Count > 0)
        {
            return hardest;
        }

        return TryLeastDangerous(brain, bot, out var least, out _) && SiteNear(map, least) is { } site ? site.Threat : 0;
    }

    /// <summary>A [BotWatch line: the bot's power against <paramref name="site"/>'s typical spawn.</summary>
    internal static string Describe(PlayerMobile bot, Rating site)
    {
        var power = BotCombat.Power(bot, BotCombat.CastSkill);
        var label = string.IsNullOrWhiteSpace(site.Label) ? "Dungeon" : site.Label;
        return IsRated(site)
            ? $"{label} ({site.Map?.Name} {site.Waypoint.X},{site.Waypoint.Y}): typical spawn threat {site.Threat:F1} ({site.Typical}); its power {power:F1}, danger {site.Threat / power:F2} (picks below {HuntLimit(bot):F2})"
            : $"{label} ({site.Map?.Name} {site.Waypoint.X},{site.Waypoint.Y}): no hostile spawn found (not rated); its power {power:F1}";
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

                var inside = r.HasInside ? $", way in to {r.InsideMap.Name} {r.Inside.X},{r.Inside.Y}" : ", no way in";

                lines.Add(
                    r.Threat <= 0
                        ? $"  {label} ({map.Name} {wp.X},{wp.Y}): no hostile spawn ({r.Spawners} spawners{inside}) (not rated)"
                        : $"  {label} ({map.Name} {wp.X},{wp.Y}): threat {r.Threat:F1} ({r.Typical}; {r.Spawners} spawners{inside}), {r.Threat / NovicePower:F2} / {r.Threat / VeteranPower:F2}"
                );
            }
        }
    }
}
