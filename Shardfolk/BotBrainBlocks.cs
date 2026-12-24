// =====================================================================================
//  Shardfolk / BotBrainBlocks.cs
//
//  Places a bot cannot get to, and how long it stays away from them.
//
//  Shopkeepers: one behind a locked door, or in a corner with no tile to stand on. A walk to one
//  that fails blocks that NPC (never the shop next door) for this bot, so its planners pick another.
//
//  Dungeons: one whose gate the bot cannot reach (under a ledge, behind a wall) though it reaches the
//  waypoint. The gate is blocked, and the dungeon with it (IsDungeonBlocked), however far apart they are.
//
//  Each failure in a row makes the block longer; getting there clears it. A walk that ended for
//  another reason (a fight, a request, a player watching) says nothing about the way there and
//  counts as no failure.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Server.Mobiles;

namespace Server.Shardfolk;

public sealed partial class BotBrain
{
    /// <summary>The longest a shopkeeper or a dungeon is skipped, however often the bot failed to reach it.</summary>
    internal const int MaxBlockMinutes = 4 * 60;

    // Each failure in a row multiplies the block by this: 10, 30, 90, 240 minutes by default.
    private const int BlockGrowth = 3;

    // A failure this old no longer counts towards the next block; also keeps the lists short.
    private const long FailureForgottenMs = 24 * 60 * 60 * 1000L;

    private readonly Dictionary<Serial, (int Fails, long At)> _shopkeeperFails = new();
    private readonly Dictionary<(Map Map, Point3D Gate), (int Fails, long At)> _gateFails = new();

    private static bool IsShopkeeper(Mobile m) => m is BaseVendor or PlayerVendor;

    // Players near the end of a walk to a shop or a dungeon's gate say nothing about the way there.
    private static bool KeepsOpenWhenWatched(BotStep step) => step.ToGate || IsShopkeeper(step.TargetMobile);

    /// <summary>
    /// Blocks the shopkeeper the current step walks to, and only it. <paramref name="unreachable"/>:
    /// the bot found no way there (not merely a crowd), so the next block is longer.
    /// </summary>
    private void BlockShopkeeper(Mobile npc, bool unreachable)
    {
        var minutes = unreachable ? CountFailure(_shopkeeperFails, npc.Serial) : BotConfig.WalkBlockMinutes;

        // No map or point: a reachable shopkeeper standing next to it stays open.
        _blocked.Add(new BlockedGoal(null, default, npc.Serial, Core.TickCount + minutes * 60000L));
        Watch?.Add($"cannot get to {npc.Name} ({npc.GetType().Name}): skipped for {minutes} min");
    }

    /// <summary>
    /// Blocks the dungeon gate the current step walks to. <paramref name="unreachable"/>: as for
    /// <see cref="BlockShopkeeper"/>.
    /// </summary>
    private void BlockGate(Map map, Point3D gate, bool unreachable)
    {
        var minutes = unreachable ? CountFailure(_gateFails, (map, gate)) : BotConfig.WalkBlockMinutes;
        _blocked.Add(new BlockedGoal(map, gate, Serial.Zero, Core.TickCount + minutes * 60000L));
        Watch?.Add($"cannot get to the dungeon gate at {gate}: skipped for {minutes} min");
    }

    /// <summary>
    /// True if this bot recently could not get to the dungeon at <paramref name="waypoint"/>: neither to the
    /// waypoint nor, if it has one, to its gate. Every choice of a dungeon asks this, never
    /// <see cref="IsGoalBlocked"/>: a gate may stand farther from its waypoint than a block reaches.
    /// </summary>
    public bool IsDungeonBlocked(Map map, Point3D waypoint) =>
        IsGoalBlocked(map, waypoint) ||
        BotDungeons.Get(map, waypoint) is { HasInside: true } site && IsGoalBlocked(map, site.Gate);

    // One more failure in a row; returns how long the block after it lasts.
    private static int CountFailure<T>(Dictionary<T, (int Fails, long At)> failures, T place)
    {
        var now = Core.TickCount;

        foreach (var (key, fail) in failures)
        {
            if (now - fail.At >= FailureForgottenMs)
            {
                failures.Remove(key);
            }
        }

        ref var known = ref CollectionsMarshal.GetValueRefOrAddDefault(failures, place, out _);
        known = (known.Fails + 1, now);
        return BlockMinutes(known.Fails);
    }

    /// <summary>How long the block after <paramref name="fails"/> failures in a row lasts.</summary>
    internal static int BlockMinutes(int fails)
    {
        long minutes = BotConfig.WalkBlockMinutes;
        var most = Math.Max(MaxBlockMinutes, minutes);

        for (var i = 1; i < fails && minutes < most; i++)
        {
            minutes *= BlockGrowth;
        }

        return (int)Math.Min(minutes, most);
    }

    /// <summary>The mobiles this bot skips now because it could not get to them, or null.</summary>
    internal List<Serial> BlockedShopkeepers()
    {
        List<Serial> blocked = null;

        foreach (var b in _blocked)
        {
            if (b.Mobile != Serial.Zero && Core.TickCount - b.Until < 0)
            {
                (blocked ??= new List<Serial>()).Add(b.Mobile);
            }
        }

        return blocked;
    }

    // It got there after all: the way is open, whatever failed before.
    private void ShopkeeperReached(Mobile npc)
    {
        if (npc != null && _shopkeeperFails.Remove(npc.Serial))
        {
            _blocked.RemoveAll(b => b.Mobile == npc.Serial);
        }
    }

    /// <summary>The bot is inside: the way to this gate is open, whatever failed before.</summary>
    internal void GatePassed(Map map, Point3D gate)
    {
        _gateFails.Remove((map, gate));
        _blocked.RemoveAll(b => b.Map == map && b.Point == gate);
    }

    // Shopkeepers already reported as out of reach; game thread only.
    private static readonly HashSet<Serial> _shopkeepersWarned = new();

    /// <summary>There is no tile by the shopkeeper a bot could stand on and leave again: blocks it for this bot.</summary>
    private void NoWayToShopkeeper(Mobile npc)
    {
        if (_shopkeepersWarned.Add(npc.Serial))
        {
            logger.Warning(
                "Shardfolk: {Name} ({Activity}): cannot get to {Npc} ({Type}) at {Location} on {Map}: no free tile with a way out near it, as behind a locked door or a closed counter. Bots skip it for a while; logged once per shopkeeper",
                Profile.Name, Activity, npc.Name, npc.GetType().Name, npc.Location, npc.Map?.Name
            );
        }

        BlockGoal(npc.Map, npc.Location, true);
    }
}
