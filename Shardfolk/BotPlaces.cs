// =====================================================================================
//  Shardfolk / BotPlaces.cs
//
//  Where "the bank", "the blacksmith", "Minoc" or "Despise" is for a bot asked to lead the way,
//  whether the way there is one it may walk with a player, and real directions for when it is
//  not: the compass direction, a rough distance and a landmark on the road there. Canned text,
//  from the facet's waypoints, regions, NPCs and road graph.
//
//  Guards: a guide walk stays where guards are, but may end up to ShopTilesOutside tiles
//  outside them for a bot's shop (houses cannot stand inside), and may leave them altogether
//  only for a dungeon entrance, never going in.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Mobiles;
using Server.Regions;

namespace Server.Shardfolk;

public enum BotPlaceKind
{
    /// <summary>A town, a bank or another named spot.</summary>
    Spot,

    /// <summary>An NPC.</summary>
    Npc,

    /// <summary>A bot's shop house.</summary>
    Shop,

    /// <summary>A dungeon, by its entrance outside.</summary>
    Dungeon,

    /// <summary>A dungeon with no known entrance: directions only.</summary>
    DungeonInside
}

/// <summary>A place a bot can lead to. <paramref name="Range"/> = how near counts as there.</summary>
public readonly record struct BotPlace(string Name, Map Map, Point3D Location, int Range, BotPlaceKind Kind);

/// <summary>Whether a guide walk can be made, and how long it is.</summary>
public enum BotWay
{
    Open,

    /// <summary>It leads out of the guards farther than the place allows.</summary>
    Unguarded,

    /// <summary>It takes longer than GuideMaxMs.</summary>
    TooFar,

    /// <summary>No road found.</summary>
    NoRoad
}

public static class BotPlaces
{
    /// <summary>How far outside a guarded region a guide walk to a bot's shop may go.</summary>
    public const int ShopTilesOutside = 25;

    /// <summary>The longest a guide walk may take.</summary>
    public const int GuideMaxMs = 10 * 60 * 1000;

    // A guide walk's time: this much for each step of the route (a step is one think, 400 ms by
    // default; the rest is for waiting), and this much on top.
    private const int GuideMsPerStep = 600;
    private const int GuideSlackMs = 60_000;

    // How far a bot looks for an NPC it is asked for.
    private const int NpcRange = 150;

    // Farther than this, a place without a route on the road graph is not tried.
    private const int NoRouteTiles = 36;

    // Felucca and Trammel hold the Lost Lands and the dungeons east of this column: no road leads there.
    private const int LostLandsX = 5120;

    // A landmark is this near the road, and this far from both the asker and the place.
    private const int LandmarkTiles = 25;
    private const int LandmarkMinTiles = 40;

    private static readonly (string[] Words, Predicate<Mobile> Is)[] Npcs =
    {
        (["bank", "banker"], m => m is Banker),
        (["healer", "healers"], m => m is BaseHealer and not (EvilHealer or EvilWanderingHealer)),
        (["blacksmith", "smith", "smithy", "forge"], m => m is Blacksmith),
        (["weaponsmith", "weapon", "weapons"], m => m is Weaponsmith),
        (["armorer", "armourer", "armor", "armour"], m => m is Armorer),
        (["tailor", "clothes", "clothing"], m => m is Tailor),
        (["mage", "magic", "reagent", "reagents"], m => m is Mage),
        (["alchemist", "potion", "potions"], m => m is Alchemist),
        (["provisioner", "general", "supplies"], m => m is Provisioner),
        (["carpenter", "woodworker"], m => m is Carpenter),
        (["tinker"], m => m is Tinker),
        (["bowyer", "bow", "bows", "fletcher"], m => m is Bowyer),
        (["jeweler", "jeweller"], m => m is Jeweler),
        (["inn", "innkeeper"], m => m is InnKeeper),
        (["tavern", "pub", "tavernkeeper", "barkeeper", "bar"], m => m is TavernKeeper or Barkeeper),
        (["baker", "bakery"], m => m is Baker),
        (["butcher"], m => m is Butcher),
        (["tanner", "tannery"], m => m is Tanner),
        (["leatherworker", "leather"], m => m is LeatherWorker),
        (["stable", "stables", "stablemaster", "animal trainer"], m => m is AnimalTrainer),
        (["vet", "veterinarian"], m => m is Veterinarian),
        (["scribe", "library"], m => m is Scribe),
        (["mapmaker", "cartographer"], m => m is Mapmaker),
        (["shipwright", "ship", "docks"], m => m is Shipwright),
        (["herbalist"], m => m is Herbalist),
        (["cobbler", "shoemaker"], m => m is Cobbler),
        (["architect"], m => m is Architect),
        (["weaver"], m => m is Weaver),
        (["cook"], m => m is Cook),
        (["fisherman", "fishmonger"], m => m is Fisherman),
        (["farmer"], m => m is Farmer)
    };

    // "your shop" keeps its "your": the add-on that knows shops reads it.
    private static readonly string[] NameOpeners =
    {
        "the", "a", "an", "nearest", "closest", "nearby", "local", "some", "town of", "city of", "entrance to", "entrance of"
    };

    private static readonly string[] NameClosers = { "shop", "store", "house", "dungeon", "entrance", "npc", "vendor", "place", "guild", "shops" };

    /// <summary>"the nearest bank" as "bank": the place a player named, lower case, without its small words.</summary>
    public static string CleanName(string place)
    {
        var t = BotIntent.Normalize(place ?? "");
        bool cut;

        do
        {
            cut = false;

            foreach (var opener in NameOpeners)
            {
                if (t.Length > opener.Length && t[opener.Length] == ' ' && t.StartsWith(opener, StringComparison.Ordinal))
                {
                    t = t[(opener.Length + 1)..];
                    cut = true;
                }
            }
        }
        while (cut);

        return t is "there" or "it" or "him" or "her" or "them" ? "" : t;
    }

    /// <summary>
    /// The place <paramref name="name"/> (from <see cref="CleanName"/>) means to this bot: a place of an
    /// add-on (a bot's shop), a kind of NPC near it, a dungeon's entrance, a waypoint or a town. With
    /// <paramref name="exact"/> the name must be all of it, not just hold it: "I'm looking for a friend from
    /// Minoc" and "looking for leather" ask for no place. Game loop.
    /// </summary>
    public static bool TryFind(BotBrain brain, PlayerMobile bot, string name, out BotPlace place, bool exact = false)
    {
        place = default;
        var map = bot?.Map;

        if (string.IsNullOrEmpty(name) || map == null || map == Map.Internal)
        {
            return false;
        }

        if (BotAddons.FindPlace(brain, name) is { } theirs)
        {
            place = theirs;
            return true;
        }

        return !(exact && Array.IndexOf(GoodsWords, name) >= 0) && TryFindNpc(bot, map, name, out place) || TryFindNamed(map, name, exact, out place);
    }

    // Words for an NPC's shop that are also goods: "looking for potions" is trade talk, "the potion shop" a place.
    private static readonly string[] GoodsWords =
    {
        "weapon", "weapons", "armor", "armour", "clothes", "clothing", "magic", "reagent", "reagents", "potion", "potions", "supplies", "general", "bow", "bows", "leather", "ship"
    };

    /// <summary>True if <paramref name="word"/> is a kind of goods that finds the shop selling it ("potions", "armor").</summary>
    internal static bool IsGoodsWord(string word) => Array.IndexOf(GoodsWords, word) >= 0;

    private static bool TryFindNpc(PlayerMobile bot, Map map, string name, out BotPlace place)
    {
        place = default;
        var word = name;

        foreach (var closer in NameClosers)
        {
            if (word.Length > closer.Length + 1 && word.EndsWith(closer, StringComparison.Ordinal) && word[^(closer.Length + 1)] == ' ')
            {
                word = word[..^(closer.Length + 1)];
                break;
            }
        }

        if (word.EndsWith("'s", StringComparison.Ordinal))
        {
            word = word[..^2];
        }

        foreach (var (words, isIt) in Npcs)
        {
            if (Array.IndexOf(words, word) < 0)
            {
                continue;
            }

            Mobile best = null;
            var bestDist = int.MaxValue;

            foreach (var m in map.GetMobilesInRange<BaseCreature>(bot.Location, NpcRange))
            {
                if (m.Deleted || !isIt(m))
                {
                    continue;
                }

                // One outside the guards (a wandering healer) only if there is no other.
                var d = BotEconomy.Distance(bot.Location, m.Location) + (IsGuarded(map, m.Location) ? 0 : NpcRange * 2);

                if (d < bestDist)
                {
                    best = m;
                    bestDist = d;
                }
            }

            if (best == null)
            {
                return false;
            }

            place = new BotPlace($"the {words[0]}", map, best.Location, 3, BotPlaceKind.Npc);
            return true;
        }

        return false;
    }

    private static bool TryFindNamed(Map map, string name, bool exact, out BotPlace place)
    {
        place = default;

        // A dungeon is its entrance waypoint: the region of that name is its inside.
        Waypoint dungeon = null;

        foreach (var wp in BotWaypoints.All)
        {
            if (wp.Kind.Equals("Dungeon", StringComparison.OrdinalIgnoreCase) && wp.AppliesTo(map) && !string.IsNullOrWhiteSpace(wp.Label) &&
                (exact ? CleanName(wp.Label) == name || CleanName(wp.Label).StartsWith($"{name} ", StringComparison.Ordinal) :
                    BotChat.ContainsWord(name, wp.Label.Trim()) || BotChat.ContainsWord(wp.Label, name)))
            {
                dungeon = wp;
                break;
            }
        }

        if (dungeon != null)
        {
            place = new BotPlace(dungeon.Label.Trim(), map, dungeon.Location, 4, BotPlaceKind.Dungeon);
            return true;
        }

        if (!BotWhere.TryFindPlace(map, name, out var label, out var at, out var inDungeon) || exact && CleanName(label) != name)
        {
            return false;
        }

        place = new BotPlace(label, map, at, 5, inDungeon ? BotPlaceKind.DungeonInside : BotPlaceKind.Spot);
        return true;
    }

    // ---- Guards --------------------------------------------------------------------

    /// <summary>True if <paramref name="p"/> is in a guarded region with its guards on.</summary>
    public static bool IsGuarded(Map map, Point3D p) => BotFight.GuardedAt(map, p) != null;

    /// <summary>True if a guarded region with its guards on is within <paramref name="tiles"/> of <paramref name="p"/>, or holds it.</summary>
    public static bool NearGuarded(Map map, Point3D p, int tiles)
    {
        if (IsGuarded(map, p))
        {
            return true;
        }

        if (map == null || tiles <= 0)
        {
            return false;
        }

        foreach (var region in Region.Regions)
        {
            if (region.Map != map || region is not GuardedRegion g || g.IsDisabled())
            {
                continue;
            }

            foreach (var a in g.Area)
            {
                var dx = Math.Max(Math.Max(a.Start.X - p.X, p.X - (a.End.X - 1)), 0);
                var dy = Math.Max(Math.Max(a.Start.Y - p.Y, p.Y - (a.End.Y - 1)), 0);

                if (Math.Max(dx, dy) <= tiles)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// May a bot on a request for a place of this kind (null = no place: a plain follow, moving off) step
    /// on <paramref name="p"/>? Never into a dungeon.
    /// </summary>
    public static bool MayWalk(Map map, Point3D p, BotPlaceKind? kind) =>
        kind switch
        {
            BotPlaceKind.Dungeon => !Region.Find(p, map).IsPartOf<DungeonRegion>(),
            BotPlaceKind.Shop    => NearGuarded(map, p, ShopTilesOutside),
            _                    => IsGuarded(map, p)
        };

    // ---- The way there ---------------------------------------------------------------

    /// <summary>
    /// Whether this bot may lead a player to <paramref name="place"/> from where it stands, and the time it
    /// would get (<paramref name="ms"/>, at most GuideMaxMs). Plans the road once; <paramref name="route"/>
    /// is that plan's nodes for <see cref="Directions"/>, or null.
    /// </summary>
    public static BotWay CheckWay(PlayerMobile bot, BotPlace place, out int ms, out Point3D[] route)
    {
        ms = 0;
        route = null;
        var map = bot.Map;
        var dist = BotEconomy.Distance(bot.Location, place.Location);
        var steps = dist;

        // The steps of a player's request are few: the search is made even with this tick's searches used up.
        if (dist > BotConfig.WalkLegTiles && BotRoads.For(map) is { } graph)
        {
            BotRoads.TryTakeSearch();
            var plan = BotRoads.Plan(bot, map, bot.Location, place.Location);

            if (plan.Outcome == RouteOutcome.Found)
            {
                route = new Point3D[plan.Nodes.Length];

                for (var i = 0; i < route.Length; i++)
                {
                    route[i] = graph.Point(plan.Nodes[i]);
                }

                steps = Math.Max(dist, plan.Steps);
            }
        }

        if (place.Kind == BotPlaceKind.DungeonInside)
        {
            return BotWay.Unguarded;
        }

        if (route == null && dist > NoRouteTiles)
        {
            return place.Kind != BotPlaceKind.Dungeon && !MayWalk(map, place.Location, place.Kind) ? BotWay.Unguarded : BotWay.NoRoad;
        }

        if (!MayWalk(map, bot.Location, place.Kind) || !MayWalk(map, place.Location, place.Kind))
        {
            return BotWay.Unguarded;
        }

        // Within the pathfinder's reach the walk goes straight there, whatever the road graph says.
        if (route != null && dist > NoRouteTiles)
        {
            foreach (var p in route)
            {
                if (!MayWalk(map, p, place.Kind))
                {
                    return BotWay.Unguarded;
                }
            }
        }

        var needs = (long)steps * GuideMsPerStep;

        if (needs > GuideMaxMs)
        {
            return BotWay.TooFar;
        }

        ms = (int)Math.Min(needs + GuideSlackMs, GuideMaxMs);
        return BotWay.Open;
    }

    /// <summary>
    /// "Despise? North-east, a long walk, about 700 paces, past Minoc bank." The direction and distance
    /// are the real ones from <paramref name="from"/>; the landmark is a named place by the planned
    /// <paramref name="route"/>, else one near the place, else left out. Null where a direction would be
    /// no help: a dungeon's inside, or across the edge of the Lost Lands. Game loop.
    /// </summary>
    public static string Directions(BotPlace place, Point3D from, Point3D[] route) =>
        Way(place, from, route) is { } way ? $"{char.ToUpperInvariant(place.Name[0])}{place.Name.AsSpan(1)}? {way}" : null;

    /// <summary>False where a direction would be no help: across the edge of the Lost Lands.</summary>
    internal static bool CanDirect(Map map, Point3D from, Point3D to) =>
        map != Map.Felucca && map != Map.Trammel || from.X >= LostLandsX == to.X >= LostLandsX;

    /// <summary><see cref="Directions"/> without the place's name: "North-east, about 700 paces, past the old mill." Null where they are.</summary>
    public static string Way(BotPlace place, Point3D from, Point3D[] route, bool withLandmark = true)
    {
        if (place.Kind == BotPlaceKind.DungeonInside || !CanDirect(place.Map, from, place.Location))
        {
            return null;
        }

        var tiles = BotEconomy.Distance(from, place.Location);
        var direction = BotWhere.Direction(from, place.Location);

        if (tiles <= 15)
        {
            return $"Close by, {direction}.";
        }

        var onRoad = false;
        var landmark = withLandmark ? Landmark(place, from, route, out onRoad) : null;
        var where = $"{char.ToUpperInvariant(direction[0])}{direction.AsSpan(1)}, about {BotWhere.Paces(tiles)} paces";
        return landmark == null ? $"{where}." : onRoad ? $"{where}, past {landmark}." : $"{where}, near {landmark}.";
    }

    // ---- What a spot is called --------------------------------------------------------------

    // Farther than this from a town or a waypoint, a spot is not "near" it.
    private const int NearTiles = 150;

    /// <summary>
    /// What folk call the place this region is: the town it is part of (a shop or an inn may have a region of its
    /// own), else the region's own name; null if it has none, like a house or the wild.
    /// </summary>
    public static string NameOf(Region region)
    {
        for (var r = region; r != null; r = r.Parent)
        {
            if (r is TownRegion && !string.IsNullOrWhiteSpace(r.Name))
            {
                return r.Name.Trim();
            }
        }

        return string.IsNullOrWhiteSpace(region?.Name) ? null : region.Name.Trim();
    }

    /// <summary>The town this spot is in, by the server's regions, or null.</summary>
    public static string TownAt(Map map, Point3D p) => NamedRegionAt(map, p, true);

    /// <summary>"in Vesper" by the region there, else <see cref="Near"/>, else null.</summary>
    public static string Area(Map map, Point3D p) => NamedRegionAt(map, p, false) is { } name ? $"in {name}" : Near(map, p);

    // A house's region has neither a name nor a parent, so every region over the spot is looked at, the topmost first.
    private static string NamedRegionAt(Map map, Point3D p, bool town)
    {
        if (map == null || map == Map.Internal)
        {
            return null;
        }

        foreach (var region in map.GetSector(p).Regions)
        {
            if (!region.Contains(p))
            {
                continue;
            }

            for (var r = region; r != null; r = r.Parent)
            {
                if ((!town || r is TownRegion) && NameOf(r) is { } name)
                {
                    return name;
                }
            }
        }

        return null;
    }

    /// <summary>"near Vesper": the nearest town, else the nearest named waypoint, within reach of this spot; null if there is none.</summary>
    public static string Near(Map map, Point3D p)
    {
        if (map == null || map == Map.Internal)
        {
            return null;
        }

        string best = null;
        var bestDist = NearTiles + 1;

        foreach (var region in Region.Regions)
        {
            if (region is not TownRegion || region.Map != map || string.IsNullOrWhiteSpace(region.Name))
            {
                continue;
            }

            foreach (var area in region.Area)
            {
                var dx = Math.Max(0, Math.Max(area.Start.X - p.X, p.X - (area.End.X - 1)));
                var dy = Math.Max(0, Math.Max(area.Start.Y - p.Y, p.Y - (area.End.Y - 1)));
                var d = Math.Max(dx, dy);

                if (d < bestDist && CanDirect(map, p, area.Start))
                {
                    best = region.Name.Trim();
                    bestDist = d;
                }
            }
        }

        if (best != null)
        {
            return $"near {best}";
        }

        foreach (var wp in BotWaypoints.All)
        {
            if (string.IsNullOrWhiteSpace(wp.Label) || !wp.AppliesTo(map))
            {
                continue;
            }

            var d = BotEconomy.Distance(p, wp.Location);

            if (d < bestDist && CanDirect(map, p, wp.Location))
            {
                best = wp.Label.Trim();
                bestDist = d;
            }
        }

        if (best == null)
        {
            return null;
        }

        // "Trees near Vesper" is near Vesper, too.
        var near = best.LastIndexOf(" near ", StringComparison.OrdinalIgnoreCase);
        return near > 0 && near + 6 < best.Length ? $"near {best[(near + 6)..]}" : $"near {best}";
    }

    private static string Landmark(BotPlace place, Point3D from, Point3D[] route, out bool onRoad)
    {
        onRoad = route is { Length: > 0 };
        string best = null;
        var bestDist = int.MaxValue;

        foreach (var (name, at) in BotWhere.Landmarks(place.Map))
        {
            if (BotEconomy.Distance(at, from) < LandmarkMinTiles || at == place.Location ||
                name.Contains(place.Name, StringComparison.OrdinalIgnoreCase) || place.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int d;

            if (onRoad)
            {
                if (BotEconomy.Distance(at, place.Location) < LandmarkMinTiles)
                {
                    continue;
                }

                d = int.MaxValue;

                foreach (var p in route)
                {
                    d = Math.Min(d, BotEconomy.Distance(at, p));
                }
            }
            else
            {
                d = BotEconomy.Distance(at, place.Location);
            }

            if (d < bestDist && d <= (onRoad ? LandmarkTiles : LandmarkTiles * 4))
            {
                best = name;
                bestDist = d;
            }
        }

        // Nothing named by the road: a named place near the goal says as much.
        return best != null || !onRoad ? best : Landmark(place, from, null, out onRoad);
    }
}
