// =====================================================================================
//  Shardfolk / BotSpots.cs
//
//  Personal spots: bots at a bank, forge, shop, mine, tree, dungeon or hangout each stand on
//  their own tile, as players do, instead of piling onto the first tile in range.
//
//  A walk that uses a spot names an ANCHOR (the waypoint or NPC the action uses) and a
//  SpotKind. When the walk starts the bot picks a tile in rings around the anchor, nearest
//  ring first; inside a ring, the order is a hash of the bot and the anchor, so a bot tends
//  to get the same tile each time. The tile is CLAIMED for that bot until it walks somewhere
//  else, its plan ends or is dropped, it stops, or spotClaimSeconds pass; other bots skip
//  claimed tiles and tiles a mobile stands on. A ring with no free tile: the caller does
//  what it did before spots existed.
//
//  Which tiles a ring holds (standable ignoring mobiles, on the anchor's level, no door,
//  teleporter or moongate, in sight of the anchor, and for a forge the smith's own reach
//  rule) is worked out once per anchor and cached; [BotCheckWaypoints fix, a road build and
//  age (CacheMinutes) clear it. Nothing here runs per tick: a pick looks at the cached tiles
//  (289 at most, at MaxRingTiles) once per walk.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Engines.Harvest;
using Server.Items;

namespace Server.Shardfolk;

/// <summary>What a spot is for: decides its rings and which tiles count.</summary>
public enum SpotKind : byte
{
    None,
    Hangout,
    Mine,
    Tree,
    Dungeon,

    /// <summary>A banker, vendor, healer or player vendor: in sight of it.</summary>
    Npc,
    Home,

    /// <summary>A random stroll spot near home: the tile itself or one next to it.</summary>
    Stroll,

    /// <summary>A forge: only tiles from which the forge is in reach (BotForges.HasWorkableForge).</summary>
    Forge,

    /// <summary>A forge and an anvil in sight, for smithing.</summary>
    ForgeAndAnvil,
}

public static class BotSpots
{
    // A cached ring is rebuilt after this long: houses are placed, doors and teleporters added.
    private const int CacheMinutes = 30;

    /// <summary>The widest ring any kind may have (spotHangoutRingTiles, spotDungeonRingTiles).</summary>
    public const int MaxRingTiles = 8;

    // Ring.Group adds this to a tile that is not preferred: above every ring distance.
    private const byte NotPreferred = MaxRingTiles + 1;

    // More cached anchors than this (NPCs wander, so their anchors keep changing): start over.
    private const int MaxCachedRings = 4096;

    // A spot is on the anchor's level within this many Z units (the stand search band).
    private const int LevelZ = 15;

    // Mobiles this close in Z share a tile (the height of a standing mobile).
    private const int SameTileZ = 16;

    /// <summary>Rings per kind: the nearest and farthest (in tiles, Chebyshev) a spot may be from its anchor.</summary>
    public static (int Min, int Max) Rings(SpotKind kind)
    {
        var (min, max) = kind switch
        {
            SpotKind.Hangout                            => (1, BotConfig.SpotHangoutRingTiles),
            SpotKind.Mine                               => (0, 3),
            SpotKind.Tree                               => (0, 2),
            SpotKind.Dungeon                            => (1, BotConfig.SpotDungeonRingTiles),
            SpotKind.Npc                                => (1, 4),
            SpotKind.Home                               => (1, 3),
            SpotKind.Stroll                             => (0, 1),
            SpotKind.Forge or SpotKind.ForgeAndAnvil    => (0, 3),
            _                                           => (0, 0)
        };

        // Hangouts and dungeons have their own limit; every other kind is capped by spotRingTiles.
        if (kind is not (SpotKind.Hangout or SpotKind.Dungeon))
        {
            max = Math.Min(max, BotConfig.SpotRingTiles);
        }

        max = Math.Clamp(max, 0, MaxRingTiles);
        return (Math.Min(min, max), max);
    }

    // ---- Ring cache ---------------------------------------------------------------

    private sealed class Ring
    {
        public Point3D[] Tiles;

        /// <summary>Per tile: the ring distance, +NotPreferred = not a preferred tile (mine: no rock next to it).</summary>
        public byte[] Group;

        /// <summary>Per tile: what a bot standing there faces (the anchor, the nearest rock, tree or forge).</summary>
        public Point3D[] Face;

        public long BuiltAt;
    }

    private static readonly Dictionary<(Map Map, Point3D Anchor, SpotKind Kind), Ring> _rings = new();

    /// <summary>Forgets every cached ring ([BotCheckWaypoints fix, road builds).</summary>
    public static void ClearCache() => _rings.Clear();

    internal static int CachedRings => _rings.Count;

    private static Ring GetRing(Map map, Point3D anchor, SpotKind kind)
    {
        var key = (map, anchor, kind);
        var now = Core.TickCount;

        if (_rings.TryGetValue(key, out var ring) && now - ring.BuiltAt < CacheMinutes * 60 * 1000L)
        {
            return ring;
        }

        if (_rings.Count >= MaxCachedRings)
        {
            _rings.Clear();
        }

        ring = Build(map, anchor, kind);
        ring.BuiltAt = now;
        _rings[key] = ring;
        return ring;
    }

    /// <summary>Takes a tile out of a cached ring (a walk to it failed) until the ring is rebuilt.</summary>
    internal static void Reject(Map map, Point3D anchor, SpotKind kind, Point3D tile)
    {
        if (map == null || !_rings.TryGetValue((map, anchor, kind), out var ring))
        {
            return;
        }

        var i = Array.IndexOf(ring.Tiles, tile);

        if (i < 0)
        {
            return;
        }

        var n = ring.Tiles.Length - 1;
        var tiles = new Point3D[n];
        var group = new byte[n];
        var face = new Point3D[n];
        Array.Copy(ring.Tiles, 0, tiles, 0, i);
        Array.Copy(ring.Tiles, i + 1, tiles, i, n - i);
        Array.Copy(ring.Group, 0, group, 0, i);
        Array.Copy(ring.Group, i + 1, group, i, n - i);
        Array.Copy(ring.Face, 0, face, 0, i);
        Array.Copy(ring.Face, i + 1, face, i, n - i);
        ring.Tiles = tiles;
        ring.Group = group;
        ring.Face = face;
    }

    private static Ring Build(Map map, Point3D anchor, SpotKind kind)
    {
        var (min, max) = Rings(kind);
        var blocked = BlockedTiles(map, anchor, max);
        var tiles = new List<(Point3D Tile, byte Group, Point3D Face)>((2 * max + 1) * (2 * max + 1));
        var anchorEye = new Point3D(anchor.X, anchor.Y, anchor.Z + 14);
        HarvestDefinition ore = kind == SpotKind.Mine ? Mining.System.OreAndStone : null;
        HarvestDefinition wood = kind == SpotKind.Tree ? Lumberjacking.System.Definitions[0] : null;

        for (var dx = -max; dx <= max; dx++)
        {
            for (var dy = -max; dy <= max; dy++)
            {
                var r = Math.Max(Math.Abs(dx), Math.Abs(dy));
                var x = anchor.X + dx;
                var y = anchor.Y + dy;

                if (r < min || x < 0 || y < 0 || x >= map.Width || y >= map.Height ||
                    blocked?.Contains((x << 16) | (y & 0xFFFF)) == true ||
                    !BotPopulator.StandableIgnoringMobiles(map, x, y, anchor.Z, LevelZ, out var z))
                {
                    continue;
                }

                var tile = new Point3D(x, y, z);
                var face = anchor;
                var preferred = true;

                switch (kind)
                {
                    case SpotKind.Forge or SpotKind.ForgeAndAnvil:
                        {
                            // The same reach rule as the smelt and smith steps (BotForges.CanUseHere).
                            if (!BotForges.HasWorkableForge(map, tile, BotForges.UseRange) ||
                                kind == SpotKind.ForgeAndAnvil && !BotForges.HasAnvilInSight(map, tile, BotForges.UseRange))
                            {
                                continue;
                            }

                            face = NearestForge(map, tile, face);
                            break;
                        }
                    default:
                        {
                            if (r > 0 && !map.LineOfSight(new Point3D(x, y, z + 14), anchorEye))
                            {
                                continue;
                            }

                            if (ore != null)
                            {
                                preferred = NearestHarvest(map, tile, ore, null, 1, out var rock);
                                face = preferred || NearestHarvest(map, tile, ore, null, 2, out rock) ? rock : face;
                            }
                            else if (wood != null)
                            {
                                preferred = NearestHarvest(map, tile, null, wood, 2, out var tree);
                                face = preferred ? tree : face;
                            }

                            break;
                        }
                }

                tiles.Add((tile, (byte)(r + (preferred ? 0 : NotPreferred)), face));
            }
        }

        // Nearest ring first, preferred tiles before the rest; ties keep the scan order.
        tiles.Sort((a, b) => a.Group.CompareTo(b.Group));

        var ring = new Ring
        {
            Tiles = new Point3D[tiles.Count],
            Group = new byte[tiles.Count],
            Face = new Point3D[tiles.Count]
        };

        for (var i = 0; i < tiles.Count; i++)
        {
            (ring.Tiles[i], ring.Group[i], ring.Face[i]) = tiles[i];
        }

        return ring;
    }

    // Door tiles (shut and swung open), teleporters and moongates around the anchor: a bot
    // standing there blocks a doorway or is carried off.
    private static HashSet<int> BlockedTiles(Map map, Point3D anchor, int max)
    {
        HashSet<int> blocked = null;

        foreach (var item in map.GetItemsInRange(anchor, max + 2))
        {
            switch (item)
            {
                case BaseDoor door:
                    {
                        blocked ??= new HashSet<int>();
                        blocked.Add((door.X << 16) | (door.Y & 0xFFFF));
                        blocked.Add(((door.X + door.Offset.X) << 16) | ((door.Y + door.Offset.Y) & 0xFFFF));
                        blocked.Add(((door.X - door.Offset.X) << 16) | ((door.Y - door.Offset.Y) & 0xFFFF));
                        break;
                    }
                case Teleporter or Moongate:
                    {
                        blocked ??= new HashSet<int>();
                        blocked.Add((item.X << 16) | (item.Y & 0xFFFF));
                        break;
                    }
            }
        }

        return blocked;
    }

    private static Point3D NearestForge(Map map, Point3D p, Point3D fallback)
    {
        Span<Point3D> forges = stackalloc Point3D[8];
        var count = BotForges.FindForges(map, p, BotForges.UseRange, forges);
        var best = fallback;
        var bestDist = int.MaxValue;

        for (var i = 0; i < count; i++)
        {
            var d = BotEconomy.Distance(p, forges[i]);

            if (d < bestDist)
            {
                bestDist = d;
                best = forges[i];
            }
        }

        return best;
    }

    // The nearest mineable land tile (ore) or tree (wood) within radius of p, nearest ring first.
    private static bool NearestHarvest(Map map, Point3D p, HarvestDefinition ore, HarvestDefinition wood, int radius, out Point3D at)
    {
        for (var r = 1; r <= radius; r++)
        {
            for (var dx = -r; dx <= r; dx++)
            {
                for (var dy = -r; dy <= r; dy++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                    {
                        continue;
                    }

                    var x = p.X + dx;
                    var y = p.Y + dy;

                    if (x < 0 || y < 0 || x >= map.Width || y >= map.Height)
                    {
                        continue;
                    }

                    if (ore != null && ore.Validate(map.Tiles.GetLandTile(x, y).ID, true) ||
                        wood != null && BotAutoWaypoints.IsTree(map, wood, x, y))
                    {
                        at = new Point3D(x, y, p.Z);
                        return true;
                    }
                }
            }
        }

        at = default;
        return false;
    }

    // ---- Claims -------------------------------------------------------------------

    private readonly record struct ClaimEntry(uint Serial, long Until);

    /// <summary>A bot's claim: where, and the anchor and kind it was picked for.</summary>
    internal readonly record struct Held(Map Map, Point3D Tile, Point3D Anchor, SpotKind Kind);

    private static readonly Dictionary<(Map Map, Point3D Tile), ClaimEntry> _claims = new();
    private static readonly Dictionary<uint, Held> _held = new();

    /// <summary>How many tiles are claimed now ([BotStats).</summary>
    public static int ClaimCount => _held.Count;

    private static long ClaimUntil() => Core.TickCount + Math.Max(1, BotConfig.SpotClaimSeconds) * 1000L;

    /// <summary>Claims <paramref name="tile"/> for the bot, giving up any tile it held before.</summary>
    internal static void Claim(uint serial, Map map, Point3D tile, Point3D anchor, SpotKind kind)
    {
        Release(serial);
        _claims[(map, tile)] = new ClaimEntry(serial, ClaimUntil());
        _held[serial] = new Held(map, tile, anchor, kind);
    }

    /// <summary>Gives up the bot's claim, if it holds one.</summary>
    public static void Release(uint serial)
    {
        if (!_held.Remove(serial, out var held))
        {
            return;
        }

        if (_claims.TryGetValue((held.Map, held.Tile), out var c) && c.Serial == serial)
        {
            _claims.Remove((held.Map, held.Tile));
        }
    }

    // A bot farther than this from its claimed tile (a fight or a hunt took it away) has left it.
    private const int RefreshTiles = 4;

    /// <summary>
    /// A new step starts: a bot still at its spot (within RefreshTiles of it, on that map) keeps
    /// its claim another spotClaimSeconds; one that has left it gives it up.
    /// </summary>
    internal static void Refresh(uint serial, Map map, Point3D at)
    {
        if (!_held.TryGetValue(serial, out var held))
        {
            return;
        }

        if (held.Map != map || BotEconomy.Distance(held.Tile, at) > RefreshTiles ||
            !_claims.TryGetValue((held.Map, held.Tile), out var c) || c.Serial != serial)
        {
            Release(serial);
            return;
        }

        _claims[(held.Map, held.Tile)] = new ClaimEntry(serial, ClaimUntil());
    }

    internal static bool TryGetHeld(uint serial, out Held held) => _held.TryGetValue(serial, out held);

    /// <summary>The bot's spot and anchor, for [BotWatch.</summary>
    internal static string Describe(uint serial)
    {
        if (!BotConfig.SpotSpread)
        {
            return "Spot: off (spotSpread false)";
        }

        if (!_held.TryGetValue(serial, out var h))
        {
            return "Spot: none held";
        }

        var left = _claims.TryGetValue((h.Map, h.Tile), out var c) ? Math.Max(0, (c.Until - Core.TickCount) / 1000) : 0;
        return $"Spot: {h.Tile} on {h.Map} ({h.Kind}, {BotEconomy.Distance(h.Tile, h.Anchor)} from anchor {h.Anchor}), claim {left}s left";
    }

    /// <summary>Whether another bot holds a live claim on the tile.</summary>
    internal static bool ClaimedByOther(Map map, Point3D tile, uint serial) =>
        _claims.TryGetValue((map, tile), out var c) && c.Serial != serial && Core.TickCount - c.Until < 0;

    /// <summary>Drops expired claims. Once a minute: claims are few (one per bot at most).</summary>
    internal static void Sweep() => Sweep(Core.TickCount);

    /// <summary>As <see cref="Sweep()"/>, as if the tick count were <paramref name="now"/> (tests).</summary>
    internal static void Sweep(long now)
    {
        if (_held.Count == 0)
        {
            return;
        }

        List<uint> expired = null;

        foreach (var (serial, held) in _held)
        {
            if (!_claims.TryGetValue((held.Map, held.Tile), out var c) || c.Serial != serial || now - c.Until >= 0)
            {
                (expired ??= new List<uint>()).Add(serial);
            }
        }

        if (expired == null)
        {
            return;
        }

        foreach (var serial in expired)
        {
            Release(serial);
        }
    }

    /// <summary>Forgets every claim (tests, and a fresh start).</summary>
    internal static void ClearClaims()
    {
        _claims.Clear();
        _held.Clear();
    }

    // ---- Picking ------------------------------------------------------------------

    /// <summary>Whether a mobile other than <paramref name="self"/> stands on the tile.</summary>
    internal static bool MobileOn(Map map, Point3D tile, Mobile self)
    {
        foreach (var m in map.GetMobilesAt(tile))
        {
            if (m != self && !m.Deleted && Math.Abs(m.Z - tile.Z) < SameTileZ)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the bot could take this tile now: no other mobile on it, no other bot's claim.</summary>
    internal static bool IsFree(Map map, Point3D tile, uint serial, Mobile self) =>
        !ClaimedByOther(map, tile, serial) && !MobileOn(map, tile, self);

    /// <summary>Whether TryPick would find a tile around <paramref name="anchor"/>, without claiming it.</summary>
    internal static bool HasFreeTile(Map map, Point3D anchor, SpotKind kind, uint serial, Mobile self)
    {
        if (map == null || map == Map.Internal || kind == SpotKind.None)
        {
            return false;
        }

        foreach (var t in GetRing(map, anchor, kind).Tiles)
        {
            if (IsFree(map, t, serial, self))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether <paramref name="tile"/> is one of the anchor's ring tiles (TryShuffle stays inside the ring).</summary>
    internal static bool InRing(Map map, Point3D anchor, SpotKind kind, Point3D tile)
    {
        var ring = GetRing(map, anchor, kind);

        foreach (var t in ring.Tiles)
        {
            if (t.X == tile.X && t.Y == tile.Y && Math.Abs(t.Z - tile.Z) < SameTileZ)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Picks and claims the bot's spot around <paramref name="anchor"/>: nearest ring first,
    /// inside a ring the tile ranked first by hash(bot, anchor, tile) that is free (no other
    /// mobile, no other bot's claim) and that <paramref name="filter"/> (if given) accepts.
    /// False if no tile is free: the caller falls back to the walk it made before spots.
    /// </summary>
    internal static bool TryPick(
        Map map, Point3D anchor, SpotKind kind, uint serial, Mobile self, Predicate<Point3D> filter,
        out Point3D spot, out Point3D face
    )
    {
        spot = default;
        face = anchor;

        if (map == null || map == Map.Internal || kind == SpotKind.None)
        {
            return false;
        }

        var ring = GetRing(map, anchor, kind);
        var tiles = ring.Tiles;
        var i = 0;

        while (i < tiles.Length)
        {
            var group = ring.Group[i];
            var best = -1;
            var bestHash = uint.MaxValue;

            for (; i < tiles.Length && ring.Group[i] == group; i++)
            {
                var t = tiles[i];
                var h = Hash(serial, anchor, t);

                if ((best < 0 || h < bestHash) && (filter == null || filter(t)) && IsFree(map, t, serial, self))
                {
                    best = i;
                    bestHash = h;
                }
            }

            if (best >= 0)
            {
                spot = tiles[best];
                face = ring.Face[best];
                Claim(serial, map, spot, anchor, kind);
                return true;
            }
        }

        if (filter == null)
        {
            (tiles.Length == 0 ? NoTilesByKind : FullByKind)[(int)kind]++;

            if (kind == SpotKind.Hangout && tiles.Length > 0)
            {
                var key = (map, anchor);
                _hangoutFull[key] = _hangoutFull.TryGetValue(key, out var full) ? full + 1 : 1;
            }
        }

        return false;
    }

    // Picks that found no tile since start-up, per kind: a ring with no usable tile at all, or
    // every tile taken ([BotStats).
    internal static readonly int[] NoTilesByKind = new int[Enum.GetValues<SpotKind>().Length];
    internal static readonly int[] FullByKind = new int[Enum.GetValues<SpotKind>().Length];

    /// <summary>"Hangout 12 full/3 no tiles, ..." for the kinds that had a pick with no tile; "none" if none did.</summary>
    internal static string DescribeMisses()
    {
        var parts = new List<string>();

        for (var k = 1; k < FullByKind.Length; k++)
        {
            if (FullByKind[k] > 0 || NoTilesByKind[k] > 0)
            {
                parts.Add($"{(SpotKind)k} {FullByKind[k]} full/{NoTilesByKind[k]} no tiles");
            }
        }

        return parts.Count > 0 ? string.Join(", ", parts) : "none";
    }

    // Full hangout rings since start-up, per waypoint: where more Hangout waypoints would help.
    private static readonly Dictionary<(Map Map, Point3D Anchor), int> _hangoutFull = new();

    /// <summary>
    /// The <paramref name="count"/> Hangout waypoints whose ring was full most often since start-up:
    /// "Britain bank (Trammel 1434,1699) 812; ...", or "none".
    /// </summary>
    internal static string TopFullHangouts(int count)
    {
        if (_hangoutFull.Count == 0)
        {
            return "none";
        }

        var all = new List<KeyValuePair<(Map Map, Point3D Anchor), int>>(_hangoutFull);
        all.Sort((a, b) => b.Value.CompareTo(a.Value));

        var parts = new List<string>(Math.Min(count, all.Count));

        for (var i = 0; i < all.Count && i < count; i++)
        {
            var ((map, p), n) = all[i];
            parts.Add($"{BotWaypoints.LabelAt(map, p, "Hangout")} ({map?.Name} {p.X},{p.Y}) {n}");
        }

        return string.Join("; ", parts);
    }

    /// <summary>Forgets the full-hangout counts ([BotStats reset).</summary>
    internal static void ResetStats()
    {
        _hangoutFull.Clear();
        Array.Clear(NoTilesByKind);
        Array.Clear(FullByKind);
    }

    // Stable across restarts (string.GetHashCode and HashCode are seeded per process).
    private static uint Hash(uint serial, Point3D anchor, Point3D tile)
    {
        var h = 2166136261u;
        h = (h ^ serial) * 16777619u;
        h = (h ^ (uint)anchor.X) * 16777619u;
        h = (h ^ (uint)anchor.Y) * 16777619u;
        h = (h ^ (uint)tile.X) * 16777619u;
        h = (h ^ (uint)tile.Y) * 16777619u;
        h ^= h >> 15;
        h *= 0x2C1B3C6Du;
        h ^= h >> 12;
        return h;
    }

    public static void Initialize()
    {
        if (!BotConfig.Enabled || !BotConfig.SpotSpread)
        {
            return;
        }

        Timer.StartTimer(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1), Sweep);
    }
}
