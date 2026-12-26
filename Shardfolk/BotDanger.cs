// =====================================================================================
//  Shardfolk / BotDanger.cs
//
//  Learning from deaths. When a bot dies it notes who killed it and where: the killer as a
//  creature ("an orc"), "a player" (never a name), or "something" (poison, a trap, a field);
//  the place as the nearest waypoint within dangerRadius (inside a dungeon reached by
//  teleporter: that dungeon's waypoint at its entrance), else the region.
//
//    - The bot itself avoids that waypoint for dangerHours, if it has another choice
//      (saved in its profile as BotProfile.Dangers).
//    - dangerDeaths bot deaths at one waypoint within dangerWindowMinutes mark it dangerous
//      for every bot for that long (in memory only: a restart forgets it).
//
//  BotJobs.FindWaypoint treats a dangerous waypoint as missing, and falls back to it when
//  nothing else is left. [BotStats lists the marked waypoints and deaths by killer.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using Server.Logging;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class BotDanger
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotDanger));

    // Death ticks per waypoint (newest last), and the tick until which a waypoint is marked.
    private static readonly Dictionary<(Map Map, Point3D Location), List<long>> _deaths = new();
    private static readonly Dictionary<(Map Map, Point3D Location), long> _marked = new();

    // Deaths by killer since start-up, for [BotStats.
    private static readonly Dictionary<string, int> _killers = new(StringComparer.OrdinalIgnoreCase);

    // Deaths per Dungeon waypoint since start-up (and how many of them inside it), for [BotStats.
    private static readonly Dictionary<(Map Map, Point3D Location), (int All, int Inside)> _dungeonDeaths = new();

    private static long WindowMs => BotConfig.DangerWindowMinutes * 60_000L;

    /// <summary>
    /// Records a bot's death: killer, place, its own avoidance and the global count. Returns the
    /// memory note to keep once it is back on its feet.
    /// </summary>
    internal static string RecordDeath(BotBrain brain, PlayerMobile bot)
    {
        var killer = KillerName(bot.LastKiller);
        _killers[killer] = _killers.TryGetValue(killer, out var n) ? n + 1 : 1;

        var map = bot.Map;
        var wp = PlaceOfDeath(ref map, bot.Location, out var inside);
        string place;

        if (wp != null)
        {
            place = PlaceOf(map, wp);
            AvoidForBot(brain.Profile, map, wp.Location);

            if (BotAddons.DeathMarksPlace(brain, bot.LastKiller))
            {
                CountDeath(brain, map, wp.Location);
            }

            if (wp.Kind.Equals("Dungeon", StringComparison.OrdinalIgnoreCase))
            {
                var key = (map, wp.Location);
                var (all, deep) = _dungeonDeaths.TryGetValue(key, out var d) ? d : (0, 0);
                _dungeonDeaths[key] = (all + 1, deep + (inside ? 1 : 0));
            }
        }
        else
        {
            place = Where(map, bot.Location);
        }

        brain.Watch?.Add($"killed by {killer} {place}");
        BotNews.BotDied(brain, bot);
        BotEvents.RaiseDied(brain, bot.LastKiller, place);
        BotDeeds.NoteDeath(brain, bot.LastKiller);
        return $"Was killed by {killer} {place} and had to be resurrected.";
    }

    // "at the old mine", "at a mine spot in the hills".
    private static string PlaceOf(Map map, Waypoint wp) =>
        string.IsNullOrWhiteSpace(wp.Label) ? $"at a {wp.Kind.ToLowerInvariant()} spot {Where(map, wp.Location)}" : $"at {wp.Label.Trim()}";

    /// <summary>
    /// Where a death at <paramref name="p"/> is said to have been ("at the old mine", "in the hills"), and the spot it
    /// counts against: for one inside a dungeon, its entrance, on the entrance's facet (<paramref name="map"/> is set to it).
    /// </summary>
    internal static string DescribeDeathPlace(ref Map map, Point3D p, out Point3D at)
    {
        var wp = PlaceOfDeath(ref map, p, out _);
        at = wp?.Location ?? p;
        return wp != null ? PlaceOf(map, wp) : Where(map, p);
    }

    /// <summary>"an orc" for a creature, "a player" for a player or a player's pet, "the killer Bob Hale" for a bot known as one, else "something".</summary>
    internal static string KillerName(Mobile killer) => BotCombat.Describe(killer);

    /// <summary>The label of the nearest waypoint within <paramref name="range"/> tiles that is marked dangerous now, or null.</summary>
    internal static string NearestMarkedLabel(Map map, Point3D from, int range)
    {
        string best = null;
        var bestDist = range + 1;
        var now = Core.TickCount;

        foreach (var ((m, p), until) in _marked)
        {
            if (m != map || now - until >= 0)
            {
                continue;
            }

            var d = BotEconomy.Distance(from, p);

            if (d < bestDist)
            {
                bestDist = d;
                best = LabelAt(map, p);
            }
        }

        return best;
    }

    /// <summary>Is the waypoint at <paramref name="location"/> on <paramref name="map"/> marked dangerous now (for where-answers)?</summary>
    internal static bool IsMarked(Map map, Point3D location) =>
        _marked.TryGetValue((map, location), out var until) && Core.TickCount - until < 0;

    /// <summary>Is the waypoint a death at <paramref name="p"/> counts against (PlaceOfDeath) marked dangerous now?</summary>
    internal static bool IsPlaceMarked(Map map, Point3D p) =>
        PlaceOfDeath(ref map, p, out _) is { } wp && IsMarked(map, wp.Location);

    /// <summary>"in the hills", "near Vesper", or with nothing named around, the facet.</summary>
    internal static string Where(Map map, Point3D p) => BotPlaces.Area(map, p) ?? $"in {map?.Name ?? "the wild"}";

    /// <summary>
    /// Where a death counts: inside a dungeon reached by teleporter (BotDungeons.SiteInside),
    /// against that dungeon's waypoint at its entrance, which may be on another facet
    /// (<paramref name="map"/> is set to it); the inside is far from every waypoint, so the
    /// nearest-waypoint rule would never find it. Anywhere else, the nearest waypoint within
    /// dangerRadius, or null.
    /// </summary>
    private static Waypoint PlaceOfDeath(ref Map map, Point3D p, out bool inside)
    {
        inside = false;

        if (map != null && BotDungeons.SiteInside(map, p) is { } site)
        {
            foreach (var wp in BotWaypoints.All)
            {
                if (wp.Location == site.Waypoint && wp.AppliesTo(site.Map) &&
                    wp.Kind.Equals("Dungeon", StringComparison.OrdinalIgnoreCase))
                {
                    inside = true;
                    map = site.Map;
                    return wp;
                }
            }
        }

        return NearestWaypoint(map, p);
    }

    /// <summary>The nearest waypoint of any kind within dangerRadius, or null.</summary>
    private static Waypoint NearestWaypoint(Map map, Point3D p)
    {
        if (map == null || map == Map.Internal || BotConfig.DangerRadius <= 0)
        {
            return null;
        }

        Waypoint best = null;
        var bestDist = BotConfig.DangerRadius + 1;

        foreach (var wp in BotWaypoints.All)
        {
            if (!wp.AppliesTo(map))
            {
                continue;
            }

            var d = BotEconomy.Distance(p, wp.Location);

            if (d < bestDist)
            {
                best = wp;
                bestDist = d;
            }
        }

        return best;
    }

    // ---- Per bot ---------------------------------------------------------------------

    // Entries are "map x y z until", until in UTC ticks.
    private static void AvoidForBot(BotProfile profile, Map map, Point3D p)
    {
        if (BotConfig.DangerHours <= 0)
        {
            return;
        }

        var list = profile.Dangers ??= new List<string>();
        var now = DateTime.UtcNow;

        list.RemoveAll(e => !TryParse(e, out var m, out var q, out var until) || until <= now || m == map.Name && q == p);

        var expires = now.AddHours(BotConfig.DangerHours);
        list.Add(string.Create(CultureInfo.InvariantCulture, $"{map.Name} {p.X} {p.Y} {p.Z} {expires.Ticks}"));
        BotManager.SaveProfiles();
    }

    private static bool TryParse(string entry, out string map, out Point3D p, out DateTime until)
    {
        map = null;
        p = default;
        until = default;

        var parts = entry?.Split(' ');

        if (parts is not { Length: 5 } ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) ||
            !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y) ||
            !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var z) ||
            !long.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks) ||
            ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
        {
            return false;
        }

        map = parts[0];
        p = new Point3D(x, y, z);
        until = new DateTime(ticks, DateTimeKind.Utc);
        return true;
    }

    // ---- Global ----------------------------------------------------------------------

    private static void CountDeath(BotBrain brain, Map map, Point3D p)
    {
        if (BotConfig.DangerDeaths <= 0 || WindowMs <= 0)
        {
            return;
        }

        var key = (map, p);
        var now = Core.TickCount;

        if (!_deaths.TryGetValue(key, out var ticks))
        {
            _deaths[key] = ticks = new List<long>();
        }

        ticks.RemoveAll(t => now - t >= WindowMs);
        ticks.Add(now);

        if (ticks.Count >= BotConfig.DangerDeaths)
        {
            // A mark that is only renewed is no news.
            if (!IsMarked(map, p) && WaypointAt(map, p) is { } wp)
            {
                BotNews.PlaceDangerous(brain, map, p, $"folk keep dying {PlaceOf(map, wp)}");
            }

            _marked[key] = now + WindowMs;
            BotStats.Add(BotStat.DangerMarked);
            logger.Information(
                "Shardfolk: {Label} ({Map} {X},{Y}) marked dangerous for {Minutes} min after {Deaths} bot deaths",
                LabelAt(map, p), map.Name, p.X, p.Y, BotConfig.DangerWindowMinutes, ticks.Count
            );
        }
    }

    /// <summary>Drops expired marks and death counts. Cheap: there are few of either.</summary>
    private static void Prune()
    {
        if (_marked.Count == 0 && _deaths.Count == 0)
        {
            return;
        }

        var now = Core.TickCount;
        List<(Map, Point3D)> old = null;

        foreach (var (key, until) in _marked)
        {
            if (now - until >= 0)
            {
                (old ??= new List<(Map, Point3D)>()).Add(key);
            }
        }

        foreach (var (key, ticks) in _deaths)
        {
            if (ticks.Count == 0 || now - ticks[^1] >= WindowMs)
            {
                (old ??= new List<(Map, Point3D)>()).Add(key);
            }
        }

        if (old == null)
        {
            return;
        }

        foreach (var key in old)
        {
            if (_marked.TryGetValue(key, out var until) && now - until >= 0)
            {
                _marked.Remove(key);
            }

            if (_deaths.TryGetValue(key, out var ticks) && (ticks.Count == 0 || now - ticks[^1] >= WindowMs))
            {
                _deaths.Remove(key);
            }
        }
    }

    // ---- Queries ---------------------------------------------------------------------

    /// <summary>
    /// A predicate for BotWaypoints.TryFind matching waypoints this bot should avoid, or null if
    /// there are none (so the caller skips the second search).
    /// </summary>
    internal static Predicate<Point3D> AvoidFor(BotBrain brain, Map map)
    {
        Prune();

        var dangers = brain.Profile.Dangers;
        List<Point3D> own = null;

        if (dangers is { Count: > 0 } && map != null)
        {
            var now = DateTime.UtcNow;

            // Expired entries are dropped here too, so a profile never keeps them for long.
            dangers.RemoveAll(e => !TryParse(e, out _, out _, out var until) || until <= now);

            foreach (var e in dangers)
            {
                if (TryParse(e, out var m, out var p, out _) && m == map.Name)
                {
                    (own ??= new List<Point3D>()).Add(p);
                }
            }
        }

        var anyGlobal = false;

        foreach (var (key, _) in _marked)
        {
            if (key.Map == map)
            {
                anyGlobal = true;
                break;
            }
        }

        if (own == null && !anyGlobal)
        {
            return null;
        }

        return p => own?.Contains(p) == true || anyGlobal && _marked.ContainsKey((map, p));
    }

    /// <summary>[BotStats lines: the marked waypoints and deaths by killer.</summary>
    internal static void AddStatsLines(List<string> lines)
    {
        Prune();

        if (_marked.Count == 0)
        {
            lines.Add("Dangerous waypoints: none");
        }
        else
        {
            var now = Core.TickCount;
            lines.Add($"Dangerous waypoints ({_marked.Count}):");

            foreach (var ((map, p), until) in _marked)
            {
                var label = LabelAt(map, p);
                lines.Add($"  {label} ({map?.Name} {p.X},{p.Y}): {(_deaths.TryGetValue((map, p), out var d) ? d.Count : 0)} deaths, {Math.Max(0, (until - now) / 60000)} min left");
            }
        }

        lines.Add(DungeonDeathsLine());

        if (_killers.Count == 0)
        {
            lines.Add("Bot deaths by killer since start: none");
            return;
        }

        var killers = new List<KeyValuePair<string, int>>(_killers);
        killers.Sort((a, b) => b.Value.CompareTo(a.Value));

        var shown = new List<string>(Math.Min(killers.Count, 8));

        for (var i = 0; i < killers.Count && i < 8; i++)
        {
            shown.Add($"{killers[i].Key} {killers[i].Value}");
        }

        lines.Add($"Bot deaths by killer since start: {string.Join(", ", shown)}{(killers.Count > 8 ? $" (+{killers.Count - 8} more)" : "")}");
    }

    /// <summary>
    /// "Bot deaths by dungeon since start: Destard 12 (9 inside, marked dangerous), ...", the
    /// most first: whether bots start avoiding one shows here and in the marked list.
    /// </summary>
    private static string DungeonDeathsLine()
    {
        if (_dungeonDeaths.Count == 0)
        {
            return "Bot deaths by dungeon since start: none";
        }

        var all = new List<KeyValuePair<(Map Map, Point3D Location), (int All, int Inside)>>(_dungeonDeaths);
        all.Sort((a, b) => b.Value.All.CompareTo(a.Value.All));

        var parts = new List<string>(Math.Min(all.Count, 10));

        for (var i = 0; i < all.Count && i < 10; i++)
        {
            var ((map, p), (n, inside)) = all[i];
            var marked = _marked.ContainsKey((map, p)) ? ", marked dangerous" : "";
            parts.Add($"{LabelAt(map, p)} {n} ({inside} inside{marked})");
        }

        return $"Bot deaths by dungeon since start: {string.Join(", ", parts)}{(all.Count > 10 ? $" (+{all.Count - 10} more)" : "")}";
    }

    /// <summary>
    /// The waypoints this bot avoids ([BotWatch): "Mine near Britain (Trammel 1759,1580) until
    /// 15:50 UTC", or "none".
    /// </summary>
    internal static string DescribeOwn(BotProfile profile)
    {
        var dangers = profile.Dangers;

        if (dangers is not { Count: > 0 })
        {
            return "none";
        }

        var now = DateTime.UtcNow;
        var parts = new List<string>(dangers.Count);

        foreach (var e in dangers)
        {
            if (!TryParse(e, out var mapName, out var p, out var until) || until <= now)
            {
                continue;
            }

            var map = Map.Parse(mapName);
            parts.Add($"{(map == null ? "waypoint" : LabelAt(map, p))} ({mapName} {p.X},{p.Y}) until {until:HH:mm} UTC");
        }

        return parts.Count > 0 ? string.Join("; ", parts) : "none";
    }

    private static string LabelAt(Map map, Point3D p) =>
        WaypointAt(map, p) is { } wp ? string.IsNullOrWhiteSpace(wp.Label) ? wp.Kind : wp.Label : "waypoint";

    private static Waypoint WaypointAt(Map map, Point3D p)
    {
        foreach (var wp in BotWaypoints.All)
        {
            if (wp.Location == p && wp.AppliesTo(map))
            {
                return wp;
            }
        }

        return null;
    }

    internal static void ResetStats()
    {
        _killers.Clear();
        _dungeonDeaths.Clear();
    }

    /// <summary>Forgets every death, mark and count (tests).</summary>
    internal static void ResetAll()
    {
        _killers.Clear();
        _dungeonDeaths.Clear();
        _deaths.Clear();
        _marked.Clear();
    }
}
