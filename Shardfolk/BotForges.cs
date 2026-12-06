using System;
using Server.Engines.Craft;
using Server.Mobiles;

namespace Server.Shardfolk;

/// <summary>What a Work step needs within reach, as a player would to do the same thing.</summary>
public enum BotStation
{
    None,
    Forge,          // Smelting ore
    ForgeAndAnvil   // Blacksmithing
}

/// <summary>
/// Forges and anvils as ModernUO's blacksmithing sees them. A bot smelts and smiths under the
/// player rule (<see cref="DefBlacksmithy.CheckAnvilAndForge"/>, 2 tiles), and Forge waypoints
/// sit within <see cref="WaypointRange"/> of a forge so that a bot arriving within its walk
/// range of the waypoint (also 1) ends within 2.
/// </summary>
public static class BotForges
{
    /// <summary>Players smelt and smith within this many tiles of the forge and anvil.</summary>
    public const int UseRange = 2;

    /// <summary>A Forge waypoint is within this of a forge, and bots walk to within this of it.</summary>
    public const int WaypointRange = 1;

    private static readonly Type _forgeAttribute = typeof(ForgeAttribute);
    private static readonly Type _anvilAttribute = typeof(AnvilAttribute);

    // The item IDs DefBlacksmithy.CheckAnvilAndForge accepts; keep the two in step.
    public static bool IsForgeId(int id) => id is 4017 or >= 6522 and <= 6569 or 11736;

    public static bool IsAnvilId(int id) => id is 4015 or 4016 or 11733 or 11734;

    /// <summary>Whether the bot could do work needing <paramref name="needs"/> where it stands.</summary>
    public static bool CanUseHere(PlayerMobile bot, BotStation needs)
    {
        if (needs == BotStation.None)
        {
            return true;
        }

        DefBlacksmithy.CheckAnvilAndForge(bot, UseRange, out var anvil, out var forge);
        return needs == BotStation.ForgeAndAnvil ? forge && anvil : forge;
    }

    /// <summary>
    /// Whether a forge (and an anvil) stands within <paramref name="range"/> of
    /// <paramref name="p"/>, within 16 of its height and in sight of someone standing there:
    /// statics, multis and items, as the player check counts them.
    /// </summary>
    public static void FindNear(Map map, Point3D p, int range, out bool forge, out bool anvil)
    {
        forge = false;
        anvil = false;

        if (map == null || map == Map.Internal)
        {
            return;
        }

        var eye = new Point3D(p.X, p.Y, p.Z + 14);

        foreach (var item in map.GetItemsInRange(p, range))
        {
            var type = item.GetType();
            var isForge = IsForgeId(item.ItemID) || type.IsDefined(_forgeAttribute, false);
            var isAnvil = IsAnvilId(item.ItemID) || type.IsDefined(_anvilAttribute, false);

            if ((isForge || isAnvil) && Math.Abs(item.Z - p.Z) <= 16 && map.LineOfSight(eye, item.Location))
            {
                forge |= isForge;
                anvil |= isAnvil;
            }
        }

        for (var x = -range; x <= range && !(forge && anvil); x++)
        {
            for (var y = -range; y <= range && !(forge && anvil); y++)
            {
                foreach (var tile in map.Tiles.GetStaticAndMultiTiles(p.X + x, p.Y + y))
                {
                    var isForge = IsForgeId(tile.ID);
                    var isAnvil = IsAnvilId(tile.ID);

                    if ((isForge || isAnvil) && Math.Abs(tile.Z - p.Z) <= 16 &&
                        map.LineOfSight(eye, new Point3D(p.X + x, p.Y + y, tile.Z + tile.Height / 2 + 1)))
                    {
                        forge |= isForge;
                        anvil |= isAnvil;
                    }
                }
            }
        }
    }

    /// <summary>Whether a forge and an anvil are both within <paramref name="range"/> of <paramref name="p"/> (see FindNear).</summary>
    public static bool HasForgeAndAnvilNear(Map map, Point3D p, int range)
    {
        FindNear(map, p, range, out var forge, out var anvil);
        return forge && anvil;
    }

    /// <summary>Whether a forge is within <paramref name="range"/> of <paramref name="p"/> (see FindNear).</summary>
    public static bool HasForgeNear(Map map, Point3D p, int range)
    {
        FindNear(map, p, range, out var forge, out _);
        return forge;
    }

    /// <summary>
    /// A standable tile within <see cref="WaypointRange"/> of the forge nearest to
    /// <paramref name="near"/> (searched up to <paramref name="radius"/>), preferring one with an
    /// anvil in reach too, so smiths can work there as well as smelters. False if there is none.
    /// </summary>
    public static bool TryFindForgeSpot(Map map, Point3D near, int radius, out Point3D spot)
    {
        spot = default;

        if (map == null || map == Map.Internal)
        {
            return false;
        }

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

                    var x = near.X + dx;
                    var y = near.Y + dy;

                    if (x < 0 || y < 0 || x >= map.Width || y >= map.Height || !HasForgeTile(map, x, y, near.Z))
                    {
                        continue;
                    }

                    if (TryStandNextTo(map, x, y, near.Z, out spot))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool HasForgeTile(Map map, int x, int y, int z)
    {
        foreach (var tile in map.Tiles.GetStaticAndMultiTiles(x, y))
        {
            if (IsForgeId(tile.ID) && Math.Abs(tile.Z - z) <= 30)
            {
                return true;
            }
        }

        foreach (var item in map.GetItemsAt(new Point2D(x, y)))
        {
            if ((IsForgeId(item.ItemID) || item.GetType().IsDefined(_forgeAttribute, false)) && Math.Abs(item.Z - z) <= 30)
            {
                return true;
            }
        }

        return false;
    }

    // A standable tile next to the forge at (fx, fy) from which a forge is in reach; one with
    // an anvil in reach too wins.
    private static bool TryStandNextTo(Map map, int fx, int fy, int z, out Point3D spot)
    {
        var found = false;
        spot = default;

        for (var dx = -WaypointRange; dx <= WaypointRange; dx++)
        {
            for (var dy = -WaypointRange; dy <= WaypointRange; dy++)
            {
                if ((dx == 0 && dy == 0) || !TryStandZ(map, fx + dx, fy + dy, z, out var sz))
                {
                    continue;
                }

                var p = new Point3D(fx + dx, fy + dy, sz);
                FindNear(map, p, WaypointRange, out var forge, out var anvil);

                if (!forge)
                {
                    continue;
                }

                if (anvil)
                {
                    spot = p;
                    return true;
                }

                if (!found)
                {
                    spot = p;
                    found = true;
                }
            }
        }

        return found;
    }

    // A height a mobile fits at on (x, y) near z: the ground, or the top of a static floor.
    // Mobiles are ignored: the smith who stands at the forge must not hide the tile.
    private static bool TryStandZ(Map map, int x, int y, int z, out int standZ)
    {
        if (x < 0 || y < 0 || x >= map.Width || y >= map.Height)
        {
            standZ = 0;
            return false;
        }

        standZ = map.GetAverageZ(x, y);

        if (Math.Abs(standZ - z) <= 30 && map.CanFit(x, y, standZ, 16, false, false))
        {
            return true;
        }

        foreach (var tile in map.Tiles.GetStaticAndMultiTiles(x, y))
        {
            var top = tile.Z + TileData.ItemTable[tile.ID & TileData.MaxItemValue].CalcHeight;

            if (Math.Abs(top - z) <= 30 && map.CanFit(x, y, top, 16, false, false))
            {
                standZ = top;
                return true;
            }
        }

        return false;
    }
}
