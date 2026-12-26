// =====================================================================================
//  Shardfolk / BotsPanelHelp.cs
//
//  The '?' text of each [Bots panel page. docs/staff-panel.md says the same at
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
        "Bots active and dormant (over maxActive), and the maxBots and maxActive settings. Daily rhythm on or off, " +
        "bots online and offline, and the online share it aims for now. Bots per home facet " +
        "against the autoPopulateFacets target. Players online, and Paused: yes when pauseWhenEmpty is on and no " +
        "one is online. LLM chat state and any back-off. Installed add-ons, on or off. Think time over the last minute. The last bots.json write " +
        "at a world save, whether bots.json matches the world save, and changes still waiting for the next save. A red line means that " +
        "bots.json is read-only, that it and the world come from different moments, or that a write failed: see the server log." +
        "<BR><BR><B>Refresh</B> redraws the page." + Common;

    private const string BotsCreate =
        "<B>Bots: Create</B><BR>" +
        "<B>Job</B> and <B>Crafter role</B>: the job for the next bot, and for a crafter its speciality ('rolled' " +
        "lets crafterMix pick). The role is ignored for other jobs.<BR>" +
        "<B>New bot + Create at my feet</B> [BotCreate \"First Last\" job]: a first and a last name (not a bot's or player " +
        "character's, no digits, no job as the last name; at most 16 characters), or blank for a made-up one; job and " +
        "role picked above.<BR>" +
        "<B>Count, here, radius + Populate</B> [BotPopulate]: that many bots over the spawn points, or with 'here' " +
        "around you within the radius (default 12).<BR>" +
        "<B>Fix-ups: Range + Unstick</B> [BotUnstick]: sends bots within range of you (default 30) home.<BR>" +
        "<B>Re-dress all bots</B> [BotOutfit all]: every bot, a few a second, each when no player can see it, for " +
        "its current skills and Str, free (upgrade pieces included, no re-roll); only outfit items are replaced " +
        "(asks first, with the count).<BR>" +
        "The boxes empty after a command runs; picks and filters are kept when you switch tabs." + Common;

    private const string BotsInspect =
        "<B>Bots: Inspect</B><BR>" +
        "<B>Name, Job, Facet + Filter</B>: show only bots whose name contains, job or crafter speciality starts " +
        "with, or facet starts with the text. X clears the filter.<BR>" +
        "<B>Target a bot</B>: click a bot to open its page.<BR>" +
        "<B>Rows</B>: Open (the bot's page), Go (to the bot), Watch (record its decisions; one bot at a time), " +
        "Del (deletes it; asks first). Job shows a crafter's speciality. Doing is Walking, Working, Travelling, " +
        "Chatting, Fighting, Waiting, Dead or Offline (logged out by the daily rhythm; Facet is where it logged out).<BR>" +
        "The arrows at the bottom page through the list; the green line counts the bots shown by the filter " +
        "against all running bots." + Common;

    private const string Bot =
        "<B>One bot</B><BR>" +
        "Where it is (or, offline, where it logged out), its home, what it is doing, add-on state, persona, and its outfit (level, rolled level and " +
        "main skill, pieces it still wants to buy). Go, Watch, Watch off, Log to journal [BotWatch], Delete (asks " +
        "first). <B>Re-dress</B> [BotOutfit name]: dresses it now for its job and its current skills and Str, " +
        "free: any upgrade pieces it was saving for are given too and its wanted list is cleared; lowered skills " +
        "dress it down. It never re-rolls its level, and only outfit items are replaced (plain clothes with outfits " +
        "off). [BotOutfit name show lists what it wants and when it will shop. <B>Rumours</B> [BotRumours name]: the news " +
        "it knows, from whom, and what it would say. While watched, its last decisions " +
        "show here. <B>Back to the list</B> returns to the Inspect tab." + Common;

    private const string Waypoints =
        "<B>Waypoints</B><BR>" +
        "<B>Kind + Label + this facet only + Add waypoint here</B> [BotAddWaypoint]: a waypoint where you stand. " +
        "'This facet only' needs a label. A Forge needs a forge within 1 tile.<BR>" +
        "<B>Clear kind</B> [BotClearWaypoints]: removes every waypoint of the kind picked (asks first, with the count).<BR>" +
        "<B>Check all</B> [BotCheckWaypoints]: lists waypoints a bot cannot use, in your journal.<BR>" +
        "<B>Check and fix</B> [BotCheckWaypoints fix]: removes them, or limits a 'Both' one to the facet where it " +
        "works (asks first, with the count).<BR>" +
        "<B>Auto</B> (Admin) [BotAutoWaypoints]: builds waypoints from the world.<BR>" +
        "<B>Kind</B> and <B>Facet + Filter</B> show only waypoints whose kind or facet starts with the text; X " +
        "clears both. The facet filter is shared with the Spawns tab. # is the number in the whole list. Each " +
        "row: Del removes it (asks first), Go takes you there ('Both' means your facet if it is Felucca or " +
        "Trammel)." + Common;

    private const string Spawns =
        "<B>Spawns</B><BR>" +
        "<B>Spawn radius + Add spawn here</B> [BotAddSpawn]: a spawn point where you stand.<BR>" +
        "<B>Town radius + Add towns</B> [BotAddTownSpawns]: spawn points at every town on the facet you stand on.<BR>" +
        "<B>Facet + Filter</B> shows only spawn points whose facet starts with the text; X clears it. The facet " +
        "filter is shared with the Waypoints tab. # is the number in the whole list. Each row: Del removes it " +
        "(asks first), Go takes you there." + Common;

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
        "<B>Rumours</B> [BotRumours]: the news going round, how many bots know it and how far from the event; the newest " +
        "show here, more in your journal.<BR>" +
        "<B>Chat name test</B> [BotChatTest]: only with devCommands.<BR>" +
        "Living costs are tested with [BotCostTest] (only with devCommands; no button).<BR>" +
        "<B>Find orphans</B>: lists bot bodies with no profile (only when pressed: it scans every facet).<BR>" +
        "<B>Delete orphans</B> (Admin) [BotOrphans delete]: deletes them, except house owners (asks first, with " +
        "the count)." + Common;

    private const string Modules =
        "<B>Modules</B><BR>" +
        "The core and every add-on: whether it is in this build, and whether it is on [BotModules].<BR>" +
        "<B>Enable / Disable</B> (Admin) [BotModules name on|off]: saves the choice to modernuo.json (asks first; a " +
        "copy goes to Backups/Shardfolk, and nothing else in the file changes). The running add-on is not touched: " +
        "the row shows 'On after restart' or 'Off after restart' until the server restarts. Pressing the button " +
        "again before that takes it back.<BR>" +
        "<B>Not installed</B>: the add-on's folder is not in this build, so there is nothing to switch. " +
        "<B>On (no switch)</B>: an add-on that did not tell Shardfolk its setting; see its own README.<BR>" +
        "<B>Below the list</B>: switches of the add-ons' own, such as PvP by bots per facet [BotPvp facet on|off] (Admin). " +
        "These work at once and are saved.<BR>" +
        "The core has no switch: to take Shardfolk out, use Uninstall on the Admin page." + Common;

    private const string Admin =
        "<B>Admin</B> (Administrators only)<BR>" +
        "<B>LLM</B> [BotLlm on|off]: turns LLM chat on or off until restart. Turning it on also ends a back-off.<BR>" +
        "<B>LLM settings</B>: the LLM connection (enabled, base URL, model, API key, max tokens, timeout, max " +
        "concurrent). Owners edit them; Administrators see them read-only, the key hidden. <B>Save</B> checks them " +
        "(an http or https URL with no spaces, numbers in range), copies modernuo.json to Backups/Shardfolk (the last " +
        "5 are kept), writes the changed settings to modernuo.json and uses them at once: requests already running " +
        "finish on the old ones, and a back-off ends. Nothing else in modernuo.json changes: other hand edits made " +
        "while the server runs are kept, for the next restart. API key: empty keeps it, - clears it; it is stored " +
        "in plain text. Every change is logged " +
        "(who, old and new values, never the key). <B>Test</B>: one tiny request on the values typed in the form, before " +
        "saving (a throw-away client; nothing is saved or applied); OK with the reply time, or the error, shows at " +
        "the top. Administrators test the saved settings. <B>Save</B> shows the backup's full path. <B>Back</B>, at " +
        "the bottom, returns to the Admin page.<BR>" +
        "<B>Daily rhythm</B> [BotRhythm on|off]: turns the daily rhythm on or off until restart. On: bots log out " +
        "by the curve, a few at a time. Off: the logged-out bots come back over about 3 minutes. " +
        "shardfolk.dailyRhythm in modernuo.json sets it for good.<BR>" +
        "<B>Delete every bot on my facet</B> [BotDeleteFacet confirm]: active and dormant (asks first, with the " +
        "count; nothing happens if you change facet meanwhile).<BR>" +
        "<B>Facet + Retire</B> [BotRetireFacet]: deletes the facet's bots, waypoints and spawn points (asks first, " +
        "with the counts).<BR>" +
        "<B>Reset: preview</B> [BotResetFacet]: what a reset would do. <B>Reset</B> [BotResetFacet confirm]: " +
        "rebuilds a replaced map's waypoints and spawn points and moves its bots to the new towns (asks first).<BR>" +
        "<B>Uninstall Shardfolk</B>, for removing the module (docs/install.md, Uninstall): <B>Survey</B> [BotUninstall] " +
        "shows what would go: bots per facet (dormant, logged-out and dead ones included), orphan bodies, road " +
        "markers and bots that own a house, with where their houses are (long lists are cut short: [BotUninstall " +
        "lists them all). <B>Uninstall</B> appears after a survey and asks first [BotUninstall confirm]: it deletes " +
        "every bot, orphan body and road marker, turns shardfolk.enabled off in modernuo.json (a copy goes to " +
        "Backups/Shardfolk first), stops bots being created until restart and saves the world. It must follow your " +
        "survey within 2 minutes. Bots that own a house are kept unless <B>Also delete bots that own houses</B> is " +
        "ticked, which leaves their houses without an owner. Afterwards the panel only says Shardfolk is uninstalled " +
        "and what to do next: stop the server, reverse the patches, remove the module." +
        Common;

    public static string For(BotsPanelPage page, BotsPanelTab botsTab, bool spawns) =>
        page switch
        {
            BotsPanelPage.Bots when botsTab == BotsPanelTab.Create => BotsCreate,
            BotsPanelPage.Bots                                     => BotsInspect,
            BotsPanelPage.Bot                                      => Bot,
            BotsPanelPage.Waypoints when spawns                    => Spawns,
            BotsPanelPage.Waypoints                                => Waypoints,
            BotsPanelPage.Roads                                    => Roads,
            BotsPanelPage.Stats                                    => Stats,
            BotsPanelPage.Modules                                  => Modules,
            BotsPanelPage.Admin                                    => Admin,
            _                                                      => Overview
        };
}
