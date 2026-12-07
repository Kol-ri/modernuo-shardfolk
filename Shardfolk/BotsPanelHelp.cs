// =====================================================================================
//  Shardfolk / BotsPanelHelp.cs
//
//  The '?' text of each [Bots panel page. README.md, "Staff panel ([Bots)", says the same at
//  more length: change both together.
// =====================================================================================

namespace Server.Shardfolk;

internal static class BotsPanelHelp
{
    private const string Common =
        "<BR><BR>Every button runs the command named in brackets, as if you typed it; its reply shows in yellow at the " +
        "top (red for a refusal) and in your journal. Buttons marked (Admin) in this help need Administrator access " +
        "and are hidden from Game Masters.";

    private const string Overview =
        "<B>Overview</B><BR>" +
        "Bots active and dormant (over maxActive), and the maxBots and maxActive settings. Bots per home facet " +
        "against the autoPopulateFacets target. Players online, and Paused: yes when pauseWhenEmpty is on and no " +
        "one is online. LLM chat state and any back-off. Think time over the last minute. The last bots.json write " +
        "at a world save, and changes still waiting for the next save. A red line means bots.json is read-only." +
        "<BR><BR><B>Refresh</B> redraws the page." + Common;

    private const string Bots =
        "<B>Bots</B><BR>" +
        "<B>Name, Job, Facet + Filter</B>: show only bots whose name contains, job starts with, or facet starts " +
        "with the text. X clears the filter.<BR>" +
        "<B>New bot + Create at my feet</B> [BotCreate name job]: one-word name, job from the buttons below.<BR>" +
        "<B>Count, here, radius + Populate</B> [BotPopulate]: that many bots over the spawn points, or with 'here' " +
        "around you within the radius (default 12).<BR>" +
        "<B>Range + Unstick</B> [BotUnstick]: sends bots within range of you (default 30) home.<BR>" +
        "The boxes empty after a command runs.<BR>" +
        "<B>Target a bot</B>: click a bot to open its page.<BR>" +
        "<B>Rows</B>: Open (the bot's page), Go (to the bot), Watch (record its decisions; one bot at a time), " +
        "Delete (asks first). Doing is Walking, Working, Travelling, Chatting, Fighting, Waiting or Dead.<BR>" +
        "<B>Re-dress all bots</B> [BotOutfit all] (bottom of the page): every bot, a few a second, each when no " +
        "player can see it, for its current skills and Str, free (upgrade pieces included, no re-roll); only " +
        "outfit items are replaced (asks first, with the count)." +
        "<BR><BR><B>One bot</B>: where it is, its home, what it is doing, add-on state, persona, and its outfit " +
        "(level, rolled level and main skill, pieces it still wants to buy). Go, Watch, Watch off, Log to journal " +
        "[BotWatch], Delete (asks first). <B>Re-dress</B> [BotOutfit name]: dresses it now for its job and its " +
        "current skills and Str, free: any upgrade pieces it was saving for are given too and its wanted list is " +
        "cleared; lowered skills dress it down. It never re-rolls its level, and only outfit items are replaced " +
        "(plain clothes with outfits off). [BotOutfit name show lists what it wants and when it will shop. While watched, its last decisions show here." +
        Common;

    private const string Waypoints =
        "<B>Waypoints and spawns</B><BR>" +
        "<B>Kind + Label + this facet only + Add waypoint here</B> [BotAddWaypoint]: a waypoint where you stand. " +
        "'This facet only' needs a label. A Forge needs a forge within 1 tile.<BR>" +
        "<B>Clear kind</B> [BotClearWaypoints]: removes every waypoint of the kind picked (asks first, with the count).<BR>" +
        "<B>Check all</B> [BotCheckWaypoints]: lists waypoints a bot cannot use, in your journal.<BR>" +
        "<B>Check and fix</B> [BotCheckWaypoints fix]: removes them, or limits a 'Both' one to the facet where it " +
        "works (asks first, with the count).<BR>" +
        "<B>Auto</B> (Admin) [BotAutoWaypoints]: builds waypoints from the world.<BR>" +
        "<B>Spawn radius + Add spawn here</B> [BotAddSpawn], <B>Town radius + Add towns</B> [BotAddTownSpawns].<BR>" +
        "<B>Waypoints / Spawns</B> switch the list below. <B>Kind</B> and <B>Facet + Filter</B> show only entries whose " +
        "kind or facet starts with the text; X clears it. # is the number in the whole list. Each row: Del removes " +
        "it (asks first), Go takes you there ('Both' means your facet if it is Felucca or Trammel)." + Common;

    private const string Roads =
        "<B>Roads</B><BR>" +
        "<B>Info</B> [BotRoads info]: the road graphs loaded.<BR>" +
        "<B>Route to a target</B> [BotRoads route]: target a spot; the route from you shows with markers for 60 s.<BR>" +
        "<B>Tile under me</B> [BotRoads tile]: the land tile and whether it counts as road.<BR>" +
        "<B>Build</B> (Admin) [BotRoads build facet]: press Build next to a facet to make or replace its road " +
        "graph, or 'Build all' for every facet in shardfolk.facets, which the button names. It runs in slices over a few minutes; " +
        "while it runs and this page is open, the progress shows at the top every 3 seconds. When it ends, " +
        "the page lists each facet of that build: done with its nodes and time, or in red, failed or skipped " +
        "with the reason." + Common;

    private const string Stats =
        "<B>Stats and debug</B><BR>" +
        "The [BotStats report: last 60 minutes / since start-up.<BR>" +
        "<B>Reset stats</B> [BotStats reset]: clears the counters (asks first).<BR>" +
        "<B>Chat name test</B> [BotChatTest]: only with devCommands.<BR>" +
        "<B>Find orphans</B>: lists bot bodies with no profile (only when pressed: it scans every facet).<BR>" +
        "<B>Delete orphans</B> (Admin) [BotOrphans delete]: deletes them, except house owners (asks first, with " +
        "the count)." + Common;

    private const string Admin =
        "<B>Admin</B> (Administrators only)<BR>" +
        "<B>LLM</B> [BotLlm on|off]: turns LLM chat on or off until restart. Turning it on also ends a back-off.<BR>" +
        "<B>Delete every bot on my facet</B> [BotDeleteFacet confirm]: active and dormant (asks first, with the " +
        "count; nothing happens if you change facet meanwhile).<BR>" +
        "<B>Facet + Retire</B> [BotRetireFacet]: deletes the facet's bots, waypoints and spawn points (asks first, " +
        "with the counts).<BR>" +
        "<B>Reset: preview</B> [BotResetFacet]: what a reset would do. <B>Reset</B> [BotResetFacet confirm]: " +
        "rebuilds a replaced map's waypoints and spawn points and moves its bots to the new towns (asks first)." +
        Common;

    public static string For(BotsPanelPage page) =>
        page switch
        {
            BotsPanelPage.Bots or BotsPanelPage.Bot => Bots,
            BotsPanelPage.Waypoints                 => Waypoints,
            BotsPanelPage.Roads                     => Roads,
            BotsPanelPage.Stats                     => Stats,
            BotsPanelPage.Admin                     => Admin,
            _                                       => Overview
        };
}
