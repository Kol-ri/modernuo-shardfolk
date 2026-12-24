// =====================================================================================
//  Shardfolk / BotBrainBlocks.cs
//
//  Shopkeepers a bot cannot get to: one behind a locked door, or in a corner with no tile to
//  stand on. A walk to one that fails blocks that NPC (never the shop next door) for this bot,
//  so its planners pick another. Each failure in a row makes the block longer; an arrival
//  clears it. A walk that ended for another reason (a fight, a request, a player watching)
//  says nothing about the way there and blocks nothing.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Mobiles;

namespace Server.Shardfolk;

public sealed partial class BotBrain
{
    /// <summary>The longest a shopkeeper is skipped, however often the bot failed to reach it.</summary>
    internal const int MaxShopkeeperBlockMinutes = 4 * 60;

    // Each failure in a row multiplies the block by this: 10, 30, 90, 240 minutes by default.
    private const int BlockGrowth = 3;

    // A failure this old no longer counts towards the next block; also keeps the list short.
    private const long FailureForgottenMs = 24 * 60 * 60 * 1000L;

    private readonly Dictionary<Serial, (int Fails, long At)> _shopkeeperFails = new();

    private static bool IsShopkeeper(Mobile m) => m is BaseVendor or PlayerVendor;

    /// <summary>
    /// Blocks the shopkeeper the current step walks to, and only it. <paramref name="unreachable"/>:
    /// the bot found no way there (not merely a crowd), so the next block is longer.
    /// </summary>
    private void BlockShopkeeper(Mobile npc, bool unreachable)
    {
        var minutes = BotConfig.WalkBlockMinutes;

        if (unreachable)
        {
            var now = Core.TickCount;
            ForgetOldFailures(now);
            var fails = _shopkeeperFails.TryGetValue(npc.Serial, out var known) ? known.Fails + 1 : 1;
            _shopkeeperFails[npc.Serial] = (fails, now);
            minutes = ShopkeeperBlockMinutes(fails);
        }

        // No map or point: a reachable shopkeeper standing next to it stays open.
        _blocked.Add(new BlockedGoal(null, default, npc.Serial, Core.TickCount + minutes * 60000L));
        Watch?.Add($"cannot get to {npc.Name} ({npc.GetType().Name}): skipped for {minutes} min");
    }

    /// <summary>How long the block after <paramref name="fails"/> failures in a row lasts.</summary>
    internal static int ShopkeeperBlockMinutes(int fails)
    {
        long minutes = BotConfig.WalkBlockMinutes;
        var most = Math.Max(MaxShopkeeperBlockMinutes, minutes);

        for (var i = 1; i < fails && minutes < most; i++)
        {
            minutes *= BlockGrowth;
        }

        return (int)Math.Min(minutes, most);
    }

    private void ForgetOldFailures(long now)
    {
        foreach (var (serial, fail) in _shopkeeperFails)
        {
            if (now - fail.At >= FailureForgottenMs)
            {
                _shopkeeperFails.Remove(serial);
            }
        }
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
        if (npc == null || !_shopkeeperFails.Remove(npc.Serial))
        {
            return;
        }

        for (var i = _blocked.Count - 1; i >= 0; i--)
        {
            if (_blocked[i].Mobile == npc.Serial)
            {
                _blocked.RemoveAt(i);
            }
        }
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
