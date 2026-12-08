// =====================================================================================
//  Shardfolk / BotPopulator.cs
//
//  Bulk-creates bots so you never have to run [BotCreate by hand.
//
//  Three ways to use it:
//    [BotPopulate 30            Create 30 bots spread across your spawn points
//    [BotPopulate 10 here       Create 10 bots in a radius around where you stand
//    BotConfig.AutoPopulateTarget = 40   Keep at least 40 bots alive; tops up at every
//                                        server start (does nothing once the target is met)
//
//  SPAWN POINTS
//  Stored in  Data/Shardfolk/spawnpoints.json. There are none until a GM adds them
//  ([BotAddTownSpawns, [BotAddSpawn). Every candidate tile is checked with
//  Map.CanSpawnMobile, so a slightly wrong coordinate just skips that attempt instead
//  of dropping a bot in a wall.
//  The easiest way to build your own list: stand somewhere you like and run
//      [BotAddSpawn 10
//  (10 = how many tiles around you bots may appear).
//
//  HOW TO CUSTOMISE
//    - New job?  Add a JobTemplate to Jobs below (persona lines, skills, wants, gold).
//    - Names?    Edit the name arrays.
//    - Odds?     Change each template's Weight.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Server.Logging;
using Server.Mobiles;

namespace Server.Shardfolk;

public class SpawnPoint
{
    /// <summary>"Both" = Felucca or Trammel, whichever of them shardfolk.facets lists, picked
    /// at random each time; or a facet name.</summary>
    public string Map { get; set; } = "Both";
    public int X { get; set; }
    public int Y { get; set; }
    public int Z { get; set; }
    public int Radius { get; set; } = 10;
    public string Label { get; set; } = "";
}

public sealed class JobTemplate
{
    public string Job;
    public int Weight;                                   // Relative chance of being picked
    public string[] Personas;                            // One is chosen per bot
    public (SkillName Skill, double Value)[] Skills;     // Starting skills
    public string[] Wants;                               // Item type-name fragments to shop for
    public int MinGold, MaxGold;                         // Starting pack gold
    public int MinChat, MaxChat;                         // Chattiness range (0-100)

    // Starting stat ranges, shaped by the job's skills as a real player's would be. Each
    // stat stays at or below 100 (the pre-LBR per-stat maximum) and the three maximums sum
    // to no more than 225 (the default stat cap); ApplyStats still enforces the body's cap.
    public (int Min, int Max) Str, Dex, Int;
}

public static class BotPopulator
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotPopulator));

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static string SpawnFile => Path.Combine(ShardfolkPaths.DataDir, "spawnpoints.json");

    private static List<SpawnPoint> _spawnPoints;

    // ---- Spawn points -------------------------------------------------------------

    /// <summary>
    /// The shard's spawn points, from spawnpoints.json. There are no built-in ones: town
    /// coordinates differ between eras and custom maps, so a new shard makes its own with
    /// [BotAddTownSpawns or [BotAddSpawn. Loading never writes the file, so one that cannot
    /// be read is left as it is for the admin to fix.
    /// </summary>
    public static List<SpawnPoint> SpawnPoints
    {
        get
        {
            if (_spawnPoints != null)
            {
                return _spawnPoints;
            }

            try
            {
                if (File.Exists(SpawnFile))
                {
                    _spawnPoints = JsonSerializer.Deserialize<List<SpawnPoint>>(File.ReadAllText(SpawnFile), JsonOptions);
                }
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Could not read {Path}", SpawnFile);
            }

            _spawnPoints ??= new List<SpawnPoint>();
            return _spawnPoints;
        }
    }

    public static void SaveSpawnPoints()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SpawnFile)!);
            File.WriteAllText(SpawnFile, JsonSerializer.Serialize(_spawnPoints, JsonOptions));
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Could not write {Path}", SpawnFile);
        }
    }

    public static void AddSpawnPoint(Mobile at, int radius, string label)
    {
        SpawnPoints.Add(new SpawnPoint
        {
            Map = at.Map?.Name ?? BotConfig.DefaultFacet.Name,
            X = at.X,
            Y = at.Y,
            Z = at.Z,
            Radius = radius,
            Label = label
        });

        SaveSpawnPoints();
    }

    /// <summary>
    /// Finds a free standing spot near a point. Tries a number of random tiles and
    /// returns false if none are valid (water, inside a building, bad coordinates).
    /// With a <paramref name="walker"/>, a spot must also be one it can walk away from
    /// (see CanLeave): pass the bot whenever the spot is where a bot will be put.
    /// </summary>
    internal static bool TryFindSpot(Map map, int cx, int cy, int cz, int radius, out Point3D spot, Mobile walker = null)
    {
        for (var i = 0; i < 30; i++)
        {
            var x = cx + Utility.RandomMinMax(-radius, radius);
            var y = cy + Utility.RandomMinMax(-radius, radius);

            // Search a band of heights around the point so floors of buildings count too.
            if (map.CanSpawnMobile(x, y, cz - 15, cz + 15, false, false, out var z) &&
                (walker == null || CanLeave(walker, map, new Point3D(x, y, z))))
            {
                spot = new Point3D(x, y, z);
                return true;
            }
        }

        spot = default;
        return false;
    }

    /// <summary>
    /// The nearest standable tile to <paramref name="p"/>, searching outward ring by ring.
    /// Checks around p's own height first (building floors, dungeon levels), then around
    /// the ground height - so a point buried inside a mountain finds the surface. The ground
    /// height only counts when it is near p's own, or p is buried: otherwise it is a roof.
    /// <paramref name="walker"/>: as for TryFindSpot. <paramref name="ignoreMobiles"/>: a tile a
    /// mobile stands on counts too (Map.CanSpawnMobile counts one as a blocker); for judging a
    /// place rather than finding room in it now, where a crowd at a bank is not a wall.
    /// </summary>
    internal static bool TryFindNearestSpot(
        Map map, Point3D p, int radius, out Point3D spot, Mobile walker = null, bool ignoreMobiles = false
    )
    {
        var buried = !map.CanFit(p.X, p.Y, p.Z, 16, false, false);

        for (var r = 0; r <= radius; r++)
        {
            for (var dx = -r; dx <= r; dx++)
            {
                for (var dy = -r; dy <= r; dy++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                    {
                        continue; // Only the ring at distance r
                    }

                    var x = p.X + dx;
                    var y = p.Y + dy;

                    if (x < 0 || y < 0 || x >= map.Width || y >= map.Height)
                    {
                        continue;
                    }

                    int z;
                    if (StandableAt(map, x, y, p.Z - 15, p.Z + 15, p.Z, ignoreMobiles, out z) &&
                        (walker == null || CanLeave(walker, map, new Point3D(x, y, z))))
                    {
                        spot = new Point3D(x, y, z);
                        return true;
                    }

                    var landZ = map.GetAverageZ(x, y);
                    if (StandableAt(map, x, y, landZ - 20, landZ + 40, landZ, ignoreMobiles, out z) &&
                        (buried || Math.Abs(z - p.Z) <= 15) &&
                        (walker == null || CanLeave(walker, map, new Point3D(x, y, z))))
                    {
                        spot = new Point3D(x, y, z);
                        return true;
                    }
                }
            }
        }

        spot = default;
        return false;
    }

    /// <summary>
    /// Map.CanSpawnMobile over <paramref name="minZ"/>..<paramref name="maxZ"/> (lowest surface first,
    /// as its four-argument form). With <paramref name="ignoreMobiles"/>, a tile that fails only for
    /// something transient is tried again without mobiles (Map.CanFit), the surface nearest
    /// <paramref name="preferredZ"/> first.
    /// </summary>
    /// <summary>Whether a mobile could stand at x, y within <paramref name="band"/> Z of <paramref name="z0"/> if no mobile stood there (BotSpots rings).</summary>
    internal static bool StandableIgnoringMobiles(Map map, int x, int y, int z0, int band, out int z) =>
        StandableAt(map, x, y, z0 - band, z0 + band, z0, true, out z);

    private static bool StandableAt(Map map, int x, int y, int minZ, int maxZ, int preferredZ, bool ignoreMobiles, out int z)
    {
        if (map.CanSpawnMobile(x, y, minZ, maxZ, false, false, out z, out var reason))
        {
            return true;
        }

        if (!ignoreMobiles || (reason & SpawnFailureReason.TransientBlocker) == 0)
        {
            return false;
        }

        for (var d = 0; d <= maxZ - minZ; d++)
        {
            if (preferredZ - d >= minZ && map.CanFit(x, y, preferredZ - d, 16, false, false, true))
            {
                z = preferredZ - d;
                return true;
            }

            if (d > 0 && preferredZ + d <= maxZ && map.CanFit(x, y, preferredZ + d, 16, false, false, true))
            {
                z = preferredZ + d;
                return true;
            }
        }

        return false;
    }

    // A spot is usable when a tile this far from it (in a straight line) can be walked to,
    // through doors the walker may open but never a locked one: that tells a sealed pocket, a
    // closed-off nook or a room whose only exits are locked from a place a bot can leave.
    private const int LeaveDistanceTiles = 12;
    private const int LeaveSearchTiles = 20;

    // A search that has seen this many tiles is in a big open area, not a closed room. No room
    // within LeaveDistanceTiles of the start can hold this many (23 x 23 = 529).
    private const int MaxLeaveTiles = 600;

    // Reused by every CanLeave call: game logic is single-threaded. A depth-first walk that
    // tries the direction leading away from the start first: on open ground it heads straight
    // out (about one movement check per tile); a closed room is still searched in full. The
    // stack is never deeper than the tiles seen.
    private static readonly Point3D[] _leaveStack = new Point3D[MaxLeaveTiles + 1];
    private static readonly byte[] _leaveTried = new byte[MaxLeaveTiles + 1];

    // Turns tried at each tile, relative to the direction away from the start: straight on, then
    // 45 degrees either way, and so on, and back last.
    private static readonly int[] LeaveTurns = { 0, 1, 7, 2, 6, 3, 5, 4 };
    private static readonly HashSet<int> _leaveSeen = new();

    /// <summary>
    /// Can <paramref name="walker"/> walk away from <paramref name="p"/>? A search with
    /// ModernUO's own movement rules (the ones real steps use) must reach a tile
    /// LeaveDistanceTiles away. A closed door the walker may open (BotDoors.MayOpen) counts as
    /// open; a locked door, or another's house door, is a wall.
    /// <see cref="Map.CanSpawnMobile(int, int, int, int, bool, bool, out int)"/> only says a
    /// mobile fits; a tile inside a building's wall or a sealed nook fits too.
    /// </summary>
    internal static bool CanLeave(Mobile walker, Map map, Point3D p)
    {
        if (walker == null || map == null || map == Map.Internal)
        {
            return false;
        }

        _leaveSeen.Clear();
        _leaveSeen.Add(LeaveKey(p, p));
        _leaveStack[0] = p;
        _leaveTried[0] = 0;
        var top = 0;

        try
        {
            while (top >= 0)
            {
                var at = _leaveStack[top];

                if (_leaveTried[top] >= LeaveTurns.Length)
                {
                    top--;
                    continue;
                }

                var away = at == p ? Direction.North : Utility.GetDirection(p, at);
                var d = (Direction)(((int)away + LeaveTurns[_leaveTried[top]++]) & 7);

                if (!TryLeaveStep(walker, map, at, d, out var next))
                {
                    continue;
                }

                var dist = Math.Max(Math.Abs(next.X - p.X), Math.Abs(next.Y - p.Y));

                if (dist > LeaveSearchTiles || !_leaveSeen.Add(LeaveKey(p, next)))
                {
                    continue;
                }

                if (dist >= LeaveDistanceTiles || _leaveSeen.Count >= MaxLeaveTiles)
                {
                    return true;
                }

                top++;
                _leaveStack[top] = next;
                _leaveTried[top] = 0;
            }

            return false;
        }
        finally
        {
            _leaveSeen.Clear();
        }
    }

    /// <summary>One step of the CanLeave search: a normal step, or into the doorway of a closed door the walker may open.</summary>
    private static bool TryLeaveStep(Mobile walker, Map map, Point3D at, Direction d, out Point3D next)
    {
        var x = at.X;
        var y = at.Y;
        Movement.Movement.Offset(d, ref x, ref y);

        if (Movement.Movement.CheckMovement(walker, map, at, d, out var z))
        {
            next = new Point3D(x, y, z);
            return true;
        }

        if (BotConfig.OpenDoors && BotDoors.ClosedDoorAt(map, x, y, at.Z) is { } door && BotDoors.MayOpen(walker, door))
        {
            next = new Point3D(x, y, door.Z);
            return true;
        }

        next = default;
        return false;
    }

    // Tiles within LeaveSearchTiles of the start, as one int.
    private static int LeaveKey(Point3D start, Point3D p) =>
        (p.X - start.X + LeaveSearchTiles) * (2 * LeaveSearchTiles + 1) + (p.Y - start.Y + LeaveSearchTiles);

    /// <summary>A standable spot at a random spawn point that applies to <paramref name="map"/>.</summary>
    internal static bool TryPickSpawnSpot(Map map, out Point3D spot, Mobile walker = null)
    {
        var points = new List<SpawnPoint>();
        foreach (var sp in SpawnPoints)
        {
            var both = BotConfig.IsBoth(sp.Map) && BotConfig.IsBothFacet(map.Name) && BotConfig.IsListedFacet(map.Name);

            if (both || sp.Map.Equals(map.Name, StringComparison.OrdinalIgnoreCase))
            {
                points.Add(sp);
            }
        }

        // Random order, so rescued/re-homed bots spread over the towns.
        for (var i = points.Count - 1; i > 0; i--)
        {
            var j = Utility.Random(i + 1);
            (points[i], points[j]) = (points[j], points[i]);
        }

        foreach (var sp in points)
        {
            if (TryFindSpot(map, sp.X, sp.Y, sp.Z, sp.Radius, out spot, walker))
            {
                return true;
            }
        }

        spot = default;
        return false;
    }

    private static Map ParseMap(string name)
    {
        try
        {
            return Map.Parse(name);
        }
        catch
        {
            return BotConfig.DefaultFacet;
        }
    }

    // ---- Populate -----------------------------------------------------------------

    /// <summary>
    /// Create up to <paramref name="count"/> bots. If <paramref name="here"/> is given they
    /// spawn around that mobile. Otherwise they are spread over the spawn points, or, with
    /// shardfolk.autoPopulateFacets set, each goes to the facet furthest below its target.
    /// Returns how many were actually created.
    /// </summary>
    public static int Populate(int count, Mobile here = null, int hereRadius = 12)
    {
        var created = 0;
        var failures = 0;

        // Only spawn points on facets bots live on (BotConfig.Facets).
        var points = SpawnPoints.FindAll(sp =>
            BotConfig.IsBoth(sp.Map) ? BotConfig.ListedBothFacets.Length > 0 : BotConfig.IsListedFacet(sp.Map));

        if (here == null && points.Count == 0)
        {
            logger.Warning(
                "Shardfolk: no spawn points on the facets in shardfolk.facets ({Facets}); add them with [BotAddTownSpawns or [BotAddSpawn",
                string.Join(", ", BotConfig.Facets)
            );
            return 0;
        }

        var targets = here == null ? FacetTargets : null;
        Dictionary<string, List<SpawnPoint>> pointsOn = null;
        Dictionary<string, int> botsOn = null;

        if (targets?.Count > 0)
        {
            pointsOn = new Dictionary<string, List<SpawnPoint>>(StringComparer.OrdinalIgnoreCase);
            botsOn = BotManager.BotsPerHomeFacet();

            foreach (var (facet, _) in targets)
            {
                var list = points.FindAll(sp => BotConfig.AppliesOn(sp.Map, facet));

                if (list.Count == 0)
                {
                    WarnNoSpawnPoints(facet);
                    continue;
                }

                pointsOn[facet] = list;
            }

            if (pointsOn.Count == 0)
            {
                return 0;
            }
        }

        while (created < count && BotManager.BotCount < BotConfig.MaxBots && failures < count * 3 + 10)
        {
            Map map;
            Point3D spot;
            string where;

            if (here != null)
            {
                map = here.Map;
                where = "your location";

                if (map == null || !TryFindSpot(map, here.X, here.Y, here.Z, hereRadius, out spot))
                {
                    failures++;
                    continue;
                }
            }
            else
            {
                SpawnPoint sp;
                string facet;

                if (pointsOn != null)
                {
                    facet = FurthestBelowTarget(targets, pointsOn, botsOn);
                    var list = pointsOn[facet];
                    sp = list[Utility.Random(list.Count)];
                }
                else
                {
                    sp = points[Utility.Random(points.Count)];

                    // CPU cost is per bot, not per facet, so "Both" picks either at random.
                    var both = BotConfig.ListedBothFacets;
                    facet = BotConfig.IsBoth(sp.Map) ? both[Utility.Random(both.Length)] : sp.Map;
                }

                map = ParseMap(facet);
                where = sp.Label;

                if (!TryFindSpot(map, sp.X, sp.Y, sp.Z, sp.Radius, out spot))
                {
                    failures++;

                    if (failures == 1 || failures % 10 == 0)
                    {
                        logger.Warning("Shardfolk: spawn point '{Label}' ({X},{Y}) has no valid tile; edit spawnpoints.json", sp.Label, sp.X, sp.Y);
                    }

                    continue;
                }
            }

            var female = Utility.RandomBool();
            var template = PickJob();

            var profile = BotManager.SpawnBot(
                MakeName(female),
                template.Job,
                map,
                spot,
                female,
                template
            );

            if (profile != null)
            {
                created++;

                if (botsOn != null)
                {
                    botsOn[profile.HomeMap] = botsOn.GetValueOrDefault(profile.HomeMap) + 1;
                }

                logger.Debug("Shardfolk: spawned {Name} ({Job}) at {Where}", profile.Name, profile.Job, where);
            }
            else
            {
                failures++;
            }
        }

        // Save once for the whole batch rather than once per bot.
        BotManager.SaveProfiles();

        return created;
    }

    // The facet with the largest shortfall (target minus bots living there); ties go to the
    // one listed first.
    private static string FurthestBelowTarget(
        List<(string Facet, int Target)> targets, Dictionary<string, List<SpawnPoint>> pointsOn, Dictionary<string, int> botsOn
    )
    {
        string best = null;
        var bestGap = int.MinValue;

        foreach (var (facet, target) in targets)
        {
            if (!pointsOn.ContainsKey(facet))
            {
                continue;
            }

            var gap = target - botsOn.GetValueOrDefault(facet);

            if (gap > bestGap)
            {
                best = facet;
                bestGap = gap;
            }
        }

        return best;
    }

    private static List<(string Facet, int Target)> _facetTargets;
    private static HashSet<string> _warnedNoSpawnPoints;

    private static void WarnNoSpawnPoints(string facet)
    {
        if ((_warnedNoSpawnPoints ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase)).Add(facet))
        {
            logger.Warning(
                "Shardfolk: no spawn points on {Facet}, so shardfolk.autoPopulateFacets puts no bots there; add them with [BotAddTownSpawns",
                facet
            );
        }
    }

    /// <summary>
    /// shardfolk.autoPopulateFacets as (facet, target) pairs, facet names as the maps spell
    /// them. Entries that are malformed, name no map, or a facet not in shardfolk.facets are
    /// left out with a warning. Empty when the setting is empty. Read once the maps exist.
    /// </summary>
    internal static List<(string Facet, int Target)> FacetTargets
    {
        get
        {
            if (_facetTargets != null)
            {
                return _facetTargets;
            }

            var list = new List<(string, int)>();

            foreach (var entry in BotConfig.AutoPopulateFacets)
            {
                var eq = entry.IndexOf('=');
                Map map = null;

                if (eq <= 0 || !int.TryParse(entry.AsSpan(eq + 1).Trim(), out var target) || target < 0)
                {
                    logger.Warning("Shardfolk: shardfolk.autoPopulateFacets entry '{Entry}' is not <facet>=<count>; ignored", entry);
                    continue;
                }

                if (!Map.TryParse(entry[..eq].Trim(), null, out map) || map == null || map == Map.Internal)
                {
                    logger.Warning("Shardfolk: shardfolk.autoPopulateFacets entry '{Entry}' names no facet; ignored", entry);
                    continue;
                }

                if (!BotConfig.IsListedFacet(map.Name))
                {
                    logger.Warning(
                        "Shardfolk: shardfolk.autoPopulateFacets names {Facet}, which is not in shardfolk.facets; ignored",
                        map.Name
                    );
                    continue;
                }

                if (list.Exists(t => t.Item1 == map.Name))
                {
                    logger.Warning("Shardfolk: shardfolk.autoPopulateFacets names {Facet} twice; the first one counts", map.Name);
                    continue;
                }

                list.Add((map.Name, target));
            }

            return _facetTargets = list;
        }
    }

    /// <summary>Called at start-up: top the population up to shardfolk.autoPopulateFacets, or
    /// else to BotConfig.AutoPopulateTarget.</summary>
    public static void TopUp()
    {
        if (BotConfig.AutoPopulateFacets.Length > 0)
        {
            TopUpFacets();
            return;
        }

        var target = Math.Min(BotConfig.AutoPopulateTarget, BotConfig.MaxBots);

        if (BotConfig.MaxActiveBots > 0)
        {
            target = Math.Min(target, BotConfig.MaxActiveBots);
        }

        var missing = target - BotManager.BotCount;

        if (missing > 0)
        {
            var made = Populate(missing);
            logger.Information("Shardfolk: auto-populated {Made}/{Missing} bots (target {Target})", made, missing, target);
        }
    }

    private static void TopUpFacets()
    {
        if (BotConfig.AutoPopulateTarget > 0)
        {
            logger.Information("Shardfolk: shardfolk.autoPopulateFacets is set, so shardfolk.autoPopulateTarget is not used");
        }

        var targets = FacetTargets;
        var botsOn = BotManager.BotsPerHomeFacet();
        var missing = 0;

        // Only facets that can take bots count, or the rest would go over the others' targets.
        foreach (var (facet, target) in targets)
        {
            if (SpawnPoints.Exists(sp => BotConfig.AppliesOn(sp.Map, facet)))
            {
                missing += Math.Max(0, target - botsOn.GetValueOrDefault(facet));
            }
            else if (botsOn.GetValueOrDefault(facet) < target)
            {
                WarnNoSpawnPoints(facet);
            }
        }

        missing = Math.Min(missing, BotConfig.MaxBots - BotManager.BotCount);

        if (BotConfig.MaxActiveBots > 0)
        {
            missing = Math.Min(missing, BotConfig.MaxActiveBots - BotManager.BotCount);
        }

        if (missing <= 0)
        {
            return;
        }

        var made = Populate(missing);
        botsOn = BotManager.BotsPerHomeFacet();

        var parts = new List<string>(targets.Count);
        foreach (var (facet, target) in targets)
        {
            parts.Add($"{facet} {botsOn.GetValueOrDefault(facet)}/{target}");
        }

        logger.Information("Shardfolk: auto-populated {Made}/{Missing} bots ({Facets})", made, missing, string.Join(", ", parts));
    }

    // ---- Names --------------------------------------------------------------------

    private static readonly string[] MaleNames =
    {
        "Aldric", "Brant", "Corin", "Dunstan", "Edmund", "Faolan", "Gareth", "Hadrian", "Ivor", "Jarek",
        "Kellan", "Lothar", "Marcus", "Nolan", "Osric", "Percival", "Quinn", "Roderick", "Silas", "Tobias",
        "Ulric", "Varian", "Wystan", "Xander", "Yorick", "Zane", "Alaric", "Bram", "Cedric", "Doran",
        "Elias", "Finn", "Gideon", "Harlan", "Iain", "Joren", "Kieran", "Leif", "Magnus", "Neville"
    };

    private static readonly string[] FemaleNames =
    {
        "Adela", "Brenna", "Cora", "Daria", "Elara", "Freya", "Gwen", "Helena", "Isolde", "Jessa",
        "Kira", "Lyra", "Mira", "Nessa", "Ophelia", "Petra", "Rhea", "Sable", "Thea", "Una",
        "Vera", "Willow", "Ysolde", "Zara", "Annika", "Bryn", "Cassia", "Dara", "Eira", "Fiona",
        "Greta", "Hilde", "Ingrid", "Jora", "Kaia", "Lena", "Maeve", "Nora", "Orla", "Rowan"
    };

    // Optional surnames/epithets. UO players often have plain names, so these are only
    // added to some bots (see MakeName).
    private static readonly string[] Surnames =
    {
        "Ironhand", "Blackwood", "Stormwind", "Greaves", "Thorne", "Ashford", "Hollow", "Marsh",
        "Fletcher", "Cooper", "Wainwright", "Holt", "Draycott", "Merrow", "Kettle", "Rook"
    };

    private static string MakeName(bool female)
    {
        var first = female ? FemaleNames : MaleNames;

        for (var i = 0; i < 25; i++)
        {
            var name = first[Utility.Random(first.Length)];

            // ~40% get a surname, which also makes duplicates much less likely.
            if (Utility.Random(100) < 40)
            {
                name += " " + Surnames[Utility.Random(Surnames.Length)];
            }

            if (!BotManager.NameInUse(name))
            {
                return name;
            }
        }

        // Ran out of unused combinations: add a number so it is still unique.
        return first[Utility.Random(first.Length)] + Utility.RandomMinMax(2, 99);
    }

    // ---- Jobs ---------------------------------------------------------------------

    // Extra quirks mixed into every persona so two blacksmiths don't sound identical.
    // This is cheap and makes a big difference to how varied the LLM's replies feel.
    private static readonly string[] Quirks =
    {
        "Tends to complain about the weather.",
        "Brags about a rare item they once found.",
        "Is a little superstitious.",
        "Misses the old days of the game.",
        "Is always short of gold and says so.",
        "Loves to gossip about other players.",
        "Is blunt and a bit sarcastic.",
        "Is very polite, almost formal.",
        "Often loses their train of thought.",
        "Asks people if they know where to find a bargain."
    };

    private static readonly JobTemplate[] Jobs =
    {
        new()
        {
            // Keep below every other job's Weight: socialite is the rarest job.
            Job = "socialite", Weight = 3, MinChat = 55, MaxChat = 85, MinGold = 800, MaxGold = 4000,
            Personas = new[]
            {
                "A chatty townsperson who spends the day hanging around the bank and the tavern, trading news.",
                "A friendly newcomer who is still learning the world and asks others for advice.",
                "A veteran who likes giving unasked-for tips about dungeons and monsters."
            },
            Skills = new[] { (SkillName.Musicianship, 50.0), (SkillName.Peacemaking, 40.0) },
            Str = (25, 40), Dex = (35, 50), Int = (45, 65), // Bard: light, quick, sharp
            Wants = new[] { "Robe", "Hat", "Cloak" }
        },
        new()
        {
            Job = "crafter", Weight = 20, MinChat = 30, MaxChat = 60, MinGold = 1500, MaxGold = 6000,
            // Personas, skills, stats and wants come from the speciality (BotCrafting.Specs); these are a blacksmith's.
            Personas = new[] { "A blacksmith who takes pride in their work and complains about the price of ingots." },
            Skills = new[] { (SkillName.Blacksmith, 75.0), (SkillName.Mining, 60.0), (SkillName.ArmsLore, 60.0) },
            Str = (60, 80), Dex = (30, 45), Int = (30, 45), // Smithing and mining train Str
            Wants = new[] { "Ingot" }
        },
        new()
        {
            Job = "merchant", Weight = 15, MinChat = 35, MaxChat = 65, MinGold = 5000, MaxGold = 20000,
            Personas = new[]
            {
                "A shrewd trader who is always hunting for a bargain to resell at a profit.",
                "A collector who only buys rare and unusual items and haggles over everything."
            },
            Skills = new[] { (SkillName.ItemID, 60.0), (SkillName.ArmsLore, 55.0) },
            Str = (25, 40), Dex = (25, 40), Int = (55, 75), // Lore skills train Int
            Wants = new[] { "Sword", "Mace", "Armor", "Spellbook", "Ring", "Bracelet" }
        },
        new()
        {
            Job = "adventurer", Weight = 20, MinChat = 30, MaxChat = 60, MinGold = 1000, MaxGold = 8000,
            Personas = new[]
            {
                "A battle-scarred fighter who talks about dungeons and dangerous monsters.",
                "A ranger who prefers the wilderness to towns and speaks plainly."
            },
            Skills = new[]
            {
                (SkillName.Swords, 70.0), (SkillName.Tactics, 70.0), (SkillName.Anatomy, 60.0),
                (SkillName.Healing, 60.0), (SkillName.Parry, 50.0)
            },
            // Str-heavy warrior. Str covers every level in BotLevels (novice 50 to master 100);
            // the level roll sets it. Str.Min stays above the 45 a mace or metal kite shield needs.
            Str = (50, 100), Dex = (50, 70), Int = (25, 40),
            Wants = new[] { "Sword", "Armor", "Shield", "Potion" }
        },
        new()
        {
            Job = "mage", Weight = 10, MinChat = 30, MaxChat = 65, MinGold = 1000, MaxGold = 8000,
            Personas = new[]
            {
                "A confident mage who is a little arrogant about their spells.",
                "A bookish scholar of the arcane who quotes spell theory to anyone who will listen.",
                "A wandering battle mage who prefers a good lightning bolt to a long conversation.",
                "A nervous apprentice mage, always counting their reagents."
            },
            Skills = new[]
            {
                (SkillName.Magery, 75.0), (SkillName.EvalInt, 70.0), (SkillName.Meditation, 65.0),
                (SkillName.MagicResist, 50.0), (SkillName.Wrestling, 40.0)
            },
            // Int-heavy caster. Int covers every level in BotLevels (55 to 95); the level roll
            // sets it. Str.Min is above what full leather needs (25 Str).
            Str = (35, 50), Dex = (25, 40), Int = (55, 95),
            Wants = new[]
            {
                "BlackPearl", "Bloodmoss", "Garlic", "Ginseng", "MandrakeRoot", "Nightshade",
                "SpidersSilk", "SulfurousAsh", "Spellbook", "Scroll", "Robe"
            }
        },
        new()
        {
            Job = "miner", Weight = 10, MinChat = 15, MaxChat = 40, MinGold = 500, MaxGold = 3000,
            Personas = new[]
            {
                "A quiet miner who speaks in short sentences and cares mostly about ore prices."
            },
            Skills = new[] { (SkillName.Mining, 75.0), (SkillName.Lumberjacking, 50.0) },
            Str = (70, 90), Dex = (30, 45), Int = (20, 35), // Mining and lumberjacking train Str
            Wants = new[] { "Pickaxe", "Shovel", "Boots" }
        },
        new()
        {
            Job = "builder", Weight = 5, MinChat = 25, MaxChat = 55, MinGold = 50000, MaxGold = 120000, // Must cover BotConfig.HouseDeedCost
            Personas = new[]
            {
                "A wealthy settler saving up for a house and often asking where there is good land."
            },
            Skills = new[] { (SkillName.Carpentry, 65.0) },
            Str = (50, 70), Dex = (35, 50), Int = (35, 50), // Carpentry trains Str, then Dex
            Wants = new[] { "Boards", "Hammer" }
        }
    };

    /// <summary>True unless the job is listed in BotConfig.DisabledJobs. A disabled job is never
    /// picked for a new bot; existing bots keep it, and every job still falls back to
    /// socialite behaviour (BotJobs.PlanSocialite) when it has nothing to do.</summary>
    public static bool IsJobEnabled(string job) =>
        !Array.Exists(BotConfig.DisabledJobs, d => d.Equals(job, StringComparison.OrdinalIgnoreCase));

    /// <summary>The first enabled job, for [BotCreate without a job.</summary>
    public static string DefaultJob
    {
        get
        {
            foreach (var j in Jobs)
            {
                if (IsJobEnabled(j.Job))
                {
                    return j.Job;
                }
            }

            return Jobs[0].Job;
        }
    }

    private static JobTemplate PickJob()
    {
        var total = 0;

        foreach (var j in Jobs)
        {
            if (IsJobEnabled(j.Job))
            {
                total += j.Weight;
            }
        }

        // Every job disabled: fall back to the full list rather than spawn nothing.
        var all = total == 0;

        if (all)
        {
            foreach (var j in Jobs)
            {
                total += j.Weight;
            }
        }

        var roll = Utility.Random(total);

        foreach (var j in Jobs)
        {
            if (!all && !IsJobEnabled(j.Job))
            {
                continue;
            }

            if (roll < j.Weight)
            {
                return j;
            }

            roll -= j.Weight;
        }

        return Jobs[0];
    }

    /// <summary>Finds a template by job name, or null (used by [BotCreate for a custom job).</summary>
    /// <summary>The job names bots can have, for messages: "socialite, crafter, ...".</summary>
    public static string JobNames => string.Join(", ", Array.ConvertAll(Jobs, j => j.Job));

    private static string[] _jobList;

    /// <summary>The job names, in template order (the [Bots panel's job picker).</summary>
    internal static string[] JobList => _jobList ??= Array.ConvertAll(Jobs, j => j.Job);

    public static JobTemplate FindJob(string job)
    {
        foreach (var j in Jobs)
        {
            if (j.Job.Equals(job, StringComparison.OrdinalIgnoreCase))
            {
                return j;
            }
        }

        return null;
    }

    /// <summary>Fills a profile and body from a template. Called by BotManager.SpawnBot.</summary>
    public static void ApplyTemplate(JobTemplate t, BotProfile profile, PlayerMobile body)
    {
        // A crafter's speciality: the one asked for ([BotCreate), else rolled by crafterMix among the
        // trades it can buy a tool for near home. With crafterSpecialities off a new crafter is a
        // blacksmith with none, so turning it on later upgrades it too.
        CraftSpec spec = null;

        if (BotCrafting.IsCrafter(profile))
        {
            spec = BotCrafting.Find(profile.Speciality) ?? BotCrafting.RollNew(BotCrafting.HomeMapOf(profile), BotCrafting.HomeOf(profile));
            profile.Speciality = profile.Speciality != null || BotConfig.CrafterSpecialities ? spec.Name : null;
            profile.SpecialityChecked = profile.Speciality != null;
        }

        var personas = spec?.Personas ?? t.Personas;
        profile.Persona = personas[Utility.Random(personas.Length)] + " " + Quirks[Utility.Random(Quirks.Length)];
        profile.Chattiness = Utility.RandomMinMax(t.MinChat, t.MaxChat);
        profile.WantList = new List<string>(spec?.Wants ?? t.Wants);

        foreach (var (skill, value) in spec != null ? SpecSkills(spec) : t.Skills)
        {
            // +/- 10 so no two bots of the same job are identical.
            body.Skills[skill].Base = Math.Clamp(value + Utility.RandomMinMax(-10, 10), 30.0, BotLevels.MaxStartSkill);
        }

        var gold = Utility.RandomMinMax(t.MinGold, t.MaxGold);
        profile.GoldReserve = gold / 4;

        // Starting gold comes from the template, not the generic 2000 in CreateBody.
        body.Backpack?.DropItem(new Items.Gold(gold));

        var (strRange, dexRange, intRange) = StatRanges(profile, t);
        ApplyStats(
            body,
            Utility.RandomMinMax(strRange.Min, strRange.Max),
            Utility.RandomMinMax(dexRange.Min, dexRange.Max),
            Utility.RandomMinMax(intRange.Min, intRange.Max)
        );

        // Levelled jobs: the roll sets the main skills and stat (a fresh body, so it is filled up again).
        if (BotLevels.Roll(t.Job, (uint)Utility.Random(int.MaxValue), spec?.Id ?? CrafterSpeciality.Blacksmith) is { } roll)
        {
            ApplyLevel(roll, profile, body);
            body.Hits = body.HitsMax;
            body.Stam = body.StamMax;
            body.Mana = body.ManaMax;
        }
    }

    /// <summary>
    /// Sets a bot's skills and main stat from a level roll (BotLevels), lowering them if the roll
    /// says so, and records the roll on the profile. Adventurers: every weapon skill but the rolled
    /// one goes to 0 (a re-rolled swordsman's Swords moves to the rolled skill), and Tactics is set.
    /// The other stats are kept within the job's template range, so the total stays under the cap.
    /// Hits, stamina and mana are not refilled.
    /// </summary>
    public static void ApplyLevel(LevelRoll roll, BotProfile profile, PlayerMobile body)
    {
        if (roll == null)
        {
            return;
        }

        var job = profile.Job.ToLowerInvariant();
        var skills = body.Skills;

        if (job == "adventurer")
        {
            foreach (var s in BotLevels.WeaponSkills)
            {
                if (s != roll.MainSkill)
                {
                    skills[s].Base = 0;
                }
            }

            skills[SkillName.Tactics].Base = roll.Tactics;
        }

        // A crafter keeps only its speciality's skills among the crafting ones.
        if (job == "crafter")
        {
            foreach (var s in BotCrafting.CrafterSkills)
            {
                if (s != roll.MainSkill && Array.FindIndex(roll.Sides, x => x.Skill == s) < 0)
                {
                    skills[s].Base = 0;
                }
            }
        }

        skills[roll.MainSkill].Base = roll.MainValue;

        foreach (var (skill, value) in roll.Sides)
        {
            skills[skill].Base = value;
        }

        int str = body.RawStr, dex = body.RawDex, intel = body.RawInt;

        if (FindJob(profile.Job) is { } t)
        {
            var (s1, d1, i1) = StatRanges(profile, t);
            str = Math.Clamp(str, s1.Min, s1.Max);
            dex = Math.Clamp(dex, d1.Min, d1.Max);
            intel = Math.Clamp(intel, i1.Min, i1.Max);
        }

        if (job == "adventurer")
        {
            str = roll.MainStat;
        }
        else if (job == "mage")
        {
            intel = roll.MainStat;
        }

        TrimToCap(body, ref str, ref dex, ref intel);
        body.RawStr = str;
        body.RawDex = dex;
        body.RawInt = intel;

        profile.OutfitLevel = roll.Level;
        profile.MainSkill = roll.MainSkill.ToString();
    }

    /// <summary>A job's starting stat ranges; a crafter's are its speciality's.</summary>
    internal static ((int Min, int Max) Str, (int Min, int Max) Dex, (int Min, int Max) Int) StatRanges(BotProfile p, JobTemplate t) =>
        BotCrafting.IsCrafter(p) && BotCrafting.Find(p.Speciality) is { } s ? (s.Str, s.Dex, s.Int) : (t.Str, t.Dex, t.Int);

    /// <summary>A crafter speciality's starting skills before its level roll: main 75, sides 55.</summary>
    private static (SkillName, double)[] SpecSkills(CraftSpec spec)
    {
        var skills = new (SkillName, double)[1 + spec.Sides.Length];
        skills[0] = (spec.Main, 75.0);

        for (var i = 0; i < spec.Sides.Length; i++)
        {
            skills[i + 1] = (spec.Sides[i], 55.0);
        }

        return skills;
    }

    /// <summary>Moves the bot's stats into its job's ranges (a crafter's: its speciality's), under the stat cap.</summary>
    public static void FitStats(BotProfile profile, PlayerMobile body)
    {
        if (FindJob(profile.Job) is not { } t)
        {
            return;
        }

        var (s, d, i) = StatRanges(profile, t);
        var str = Math.Clamp(body.RawStr, s.Min, s.Max);
        var dex = Math.Clamp(body.RawDex, d.Min, d.Max);
        var intel = Math.Clamp(body.RawInt, i.Min, i.Max);
        TrimToCap(body, ref str, ref dex, ref intel);
        body.RawStr = str;
        body.RawDex = dex;
        body.RawInt = intel;
    }

    /// <summary>
    /// Raises any stat below the minimum of the bot's job range up to it (bodies made before
    /// bots had stats start at 0). Never lowers a stat, never exceeds the body's stat cap, and
    /// does nothing for a job without a template. Returns true if anything changed.
    /// </summary>
    public static bool RaiseStatsToJob(BotProfile profile, PlayerMobile body)
    {
        var t = FindJob(profile.Job);

        if (t == null)
        {
            return false;
        }

        var (strRange, dexRange, intRange) = StatRanges(profile, t);
        var str = Math.Max(body.RawStr, strRange.Min);
        var dex = Math.Max(body.RawDex, dexRange.Min);
        var intel = Math.Max(body.RawInt, intRange.Min);

        if (str == body.RawStr && dex == body.RawDex && intel == body.RawInt)
        {
            return false;
        }

        // Only the raises are trimmed to fit the cap; a stat already above its minimum stays.
        var room = body.StatCap - (body.RawStr + body.RawDex + body.RawInt);
        str = body.RawStr + Raise(str - body.RawStr, ref room);
        dex = body.RawDex + Raise(dex - body.RawDex, ref room);
        intel = body.RawInt + Raise(intel - body.RawInt, ref room);

        if (str == body.RawStr && dex == body.RawDex && intel == body.RawInt)
        {
            return false;
        }

        ApplyStats(body, str, dex, intel);
        return true;
    }

    private static int Raise(int wanted, ref int room)
    {
        var given = Math.Clamp(wanted, 0, Math.Max(room, 0));
        room -= given;
        return given;
    }

    /// <summary>Lowers the largest stat first until the total fits the body's stat cap, so the
    /// job's main stat keeps its lead.</summary>
    private static void TrimToCap(PlayerMobile body, ref int str, ref int dex, ref int intel)
    {
        while (str + dex + intel > body.StatCap)
        {
            if (str >= dex && str >= intel)
            {
                str--;
            }
            else if (dex >= intel)
            {
                dex--;
            }
            else
            {
                intel--;
            }
        }
    }

    /// <summary>Sets the raw stats, trimmed to the body's stat cap, then fills hits, stamina and mana.</summary>
    private static void ApplyStats(PlayerMobile body, int str, int dex, int intel)
    {
        TrimToCap(body, ref str, ref dex, ref intel);

        body.RawStr = str;
        body.RawDex = dex;
        body.RawInt = intel;

        // A ghost stays a ghost; it is filled up when resurrected.
        if (body.Alive)
        {
            body.Hits = body.HitsMax;
            body.Stam = body.StamMax;
            body.Mana = body.ManaMax;
        }
    }
}
