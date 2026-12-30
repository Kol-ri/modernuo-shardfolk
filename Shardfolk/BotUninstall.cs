// =====================================================================================
//  Shardfolk / BotUninstall.cs
//
//  [BotUninstall: takes Shardfolk out of a running shard before the module is removed.
//
//  Without an argument it reports what would go: bots per facet (dormant, logged-out and ghost
//  bots included: it walks the profiles, and a logged-out bot counts on the facet it left),
//  orphan bodies (BotOrphans, internal map included), [BotRoads route markers (the only
//  Shardfolk type a world save can hold) and every bot or orphan that owns a house.
//
//  "confirm", within ConfirmWindow of the same staff member's report, deletes it all: brains
//  stopped, bodies and profiles deleted, orphans and markers deleted. A house owner is kept
//  (and stays in bots.json) without its skill title, unless "houses" is given; deleting one
//  leaves its house without an owner. Then shardfolk.enabled is written false to modernuo.json (backed up first), no bot is
//  created for the rest of the run, and a world save starts, so the bodies and bots.json are
//  written together. The [Bots panel's Admin page (Survey, Uninstall) uses Look, NoteReport and Confirm.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Commands;
using Server.Logging;
using Server.Mobiles;
using Server.Multis;

namespace Server.Shardfolk;

public static class BotUninstall
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotUninstall));

    /// <summary>How long after their report a staff member may confirm.</summary>
    public static readonly TimeSpan ConfirmWindow = TimeSpan.FromMinutes(2);

    internal const string NextSteps =
        "Next: stop the server, reverse the patches you applied and remove the module (docs/install.md, \"Uninstall\").";

    // When each staff member last ran the report: Core.TickCount values.
    private static readonly Dictionary<Serial, long> _reports = new();

    private static bool _configWritten;

    private static Action _saveWorld = World.Save;

    /// <summary>Tests: stands in for World.Save (null = back to normal).</summary>
    internal static void SetSaveForTests(Action save) => _saveWorld = save ?? World.Save;

    /// <summary>Tests: forgets the reports and the config write.</summary>
    internal static void ResetForTests()
    {
        _reports.Clear();
        _configWritten = false;
    }

    /// <summary>A bot or orphan body that owns houses, and where they are.</summary>
    public sealed record HouseOwner(Mobile Body, bool Orphan, List<BaseHouse> Houses);

    public sealed record Survey(
        SortedDictionary<string, int> BotsPerFacet, int Bots, List<PlayerMobile> Orphans, int Markers, List<HouseOwner> HouseOwners
    );

    public sealed record Result(
        int Bots, int Orphans, int Markers, List<HouseOwner> Kept, List<HouseOwner> DeletedOwners, string Backup, string ConfigError
    );

    /// <summary>What [BotUninstall confirm would delete. Cold path: scans every map once.</summary>
    public static Survey Look()
    {
        var perFacet = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var owners = new List<HouseOwner>();

        foreach (var profile in BotManager.AllProfiles)
        {
            var body = World.FindMobile((Serial)profile.Serial) is { Deleted: false } b ? b : null;
            var facet = BotManager.EffectiveMap(body)?.Name ?? "no body";
            perFacet[facet] = perFacet.GetValueOrDefault(facet) + 1;
            AddIfOwner(owners, body, false);
        }

        var orphans = FindOrphans();

        foreach (var m in orphans)
        {
            AddIfOwner(owners, m, true);
        }

        return new Survey(perFacet, BotManager.ProfileCount, orphans, RoadMarker.Count, owners);
    }

    /// <summary>Orphan bodies on the facets and on the internal map.</summary>
    private static List<PlayerMobile> FindOrphans()
    {
        var orphans = BotOrphans.Find();
        orphans.AddRange(BotOrphans.FindOnInternalMap());
        return orphans;
    }

    private static void AddIfOwner(List<HouseOwner> owners, Mobile body, bool orphan)
    {
        if (body != null && BaseHouse.HasHouse(body))
        {
            owners.Add(new HouseOwner(body, orphan, BaseHouse.GetHouses(body)));
        }
    }

    /// <summary>
    /// Deletes every bot, orphan body and route marker (house owners only with
    /// <paramref name="houses"/>), writes shardfolk.enabled false and stops bot creation for
    /// the rest of the run. Does not save the world: the command does. Game thread.
    /// </summary>
    public static Result Execute(bool houses)
    {
        var orphans = FindOrphans();
        var kept = new List<HouseOwner>();
        var deletedOwners = new List<HouseOwner>();
        int bots = 0, orphanCount = 0;

        BotManager.StopAllBrains();

        var profiles = new BotProfile[BotManager.ProfileCount];

        for (var i = 0; i < profiles.Length; i++)
        {
            profiles[i] = BotManager.AllProfiles[i];
        }

        foreach (var profile in profiles)
        {
            var body = World.FindMobile((Serial)profile.Serial) is { Deleted: false } b ? b : null;

            if (!Remove(body, false, houses, kept, deletedOwners))
            {
                continue;
            }

            BotManager.RemoveProfileForUninstall(profile);
            bots++;
        }

        foreach (var m in orphans)
        {
            if (!m.Deleted && Remove(m, true, houses, kept, deletedOwners))
            {
                orphanCount++;
            }
        }

        var markers = RoadMarker.DeleteAll();

        BotManager.SaveProfiles();
        BotManager.MarkUninstalled();

        string backup = null, configError = null;

        if (!_configWritten)
        {
            (configError, backup) = ShardfolkConfigFile.Write([("enabled", "false")]);
            _configWritten = configError == null;
        }

        return new Result(bots, orphanCount, markers, kept, deletedOwners, backup, configError);
    }

    /// <summary>Deletes <paramref name="body"/> (null: nothing to delete) unless it owns a house and <paramref name="houses"/> is off. False if kept.</summary>
    private static bool Remove(Mobile body, bool orphan, bool houses, List<HouseOwner> kept, List<HouseOwner> deletedOwners)
    {
        if (body == null)
        {
            return true;
        }

        if (BaseHouse.HasHouse(body))
        {
            var owner = new HouseOwner(body, orphan, BaseHouse.GetHouses(body));

            if (!houses)
            {
                kept.Add(owner);
                BotTitles.Clear(body);
                return false;
            }

            deletedOwners.Add(owner);
        }

        body.Delete();
        return true;
    }

    /// <summary>Notes that <paramref name="from"/> saw the report now.</summary>
    internal static void NoteReport(Mobile from) => _reports[from.Serial] = Core.TickCount;

    /// <summary>True if <paramref name="from"/> ran the report within ConfirmWindow.</summary>
    internal static bool HasRecentReport(Mobile from) =>
        _reports.TryGetValue(from.Serial, out var at) && Core.TickCount - at <= (long)ConfirmWindow.TotalMilliseconds;

    [Usage("BotUninstall [confirm] [houses]")]
    [Description("Removes Shardfolk from the running shard before the module is taken out. Without an argument it reports what would go: bots per facet, orphan bodies, road markers and house-owning bots. 'confirm' (within 2 minutes of your report) deletes them, sets shardfolk.enabled false in modernuo.json (backed up first), stops bot creation until restart and saves the world. House owners are kept unless 'houses' is given.")]
    internal static void BotUninstall_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;
        bool confirm = false, houses = false;

        for (var i = 0; i < e.Length; i++)
        {
            var arg = e.GetString(i);

            if (arg.InsensitiveEquals("confirm"))
            {
                confirm = true;
            }
            else if (arg.InsensitiveEquals("houses"))
            {
                houses = true;
            }
            else
            {
                BotReply.Send(from, "Usage: [BotUninstall [confirm] [houses]");
                return;
            }
        }

        if (WhyRefused() is { } refusal)
        {
            BotReply.Send(from, 33, refusal);
            return;
        }

        if (confirm)
        {
            Confirm(from, houses);
            return;
        }

        Report(from, Look(), houses);
        NoteReport(from);
    }

    /// <summary>Null if [BotUninstall can run now (report or confirm), else why not, for the staff member.</summary>
    public static string WhyRefused()
    {
        if (!BotConfig.Enabled)
        {
            return "Shardfolk is disabled (shardfolk.enabled is false), so bots.json was not read and bots cannot be told from orphans. Enable it and restart to use [BotUninstall, or delete the bodies with [Delete (see docs/install.md, \"Uninstall\").";
        }

        if (BotProfileStore.ReadOnly)
        {
            return $"Shardfolk is read-only ({BotProfileStore.ReadOnlyReason}): fix bots.json first, or delete the bodies with [Delete (see docs/install.md, \"Uninstall\").";
        }

        return null;
    }

    /// <summary>
    /// [BotUninstall confirm [houses] and the [Bots panel's Uninstall: refused (and says why) unless
    /// <paramref name="from"/> saw a report within ConfirmWindow; otherwise deletes, tells
    /// <paramref name="from"/> the result and next steps, logs it and starts a world save.
    /// Null if refused. Game thread.
    /// </summary>
    public static Result Confirm(Mobile from, bool houses)
    {
        if (WhyRefused() is { } refusal)
        {
            BotReply.Send(from, 33, refusal);
            return null;
        }

        if (!HasRecentReport(from))
        {
            BotReply.Send(from, 33, "Run the [BotUninstall report (or the panel's Survey) first and check it, then confirm within 2 minutes.");
            return null;
        }

        _reports.Remove(from.Serial);

        var result = Execute(houses);
        Reply(from, result);

        logger.Information(
            "Shardfolk: {Staff} uninstalled Shardfolk: deleted {Bots} bots, {Orphans} orphan bodies, {Markers} road markers; " +
            "kept {Kept} house owners, deleted {DeletedOwners} (houses left without an owner); shardfolk.enabled false, backup {Backup}",
            from.Name, result.Bots, result.Orphans, result.Markers, result.Kept.Count, result.DeletedOwners.Count,
            result.Backup ?? "none"
        );

        foreach (var owner in result.Kept)
        {
            logger.Information("Shardfolk:   kept house owner {Owner}", Describe(owner));
        }

        foreach (var owner in result.DeletedOwners)
        {
            logger.Warning("Shardfolk:   deleted house owner {Owner}; the house has no owner now", Describe(owner));
        }

        logger.Information("Shardfolk: uninstalled for this run. {Next}", NextSteps);

        _saveWorld();
        return result;
    }

    private static void Report(Mobile from, Survey s, bool houses)
    {
        BotReply.Send(from, $"[BotUninstall would delete {s.Bots} bots, {s.Orphans.Count} orphan bodies and {s.Markers} road markers.");

        foreach (var (facet, count) in s.BotsPerFacet)
        {
            BotReply.Send(from, $"  {facet}: {count} bots");
        }

        foreach (var m in s.Orphans)
        {
            BotReply.Send(from, $"  orphan: {m.Name} ({m.Serial}) on {BotManager.EffectiveMap(m)}");
        }

        if (s.HouseOwners.Count > 0)
        {
            BotReply.Send(
                from, 33,
                $"{s.HouseOwners.Count} own a house: {(houses ? "'houses' deletes them too, leaving each house without an owner" : "kept unless you add 'houses' (which leaves each house without an owner)")}:"
            );

            foreach (var owner in s.HouseOwners)
            {
                BotReply.Send(from, $"  {Describe(owner)}");
            }
        }

        BotReply.Send(
            from,
            $"Then shardfolk.enabled is set false in modernuo.json (backed up first) and the world is saved. To go ahead: [BotUninstall confirm{(houses ? " houses" : "")} within 2 minutes."
        );
    }

    private static void Reply(Mobile from, Result r)
    {
        BotReply.Send(from, $"Shardfolk uninstalled: deleted {r.Bots} bots, {r.Orphans} orphan bodies and {r.Markers} road markers.");

        if (r.Kept.Count > 0)
        {
            BotReply.Send(from, 33, $"Kept {r.Kept.Count} house owners (they stay in bots.json and stand still from now on):");

            foreach (var owner in r.Kept)
            {
                BotReply.Send(from, $"  {Describe(owner)}");
            }
        }

        if (r.DeletedOwners.Count > 0)
        {
            BotReply.Send(from, 33, $"Deleted {r.DeletedOwners.Count} house owners: their houses have no owner now:");

            foreach (var owner in r.DeletedOwners)
            {
                BotReply.Send(from, $"  {Describe(owner)}");
            }
        }

        if (r.ConfigError != null)
        {
            BotReply.Send(from, 33, $"shardfolk.enabled was NOT written: {r.ConfigError} Set it false by hand before the next start.");
        }
        else if (r.Backup != null)
        {
            BotReply.Send(from, $"shardfolk.enabled is false in modernuo.json; the copy from before is {r.Backup}.");
        }
        else
        {
            BotReply.Send(from, "shardfolk.enabled was already written false earlier in this run.");
        }

        BotReply.Send(from, "No bots are created until restart. Saving the world now, so the bodies and bots.json are written together.");
        BotReply.Send(from, NextSteps);
    }

    /// <summary>"Name (serial), orphan, house at (x, y, z) on Facet; ...".</summary>
    internal static string Describe(HouseOwner owner)
    {
        var houses = new List<string>(owner.Houses.Count);

        foreach (var house in owner.Houses)
        {
            houses.Add($"{house.Location} on {house.Map}");
        }

        var where = houses.Count > 0 ? string.Join("; ", houses) : "unknown";
        return $"{owner.Body.Name} ({owner.Body.Serial}){(owner.Orphan ? ", orphan" : "")}, house at {where}";
    }
}
