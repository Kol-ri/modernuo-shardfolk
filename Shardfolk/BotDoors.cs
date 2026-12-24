// =====================================================================================
//  Shardfolk / BotDoors.cs
//
//  Bots open doors the way players do. ModernUO's pathfinder plans through doors only for
//  creatures that can open them (BaseCreature.CanOpenDoors), so a bot is walled in by any
//  closed door unless it opens it. The rules a player has apply:
//    - a locked door stays shut, unless the bot owns or co-owns its house and could open it
//      as a player could (key in its pack, or locked doors usable from inside);
//    - a house door opens for the house's owner or a co-owner, and in a public house for anyone
//      not banned from it whom the door's own access level lets in. Bots go to the shops in such
//      houses, and one that could not open the door would be shut in while a player watches.
//  Game thread only.
// =====================================================================================

using System;
using Server.Items;
using Server.Multis;
using Server.PathAlgorithms;

namespace Server.Shardfolk;

public static class BotDoors
{
    /// <summary>The closed door on tile (<paramref name="x"/>, <paramref name="y"/>) in the way of a mobile standing at <paramref name="z"/>, or null.</summary>
    public static BaseDoor ClosedDoorAt(Map map, int x, int y, int z)
    {
        if (map == null || map == Map.Internal)
        {
            return null;
        }

        foreach (var item in map.GetItemsAt(x, y))
        {
            if (item is BaseDoor { Open: false, Deleted: false } door && door.Z + door.ItemData.Height > z && z + 16 > door.Z)
            {
                return door;
            }
        }

        return null;
    }

    /// <summary>
    /// Would <paramref name="bot"/> be allowed to open <paramref name="door"/>, by the rules a
    /// player has? False whenever shardfolk.openDoors is off. Staff (a GM standing in for a
    /// bot in [BotCheckWaypoints) count as a bot that owns no house.
    /// </summary>
    public static bool MayOpen(Mobile bot, BaseDoor door)
    {
        if (!BotConfig.OpenDoors || bot == null || door == null || door.Deleted || door.Open)
        {
            return false;
        }

        var house = door is BaseHouseDoor houseDoor ? houseDoor.FindHouse() : BaseHouse.FindHouseAt(door);
        var ownsHouse = house != null && bot.AccessLevel == AccessLevel.Player && (house.IsOwner(bot) || house.IsCoOwner(bot));

        // Before AOS a house has no public setting: its doors are locked, or open to all by the owner's choice.
        if (house != null && !ownsHouse)
        {
            return door is BaseHouseDoor publicDoor && LetsIn(house, bot, publicDoor.Level);
        }

        if (door.Locked && door.UseLocks())
        {
            return ownsHouse && (Key.ContainsKey(bot.Backpack, door.KeyValue) || door.IsInside(bot));
        }

        return true;
    }

    /// <summary>
    /// The staff body: ModernUO's pathfinder lets it plan through closed doors (as for a ghost). Paths of a
    /// stand-in with it are kept only if a bot may open every door on them (<see cref="Openable"/>).
    /// </summary>
    internal const int PlanningBody = 0x3DB;

    /// <summary>May <paramref name="walker"/> open every closed door on this path?</summary>
    internal static bool Openable(Mobile walker, Map map, Direction[] path, Point3D from, Point3D to)
    {
        var x = from.X;
        var y = from.Y;

        for (var i = 0; i < path.Length; i++)
        {
            Movement.Movement.Offset(path[i] & Direction.Mask, ref x, ref y);
            var door = ClosedDoorAt(map, x, y, from.Z) ?? ClosedDoorAt(map, x, y, to.Z);

            if (door != null && !MayOpen(walker, door))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The pathfinder's way from one spot to another near it, through closed doors only where
    /// <paramref name="walker"/> may open them; null if there is none. <paramref name="doorWalker"/>: a stand-in
    /// with <see cref="PlanningBody"/>.
    /// </summary>
    internal static Direction[] FindPath(Mobile walker, Mobile doorWalker, Map map, Point3D from, Point3D to)
    {
        var alg = BitmapAStarAlgorithm.Instance;

        if (!alg.CheckCondition(walker, map, from, to))
        {
            return null;
        }

        if (alg.Find(walker, map, from, to) is { Length: > 0 } open)
        {
            return open;
        }

        return BotConfig.OpenDoors && alg.Find(doorWalker, map, from, to) is { Length: > 0 } path && Openable(walker, map, path, from, to)
            ? path
            : null;
    }

    /// <summary>The tile a door shuts off, also while it stands open (an open door has swung to the tile beside it).</summary>
    public static Point3D Doorway(BaseDoor door) =>
        door.Open ? new Point3D(door.X - door.Offset.X, door.Y - door.Offset.Y, door.Z - door.Offset.Z) : door.Location;

    /// <summary>Does anyone but <paramref name="bot"/> stand in this door's way: in the doorway, or within 2 tiles of it (its steps)?</summary>
    public static bool IsCrowded(Mobile bot, BaseDoor door)
    {
        var way = Doorway(door);

        foreach (var m in door.Map.GetMobilesInRange(way, 2))
        {
            if (m != bot && m.Alive && Math.Abs(m.Z - way.Z) < 16)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Does a public house let <paramref name="bot"/> through a door with this access level? The rule
    /// of BaseHouseDoor.CheckAccess, for a house the bot has no part in.
    /// </summary>
    internal static bool LetsIn(BaseHouse house, Mobile bot, SecureLevel level) =>
        house.IsAosRules && house.Public && !house.IsBanned(bot) && house.HasSecureAccess(bot, level);

    /// <summary>Opens <paramref name="door"/> for <paramref name="bot"/> as a player double-click would, if it may. True if the door is now open.</summary>
    public static bool TryOpen(Mobile bot, BaseDoor door)
    {
        if (!MayOpen(bot, door) || !bot.InRange(door.GetWorldLocation(), 2))
        {
            return false;
        }

        door.Use(bot);
        return door.Open;
    }
}
