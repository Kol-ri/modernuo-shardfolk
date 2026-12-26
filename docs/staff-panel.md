# Staff panel

`[Bots` (GameMaster) opens a panel for the core's [GM commands](commands.md) (add-on commands such as
`[BotMarket`, `[BotMind`, `[BotSocial` and `[BotPvp` are typed, but for the PvP switches on the
[Modules](#modules) page), laid out like `[Admin`: pages
down the left, the replies to the last button at the top, the page below. Every button runs the
command named in brackets as if you had typed it, so the access check, the command log and the
reply are the command's own. The reply shows at the top in yellow (red for a refusal), and the
whole of it is in your journal; after a button the panel reopens on the same page. Each page has
a **?** button (top right) with a short version of the text below.

Buttons marked **Admin** here need Administrator access and are not shown to Game Masters; the
`[BotChatTest` button is shown only with `devCommands`. Every button that deletes, removes,
retires, resets, clears or fixes asks first, in a window that names how many things it affects;
the action runs only if you answer Yes, and the panel checks your access again when you do.

## Overview

Bots active and dormant (over `maxActive`), with the `maxBots` and `maxActive` settings; bots per
home facet against the `autoPopulateFacets` target; players online, and **Paused** (yes when
`pauseWhenEmpty` is on and no one is online, so staff online count too); LLM chat state and any
back-off; the installed add-ons, on or off (see [Modules](#modules)); think time over the last minute; the last `bots.json` write at a world save; whether `bots.json` matches the world save, and any
changes still waiting for the next save. A red line means that `bots.json` is read-only, that it and the
world come from different moments (with the folder to restore from; see
[the check at start-up](data-files.md#the-check-at-start-up)), or that a write failed. **Refresh**
redraws the page.

## Bots

Two tabs at the top of the page: **Create** and **Inspect** (the one the page opens on). What you
type or pick on one tab is kept while you look at the other.

**Create**

- **Job** and **Crafter role** + **New bot** + **Create at my feet**: `[BotCreate "First Last" <job>
  [speciality]`. The role is used only for crafters; "rolled" leaves the speciality to
  `crafterMix`. The name is a first and a last name, checked as `[BotCreate` checks it; blank
  makes one up.
- **Count, here, radius + Populate**: `[BotPopulate <count> [here [radius]]`.
- **Fix-ups**: **Range + Unstick** (`[BotUnstick [range]`), and **Re-dress all bots** (GameMaster):
  `[BotOutfit all` (asks first, with the count): each bot when no player can see it, free, for its
  current skills and Str.
- The name, count, radius and range boxes and the "here" box empty after one of these runs, so a
  second press does not repeat it by accident (a refused entry stays, to be corrected).

**Inspect**

- **Name / Job / Facet + Filter**: list only bots whose name contains, job or crafter speciality
  starts with, or facet starts with the text; **X** clears the filter.
- **Target a bot**: click a bot to open its page. Clicking anything else gets a polite refusal.
- The list, 13 bots a page: each row has **Open** (the bot's page), **Go** (`[Go <serial>`, to
  that exact bot), **Watch** (as `[BotWatch`, on that exact bot), **Del** (as `[BotDelete`, on that
  exact bot; asks first). Names can repeat, which is why these act on the bot rather than its
  name. **Job** shows a crafter's speciality. **Doing** is one of Walking, Working, Travelling
  (fast travel), Chatting, Fighting, Waiting (also paused), Dead or Offline (logged out by the
  [daily rhythm](daily-life.md#daily-rhythm); **Facet** is then where it logged out).
- The arrows at the bottom page through the list; between them, "N of M bots, page x of y" counts
  the bots the filter shows against all running bots.

**One bot** (from Open or Target a bot): where it is and its home, what it is doing, what an
add-on reports, persona, chattiness and money limits, and its outfit (level, rolled level and
main skill, pieces still to buy). **Go**, **Watch** / **Watch off**, **Log to journal**
(`[BotWatch`), **Delete** (asks first), **Re-dress** (as `[BotOutfit name`, on that exact bot: free, for its current skills and Str, upgrade pieces included, no re-roll), **Rumours** (as `[BotRumours name`, on that exact bot; not with `rumours` off).
While it is watched, its last decisions show on the page. **Back to the list** returns to Inspect.

## Waypoints and spawns

The page's nav button is **Waypoints**. Two tabs at the top: **Waypoints** and **Spawns**, each
with its own list. The **Facet** filter is shared by both.

**Waypoints**

- **Kind buttons + Label + this facet only + Add waypoint here**: `[BotAddWaypoint <kind> [label]
  [this]`. "This facet only" needs a label, since the command reads `this` as the third word.
- **Clear kind**: `[BotClearWaypoints <kind>` for the kind picked (asks first, with the count).
- **Check all**: `[BotCheckWaypoints`. **Check and fix**: `[BotCheckWaypoints fix` (asks first,
  with the number that fail).
- **Auto** (Admin): `[BotAutoWaypoints`.
- **Kind** and **Facet + Filter** list only waypoints whose kind or facet starts with the text
  ("Both" entries match Felucca and Trammel); **X** clears the filter. Columns: Del, Go, #, Kind,
  Label, Location, Facet.

**Spawns**

- **Spawn radius + Add spawn here**: `[BotAddSpawn [radius]`. **Town radius + Add towns**:
  `[BotAddTownSpawns [radius]`.
- **Facet + Filter** as on the Waypoints tab. Columns: Del, Go, #, Label, Location, Facet, Radius.

On both lists, # is the entry's number in the whole list (the one `[BotListWaypoints` shows).
**Del** removes it (asks first; for waypoints this is `[BotRemoveWaypoint <n>`) and **Go** goes
there. On your own facet Go is `[Go x y z`; for a place on another facet the panel moves you there
(logged). "Both" means your facet if it is Felucca or Trammel, else the first listed one.

## Roads

- **Info**: `[BotRoads info`. **Route to a target**: `[BotRoads route` (target a spot).
  **Tile under me**: `[BotRoads tile`.
- **Build** (Admin): press **Build** next to a facet for `[BotRoads build <facet>`, or **Build all:
  <facets>** for `[BotRoads build` (every facet in `facets`, which the button names; it builds them one
  after the other). A build runs over a few minutes; while
  it runs and the panel is open on this page, the progress shows at the top every 3 seconds. When
  it ends, the page lists every facet of that build, one line each: done with its node count and
  time (e.g. "Felucca: done, 34,840 nodes, 2.9 s"), or in red, failed or skipped with the reason (a
  name in `facets` that is not a map, a failed file save, or a facet after one that failed). The
  same lines go to your journal and the server log.

## Stats and debug

- The `[BotStats` report, in a scrolling box.
- **Reset stats**: `[BotStats reset` (asks first).
- **Rumours**: `[BotRumours`; the newest show at the top, the whole list goes to your journal. Not with `rumours` off.
- **Chat name test**: `[BotChatTest` (only with `devCommands`).
- **Find orphans**: lists bot bodies with no profile, paged, on every facet and logged out on
  the internal map. It scans the whole world, so it runs only when pressed.
- **Delete orphans** (Admin): `[BotOrphans delete`. It asks first, with the count per facet and
  how many own a house (those are kept). If the safety guard refuses (as many orphans as bots,
  or no bots at all: what a broken or replaced `bots.json` looks like; or a `bots.json` that does not
  match the world save), the question says so
  and Yes runs `[BotOrphans delete force`: only when you know `bots.json` is right. The log
  records who deleted how many, and whether past the guard. Nothing is deleted if `bots.json`
  was not loaded.

## Modules

The core and every add-on, one row each: its name, whether it is in this build, its state and what it
does. The same list as `[BotModules`.

- **State**: **On**, **Off**, **On after restart** or **Off after restart** (switched since start-up).
  **Not installed**: a shipped add-on whose folder is not in this build. **On (no switch)**: an add-on
  that does not tell the core its setting (see [Writing add-ons](writing-addons.md#registering)).
- **Enable** / **Disable** (Admin, installed add-ons only): `[BotModules <name> on|off`. It asks first,
  then saves `shardfolk.<add-on>.enabled` to `modernuo.json`, after a copy to `Backups/Shardfolk/`;
  nothing else in the file changes. **It takes effect at the next restart**: until then the add-on
  keeps doing what it did. Pressing the button again before the restart takes it back.
- **Below the list**, an add-on's own switches (Admin): PvP by bots per facet, `[BotPvp <facet> on|off`.
  They work at once and are saved. "Blocked by facet rules" has no button.
- The core has no switch: it is on unless `shardfolk.enabled` is false. To take Shardfolk out, use
  **Uninstall** on the Admin page.

## Admin (Administrators only)

- **LLM** + **Status**: the button runs `[BotLlm off` when LLM chat is on and `[BotLlm on` when it
  is off (until restart). The status shows any back-off; turning it on ends one.
- **LLM settings**: the LLM connection: enabled, `llmBaseUrl`, `llmModel`, `llmApiKey`,
  `llmMaxTokens`, `llmTimeoutSeconds`, `llmMaxConcurrent`. **Only an Owner can change them**
  (the base URL decides where every bot's chat goes); Administrators see them read-only, with the
  API key hidden. **Save** refuses anything but an absolute `http://` or `https://` URL with a
  host and no spaces, user name, password, query or fragment, a model with no spaces, an API key
  of printable ASCII with no spaces, max tokens 1-2000, timeout 1-300 seconds and max concurrent
  1-16. It then copies `modernuo.json` to `Backups/Shardfolk/modernuo-<date>-<time>.json` (the
  newest 5 are kept), writes the changed settings to it and uses them at once: new requests get a new HTTP
  client, requests already running finish on the old one (it is disposed after the last), and a
  back-off ends. Each change is logged with who made it and the old and new values; the API key
  is never logged ("llmApiKey changed").
  **Saving changes only these settings in modernuo.json; other hand edits are kept.** The file is
  read again at each save and only the changed values are replaced, so other settings, comments
  and layout stay as they are; the result is written to `modernuo.json.tmp` and renamed into
  place, so a crash never leaves half a file. If the file is not valid JSON at that moment, the
  save is refused and nothing is written or applied. Hand edits still take effect only at a
  restart, and ModernUO's own commands can overwrite them (see [Known issues](../README.md#known-issues)).
  In the API key box, an empty box keeps the current key and `-` clears it.
  **Test** sends one tiny request on the values typed in the form, before saving: a throw-away
  client built from them, past any back-off; nothing is saved or applied. It shows OK with the
  reply time, or the error, at the top of the panel. An Administrator's Test uses the saved
  settings. After a save, the panel and your journal show the backup's full path, and the
  console logs it. **Back**, at the bottom of the page, returns to the Admin page.
- **Daily rhythm** + **Status**: the button runs `[BotRhythm off` when the
  [daily rhythm](daily-life.md#daily-rhythm) is on and `[BotRhythm on` when it is off. The status
  shows on or off (until restart) and the bots online and offline. The switch is not saved: a
  restart goes back to `shardfolk.dailyRhythm` in `modernuo.json`, which sets it for good (the
  line under the button shows its value). Turned on, bots log out by the curve at the usual
  per-tick cap; turned off, the logged-out bots come back over about 3 minutes.
- **Delete every bot on my facet**: `[BotDeleteFacet confirm` (asks first, with the count of
  active and dormant bots; nothing is deleted if you change facet before answering).
- **Facet buttons + Retire**: `[BotRetireFacet <facet>` (asks first, with the bot, waypoint and
  spawn-point counts).
- **Reset: preview**: `[BotResetFacet <facet>`. **Reset**: `[BotResetFacet <facet> confirm` (asks
  first, with the number of bots that move).
- **Uninstall Shardfolk** (red, at the bottom), for removing the module (see
  [Uninstall](install.md#uninstall)). **Survey** is the `[BotUninstall` report: bots per facet
  (dormant, logged-out and dead bots included), orphan bodies, `[BotRoads route` markers and bots
  that own a house, with each house's location and facet. Long lists are cut short ("and N more,
  see [BotUninstall"); the command lists everything. **Uninstall** appears after a survey and asks
  first, with the survey's numbers; **Yes** runs `[BotUninstall confirm`: it deletes every bot,
  orphan body and road marker, turns `shardfolk.enabled` off in `modernuo.json` (copied to
  `Backups/Shardfolk/` first), stops bots being created until restart and saves the world. As with
  the command, it must follow your own survey within 2 minutes (otherwise it says so and hides
  **Uninstall** until you survey again), and it is refused while `bots.json` is read-only or
  Shardfolk is disabled. Bots that own a house are kept (and stay in `bots.json`) unless **Also
  delete bots that own houses** is ticked, which leaves their houses without an owner. The result
  shows at the top of the panel and in your journal. From then until restart the panel shows
  only that Shardfolk is uninstalled and the next steps: stop the server, reverse the
  patches you applied, remove the module.
