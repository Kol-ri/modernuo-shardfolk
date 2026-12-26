// =====================================================================================
//  Shardfolk / BotOrphans.cs
//
//  Orphan bot bodies: bot bodies whose profile is gone. bots.json and the bodies are both
//  written only with world saves, so they match after a crash or a stop. Orphans come from a
//  bots.json restored or replaced without its world save (see docs/data-files.md).
//  Start-up drops profiles whose body is missing, but nothing else ever finds bodies whose
//  profile is missing: they stand where they were, brainless.
//
//  A body counts as an orphan only if it is a PlayerMobile with no account and no
//  Mobile.Player flag that is not in bots.json. Every real player's character has an
//  account and the Player flag (only character creation makes PlayerMobiles), so no real
//  character can match. The scan uses a whole-map spatial query on each facet; the Internal
//  map has no spatial index and is skipped there (logged-out players wait on it, and so do
//  bots the daily rhythm logged out); [BotOrphans and the panel's Delete orphans also scan
//  it (FindOnInternalMap, a cold full pass) and delete what they find there too.
//
//  Start-up logs them, and deletes them when shardfolk.removeOrphans is on (default off).
//  [BotOrphans lists them; [BotOrphans delete (Administrator) deletes them. One that owns a
//  house is never deleted: that would leave the house without an owner. The count guard
//  (WhyGuardRefuses) refuses when the orphans look like a broken bots.json; an Administrator
//  who knows bots.json is right passes it with [BotOrphans delete force (or the panel's
//  confirm). The same guard refuses while bots.json and the world save do not match
//  (BotSaveCheck): those bodies may get their profiles back. Nothing passes WhyNeverDelete: with bots.json not loaded, every bot looks like
//  an orphan.
// =====================================================================================

using System.Collections.Generic;
using Server.Commands;
using Server.Logging;
using Server.Mobiles;
using Server.Multis;
using Server.Text;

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
            unsafeReason != null ? $"; NOT deleting them{(BotConfig.RemoveOrphans ? " (shardfolk.removeOrphans skipped at this start)" : "")}: {unsafeReason}"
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
    /// would look like an orphan. Then nothing is deleted automatically, and by hand only with
    /// force past the count guard (see WhyNeverDelete, WhyGuardRefuses).
    /// </summary>
    public static string WhyUnsafeToDelete(List<PlayerMobile> orphans) => WhyNeverDelete(orphans) ?? WhyGuardRefuses(orphans);

    /// <summary>
    /// Null unless bots.json was not loaded (Shardfolk disabled, the file unreadable): then there
    /// is nothing to tell bots from orphans by, and not even force deletes.
    /// </summary>
    public static string WhyNeverDelete(List<PlayerMobile> orphans) =>
        orphans.Count > 0 && (!BotConfig.Enabled || !BotManager.ProfilesLoaded)
            ? "bots.json was not loaded (Shardfolk disabled, or the file could not be read)"
            : null;

    /// <summary>
    /// Null unless the guard refuses: bots.json does not match the world save, no profiles at all, or at
    /// least as many orphans as bots with a profile. An Administrator passes it with force when bots.json is known right.
    /// </summary>
    public static string WhyGuardRefuses(List<PlayerMobile> orphans)
    {
        if (orphans.Count == 0)
        {
            return null;
        }

        if (BotSaveCheck.Mismatch)
        {
            return "the world save and bots.json come from different moments, so these bots may only miss their profiles (see the log for how to restore them)";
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

    /// <summary>"578 on Trammel, 3 on Felucca; 2 own a house": the count per facet and the house owners (which are kept).</summary>
    public static string Summary(List<PlayerMobile> orphans)
    {
        var perFacet = new SortedDictionary<string, int>();
        var owners = 0;

        foreach (var m in orphans)
        {
            var name = m.Map == Map.Internal ? $"{m.LogoutMap?.Name ?? "no facet"} (logged out)" : m.Map?.Name ?? "no facet";
            perFacet[name] = perFacet.GetValueOrDefault(name) + 1;

            if (BaseHouse.HasHouse(m))
            {
                owners++;
            }
        }

        using var sb = ValueStringBuilder.Create();

        foreach (var (facet, count) in perFacet)
        {
            if (sb.Length > 0)
            {
                sb.Append(", ");
            }

            sb.Append($"{count} on {facet}");
        }

        if (owners > 0)
        {
            sb.Append($"; {owners} own a house");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Deletes <paramref name="orphans"/> for <paramref name="staff"/> ([BotOrphans delete, the
    /// panel), keeping house owners, and logs who did it, how many per facet, and whether it
    /// went past the count guard (<paramref name="forcedPast"/>: the guard's reason). Callers
    /// check WhyNeverDelete, and WhyGuardRefuses unless forced. Returns the reply.
    /// </summary>
    public static string DeleteFor(Mobile staff, List<PlayerMobile> orphans, string forcedPast)
    {
        var summary = Summary(orphans);
        var (deleted, kept) = Delete(orphans);

        if (forcedPast != null)
        {
            logger.Warning(
                "{Staff} deleted {Deleted} orphan bot bodies ({Summary}), kept {Kept} that own a house, past the guard ({Reason})",
                staff.Name, deleted, summary, kept, forcedPast
            );
        }
        else
        {
            logger.Information(
                "{Staff} deleted {Deleted} orphan bot bodies ({Summary}), kept {Kept} that own a house",
                staff.Name, deleted, summary, kept
            );
        }

        return $"Deleted {deleted} orphan bot bodies; kept {kept} that own a house.";
    }

    /// <summary>One line for a list or the log.</summary>
    public static string Describe(PlayerMobile m) =>
        m.Map == Map.Internal
            ? $"{m.Name} ({m.Serial}), logged out at {m.LogoutLocation} on {m.LogoutMap}{(BaseHouse.HasHouse(m) ? ", owns a house" : "")}"
            : $"{m.Name} ({m.Serial}) at {m.Location} on {m.Map}{(BaseHouse.HasHouse(m) ? ", owns a house" : "")}";

    /// <summary>Every orphan body, on the facets and waiting on the internal map: what delete removes.</summary>
    public static List<PlayerMobile> FindAll()
    {
        var all = Find();
        all.AddRange(FindOnInternalMap());
        return all;
    }

    [Usage("BotOrphans [delete [force]]")]
    [Description("Lists bot bodies with no bot profile (name, serial, location, facet), on the facets and logged out on the internal map. 'delete' (Administrator) deletes them, except any that own a house; it refuses when the orphans look like a broken bots.json (as many orphans as bots, or no bots at all), unless 'force' is given by an Administrator who knows bots.json is right.")]
    internal static void BotOrphans_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;
        var delete = e.Length > 0 && e.GetString(0).InsensitiveEquals("delete");
        var force = delete && e.Length > 1 && e.GetString(1).InsensitiveEquals("force");

        if (e.Length > (delete ? 2 : 0) || delete && e.Length == 2 && !force)
        {
            BotReply.Send(from, "Usage: [BotOrphans [delete [force]]");
            return;
        }

        var orphans = Find();
        var waiting = FindOnInternalMap();
        var all = new List<PlayerMobile>(orphans);
        all.AddRange(waiting);

        BotReply.Send(from, $"{orphans.Count} orphan bot bodies:");

        foreach (var m in orphans)
        {
            BotReply.Send(from, $"  {Describe(m)}");
        }

        if (waiting.Count > 0)
        {
            BotReply.Send(from, 33, $"{waiting.Count} bot bodies with no profile wait on the internal map (logged out):");

            foreach (var m in waiting)
            {
                BotReply.Send(from, $"  {Describe(m)}");
            }
        }

        if (all.Count > 0)
        {
            BotReply.Send(from, $"In all: {Summary(all)}.");
        }

        var never = WhyNeverDelete(all);
        var guard = never == null ? WhyGuardRefuses(all) : null;

        if (never != null)
        {
            BotReply.Send(from, 33, $"These may not be real orphans and will not be deleted: {never}.");
        }
        else if (guard != null)
        {
            BotReply.Send(
                from, 33,
                $"These may not be real orphans: {guard}. They are not deleted unless an Administrator who knows bots.json is right uses [BotOrphans delete force."
            );
        }

        if (!delete || all.Count == 0 || never != null || guard != null && !force)
        {
            return;
        }

        if (from.AccessLevel < AccessLevel.Administrator)
        {
            BotReply.Send(from, "Deleting orphans needs Administrator access.");
            return;
        }

        BotReply.Send(from, DeleteFor(from, all, guard));
    }
}
