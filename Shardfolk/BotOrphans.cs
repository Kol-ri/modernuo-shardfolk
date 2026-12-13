// =====================================================================================
//  Shardfolk / BotOrphans.cs
//
//  Orphan bot bodies: bot bodies whose profile is gone. Profiles are written to bots.json
//  the moment a bot is created or deleted, bodies only at the next world save, so a stop
//  without a save after [BotDelete (or a crash) brings the body back without its profile.
//  Start-up drops profiles whose body is missing, but nothing else ever finds bodies whose
//  profile is missing: they stand where they were, brainless.
//
//  A body counts as an orphan only if it is a PlayerMobile with no account and no
//  Mobile.Player flag that is not in bots.json. Every real player's character has an
//  account and the Player flag (only character creation makes PlayerMobiles), so no real
//  character can match. The scan uses a whole-map spatial query on each facet; the Internal
//  map has no spatial index and is skipped there (logged-out players wait on it, and so do
//  bots the daily rhythm logged out); [BotOrphans alone also scans it (FindOnInternalMap).
//
//  Start-up logs them, and deletes them when shardfolk.removeOrphans is on (default off).
//  [BotOrphans lists them; [BotOrphans delete (Administrator) deletes them. One that owns a
//  house is never deleted: that would leave the house without an owner.
// =====================================================================================

using System.Collections.Generic;
using Server.Commands;
using Server.Logging;
using Server.Mobiles;
using Server.Multis;

namespace Server.Shardfolk;

public static class BotOrphans
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotOrphans));

    public static void Configure()
    {
        CommandSystem.Register("BotOrphans", AccessLevel.GameMaster, BotOrphans_OnCommand);
    }

    /// <summary>Every orphan bot body on the facets. Cold path: a full scan of each map.</summary>
    public static List<PlayerMobile> Find()
    {
        var known = BotManager.ProfileSerials();
        var orphans = new List<PlayerMobile>();

        foreach (var map in Map.AllMaps)
        {
            if (map == null || map == Map.Internal)
            {
                continue;
            }

            foreach (var m in map.GetMobilesInBounds<PlayerMobile>(new Rectangle2D(0, 0, map.Width, map.Height)))
            {
                if (IsOrphan(m, known))
                {
                    orphans.Add(m);
                }
            }
        }

        return orphans;
    }

    private static bool IsOrphan(PlayerMobile m, HashSet<uint> known) =>
        !m.Deleted && m.Account == null && !m.Player && !known.Contains(m.Serial.Value);

    /// <summary>
    /// Start-up: logs every orphan, and deletes them when shardfolk.removeOrphans is on.
    /// </summary>
    public static void CheckAtStartup()
    {
        var orphans = Find();

        if (orphans.Count == 0)
        {
            return;
        }

        var unsafeReason = WhyUnsafeToDelete(orphans);

        logger.Warning(
            "Shardfolk: {Count} orphan bot bodies (no profile){Action}",
            orphans.Count,
            unsafeReason != null ? $"; NOT deleting them: {unsafeReason}"
            : BotConfig.RemoveOrphans ? ", deleting them (shardfolk.removeOrphans)"
            : "; [BotOrphans delete removes them"
        );

        foreach (var m in orphans)
        {
            logger.Warning("Shardfolk:   {Orphan}", Describe(m));
        }

        if (BotConfig.RemoveOrphans && unsafeReason == null)
        {
            var (deleted, kept) = Delete(orphans);
            logger.Warning("Shardfolk: deleted {Deleted} orphan bot bodies, kept {Kept} that own a house", deleted, kept);
        }
    }

    /// <summary>
    /// Null if deleting <paramref name="orphans"/> is safe, else why not. An orphan only means
    /// something if bots.json was read: with no profiles loaded (Shardfolk disabled, or the
    /// file unreadable), or none at all, or at least as many orphans as bots with a profile
    /// (a broken or replaced bots.json, not a few bodies left by an unsaved stop), every bot
    /// would look like an orphan. Then nothing is deleted, automatically or by hand.
    /// </summary>
    public static string WhyUnsafeToDelete(List<PlayerMobile> orphans)
    {
        if (orphans.Count == 0)
        {
            return null;
        }

        if (!BotConfig.Enabled || !BotManager.ProfilesLoaded)
        {
            return "bots.json was not loaded (Shardfolk disabled, or the file could not be read)";
        }

        if (BotManager.ProfileCount == 0)
        {
            return "bots.json has no profiles at all";
        }

        if (orphans.Count >= BotManager.ProfileCount)
        {
            return $"{orphans.Count} orphans against {BotManager.ProfileCount} bots with a profile; bots.json looks broken or replaced";
        }

        return null;
    }

    /// <summary>
    /// Deletes orphan bodies (and what they carry). One that owns a house is kept, because
    /// deleting it would leave the house without an owner: that needs deciding by hand.
    /// Callers check WhyUnsafeToDelete first.
    /// </summary>
    public static (int Deleted, int Kept) Delete(List<PlayerMobile> orphans)
    {
        int deleted = 0, kept = 0;

        foreach (var m in orphans)
        {
            if (m.Deleted)
            {
                continue;
            }

            if (BaseHouse.HasHouse(m))
            {
                kept++;
                continue;
            }

            m.Delete();
            deleted++;
        }

        return (deleted, kept);
    }

    /// <summary>
    /// Bot bodies on the internal map with no profile: logged out by the daily rhythm when their
    /// profile was lost. The internal map has no spatial index, so this scans every mobile once:
    /// for the [BotOrphans command only, never per tick.
    /// </summary>
    public static List<PlayerMobile> FindOnInternalMap()
    {
        var known = BotManager.ProfileSerials();
        var found = new List<PlayerMobile>();

        foreach (var m in World.Mobiles.Values)
        {
            if (m is PlayerMobile pm && pm.Map == Map.Internal && IsOrphan(pm, known))
            {
                found.Add(pm);
            }
        }

        return found;
    }

    /// <summary>One line for a list or the log.</summary>
    public static string Describe(PlayerMobile m) =>
        $"{m.Name} ({m.Serial}) at {m.Location} on {m.Map}{(BaseHouse.HasHouse(m) ? ", owns a house" : "")}";

    [Usage("BotOrphans [delete]")]
    [Description("Lists bot bodies with no bot profile (name, serial, location, facet). 'delete' (Administrator) deletes them, except any that own a house.")]
    private static void BotOrphans_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;
        var orphans = Find();
        var delete = e.Length > 0 && e.GetString(0).InsensitiveEquals("delete");

        var unsafeReason = WhyUnsafeToDelete(orphans);

        BotReply.Send(from, $"{orphans.Count} orphan bot bodies:");

        foreach (var m in orphans)
        {
            BotReply.Send(from, $"  {Describe(m)}");
        }

        var waiting = FindOnInternalMap();

        if (waiting.Count > 0)
        {
            BotReply.Send(from, 33, $"{waiting.Count} bot bodies with no profile wait on the internal map (logged out; listed only, never deleted here):");

            foreach (var m in waiting)
            {
                BotReply.Send(from, $"  {m.Name} ({m.Serial}), logged out at {m.LogoutLocation} on {m.LogoutMap}");
            }
        }

        if (unsafeReason != null)
        {
            BotReply.Send(from, 33, $"These may not be real orphans and will not be deleted: {unsafeReason}.");
        }

        if (!delete || orphans.Count == 0 || unsafeReason != null)
        {
            return;
        }

        if (from.AccessLevel < AccessLevel.Administrator)
        {
            BotReply.Send(from, "Deleting orphans needs Administrator access.");
            return;
        }

        var (deleted, kept) = Delete(orphans);
        logger.Information("{Staff} deleted {Deleted} orphan bot bodies, kept {Kept} that own a house", from.Name, deleted, kept);
        BotReply.Send(from, $"Deleted {deleted} orphan bot bodies; kept {kept} that own a house.");
    }
}
