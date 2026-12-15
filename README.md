# Shardfolk

Simulated players for a [ModernUO](https://github.com/modernuo/ModernUO) shard. Bots are
real `PlayerMobile` characters that live in the world: they have jobs, walk between
towns, mines, forges and dungeons, trade with NPC and player vendors, die and get
resurrected, and chat with nearby players, optionally through a local LLM (KoboldCpp).

## Parts

| Folder | What it does | Depends on |
|---|---|---|
| `Shardfolk/` (core) | Bot bodies and profiles, the think loop, jobs (socialite, crafter, miner, adventurer, mage, merchant, builder), economy, travel, chat and LLM replies, GM commands. Works completely on its own. | ModernUO, plus a one-file patch so dying bots become ghosts (recommended) |
| `Shardfolk.Parties/` (add-on) | Players invite bots into their party; a bot with combat skill joins as a companion that follows, fights, heals and takes orders. | the core, plus a two-file ModernUO patch |
| `Shardfolk.Social/` (add-on) | Bots remember the players they meet (talks, trades, parties, fights) and use it in LLM replies and greetings; idle bots chat with each other where players can see them. Memory in `social.json`, or optionally SQLite. | the core (SQLite storage: one package in the shard, see "Storage") |
| `Shardfolk.<Name>/` (add-ons) | Optional behaviour that plugs into the core. Each add-on lives in its own folder and is switched on or off with its own setting. | the core |

The core never references an add-on. An add-on implements `IBotAddon`
(`Shardfolk/BotAddons.cs`) and registers itself from its `Configure()`. That interface
lets it take a bot's think tick, see player speech first, drive a bot with
`BotBrain.TakeControl`/`ReleaseControl`, react to a bot being removed, add text to
`[BotList` and `[BotStats`, add a line about the speaker to the LLM prompt (`PromptExtra`,
inside the prompt's size cap and trimmed first), hear each answer (`OnAnswered`), supply a
greeting, and take over per-player notes (`KeepsPlayerNotes`: the core then stops writing
"Talked with X." into a bot's memory). `BotEvents` tells add-ons about purchases, party
changes (raised by the add-on that runs parties), fights and deaths, so add-ons never name
each other. Deleting an add-on's folder removes it completely.

## Requirements

- A ModernUO source checkout and the .NET SDK it targets. Tested with:
  - ModernUO 0.15.6 (tag `0.15.6.292`, 2026-11-21);
  - ModernUO upstream `main` at commit `3cfadc18b6f1` (2026-12-14);
  - .NET SDK 11.0.100 (ModernUO targets `net11.0`).

  It runs wherever ModernUO runs (Windows, macOS, Linux): it is plain C# with no
  platform-specific code. It has been tested on Linux, in Docker. Reports from Windows and
  macOS users are welcome.

  Clone ModernUO with its full history (not `--depth 1`): its build computes the version
  from git history and fails on a shallow clone. ModernUO compiles content into
  `UOContent.dll`; it does not load scripts at start-up, so every change needs a rebuild
  and a restart.
- Optional: [KoboldCpp](https://github.com/LostRuins/koboldcpp), or any server with an
  OpenAI-compatible `/v1/chat/completions` endpoint, for LLM chat. Without it, bots
  answer with canned lines.
- Bots only work where there are spawn points and waypoints, and none are built in (town
  coordinates differ between eras and custom maps). `[BotAutoWaypoints` and
  `[BotAddTownSpawns` create a starting set from the world (see "First run").

## Quick start

From the root of a ModernUO checkout, with the server stopped:

```sh
git submodule add -b main https://github.com/Kol-ri/modernuo-shardfolk Projects/UOContent/Custom/Shardfolk
git apply Projects/UOContent/Custom/Shardfolk/patches/modernuo-bot-death.patch
git apply Projects/UOContent/Custom/Shardfolk/patches/modernuo-party-invite.patch
dotnet build Projects/Application/Application.csproj -c Release
cd Distribution && dotnet ModernUO.dll
```

The log shows `Shardfolk X.Y.Z loaded`, `Shardfolk: add-on Shardfolk.Parties loaded` and
`Shardfolk: add-on Shardfolk.Social loaded`.
Then, in game with an Owner account (the one ModernUO offers to create at first start):

1. **A new ModernUO world is empty**: no NPCs, no forges. Bots find their towns, vendors,
   forges and mines from what is in the world, so on a new shard generate it first (skip
   this on a shard that already has its world). Both commands are ModernUO's own and need
   Developer access or higher:
   - `[Decorate`;
   - `[ImportSpawners Data/Spawns/shared/**/*.json`, plus the spawner folder for your
     expansion: `Data/Spawns/post-uoml/**/*.json` or `Data/Spawns/uoml/**/*.json` (see
     ModernUO's documentation for which one fits your era). `[GenerateSpawners` is another
     name for the same command.
2. `[BotAutoWaypoints`: waypoints on each facet in `shardfolk.facets` (default Felucca
   and Trammel), from that facet's own NPCs, mountains and dungeons.
3. `[BotAddTownSpawns`: spawn points at every town on the facet you stand on. Run it once
   on each facet in `shardfolk.facets`.
4. `[BotPopulate 10`: ten bots spread over those spawn points (or over the facets in
   `shardfolk.autoPopulateFacets`, if set).

Bots freeze while no player is online (`shardfolk.pauseWhenEmpty`). A bot whose job finds
nothing near its home (no mine, no reagent vendor) logs a warning naming what is missing.

No LLM server is needed: without one, bots answer with canned lines (see `llmEnabled` and
`llmBackoffSeconds` under "Configuration"). The rest of this page covers each step in more
detail.

## Install

Everything goes under `Projects/UOContent/` so it compiles into `UOContent.dll`. The
usual place is `Projects/UOContent/Custom/Shardfolk`.

### Core only

```sh
# As a git submodule (recommended)
git submodule add -b main https://github.com/Kol-ri/modernuo-shardfolk Projects/UOContent/Custom/Shardfolk
# or copy the repository there, keeping only the Shardfolk/ folder
```

An add-on folder that is not there is not compiled. With a copy, leave out the
`Shardfolk.*` add-on folders you do not want. With a submodule, keep the folders and switch
the add-ons off instead (`shardfolk.parties.enabled` and `shardfolk.social.enabled` set to
`false`): deleting files inside a submodule leaves it modified in every `git status`.
Apply the bot death patch (see "Bot death patch"; without it a bot that dies is deleted),
then build and start the server. From the ModernUO root:

```sh
git apply Projects/UOContent/Custom/Shardfolk/patches/modernuo-bot-death.patch
dotnet build Projects/Application/Application.csproj -c Release
cd Distribution && dotnet ModernUO.dll
```

The patches change ModernUO's own files, so they are part of the shard's code, not the
module: commit them with the shard and make sure every server that runs this module
(e.g. a live shard you publish to) gets the same patched files. Each patch calls into the
core, so a patched ModernUO needs the module present; to remove the module, reverse the
patches first (`git apply -R ...`).

### Core + add-ons

Keep the add-on folders next to `Shardfolk/`, apply any ModernUO patch the add-on's
section below asks for, and rebuild. Each add-on has an `enabled` setting, so you can
turn it off without removing its files.

For core + `Shardfolk.Parties`, from the ModernUO root, apply both patches:

```sh
git apply Projects/UOContent/Custom/Shardfolk/patches/modernuo-bot-death.patch
git apply Projects/UOContent/Custom/Shardfolk/patches/modernuo-party-invite.patch
dotnet build Projects/Application/Application.csproj -c Release
```

The start-up log then shows `Shardfolk: add-on Shardfolk.Parties loaded`.

`Shardfolk.Social` needs no patch: keep its folder and rebuild. Its optional SQLite storage
needs one package in the shard's own project file (see "Shardfolk.Social", "Storage").

### First run

1. Log in with an Administrator (or higher) account: `[BotAutoWaypoints` needs it, the
   other commands here need GameMaster. On a new shard, generate the world first (see
   "Quick start", step 1; Developer access): `[BotAutoWaypoints` builds from the NPCs and
   forges in it.
2. `[BotAutoWaypoints` (Administrator) creates Hangout, Forge, Mine, Tree and Dungeon waypoints
   on each facet in `shardfolk.facets`, from that facet's own world. A shard set up before
   Tree waypoints existed runs `[BotAutoWaypoints trees` once to add only those.
3. On each facet, `[BotAddTownSpawns` adds a spawn point at every town.
4. `[BotPopulate 20` creates bots, or set `shardfolk.autoPopulateTarget` (one total) or
   `shardfolk.autoPopulateFacets` (a target per facet) to keep a population topped up at
   start-up.
5. `[BotCheckWaypoints` reports waypoints bots cannot use (and why); `[BotCheckWaypoints fix` removes
   or narrows them. It judges the place, not the moment: people standing there do not count.

### Data files

Written to `Distribution/Data/Shardfolk/` (next to `ModernUO.dll`):

| File | Holds | Written by |
|---|---|---|
| `bots.json` | Bot profiles: persona, job, memory, home. The bodies themselves are in the world save. | the server, with every world save and at shutdown, in step with the bodies (safely, with `bots.json.bak`; see "Keeping bots.json safe") |
| `spawnpoints.json` | Where new bots may appear | `[BotAddSpawn`, `[BotAddTownSpawns`, `[BotResetFacet`, `[BotRetireFacet` |
| `waypoints.json` | Places bots go to work | `[BotAddWaypoint`, `[BotAutoWaypoints`, `[BotCheckWaypoints fix`, ... |
| `roads-<facet>.bin` | A facet's road graph (see "Road graph") | `[BotRoads build` |
| `social.json` | What bots remember about players (`Shardfolk.Social`, json storage) | the server, with every world save and at shutdown, like `bots.json` (with `social.json.bak`) |
| `social.db` (+ `-wal`, `-shm`) | The same, SQLite storage (`Shardfolk.Social`, optional) | the server's background writer, every few seconds |

Each spawn point and waypoint names its facet, or is `"Both"`: Felucca and Trammel, whose
towns, mines and forges share coordinates. A "Both" entry is used only on those two (and only
on the ones in `shardfolk.facets`), never on Malas, Ilshenar, Tokuno, Ter Mur or a custom
facet, which have maps of their own. `[BotAddWaypoint` stores "Both" when you stand on Felucca
or Trammel (unless you add `this`), and the facet's name anywhere else; the other commands
always store the facet's name.

`bots.json` belongs to one shard and must match that shard's world save. Do not commit it
or copy it between shards: a profile whose body is missing is dropped at start-up, and a
body without a profile (an *orphan*) stands still forever.

Never commit `bots.json` or any of its copies either: `bots.json.bak`, `bots.json.tmp`,
`bots.json.broken-<date-time>` (see "Keeping bots.json safe") and the profile snapshots in
`Distribution/Backups/Shardfolk/`. They hold the same shard-specific profiles. The same
folder also holds the `modernuo-<date>-<time>.json` copies the staff panel makes before it
saves LLM settings, which contain `llmApiKey` in plain text. A shard should gitignore all of
them, for example:

```gitignore
/Distribution/Data/Shardfolk/bots.json
/Distribution/Data/Shardfolk/bots.json.*
/Distribution/Data/Shardfolk/roads-*.bin*
/Distribution/Data/Shardfolk/social.json*
/Distribution/Data/Shardfolk/social.db*
/Distribution/Backups
```

`bots.json` is written with every world save (see "Keeping bots.json safe"), so a stop
without a save brings back bodies and profiles together. They still drift apart if one is
restored without the other (a world save from one time with a `bots.json` from another), or
if the server dies in the moment between writing the world save and writing `bots.json`.
Start-up logs every orphan it finds, and
deletes them if `shardfolk.removeOrphans` is on; `[BotOrphans` lists them and
`[BotOrphans delete` removes them by hand. An orphan is a `PlayerMobile` with no account and
no `Player` flag that is not in `bots.json`, so a real player's character can never be one.
Nothing is deleted if `bots.json` was not loaded, has no profiles, or there are at least as
many orphans as bots (that means a broken or replaced `bots.json`), and an orphan that owns
a house is always kept (deleting it would leave the house without an owner). A deletion,
like any change, only lasts once the world has been saved.

#### Keeping bots.json safe

- **Safe writes.** `bots.json` is written to `bots.json.tmp`, flushed to disk and swapped in
  with one rename, keeping the previous version as `bots.json.bak`. A crash, a kill or a
  full disk during a write can no longer leave a half-written `bots.json`. This relies on
  the file system's rename being atomic, as it is on local disks; on a network or union
  file system (an NFS/SMB share, a FUSE or pooled-disk mount mapped into a container),
  check that it is before trusting it.
- **Saved with every world save, and only then.** Each world save writes the profiles as they
  are at that moment to `bots.json` and, unless `shardfolk.profileBackups` is 0, to
  `Distribution/Backups/Shardfolk/bots-<date-time>.json`, keeping the newest
  `shardfolk.profileBackups` (default 20). On the game loop the profiles are only copied;
  the JSON is made and both files are written after the save, off the loop. Creating,
  deleting or moving bots does not write `bots.json` at once: it waits for the next world
  save, like the bodies, so after a crash profiles and bodies still match. A normal
  shutdown writes `bots.json` once more. `[BotStats` shows the last writes and their times.
- **Falling back.** If `bots.json` cannot be read at start-up, it is copied to
  `bots.json.broken-<date-time>`, `bots.json.bak` is loaded instead and put back as
  `bots.json`, and a warning is logged.
- **Read-only mode.** If neither can be read, or both are missing while bot bodies exist in
  the world, Shardfolk starts read-only: no bots run, nothing creates bots (auto-populate
  is skipped and `[BotCreate`, `[BotPopulate`, `[BotDelete`, `[BotDeleteFacet`,
  `[BotRetireFacet` and `[BotResetFacet` are refused), no profile file or snapshot is
  written, and the log says why. Nothing is overwritten. Otherwise new bots would be written
  over the profiles that could not be read, and those would be lost.

To recover: stop the server, copy the snapshot taken with the world save you are running
(or the one you restore) to `Data/Shardfolk/bots.json`, and start it. Edit `bots.json` only
while the server is stopped, and keep a copy: one JSON mistake makes the file unreadable.

## Uninstall

The module adds no types to the world save: bot bodies are ordinary `PlayerMobile`s and
everything they carry is standard ModernUO items, so the save still loads without the
module. Bodies left behind, though, stand still forever as characters with no account, so
remove them first.

1. **Delete the bots**, with the server running: on each facet in `shardfolk.facets`,
   `[BotDeleteFacet confirm` (it deletes every bot on the facet you stand on, active or
   idle). Then run `[BotOrphans`: it should list nothing. If it lists bodies, go to each
   location it gives and remove the body with ModernUO's `[Delete` command
   (`[BotOrphans delete` refuses once no bots are left, as a guard against a lost
   `bots.json`). Deleting a bot that owns a house (builders place them) leaves the house
   without an owner, so deal with those houses first if you want to keep them. Then
   `[save`.
2. **Stop the server.**
3. **Revert both patches** before removing the folder: the patched ModernUO files call
   into the module and do not build without it. From the ModernUO root:

   ```sh
   git apply -R Projects/UOContent/Custom/Shardfolk/patches/modernuo-party-invite.patch
   git apply -R Projects/UOContent/Custom/Shardfolk/patches/modernuo-bot-death.patch
   ```

   If a patch no longer reverses cleanly (ModernUO changed those lines since), undo the
   changes by hand: the "Bot death patch" and "Party invite patch" sections list them.
4. **Remove the module**: `git submodule deinit -f Projects/UOContent/Custom/Shardfolk`
   and `git rm -f Projects/UOContent/Custom/Shardfolk` (or delete the folder if you
   copied it in).
5. **Remove its data**, if you do not want to keep it: `Distribution/Data/Shardfolk/`,
   `Distribution/Backups/Shardfolk/`, and the `shardfolk.*` keys in
   `Distribution/Configuration/modernuo.json`.
6. Rebuild and start the server.

If you skipped step 1, the bodies are still in the save. With the module gone they are
plain characters with no account that never move; delete them with `[Delete`, or put the
module back (with its `bots.json`), do step 1, and uninstall again.

## Configuration

Every setting is optional. Add the ones you want to change to the `"settings"` block of
`Distribution/Configuration/modernuo.json` (values are strings, like every ModernUO
setting) and restart. The code only reads these keys, so the file only holds what you
override. The one exception is the LLM connection, which an Owner can change in the staff
panel: saving there rewrites `modernuo.json` (see "Admin (Administrators only)"). Old
setting names from before 2.0.0 are still read; see the appendix, "Upgrading from versions
before 2.0.0".

```json
"shardfolk.facets": "Trammel",
"shardfolk.autoPopulateTarget": "200",
"shardfolk.llmBaseUrl": "http://192.168.1.10:5001/v1",
```

### Core (`shardfolk.*`)

| Key | Default | Meaning |
|---|---|---|
| `enabled` | `true` | Master switch. Off = no bots start and the speech hook is not installed. |
| `maxBots` | `500` | Most bots `[BotCreate`, `[BotPopulate` and auto-populate will create. |
| `autoPopulateTarget` | `0` | At start-up, create bots until this many exist (never above `maxBots`). Only tops up. 0 = off. Not used while `autoPopulateFacets` is set. |
| `autoPopulateFacets` | *(empty)* | A bot target per facet, e.g. `Felucca=1000,Trammel=1000,Malas=400,Tokuno=300,TerMur=300,Ilshenar=300`. At start-up each facet is topped up to its target (by the bots whose home is there, dormant ones included; never above `maxBots` or `maxActive`), and each bot `[BotPopulate` makes (without `here`) goes to the facet furthest below its target. A facet must be in `facets` and have spawn points; others are skipped with a warning. Empty = `autoPopulateTarget`, with bots spread over all spawn points. |
| `maxActive` | `0` | Only this many bots get a brain; the rest stay hidden and idle until the cap is raised. For a test shard. 0 = no cap. |
| `fixBotNames` | `true` | At start-up, renames bots whose name has a digit, has a job or trade as last name, fails ModernUO's player-name check (over 16 characters with the space, a filtered word), is a real player character's, or repeats another bot's (the lowest serial keeps it). See "Bot names". Off: names are left as they are. |
| `devCommands` | `false` | Registers test-only commands (`[GoBot`, `[BotChatTest`, `[BotLootTest`, `[BotDeleteBody`). |
| `facets` | `Felucca,Trammel` | Comma-separated facets bots live on. "Both" spawn points and waypoints apply to Felucca and Trammel only, if listed here. The first one is also the fallback facet wherever a bot, spawn point or profile has none of its own. |
| `disabledJobs` | *(empty)* | Comma-separated jobs never given to new bots, e.g. `socialite`. Existing bots keep theirs. |
| `raiseStatsOnStartup` | `true` | At start-up, raise any bot's Str/Dex/Int below its job's range (see "Job stats") up to the range minimum. Never lowers a stat or exceeds the stat cap. Logs how many bots changed. |
| `outfits` | `true` | Dress bots by job and level (see "Outfits and levels"): armour, weapon and shield or spellbook for adventurers and mages, job clothes for the rest. Off = plain shirt, long pants and shoes. Everything given is blessed and cannot be moved. |
| `outfitTools` | `true` | Workers hold their tool: a smith's hammer (crafters), pickaxe (miners), hatchet (builders). |
| `outfitRelevelExisting` | `true` | Existing adventurers, mages, crafters, miners and builders roll a level once, at their first outfit pass, which sets their main skills and stat even if that lowers them. Off = they keep their skills and are dressed for them. |
| `outfitUpgrades` | `true` | An adventurer or mage whose skills reach a new level buys the better pieces from an NPC shop with its own gold, never below its gold reserve. Off = it keeps its outfit until staff re-dress it. |
| `removeOrphans` | `false` | At start-up, delete orphan bot bodies (bodies with no profile, see "Data files") instead of only logging them. Orphans that own a house are kept. |
| `profileBackups` | `20` | Profile snapshots kept in `Backups/Shardfolk`, one written with every world save (see "Keeping bots.json safe"). 0 = off. |
| `pauseWhenEmpty` | `true` | Bots freeze while no player is online. |
| `resumeSpreadSeconds` | `10` | At start-up, and when the first player logs in to an empty shard, each bot waits a random 0 to this many seconds before it walks or plans again, so they don't all plan on the same tick. A bot a player can see resumes at once. 0 = no spread. |
| `packFullPercent` | `85` | A bot whose backpack holds this share of its item or weight limit stops gathering, working and shopping: it sells its job's surplus (crafters keep their ingots, mages their reagents) and banks the takings, or carries the surplus and gold above twice its reserve to a banker; with nothing to unload it hangs out. See "Full packs". |
| `statsLogMinutes` | `0` | Logs a one-line `[BotStats` summary every this many minutes. 0 = off. |
| `thinkIntervalMs` | `400` | How often each bot thinks. |
| `idleThinkMultiplier` | `10` | With no player within `playerNearbyRange`, think this many times less often. 0 = off. |
| `playerNearbyRange` | `40` | Tiles. A player this near makes bots think at full rate (see `idleThinkMultiplier`). |
| `playerSightRange` | `24` | Tiles. A player this near can see a bot or a spot: bots never start or end fast travel, get rescued or appear at an approach spot within it. A seen bot on a long trip walks (away from the player if it makes no headway toward its goal) and fast-travels once nobody sees it; one standing in for a fast trip checks every 2 s and starts walking when seen. |
| `llmEnabled` | `true` | LLM chat. Off = canned lines. `[BotLlm on\|off` overrides it until restart. |
| `llmBaseUrl` | `http://127.0.0.1:5001/v1` | **KoboldCpp address**: its OpenAI-compatible API root. From inside Docker use the host's LAN IP or the container name, not 127.0.0.1. |
| `llmModel` | `koboldcpp` | Model name sent in requests; KoboldCpp ignores it. |
| `llmApiKey` | *(empty)* | Sent as `Authorization: Bearer <key>` to servers that need one; empty sends none (KoboldCpp needs none). Stored in plain text in `modernuo.json`: keep that file out of git (ModernUO's own `.gitignore` already ignores `Distribution/Configuration/modernuo.json`; check your fork's does too) and out of shared backups. |
| `llmMaxTokens` | `60` | Reply length cap. |
| `llmTemperature` | `0.8` | |
| `llmTimeoutSeconds` | `30` | |
| `llmMaxConcurrent` | `1` | Requests in flight across all bots. Extra requests are dropped, not queued. KoboldCpp answers one request at a time: raise this only if the LLM server runs requests in parallel. |
| `llmBackoffSeconds` | `300` | After a failed request (no server, timeout, HTTP error, bad reply), send none for this long and use canned lines. One warning per back-off, and one line when the server answers again. 0 = retry on every message. |
| `llmWorldNote` | *(empty)* | A short note about the shard put first in every bot's prompt, the same for all bots (the LLM server can keep it cached). |
| `llmHistoryLines` | `3` | The last exchanges between a bot and one speaker sent with each request as chat messages (0-10). Memory only, dropped after 10 minutes of silence. 0 = none. |
| `whereAnswers` | `true` | "where is Minoc bank?" or "how do I get to Despise" naming a waypoint label, town or dungeon on the speaker's facet gets an instant canned answer with direction and rough distance, no LLM call. See "Chat". |
| `dailyRhythm` | `false` | Bots log out and in over the day (see "Daily rhythm"). Turning it off (and restarting) brings every logged-out bot back over a few minutes. |
| `rhythmPeakPercent` | `75` | Share of each home facet's bots online at `rhythmPeakHour`. |
| `rhythmPeakHour` | `20` | Hour (0-23) with the most bots online. |
| `rhythmLowPercent` | `25` | Share of each home facet's bots online at `rhythmLowHour`. |
| `rhythmLowHour` | `5` | Hour (0-23) with the fewest bots online. |
| `rhythmTimeZone` | *(empty)* | The clock for the rhythm hours and the time of day in prompts: a time zone id such as `Europe/London`. Empty = the server's local time; an unknown id logs one warning and uses local time. |
| `llmBlockedWords` | `""` | Comma-separated extra words or phrases. An LLM reply that contains one as a whole word is dropped for a canned line, like the built-in list (AI, assistant, bot, NPC, OOC, ...). |
| `hearingRange` | `12` | Tiles within which bots hear speech. |
| `replyCooldownSeconds` | `6` | Minimum time between replies from one bot. |
| `chatFollowUpSeconds` | `30` | A player who speaks again within this long without naming a bot is answered by the bot that answered them last, if it can still hear them. See "Chat". |
| `chatAmbientCooldownSeconds` | `20` | After a bot answers a line from a player that named no bot and followed no conversation, no bot answers such a line from that player for this long. |
| `idleLife` | `true` | Bots a player can see while they wait (standing around, a deferred rescue, a watched goal) turn, glance at players, shuffle, bow or emote now and then; standing or working bots greet players who come close. See "Idle life". Bots always face a player they answer (unless walking). |
| `idleWanderTiles` | `2` | How far an idle bot may shuffle from the spot where its wait began. 0 = never shuffles. |
| `spotSpread` | `true` | Bots at a bank, shop, healer, player vendor, forge, mine, tree, dungeon, hangout or home each pick their own tile around it and keep it while they use it. `false` = every bot stops on the first tile in range, as before. See "Personal spots". |
| `spotRingTiles` | `4` | The farthest (tiles, 0-4) a spot may be from what it is for; each kind has its own limit too (see "Personal spots"). Hangouts and dungeons use the two settings below instead. |
| `spotHangoutRingTiles` | `6` | The farthest (tiles, 0-8) a spot may be from a Hangout waypoint: the busiest places get the widest rings. |
| `spotDungeonRingTiles` | `6` | The farthest (tiles, 0-8) a spot may be from a Dungeon waypoint or a dungeon gate's landing tile. |
| `spotClaimSeconds` | `180` | A spot's claim lapses after this long if nothing renews or releases it (a backstop: each step renews it, and the bot gives it up when it walks on or its plan ends). At least 10. |
| `idleEmotePercent` | `3` | Chance, in percent at Chattiness 100, that an idle action is a text emote (*yawns*); quieter bots emote less. 0 = none. |
| `greetRange` | `5` | Tiles within which a standing or working bot may greet a player. |
| `greetRepeatMinutes` | `30` | A bot greets (or decides not to greet) the same player at most once in this long. |
| `greetCooldownSeconds` | `60` | After any bot greets a player, no bot greets that player for this long. |
| `typingMsPerChar` | `60` | Fake typing delay. |
| `maxMemoryNotes` | `12` | Remembered events per bot. |
| `shopRange` | `2` | How close a bot must be to a player vendor to buy. |
| `farTravelTiles` | `40` | Trips longer than this are fast travel when nobody can see the bot. A bot nobody sees whose goal has a player near it fast-travels to a spot just outside `playerSightRange` of everyone, then walks in (see "Walking and travel"); only if there is no such spot does it stand still and retry every 15 s. |
| `farTravelMsPerTile` | `350` | Fast-travel time per tile. |
| `walkTimeoutSeconds` | `150` | Give up a walk step and re-plan after this much walking, counted in think ticks (so a bot thinking 1 tick in N gets N times as long; fast-travel waits don't count). A goal that stays watched this long while its bot waits (no unseen spot to walk in from) is blocked for `walkBlockMinutes`. A walk with a road graph route gets the longer of this and 30 s + 0.6 s per route step (see "Road graph"). |
| `walkLegTiles` | `20` | Walks farther than this go in legs of about this many tiles, each checked with the pathfinder first (it searches only 38 tiles, so keep this well under that). If the straight leg can't be reached, the bot tries turning up to 180°, then 10- and 6-tile legs, and doesn't double back to where an earlier leg started (after a give-up it may, to back out of a dead end). `0` = no legs. |
| `walkStuckSeconds` | `10` | A walk gives up when it has not got a tile closer in this long (counted in think ticks, like `walkTimeoutSeconds`); the bot sidesteps and tries once more. A bot a player sees, stuck on the way to a goal more than `farTravelTiles` away, walks out of sight instead and fast-travels. |
| `walkBlockMinutes` | `10` | A goal a bot still could not reach after sidestepping, that stayed watched too long, or that was too crowded with other mobiles to stand within 3 tiles of its range at the end of a fast trip, is skipped by that bot for this long. |
| `walkLog` | `false` | Logs one line per walk event, with the step it belongs to (see "Walking and travel" for the lines). For diagnosing pathing. |
| `roadGraph` | `true` | A bot a player sees, walking farther than `walkLegTiles`, follows a route over the facet's road graph. Off, or with no graph file for the facet, bots walk with legs alone. See "Road graph". |
| `roadGridTiles` | `16` | One graph node per this many tiles. A file built with another value is not loaded: run `[BotRoads build` after changing it. |
| `roadCostFactor` | `0.6` | What a step on a road land tile costs in a route, against 1 for any other step. Baked into the file: rebuild after changing it. |
| `roadTileIds` | `""` | Land tile ids counted as road **in addition to** the built-in list, as ids and ranges: `"0x547-0x556,0x5A0"`. `[BotRoads tile` shows the id under you. Baked into the file: rebuild after changing it. |
| `roadMaxExpand` | `20000` | A route search gives up after expanding this many graph nodes. |
| `roadSearchesPerTick` | `2` | At most this many route searches per server tick, across all bots; the others wait a think. |
| `roadPenaltyMinutes` | `30` | A route edge a bot gave up on costs 4 times as much for every bot for this long, doubling each time it fails again meanwhile. |
| `openDoors` | `true` | Bots open closed doors in their way, by player rules: never a locked door, and a house door only in a house the bot owns or co-owns. Off = doors are walls to bots (and count as walls in the walk-away test). See "Walking and travel". |
| `vendorSearchRange` | `80` | How far from home to look for vendors, bankers and player shops. |
| `maxWorkDistance` | `800` | How far from home a waypoint may be. |
| `pickFromAllWaypoints` | `Mine` | Waypoint kinds picked from every waypoint in range, not the 3 nearest. |
| `waypointSpreadTiles` | `40` | Other kinds pick among the 3 nearest waypoints, but only those at most this many tiles farther than the nearest, so a town with one hangout or forge doesn't send its bots to the next town. |
| `goldPayoutPercent` | `100` | Scales all gold bots earn. The main lever against inflation. |
| `workCycleSeconds` | `12` | One mining swing / craft / hunt round. |
| `minerCyclesPerTrip` | `12` | |
| `crafterCyclesPerTrip` | `8` | |
| `adventurerCyclesPerTrip` | `12` | |
| `adventurerGoldMin` / `adventurerGoldMax` | `10` / `60` | Gold per hunting round, before `goldPayoutPercent`. |
| `ingotsToSell` | `30` | A miner sells once it holds this many. |
| `oreToSmelt` | `24` | |
| `crafterIngotsWanted` | `100` | How much of each material a crafter buys at once (ingots, cloth, leather or boards); it buys again when one falls below a quarter of this. |
| `crafterPractiseGold` | `500` | Gold a day a crafter with nothing that pays at its skill may spend on materials to practise (only above its gold reserve); it then makes the cheapest item it can still gain skill on. 0 = such crafters buy no materials. Counted from server start-up, not saved. |
| `crafterTrainPercent` | `20` | While a crafter has something that pays, this share of its choices goes to the cheapest item it can still gain skill on (raw success chance 0.5 to 1, an NPC buyer first), so its skill keeps rising. 0 = off. |
| `crafterSpecialities` | `true` | Crafters have a speciality (see "Crafters"). This is a rollout switch, not an undo: off, new crafters are blacksmiths and crafters without a speciality are not upgraded, but crafters that already have one keep it, with their moved skills. |
| `crafterMix` | `blacksmith:35,tailor:25,carpenter:20,tinker:12,bowyer:8` | How often each speciality is rolled, for new crafters and at the one-time upgrade: `name:weight` pairs, weights relative. Trades whose tool no NPC within `maxWorkDistance` of a crafter's home, reachable by road, sells weigh 0 for that crafter (blacksmith never does). A bad value falls back to the default, with a warning in the log. |
| `mageReagentsWanted` | `20` | Of each of the eight reagents a mage keeps; it restocks at an NPC shop when any falls below a quarter of this. 0 = never buys. |
| `houseDeedCost` | `45000` | What a builder pays for a house deed. |
| `vendorPriceMultiplier` | `3` | Bots skip a player-vendor listing that costs more than this many times what an NPC shop charges for the same item (times its amount). NPC prices come from the shard's own shop lists. |
| `vendorFlatPriceCap` | `500` | The most a bot pays for one player-vendor listing of an item that no NPC shop sells. |
| `vendorSpendPerHour` | `2000` | The most gold one bot spends at player vendors in an hour; a listing over it is never bought. `0` = no limit. |
| `reviveDelaySeconds` | `30` | Time spent as a ghost before resurrection (see "Death"). |
| `reviveGoldLossPercent` | `10` | Fee taken from pack gold on resurrection. |
| `deathRobe` | `true` | A revived bot wears its death robe until it reaches its corpse; its outfit waits in a bag in its bank box (see "Death"). Off: dressed at once, as before. |
| `deathRobeSeconds` | `30` | How soon a robed bot dresses when it is not going back for its corpse, or gave up on the way. |
| `reviveBandages` | `5` | A revived bot with fewer bandages is given enough to have this many. `0` = none. |
| `selfDefence` | `true` | Attacked fighters (adventurers, mages, anyone holding a real weapon) fight back; everyone flees when low, non-fighters at once (see "Fights and danger"). Off: an attacked bot stands, as before. |
| `fleeHealthPercent` | `35` | A bot flees at or below this share of its max hits. |
| `fleeDanger` | `1.5` | A fighter flees at once from an attacker whose threat/power ratio is at or above this, instead of fighting it (as a player runs from a troll). 0 = never. |
| `fleeGiveUpSeconds` | `30` | A fleeing bot stops running once its attacker has been out of reach this long (at once if it is dead, deleted or on another facet), and goes on from where it stands. |
| `watchedHunting` | `true` | An adventurer or mage a player character (not staff) watches at a Dungeon waypoint fights real creatures nobody else is fighting, and loots gold and gems from the kills it has looting rights to. |
| `huntRange` | `24` | Tiles from the Dungeon waypoint a watched bot looks for a creature to hunt. It walks out to it and back; a hunt is given up past this plus 4 tiles from the waypoint, or if the creature cannot be reached in 30 seconds. |
| `huntLog` | `false` | Logs every dungeon cycle a player character watches: whether the bot found a creature to hunt, or how many creatures in range each rule passed over (not hostile, a player's fight, not attackable unflagged, too dangerous with the least dangerous one's rating, given up on lately), and whether the cycle paid simulated loot. For testing; `[BotWatch` shows the same lines for the watched bot. |
| `huntMaxDanger` | `1.0` | Creatures whose threat/power ratio is at or above this are not hunted (for an average adventurer an orc is about 0.6, an ogre 1.0, a dragon 3.4). |
| `bandagesWanted` | `20` | Bandages an adventurer or mage with Healing keeps for its fights, bought from an NPC when below a quarter of this. 0 = never buys any. |
| `dangerHours` | `6` | A bot avoids the waypoint it died at for this long, if it has another choice. 0 = off. |
| `dangerRadius` | `24` | A death counts against the nearest waypoint within this many tiles. |
| `dangerDeaths` | `3` | This many bot deaths at one waypoint within `dangerWindowMinutes` mark it dangerous for every bot for that long. 0 = off. |
| `dangerWindowMinutes` | `60` | The window for `dangerDeaths`, and how long the mark lasts. |

### Bot names

Every new bot gets a first and a last name, unique among bots and real player characters
(case-insensitive), with no digits. The last name is descriptive (Ironhand, Fleetfoot), never a
job or trade: a job, speciality or trade word, or one ending in smith, maker or monger, is
refused. Fletcher, Cooper and Wainwright are allowed. Every name passes ModernUO's own
character-creation check (`NameVerification.ValidatePlayerName`: at most 16 characters with the
space, letters only, its word filter). Names come from 110 first names per gender and
112 last names (about 23,800 combinations within 16 characters); past those, one-word compound last names (Iron +
hand). When every name is taken, `[BotPopulate` stops and logs a warning instead of numbering
names.

At start-up (`fixBotNames`, on by default) bots whose name breaks these rules are renamed:
digits, a job as last name, a name ModernUO would refuse, a player character's name, or a name
another bot with a lower serial already has. A renamed bot keeps its first name where it is a real
one ("Freya Fleetfoot" becomes "Freya Holt", "Nolan27" becomes "Nolan Vale"). The maker's
mark on its own goods in pack and bank follows the new name, and memory notes that named it by an
old name of its own are updated. The log says `Shardfolk: renamed N bots (digits X, job surnames
Y, duplicates Z, ...)` and the renames are appended to `Data/Shardfolk/renames-<yyyy-MM-dd>.txt`
(serial, old name, new name, reason). A second start renames nothing. Existing one-word names
that break no rule stay. Not touched: memory notes about another bot under a duplicate name
(ambiguous), and goods a bot already sold, which keep the old maker's mark.

### Jobs

A new bot gets a job at random, weighted as below (jobs in `disabledJobs` are skipped);
existing bots keep theirs. `[BotCreate "First Last" <job>` picks one.

| Job | Weight | Main skills (±10) | What it does |
|---|---|---|---|
| crafter | 20 | By speciality (see "Crafters") | Buys materials and a tool from NPCs (or gathers its own), crafts with the real craft system, sells to NPCs |
| adventurer | 20 | Swords 70, Tactics 70, Anatomy 60, Healing 60, Parry 50 | Travels to a dungeon waypoint, hunts for gold and gems, sells the gems |
| merchant | 15 | Item ID 60, Arms Lore 55 | Browses player vendors and buys what it wants; sells leftovers to NPCs |
| miner | 10 | Mining 75, Lumberjacking 50 | Mines ore, smelts it at a forge, sells the ingots |
| mage | 10 | Magery 75, Eval Int 70, Meditation 65, Resisting Spells 50, Wrestling 40 | Hunts like an adventurer but casts, uses up reagents, and restocks them (`mageReagentsWanted` of each) at an NPC shop that sells them |
| builder | 5 | Carpentry 65 | Saves up for a house deed and places it at a build site |
| socialite | 3 | Musicianship 50, Peacemaking 40 | Hangs around town and window-shops; every job does this when it has nothing to do |

### Full packs

Before a bot plans gathering, work or shopping, and after each round of work, it checks its
backpack. Over `packFullPercent` of the pack's item or weight limit, it drops the rest of the
trip and unloads like a player would. A miner, smith or tinker carrying ore first smelts it at a
forge (ore is heavy, ingots light). Otherwise it walks to an NPC vendor and sells its job's
surplus (ore and ingots for a miner, its own goods for a crafter, gems for adventurers and
mages, weapons and armor for a merchant), then banks the takings. If no vendor will buy, it
walks to a banker and deposits the surplus and any gold above twice its reserve. With nothing
to unload, or nowhere to take it, it hangs out instead of working, and its job's warning is
logged once.

Nothing is dropped on the ground. If an item still does not fit in the pack, it goes to the
bot's bank box from wherever it stands, and if that is full too it is deleted; `[BotStats`
counts both, and the log (and `[BotWatch`) names the bot, the item and the pack's load. Both
should be rare.

### Forges

Bots smelt and smith under the player rule: a forge within 2 tiles to smelt, a forge and an
anvil within 2 tiles to smith (ModernUO's own blacksmithing check, line of sight included).
On top of that the forge must be on the bot's side of any wall: a walk of at most 3 steps
reaches a tile next to it. Line of sight alone passes diagonally between two wall corners and
over counters; the walk does not. Walls, closed doors and furniture block it, other mobiles
do not. Forge waypoints, `[BotAutoWaypoints`, `[BotCheckWaypoints`, `[BotAddWaypoint Forge`
and the smelt and smith steps all use this same rule.

Forge waypoints therefore sit within 1 tile of a forge, and bots walk to within 1 tile of the
waypoint itself (other kinds spread bots up to 2 tiles around theirs). Smiths only pick Forge
waypoints with an anvil within 1 tile too; for them a Forge waypoint without one does not count
at all, so it does not hold its town's place under `waypointSpreadTiles` and the town's
smithy with an anvil is still chosen. Likewise, a bot going to smelt passes over Forge waypoints with no
workable forge within 1 tile. A bot that reaches a Forge waypoint and finds no
forge (or anvil) in reach drops the plan and avoids that waypoint for `walkBlockMinutes`, and
the server log names the waypoint once: it then uses another forge, or banks or sells its ore,
or goes on mining. It never smelts or smiths without a forge. `[BotStats` counts these as
"no forge in range".

### Job stats

A new bot rolls Str, Dex and Int within its job's range, shaped by its skills the way a
real player's stats would be, then starts with full hits, stamina and mana. The ranges are
part of the job templates (`Shardfolk/BotPopulator.cs`), like skills and gold. Every
stat is at most 100, each job's maximums sum to 225 or less, and the body's stat cap is
enforced on top. `[BotCreate` refuses a job that has no template.
A stat can end one point above its range straight away: setting stats starts ModernUO's
regeneration timers, whose passive Focus and Meditation checks can gain a stat, as they
do for any player.

| Job | Str | Dex | Int | Why |
|---|---|---|---|---|
| socialite | 25–40 | 35–50 | 45–65 | Bard skills |
| crafter | by speciality | | | See "Crafters" |
| merchant | 25–40 | 25–40 | 55–75 | Lore skills train Int |
| adventurer | 50–100 | 50–70 | 25–40 | Warrior; Str is set by its level (see "Outfits and levels") |
| mage | 35–50 | 25–40 | 55–95 | Caster; Int is set by its level; full leather needs 25 Str at most |
| miner | 70–90 | 30–45 | 20–35 | Mining and lumberjacking train Str |
| builder | 50–70 | 35–50 | 35–50 | Carpentry trains Str, then Dex |

### Crafters

Each crafter has a speciality (`Speciality` in `bots.json`), rolled by `crafterMix` among the
trades whose tool an NPC within `maxWorkDistance` of its home, and reachable from it by road,
sells, where the facet has a road graph (a crafter could never work at the others; fletcher's
tools, for one, are sold only by Bowyers). Blacksmith is always open,
and takes the whole weight where nothing else is. The job is still `crafter`; `[BotList` and the `[Bots` panel show it as "crafter (tailor)", and
`[BotCreate "First Last" crafter <speciality>` or the panel's "Crafter as" picker choose one.

| Speciality | Main skill | Side skills (about 15 lower, at least 30) | Str | Dex | Int | Materials | Tool | Works at | Short of materials |
|---|---|---|---|---|---|---|---|---|---|
| blacksmith | Blacksmith | Mining, Arms Lore | 60–80 | 30–45 | 30–45 | iron ingots | tongs or smith's hammer | a Forge waypoint with an anvil in reach | mines and smelts |
| tailor | Tailoring | Arms Lore | 35–50 | 55–75 | 40–55 | cloth, leather | sewing kit | next to a tailor or weaver | waits |
| carpenter | Carpentry | Lumberjacking | 60–80 | 40–55 | 25–40 | boards or logs | dovetail saw, saw or hammer | next to a carpenter | chops logs |
| tinker | Tinkering | Mining | 35–50 | 55–70 | 45–60 | iron ingots, boards or logs | tinker's tools | next to a tinker | mines and smelts |
| bowyer | Fletching | Lumberjacking, Archery | 45–60 | 55–75 | 25–40 | boards or logs | fletcher's tools | next to a bowyer | chops logs |

The other crafting skills are 0. No crafter starts above 95 in any skill; stats keep to the stat
cap. Without a shop of its trade near home, a crafter works at a Hangout waypoint, else at its
own house.

**As a player crafts.** A crafter makes items from its craft system's own list with ModernUO's
own craft code: the real success chance (a failure uses up materials, as for a player), the
real exceptional chance, real skill and stat gains, and tool wear. It leaves out recipes, items
that need heat, an oven or a mill, items of a later expansion, and items that need materials of
another speciality. It picks what to make by expected NPC price against material cost, at
random among the profitable items, else among the three least bad. Items no NPC buys, or that
went unsold on its last trip, it makes only while it holds fewer than 3 of that item and fewer
than 10 such goods in all (pack and bank), so they never pile up. A crafter with nothing that pays at its skill
practises: it makes the cheapest item it can still gain skill on (one an NPC buys first), and buys
materials for it only within `crafterPractiseGold` a day. If it can gain on nothing it has the
materials for, it makes the item that loses least, one an NPC buys first. While something
does pay, `crafterTrainPercent` of its choices (default 20%) go to the cheapest item it can still
gain skill on with a raw success chance of 0.5 or more (an NPC buyer first): items far below its
skill pay best but, as for a player, give no gain. Like a
player using "make last", it makes the same item up to 5 times in a row while it still can,
then chooses again.

**Tools and materials are bought.** A crafter buys its tool from an NPC, and a new one when it
wears out; with no NPC selling one within `vendorSearchRange` of home it goes up to four times
as far, then as far as `maxWorkDistance` (fletcher's tools are sold only by Bowyers, which many
towns lack), and if none sells one even there, or it cannot pay, it looks again ten minutes later.
It uses its most worn tool first (as a player uses up the old one before the new), so tools in
the pack are worn out before it buys another, and it keeps at most one spare: further tools of
its trade go with its goods to an NPC or the bank. A tool breaks on the craft that uses its last
use (ModernUO's own wear).
Materials come from NPC shops at their real prices (the nearest shop with them in stock, as far as
for a tool; twice that, if none nearer has them, only for a crafter that cannot gather its own,
since near shops run out of ingots when many smiths and tinkers share them, and a town may have
one shop of 20 boards). Only a shop
with a road route from home counts (the road graph, where the facet has one): never one on an
island such as Skara Brae. A shop refills
for bots as it does for players: an hour after its last refill, and an item that sold out comes
back doubled, up to 999 (ModernUO's own restock), so supply grows where bots buy most. Buying
happens only while the bot has more gold than its reserve (pack and bank): gold paid to NPCs
leaves the economy. Without the gold or a
shop in stock, smiths and tinkers mine and smelt their own ingots, carpenters and bowyers chop
logs at a Tree waypoint (with an axe they bought, held in hand as lumberjacking requires: only one
by a guarded town, in its guarded area or within 15 tiles of it, that the road graph joins to
home, since bots chop with no thought of monsters), and
a tailor waits. Gathering is simulated as for miners: each chop or mining cycle makes one real
skill check (Lumberjacking or Mining over 0-100, as for ordinary logs and iron ore, with the
shard's anti-macro limits) for gain, and yields the same either way. They gather only when short of materials: with
plenty but nothing they may make (see the caps above) more would only fill the pack. Only smiths
and tinkers smelt or mine because they hold ore; a full pack of a crafter's own material, more
than twice `crafterIngotsWanted`, goes to the bank.

**Selling.** It sells its own work (items its speciality makes, made by a craft) to NPCs once it
has 6 an NPC buys. Never sold: anything worn, its work tool, or a free outfit item (in hand or
in the pack). A trip goes to the nearest NPC that buys any of them; what that one does not buy
waits for a trip to another NPC in reach that does, and only goods no NPC in reach buys count as
unsold (see the caps above). As NPCs buy only empty containers, it empties the boxes and crates
it made first: the key a crafted box holds is thrown away with it, anything else goes in the pack
and is sold too. `[BotStats` shows, per speciality, how many crafters there are, items made,
exceptional, failed and refused, tools bought, and gold in and out over the last hour.

**Upgrading crafters from before specialities.** Each crafter without a speciality gets one
once, in the outfit pass (`crafterSpecialities` on): rolled from its serial by `crafterMix`, with
the same tool-seller rule.
Its level is kept: its Blacksmith value moves to the new main skill, side skills are set about
15 lower, and the other crafting skills go to 0. Stats move into the speciality's ranges. Its
persona, LLM job line and wants follow the speciality. `[BotOutfit preview` (and the start-up
log) shows the mix and the main-skill spread before the pass runs.

**Crafters with no tool seller.** A crafter that already has a speciality is checked once, in
the outfit pass: if no NPC within `maxWorkDistance` of its home (and on its road network) sells its tool, it re-rolls by
the rule above, its main skill value moves to the new trade (level kept, as in the upgrade), and
it is dressed for it. The check is not repeated, so a vendor that dies or respawns later changes
nothing. `SpecialityChecked` in `bots.json` records it; crafters rolled with the rule have it
from the start, and so do crafters given a speciality with `[BotCreate`. `[BotOutfit preview`
lists the changes before the pass runs, and the log counts them after.

**Leftovers of an old trade.** After a trade change (the one-time upgrade, or the tool-seller
check), and once for every crafter that has not had it yet, a crafter clears out what its old trade
left in its pack: another trade's materials, ore (unless its trade mines) and goods it made or
marked that its own trade does not make. On its next plan it takes them to the nearest NPC near
home that buys any of them, and banks the rest on the same trip; its own goods, tools and outfit
stay. `LeftoversCleared` in `bots.json` records it, and a trade change clears it. Old goods already
in the bank stay there.

### Outfits and levels

Bots wear real ModernUO items, under the same rules as players: each piece's Str requirement
and gender rule as the item class defines them (the AOS values on an AOS shard). Bot bodies
lack the `Mobile.Player` flag, so ModernUO's own equip check skips those rules for them;
Shardfolk checks them itself before anything is equipped. Everything given is blessed and
cannot be moved: it stays on through death, is never looted, sold, banked or traded, and a
re-dress replaces only these outfit items, never what a bot bought or made. Deleting a bot
deletes what it wears.

**Levels.** Adventurers, mages, crafters, miners and builders roll a level when they are
created (40% novice, 35% journeyman, 20% veteran, 5% master). It sets the main skill; no
skill starts above 95. A novice's main skill starts at 40, the default `shardfolk.parties.minCombatSkill`,
so every adventurer and mage can join a party.

| Level | Main skill | Adventurer Str | Mage Int |
|---|---|---|---|
| novice | 40–54 | 50–65 | 55–70 |
| journeyman | 55–69 | 60–75 | 65–80 |
| veteran | 70–84 | 75–90 | 75–90 |
| master | 85–95 | 95–100 | 85–95 |

- Adventurers roll a weapon skill (Swords 40%, Macing 25%, Fencing 20%, Archery 15%) and
  Tactics in the same band.
- Mages: Magery.
- Crafters: their speciality's main skill, with its side skills about 15 lower (never below
  30); see "Crafters".
- Miners: Mining, with Lumberjacking about 15 lower.
- Builders: Carpentry.
- Other stats stay in the job's range (see "Job stats"). Socialites and merchants have no
  level and keep their skills.

The roll is stored in `bots.json` (`OutfitLevel`, `MainSkill`). With
`outfitRelevelExisting`, bots made before levels existed roll once at their first outfit
pass, even if that lowers their skills or stats; a re-rolled adventurer's Swords moves to its
rolled weapon skill. The start-up log (and `[BotOutfit preview`) shows, per job, the levels
that will be rolled and the main skills and stats before and after; once every bot has rolled,
`[BotOutfit preview` shows the levels they have now.

**What they wear.** A fighter's level is the lower of its best weapon skill and Tactics; a
mage's is its Magery. A piece the bot is too weak for falls back one material at a time
(plate, chain, ringmail, studded, leather); female bots wear the female chest pieces.

| Level | Fighter armour | Fighter weapon (Swords / Macing / Fencing / Archery) | Shield (Parry 30+, one-handed weapon) | Mage armour (leather only: full meditation) |
|---|---|---|---|---|
| novice | leather | Cutlass / Club / Kryss / Bow | Buckler | none |
| journeyman | studded, leather cap | Katana / Mace / Kryss / Bow | Bronze shield | gloves, gorget |
| veteran | chain chest, legs and coif; ringmail arms and gloves; plate gorget | Longsword / Hammer pick / War fork / Crossbow | Metal kite shield | + arms, legs |
| master | plate; plate helm or close helm | Viking sword / War mace / War fork / Heavy crossbow | Heater shield | + cap, chest |

Fighters also wear a shirt and boots, plus a cloak from veteran. Mages wear a robe and
sandals and hold a spellbook, never a shield. The other jobs wear job clothes:

| Job | Clothes | In hand (`outfitTools`) |
|---|---|---|
| socialite | fancy shirt, long pants, doublet or surcoat, boots, feathered or tricorne hat, cloak; women a fancy dress, shoes, feathered hat or bonnet, cloak | |
| merchant | fancy shirt, long pants, surcoat (women a plain dress), shoes, wide-brim hat | |
| crafter (blacksmith) | full apron, shirt, long pants, boots | smith's hammer |
| crafter (tailor) | dyed fancy shirt, long pants and doublet, shoes | sewing kit |
| crafter (carpenter) | shirt, long pants, full apron, boots | saw |
| crafter (tinker) | shirt, long pants, half apron, shoes | tinker's tools |
| crafter (bowyer) | shirt, long pants, tunic, boots | fletcher's tools |
| miner | shirt, long pants, thigh boots, bandana, full apron | pickaxe |
| builder | shirt, kilt or long pants, boots, straw hat | hatchet |

Hues come from the bot's serial, so they survive restarts: dye-tub hues for clothes, neutral
hues for work clothes and footwear, natural colour for armour, weapons and tools.

A worker holds the tool for the work it is doing, as a player swaps tools: a smith short of
ingots takes up a pickaxe at the mine and its hammer again for everything else. The tool in
hand is put in the pack, not deleted, and taken out again next time. The free outfit tool is
for show only: a crafter crafts with a real tool it bought, and chops with a real axe it
bought (see "Crafters"); while it works, that tool is in its hand and the outfit tool in its
pack.

**When.**

- A new bot is dressed when it is created.
- Existing bots get their outfit once after an upgrade (`OutfitVersion` in `bots.json`): 25 a
  second, each only while no player can see it, and a ghost when it is alive again. That pass
  deletes worn, movable plain clothes (`Shirt`, `LongPants`, `Shoes`) and moves any other worn
  movable item to the pack; the pack and bank are not touched.
- After any resurrection (its own revive, staff `[res`, a healer, an ankh or a spell), only
  missing pieces are given, and the death robe that resurrection made is removed.
- Staff can re-dress a bot (or all of them) for free with `[BotOutfit` or the `[Bots` panel: it
  gets the outfit for its current skills and Str at once, upgrade pieces included, and never
  re-rolls its level.

**Upgrades.** The first outfit is free. When an adventurer's or mage's skills reach a new
level, it notes the better pieces (`OutfitWanted` in `bots.json`; `[Bots` shows them) and buys
them one at a time, chest and legs first, from the nearest NPC shop that sells them within
`vendorSearchRange` of its home; a piece no shop there sells waits while it buys the rest. When
none of them is sold there, it travels up to `maxWorkDistance` for the first one (only
weaponsmiths sell a war fork; some towns have no armourer). It pays
the shop's price from its pack, then its bank, and only if it keeps its gold reserve. The new
piece goes on at once, and the old piece is deleted (never sold back, since it was free).
Without enough gold, or with no shop in reach, it keeps its old pieces and tries again ten
minutes later. Party companions gain skills from fights (see "Growth") and notice a new
level right away; any bot does at its next shopping decision, for example after a GM `[set`:
that is when its current plan ends (an adventurer in a dungeon finishes its fight there and
heads back first). A bot that gets stronger notes the pieces it was too weak for at its tier.
`[BotOutfit <name> show` says what it wants and when it will shop; `[BotOutfit <name> shopnow`
sends it at once.
A fighter whose best weapon skill changes at the same level (staff `[set`, growth) buys the
weapon for its new skill and keeps the rest; a two-handed weapon replaces both the weapon and
the shield.
`[BotStats` counts dressing, re-rolls, pieces given and bought, the gold spent on them, and the
items bots wear.

With `outfits` off, new bots get plain blessed clothes and `[BotOutfit all` puts every bot back
in them; turning it on again dresses each bot once more.

### Death

With the bot death patch, a bot that dies becomes a ghost like a player: its corpse holds
everything in its pack (gold, ore, crafted goods); the backpack itself, its outfit (blessed and
immovable, so it stays worn) and other blessed items stay with the bot. While a ghost it does no job, trades nothing, does not
chat (LLM or canned), refuses party invites and takes no party orders. After
`reviveDelaySeconds` it is resurrected at the healer nearest its home (or at home if there
is none), with `reviveGoldLossPercent` of its pack gold taken (usually none: the gold is on the
corpse), and given bandages to have `reviveBandages`. Its bank is untouched, so its job carries
on. Resurrected any other way (staff `[res`, a player healer, an ankh, a spell), it gets the
same at its next think.

It comes back in its death robe, as a player does (`deathRobe`). Its outfit (clothes, armour,
weapon, tools) is put away in a fixed bag in its bank box, out of everyone's reach and saved
with the world, and goes back on, with any missing pieces, when it reaches its corpse (before it
takes its belongings); `deathRobeSeconds` after the resurrection when it is not going back for
its corpse or gave up on the way; and at the latest 15 minutes after it, when the corpse would
have decayed anyway. A bot still robed when the shard stops dresses at its first think after the
restart. It can die again in the robe: its outfit stays put away. With `deathRobe` off, the
robe is removed at once (never dropped) and missing outfit pieces given back; a death robe the
bot already owned is kept either way.

Then it goes back for its corpse and takes its belongings, as a player would: what it wore goes
back on where the layer is free, the rest into its pack; what does not fit stays. It leaves the
corpse to decay when the corpse is gone or empty, on another facet, or more than
`maxWorkDistance` away; when it lies in or by a
dungeon rated at or above `huntMaxDanger` for the bot, or at a waypoint marked dangerous (see
"Fights and danger"); or when what killed it, a player, a player's pet or a creature rated at
or above `huntMaxDanger`, is still within 15 tiles of it. Its own avoidance of the waypoint it
died at does not keep it away: every death sets that. A corpse that decayed or was emptied
before it got there is given up, and so is a corpse it cannot get out to (shut in where it
stands; doors it may open count as open). The walk back is an ordinary walk (legs, road graph,
doors, stuck checks): if it gives up on the way, so does the trip, once, and the bot goes back
to its job. `[BotStats` counts the trips and how they ended; `[BotWatch` shows why a bot left
its corpse or gave up on the way.

A bot remembers who killed it and where ("Was killed by an orc at Covetous"): a creature by its
name, "a player" for a player or a player's pet (never a name), "something" when there is no
killer (poison, a trap, a field). See "Fights and danger" for what it learns from that.

Murder counts are unchanged by a bot's death: ModernUO only counts a murder when the victim
reports it, and a bot has no client to answer the report. A player who kills a bot gets the
same fame as for killing a player with that fame (`fame / 100`, plus 30% on Felucca); bots
only have fame they earned as companions.

#### Bot death patch

Bot bodies do not carry the `Mobile.Player` flag, and ModernUO deletes any mobile without
it when it dies. `patches/modernuo-bot-death.patch` changes `Mobiles/PlayerMobile.cs`: in
`OnDeath`, a mobile for which `BotManager.KeepsBodyOnDeath` is true becomes a ghost instead
of being deleted, and `Alive` treats its ghost body as dead, so `Resurrect` works.
`KeepsBodyOnDeath` is true only for bots with a running brain; everything else dies as in
stock ModernUO. The patch adds nothing to the world save. Without it (or with
`shardfolk.enabled` off), a dying bot is deleted and its profile is dropped at the next
start-up, and a bot saved as a ghost loads as a living, ghost-bodied mobile until the patch
and module are back; nothing fails at load.

### Fights and danger

Bots are attacked like players: most monsters attack anything that is not a creature, so a
bot walking past spawn or working at a Dungeon waypoint near a player gets attacked. (Creatures
only act near players: a bot nobody is near is never attacked, and none of this runs for it.)

- **Self-defence** (`selfDefence`). An attacked fighter (adventurer, mage, or anyone holding a
  real weapon; a pickaxe or hatchet does not count) fights back at whoever is attacking it,
  including a player who hit first: with its weapon, and a mage with real spells (mana,
  reagents, fizzles). Bots never start a fight with a player.
- **Fleeing.** Non-fighters flee at once, fighters from an attacker rated at or above
  `fleeDanger` (a novice from a troll), everyone at or below `fleeHealthPercent`: running,
  to home if it is guarded, else the nearest guarded town spawn point. When that is more than
  100 tiles away (Ilshenar, deep dungeons) it runs for the nearest Dungeon waypoint, which
  stands at the entrance, instead. Once no player sees it, it travels on as usual. It stops
  running where it stands as soon as the attacker is dead, deleted or on another facet, or
  once the attacker has been out of reach for `fleeGiveUpSeconds`; then it heads home if it
  was running somewhere else, or else carries on with its job from there.
- **Healing.** A bot with Healing bandages itself with real bandages; adventurers and mages
  with Healing buy `bandagesWanted` from an NPC. A mage without a bandage running heals or
  cures itself with spells.
- **Guards.** Attacked by a criminal or a monster in a guarded region, a bot shouts
  "Guards!" and calls them once per fight, as a player's shout would: guards come for a
  criminal; against a monster it is only a shout, as for a player.
- **Watched hunting** (`watchedHunting`). An adventurer or mage at a Dungeon waypoint that a
  player can see fights real creatures within `huntRange` of the waypoint that no player has
  damaged or is fighting, and that rate below `huntMaxDanger`: it walks out to one (the
  waypoints stand at entrances, the spawn further out), fights it, loots it and walks back.
  Inside a dungeon with a way in, it searches around where the entrance lands. "A player" means a player character: staff
  (Counselor and up) do not count as watchers, so to see a bot hunt, watch it from a normal
  player account. A dungeon round in which a hunt could have started (a player character
  watched and a creature fit to hunt was in range) pays none of the simulated loot
  (`adventurerGoldMin`-`adventurerGoldMax`, gems): the bot earns from the creatures it fights.
  Every other round pays it as before, including rounds only staff watched.
- **Choosing a dungeon.** Each Dungeon waypoint is rated once, at start-up and after `[BotRoads
  build` or `[BotAutoWaypoints`, by the hostile creatures the spawners within 60 tiles make
  (their typical threat, weighted by spawn count). When a teleporter within 15 tiles of the
  waypoint leads more than 100 tiles away (a dungeon entrance), the spawn within 60 tiles of
  where it lands counts too, and that is the dungeon's way in. A dungeon with no hostile spawn
  found is "not rated": its danger is unknown, not nil. An adventurer or mage goes to a rated
  dungeon whose typical spawn rates below `huntMaxDanger` for its own power; with none in
  range, to a dungeon that is not rated; with none of those, to the least dangerous rated one. `[BotStats fights` lists every rating and way in;
  `[BotWatch <name>` shows the bot's power against the dungeon it last chose.
- **Inside the dungeon.** With a way in, the bot walks to the entrance teleporter and goes
  through (ModernUO's teleporters take only mobiles with the Player flag, so the module moves
  it, with the teleporter's effects), spends its cycles where the teleporter lands, and comes
  back out the same way. A fleeing bot inside runs for the way out. Any walk that starts inside such a dungeon
  and goes somewhere outside it (a trip to a healer, a shop or the bank, another dungeon, home
  after fleeing, a plan that began in there after a restart or a dropped plan) leaves the same
  way first: to the exit teleporter (straight out from where it stands if there is none),
  through it (stepping off its destination tile when another mobile is on it), then on. Fast travel times such a trip as the walk to the gate plus the walk on
  from the entrance, never the straight line between the two areas, and vendors are chosen by
  their distance from the entrance. A bot already inside the dungeon it chooses next hunts on
  in there. A bot in a dungeon with no known way in and out walks as before; `[BotStats` counts
  those walks, the exits and the gate-timed trips. A watched cycle that finds
  nothing to hunt is spent on idle actions (turning, looking around, an emote), not on
  swinging at air; it still pays the simulated loot.
- **Looting.** When a creature dies, the bots that damaged it get looting rights by ModernUO's
  own rule, applied as if they were players (ModernUO itself gives these rights only to
  mobiles with the Player flag, which bots lack): the one that did the most damage, and anyone
  close enough behind it. A bot with the right walks over at once, takes the gold and gems,
  and carries on. It never loots a corpse a real player has looting rights to.
- **Learning from deaths.** A bot avoids the waypoint it died at (the nearest within
  `dangerRadius`) for `dangerHours`, if another one will do; `dangerDeaths` bot deaths at one
  waypoint within `dangerWindowMinutes` mark it dangerous for every bot for that long (not
  saved: a restart forgets it). With nothing else left, a dangerous waypoint is still used.
  A death inside a dungeon with a way in counts against that dungeon's waypoint at its entrance.
  Deaths count however the bot died, also with no killer (`[kill`, poison, a field): the
  killer is then "something". `[BotStats` (or just its fight lines, `[BotStats fights`) lists
  fights, flees, guard calls, hunts and loot, the waypoints marked dangerous, deaths per
  dungeon (how many inside it, and whether it is marked) and deaths by killer; `[BotWatch <name>` shows a bot's memory notes and the waypoints it avoids.

Party companions are driven by the Shardfolk.Parties add-on and none of this applies to them.

### Chat

At most one bot answers each line a player says aloud, chosen among the bots in `hearingRange` that are alive and off their `replyCooldownSeconds`:

1. A bot named in the line, by full or first name as a whole word ("Bob" names Bob Ironhand; "thanks" does not name Hank). If several are named, the nearest answers.
   A first name that is also a common word (a built-in list of about 65: Will, Rose, Mark, Grace, Willow, Rowan, Sable, Finn, ...) names a bot only when the line speaks to it: the line is just the name, or the name is followed by `,` `:` `!` or `?`, or comes after a greeting (hi, hai, hiya, hello, hail, ...), thanks or farewell word or `@` ("Will", "hail Will", "Will, ore?", "thanks Will"; not "I will go", "Will you sell" or "I know what I will."). The full name ("Will Cooper") names it anywhere.
   If the line names only someone in range who can't answer (a player, a dormant bot, a bot on its reply cooldown), no bot answers it.
2. Otherwise the bot this player is talking with: the one that answered them within `chatFollowUpSeconds`.
3. Otherwise, unless a bot answered such a line from this player within `chatAmbientCooldownSeconds`, the first bot in random order that passes its Chattiness roll.

LLM replies are cleaned before a bot says them: only the first line; no "Name:" prefix, *actions*, (asides), quotes, markdown or emojis; cut at the end of a sentence or word to fit 120 characters. A reply that talks like an AI, contains a blocked word (built-in list plus `llmBlockedWords`), a link or brackets, or repeats the player's line is dropped. Whenever there is no usable reply, the bot says a canned line that fits the line it heard (a greeting, thanks, a farewell, trade talk or a question). Rejected replies are logged at Debug level. Party chat (the Parties add-on) keeps its own rules: a companion answers when named or whispered to.

A where-question ("where", "how do I get to", "how do I find", "way to", "directions to") naming a
place on the speaker's facet (a waypoint label, or a town or dungeon region name; the longest
match wins) gets an instant canned answer from the bot the rules above pick, without the LLM:
"Minoc bank? North-east, a fair walk, about 300 paces." (close by up to 15 tiles, a short walk up
to 60, a fair walk up to 400, a long walk up to 900, then "a very long way, better by moongate or
recall"; paces are tiles, rounded). A waypoint marked dangerous adds a warning. If no bot is
picked by those rules, the nearest bot within 8 tiles of the speaker answers it. An unknown place
falls through to the normal reply. Turn it off with `whereAnswers`.

The LLM's system prompt puts the stable parts first, so the LLM server can reuse its cached prefix:
`llmWorldNote`, the reply rules, the bot's persona and trade; then one line of context (time of day
on the `rhythmTimeZone` clock, region and nearest named waypoint, what it is doing, one thing it
sells and one it wants, its latest death) and its memory notes ("Talked with X." notes merged into
one list; `bots.json` is unchanged), then any add-on's line about the speaker (`Shardfolk.Social`).
The whole prompt stays under about 350 tokens (1,400 characters), dropping the add-on lines first
(piece by piece), then the oldest memory notes. The last `llmHistoryLines` exchanges with the
same speaker go along as chat messages, where-answers included. `[BotStats` shows the average
reply time and prompt length.

### Daily rhythm

With `dailyRhythm` on, the share of each home facet's bots that is online follows a smooth curve
over the day: `rhythmLowPercent` at `rhythmLowHour`, rising to `rhythmPeakPercent` at
`rhythmPeakHour` and falling back, on the `rhythmTimeZone` clock. Only bots with a brain follow it
(dormant bots over `maxActive` stay as they are). Each bot has a play style saved in `bots.json`
(`PlayStyle`: early 30%, evening 50%, night 20%, fixed by its serial), so the same bots are on at
the same times. Every 15 seconds the least keen online bots are asked to log out, or the keenest
offline bots to log in, at most 1 per 400 bots of a facet at a time, so changes and the catch-up
after a `pauseWhenEmpty` pause are spread out.

A bot asked to log out finishes its current step first, and never leaves while fighting, fleeing,
hunting or looting, while an add-on controls it (a party companion), or inside a dungeon while a
player can see it. Unwatched, it leaves on the spot. Watched, it first walks to its own house, else
the nearest inn (ModernUO's regions with no logout delay, up to 1,600 tiles, within 100 tiles),
else the nearest banker, else the nearest Hangout (the console logs the walk and the logout). It leaves like a logged-out player: its body
waits on the internal map with its logout location, its personal spot is released, and
`bots.json` keeps it offline across restarts. A logged-out bot does not think. It logs back in
where it left, with the `resumeSpreadSeconds` spread, and never in a player's sight: while a
player can see that spot it waits.

Offline bots still count toward each facet's population (`autoPopulateFacets`, `maxBots`), keep
their house, crafter state and danger memory, and are listed as offline by `[BotList`,
`[GoBot <name>`, `[BotWatch` (with its play style and next planned change) and the `[Bots` panel.
`[BotStats` and `[BotList` show online/offline per facet and logins/logouts in the last hour.
`[BotRetireFacet` and `[BotDeleteFacet` find offline bots by the facet they logged out on.
`[BotOrphans` also lists bot bodies with no profile that wait on the internal map (it does not
delete those).

### Idle life

While a player can see it, a bot that is standing around (or waiting for a rescue or for a watched goal to clear) does one small thing every 6-20 s: turns, looks at a player within 6 tiles, shuffles one tile (never more than `idleWanderTiles` from where it started, and never while a rescue waits), bows or salutes, or rarely emotes (`idleEmotePercent`). A bot that is standing or working may greet a player who comes within `greetRange`: one bot per player per `greetCooldownSeconds`, the same bot at most once per `greetRepeatMinutes`, and only if its Chattiness roll passes. A reply to the greeting goes to the bot that greeted. A bot answering or greeting turns to the player; a working bot turns back to its work afterwards. Bots no player is near do none of this. Party companions are not affected.

### Personal spots

With `spotSpread` on, bots stand on their own tiles, as players do, instead of piling onto the
first tile in range. A walk to a bank, shop, forge, mine, tree, dungeon, hangout or home names
what the bot is going to use (its anchor: the waypoint, or the NPC where it stands when the walk
starts). The bot picks a tile in rings around it, nearest ring first:

| Going to | Rings (tiles from the anchor) | Tiles that count |
|---|---|---|
| Banker, vendor, healer, mage shop, player vendor, a crafter's trade NPC | 1-4 | in sight of the NPC |
| Hangout | 1-6 (`spotHangoutRingTiles`) | in sight of the waypoint |
| Dungeon entrance, a dungeon gate's landing tile | 1-6 (`spotDungeonRingTiles`) | in sight of the waypoint or landing tile |
| Mine | 0-3 | in sight; tiles next to mineable rock first |
| Tree | 0-2 | in sight; tiles with a tree in chopping reach first |
| Home (a house sign or the bot's home spot) | 1-3 | in sight |
| A stroll spot near home (no hangout) | 0-1 | in sight |
| Forge (smelting) / forge and anvil (smithing) | 0-3 | only tiles from which the forge (and an anvil) is in reach, by the same rule the smelt and smith steps check |

Every ring also leaves out tiles a mobile could not stand on (ignoring mobiles), tiles off the
anchor's level, door tiles (shut or swung open), teleporters and moongates. Inside a ring the
order depends on the bot and the anchor, so a bot tends to get the same tile each time. A tile
another mobile stands on, or that another bot has claimed, is skipped; the picked tile is claimed
until the bot walks somewhere else, its plan ends or is dropped (death, rescue, an add-on taking
over), it stops, or `spotClaimSeconds` pass. A bot that arrives to find another mobile on its tile
moves to a free one at most 2 steps away; it then faces what it came for (the NPC, the forge, the
rock or tree). Idle shuffling (see "Idle life") steps only onto free, unclaimed tiles of the
bot's ring. A bot that fast-travels is put on its own spot. A bot that finds its hangout's ring
full goes to the next Hangout waypoint in range with a free tile (the ones the planner chooses
from, nearest first), else to a stroll spot near home. A bot whose dungeon ring is full (some
landing tiles stand in corridors with a handful of tiles in sight) walks onto any free tile within
`spotDungeonRingTiles` of it. With every tile of a ring taken (and for a hangout, nowhere else
free), the bot walks as it did before spots (to within the step's range, crowd penalty and "goal crowded"
included). Dungeon gates, build sites and running for safety never use spots; a bot that goes
through a dungeon gate lands on the gate's one destination tile, then steps off it to a spot of its
own (Dungeon rings around the landing tile).

The rings are worked out once per anchor and kept for 30 minutes; `[BotCheckWaypoints fix` and a
road build clear them. A walk that cannot reach its spot leaves that tile out until then.
`[BotStats` shows the tiles where two or more bots stand (sampled each minute, and how many of
them a player is near), the claims held, spots picked and, per kind, picks that found no free tile, the hangout
fallbacks taken and the 5 Hangout waypoints whose ring was full most often (where another
Hangout waypoint would help); `[BotWatch` shows the bot's spot and anchor.

### Walking and travel

Bots never appear, vanish or get moved where a player could see it (the exceptions are GM
commands such as `[BotUnstick`, and party companions recalling to their master). A player within
`playerSightRange` (24) of a bot or a spot sees it; `playerNearbyRange` (40) only decides how
often bots think.

**Walking.** A bot walks with ModernUO's own NPC pathfinder. Walks longer than `walkLegTiles`
go in legs, each checked with the pathfinder first. A walk that gets no closer for
`walkStuckSeconds` gives up: the first time the bot sidesteps 3–6 tiles and tries again; the
second time the goal is blocked for that bot for `walkBlockMinutes` and it plans something
else. Three blocked walks in a row and it is rescued: moved home (or to a spawn point), once nobody
can see it.
A walk that gives up within a few tiles of its goal counts as arrived, but only if it got
closer on the way; a bot that never moved is stuck. A bot at a goal's X/Y but more than 10 Z
above or below it (another floor, a roof) has not arrived.

Walks to an NPC (vendor, banker, player vendor) aim at where the NPC stands. A walk that gives
up blocks the NPC itself, wherever it wanders, and the bot picks another one; if every
suitable NPC is blocked, it does something else for now.

**Fast travel.** A trip longer than `farTravelTiles` (more than 6 tiles, when no player is within
`playerNearbyRange`) is fast travel if nobody sees the bot: it stands still for about as long
as walking would take (`farTravelMsPerTile`), then appears at the goal. Nobody may see either
end:

- A bot standing in for a fast trip checks every 2 s. When a player sees it, it starts walking.
- A bot that walks because it is seen fast-travels again as soon as nobody sees it.
- A seen bot on its way to a far goal that is stuck, or no closer to the goal after 3 legs,
  stops heading for the goal: its legs lead away from the nearest player until it is out of
  sight, and then it fast-travels.
- If players are near the goal, the bot fast-travels to an approach spot instead: about
  `playerSightRange` + 3 tiles from the goal on its side, out of everyone's sight, standable,
  and with a path to the goal that the pathfinder can find (for a shop behind closed doors, a
  path to the outside of one of its doors, which the bot opens on the way). From there it walks in. The
  pathfinder only searches 38 tiles, so with `playerSightRange` above about 35 there are no
  approach spots. With no approach spot, the bot stands still and tries again every 15 s; a
  goal still watched after `walkTimeoutSeconds` is blocked.

**Where bots are put.** Every place a bot is put (spawning, `[BotCreate`, homes, rescues,
fast travel, approach spots, revival at a healer, a companion catching up with its master) must be a
spot the bot can stand on and walk away from: the movement rules real steps use must reach a
tile 12 tiles away from it, through doors the bot may open (see "Doors"). A tile inside a
building's wall, a sealed nook, or a room whose only ways out are locked doors fails, even
though a mobile fits there. Spots on a roof above the place asked for are not used.

- A bot that stays put where it can't walk away from is rescued (checked every 30 s; two
  failed checks in a row).
- At start-up, a bot whose home can't be walked away from gets a new home at a spawn point,
  and the log says so.
- `[BotPopulate` and `[BotCreate` look up to 8 tiles further for a usable spot, and create no
  bot if there is none.
- `[BotCheckWaypoints` reports waypoints a bot can't walk away from, and `fix` removes them.

**Doors.** ModernUO's pathfinder treats a closed door as a wall for anyone who can't open it, so
bots open doors like players (`openDoors`): a step blocked by a closed door opens it and goes
through, and a bot that finds no path (also to a shop or house a few steps away) walks to
the closed door on its way that it may open (least walk to the door plus the door to the
goal, within 12 tiles of it or of either end), stands on the near side, opens it and goes on;
an upstairs shop gets its street door first, then its own. Bots never open a locked door, and
open a house door only in a house they own or co-own. Doors close again on their own.

**Road graph.** Legs alone head roughly at the goal, so they can't plan a way round a lake or
out of a walled town. With a road graph (`roadGraph`, built by `[BotRoads build`), a bot a player
sees, walking to a goal more than `walkLegTiles` away, gets a route once per walk: a chain of
graph nodes about `roadGridTiles` apart. Its legs then head for the route's next node instead of
the goal, by the same rules (legs, stuck check, sidestep, doors); leaving sight still comes first.
After the last node the goal's own legs take over. Bots nobody sees fast-travel as before.
A goal within 36 tiles (the pathfinder's reach) that the pathfinder can walk to gets no route:
the bot walks that path, as the graph's way round can be many times longer through a town's
streets. If that walk stalls, the route and the leg rules take over. A search that finds no
route (from inside a building with its doors shut, say) is made again after the bot has moved
8 tiles, at most twice a walk.

- **The graph.** One node per `roadGridTiles` cell, at the first standable spot (no water, not
  inside a house or boat) on a spiral of radius 4 round the cell's centre, plus one node per
  waypoint. Two neighbouring nodes are joined only when ModernUO's pathfinder walks between them
  both ways. Each waypoint is joined to each of its 8 nearest nodes within 30 tiles that it can
  walk to and back from, through closed doors a bot may open (`openDoors`; never a locked or a
  house door), since smithies and banks are often behind one. An edge costs its
  path's steps, a step on a road tile costing `roadCostFactor`. Road tiles are the built-in list
  (dirt road 0x071-0x07C, 0x082-0x083 and its edges 0x085-0x0A7; cobblestones 0x3E9-0x3EC,
  0x685-0x688, 0x68D-0x694, 0x69D-0x6A0; flagstone 0x201-0x204, 0x4EB-0x4EE; stone paver
  0x563) plus `roadTileIds`. Nodes joined to each other form a *piece* (an island, a dungeon
  level); there is no route between pieces.
- **Routes.** The start node is the first of the 3 nodes nearest the bot that it can walk to, and
  the end node the first of the 3 nearest the goal from which the goal can be walked to; nodes in
  the other end's piece are tried first. Ends in different pieces: no route, legs only. The search
  stops after `roadMaxExpand` nodes, and at most `roadSearchesPerTick` searches run per tick.
- **Following.** A bot that reaches a node heads for the next; it skips one when the node after
  it is within a leg and the pathfinder reaches it. A bot more than two legs from its route
  replans. A walk with a route may take longer than `walkTimeoutSeconds`: its timeout is the time
  walked so far plus 30 s plus 0.6 s per route step, if that is more; the stuck check still ends
  a walk that gets nowhere.
- **Failures.** A give-up on a route leg makes that edge cost 4 times as much for every bot for
  `roadPenaltyMinutes` (doubling while it keeps failing), and the bot replans from where it
  stands. A second give-up in the same walk drops the route; the walk goes on with legs alone
  (sidestep, then blocked).
- **Building.** `[BotRoads build [facet]` (all facets in `facets` without one) runs on the world
  thread in slices of about 20 ms, so the shard keeps running, and reports progress and, at the
  end, nodes, edges, pieces, unlinked waypoints and time; the log lists each unlinked waypoint
  (one no node could be walked to, so walks there get no route). It writes `Data/Shardfolk/roads-<facet>.bin`, used at
  once; start-up loads the files of the facets in `facets`. Rebuild after changing the map,
  `roadGridTiles`, `roadCostFactor` or `roadTileIds`, or after adding many waypoints. A file built
  for another map size or grid, or by another file version, is not loaded (the log says why). The file describes one shard's
  map: like `waypoints.json`, don't commit it.
- `[BotRoads route` draws the route from you to a target with markers that disappear after 60 s
  (and at the next start-up), `[BotRoads info` shows what is loaded, `[BotRoads tile` the land
  tile under you. `[BotRoads info` also counts each facet's unlinked waypoints.

**Walk log.** With `walkLog` on, each event is one line, with the step in brackets:
`Shardfolk walk: <name> <event> (<step>): <from> -> <goal>, <legs> legs, <seconds>s, now at <location>`.

| Event | Meaning |
|---|---|
| `arrived`, `arrived (fast travel)` | At the goal. |
| `arrived (close enough)` | Gave up within a few tiles of the goal, having got closer. |
| `no reachable leg, walking to the door at (x, y, z)` | No leg passed the pathfinder, but a closed door the bot may open is near: it walks up to the door. |
| `no reachable leg, walking straight` | No leg passed the pathfinder; the straight leg it is. |
| `opened a door` | The bot opened a closed door in its way (a step into it, or the end of a door leg). |
| `door leg: could not open the door` | The door leg ended, but the door could not be opened (it was locked meanwhile, or is out of reach). |
| `sidestep` | First give-up: stepping aside to try again. |
| `blocked` | Second give-up: the goal (or NPC) is skipped for `walkBlockMinutes`. |
| `arrived (fast travel, goal crowded)` | Other mobiles filled every tile in range of the goal: the bot stands up to 3 tiles further out. |
| `blocked (goal crowded)` | Not even that was free (but the goal is standable): the goal is skipped for `walkBlockMinutes`, with no "outdated waypoint" warning. |
| `blocked (goal recently unreachable)` | The plan went to a blocked goal; dropped. |
| `gave up (timeout)` | Walked for `walkTimeoutSeconds`; dropped. |
| `fast-travel cancelled (bot watched)` | A player saw the bot standing in for a fast trip. |
| `out of sight, fast travelling` | A bot that walked because it was seen is now unseen. |
| `no headway while watched, leaving sight`, `stuck while watched, leaving sight` | Heading away from the nearest player instead of toward the goal. |
| `goal watched, travelling to <spot> to walk in` | Fast travel to an approach spot. |
| `out of sight of the goal, walking in`, `goal watched, walking in` | Walking the rest to a watched goal. |
| `waiting (goal watched)`, `goal clear, fast travelling`, `blocked (goal watched too long)` | No approach spot: waiting for the goal to be unwatched. |
| `rescue deferred (...)`, `rescue done (...)` | Moving a stuck bot, once nobody sees it. |
| `route: <n> nodes, <s> steps (cost <c>), <e> expanded, timeout <t> s` | The walk got a road graph route, and its walk timeout. |
| `replan: ...`, `route leg failed, replanning`, `off route, replanning` | A new route from where the bot stands. |
| `route dropped` | Second failed route leg in this walk: legs only from now on. |
| `no route (different pieces)`, `no route (<reason>, <e> expanded)` | No route for this walk: legs only. |
| `retry: ...` | A new route search after one that found nothing, once the bot has moved 8 tiles (at most twice per walk). |
| `direct path` | The goal is within 36 tiles and the pathfinder reaches it: the bot walks straight there, with no road graph route. |
| `direct path failed` | That straight walk stalled (a door shut, someone in the way): the route and legs take over. |

## Shardfolk.Parties (add-on)

A player adds a bot to their party with the normal party "Add" (context menu or the party
target cursor). After 1–3 seconds the bot answers on its own:

- It **joins** if a weapon skill or Magery is at least `minCombatSkill`, the inviter is a
  real player within `inviteRange`, the player has fewer than `maxPerPlayer` bot
  companions, and the player is not a murderer.
- Otherwise it **declines** with a line of speech (most crafters, miners and merchants
  are not fighters).

A companion stops its job and follows its master on its own faster timer: it fights what
attacks the party (and, in the Aggressive stance, hostile monsters near the master), casts
real spells with real reagents, bandages and cures the party, and catches up after a
recall. It leaves when told to, when removed from the party, or when the master logs out.
Parties are not saved, so companions end at a restart. A companion that dies (with the bot
death patch, see "Death") follows its master as a ghost, takes no orders, says nothing,
and is revived where it stands after `reviveSeconds`.

On joining, the bot banks its gold and loose items, and everything it is given (weapon,
shield, armor, spellbook, supplies) is blessed and immovable, so a dead companion leaves
nothing worth looting.

### Party invite patch

Bot bodies do not carry the `Mobile.Player` flag, and ModernUO's party "Add" checks reject
any mobile without it as a creature ("The creature ignores your offer."). The patch in
`patches/modernuo-party-invite.patch` changes the two checks
(`Engines/Party/AddPartyTarget.cs`, `Context Menus/AddToParty.cs`) to also admit mobiles
for which `BotManager.AcceptsPartyInvites` is true. That is false unless an add-on that
answers invites is loaded (and for a ghost bot), so a core-only shard behaves exactly like
stock ModernUO even with the patch applied. Without the patch the add-on loads but bots
cannot be invited.

### Orders

From the master only. In party chat (`/` in the client) an unaddressed order goes to every
companion (`/follow`); `/Bob stay` goes to one. Spoken aloud, an order must be addressed:
`Bob follow`, `all attack`.

| Order | Effect |
|---|---|
| `follow`, `follow me` | Follow the master (default). |
| `stay`, `hold`, `wait`, `stop` | Hold the current spot; still fights within the leash. |
| `come`, `come here`, `regroup` | Break off any fight and come back. |
| `attack`, `kill`, `get` | The master gets a target cursor to pick the foe. |
| `heal`, `heal me` | Heal or cure the master first. |
| `aggressive`, `defensive`, `passive` | Fighting stance. |
| `status`, `report` | Hits, mana, bandages, stance. |
| `leave`, `dismiss`, `go home` | Leave the party and go back to work. |
| `help`, `orders`, `commands` | List the orders. |

Anything else said in party chat that names a companion goes to normal bot chat, so
companions can be talked to as well as ordered about.

### Danger judgement

A companion rates every creature it might fight as one number, the creature's threat
divided by its own power:

- threat = HitsMax / 10 + 2 × average melee damage + Fame / 250
- power = HitsMax / 10 + (best weapon skill or Magery + Tactics) / 4; a pure mage counts
  Evaluating Intelligence instead of Tactics, so it rates about the same as an equally
  skilled fighter

For a typical adventurer an orc rates about 0.6, an ogre 1.0, a lich 2.1 and a dragon 3.4;
a grandmaster warrior rates the dragon about 2.4. Players and bots always rate 0.

| Rating | Behaviour |
|---|---|
| below `dangerWarn` | Fair fight: as before. |
| `dangerWarn` or more | Dangerous: it fights, but warns its master once per creature ("That's a nasty one, watch my back!"). |
| `dangerRefuse` or more | Hopeless: never picked as a target on its own, not even when it attacks the party. Ordered to attack it, the companion warns ("That dragon will kill us both. Say it again if you really mean it.") and engages only if the same order comes again within 20 seconds ("You're sure? Fine, it's your funeral."). |

### Growth

When a creature dies, every companion that damaged it in the last two minutes learns from
the fight, scaled by the same rating: nothing below 0.25 (an orc teaches a strong warrior
almost nothing), then 0.5 skill points × rating², at most 2.0 points per skill per kill,
times `growthRate`. It raises the skills the companion used: its weapon skill and Tactics
if it fought with a weapon, Magery if it cast, Evaluating Intelligence if it cast an attack
spell, Healing if it bandaged, and half as much Meditation if it ran low on mana (companions
do not meditate actively). It also has a
chance of 10% × rating (at most 50%, times `growthRate`) at +1 to that skill's primary
stat. Skill and stat locks, 100 per skill, the 700 skill total, 100 per stat and the 225
stat total all apply, and tamed, summoned and no-award creatures teach nothing. Kills
rated `dangerWarn` or more go into the bot's memory ("Helped Aria bring down a dragon."),
once per kind of creature and master, and every gain is logged.
A gain that lifts the bot to a new level makes it note the better gear to buy (see "Outfits and
levels", Upgrades).

### Settings (`shardfolk.parties.*`)

| Key | Default | Meaning |
|---|---|---|
| `enabled` | `true` | Off = the add-on does not register and bots cannot be invited. |
| `maxPerPlayer` | `3` | Bot companions one player may have. |
| `minCombatSkill` | `40` | A weapon skill or Magery needed to join. |
| `inviteRange` | `12` | The inviter must be this close. |
| `thinkMs` | `200` | Companion think interval. |
| `followDistance` | `3` | Tiles behind the master when idle. |
| `scanRange` | `12` | How far it looks for foes. |
| `aggroRange` | `8` | Aggressive stance: hostiles this close to the master. |
| `leash` | `14` | Drops a foe this far from the master or its stay spot. |
| `orderLeash` | `24` | Leash for a foe it was told to attack. |
| `rangedDistance` | `6` | Archers and mages fight from here. |
| `spellRange` | `10` | |
| `healSearchRange` | `12` | Out of combat, walks this far to bandage a friend. |
| `healPercent` / `selfHealPercent` | `70` / `60` | Heal others / itself at or below this % of hits. |
| `manaReservePercent` | `30` | Mana kept for healing; attack spells stop below it. |
| `catchUpRange` / `catchUpDelaySeconds` | `30` / `4` | Master this far (or on another facet) this long: the bot recalls to them. |
| `stuckSeconds` | `8` | No progress this long: moved beside the master. |
| `reviveSeconds` | `45` | Ghost time before a dead companion revives (needs the bot death patch). |
| `outfit` / `armor` | `true` / `true` | Give a combat kit on joining / with armour in it, from the core's outfit builder (see "Outfits and levels"): weapon and shield by best weapon skill and level, spellbook, armour for its level (leather only for pure mages). With `shardfolk.outfits` on, adventurers and mages that have had their outfit pass already wear theirs and get no kit; other bots get the kit on layers their job clothes leave free. With `shardfolk.outfits` off, the kit replaces earlier kit pieces. |
| `freeSupplies` | `true` | Keep bandages, reagents and arrows topped up (blessed). |
| `supplySeconds` | `30` | How often supplies are checked. |
| `bandages` / `reagents` / `arrows` | `30` / `20` / `100` | Amounts kept. |
| `growthRate` | `1.0` | Scales what a companion learns from kills (see "Growth"). 0 = off. |
| `danger` | `true` | Off = no danger rating: no warnings, and hopeless foes are fought like any other. |
| `dangerWarn` | `1.0` | Rating at which a companion warns its master (see "Danger judgement"). |
| `dangerRefuse` | `3.0` | Rating at which a foe is hopeless: not auto-picked, and an order must be given twice. |

## Shardfolk.Social (add-on)

Bots remember the players they meet, and idle bots chat with each other where a player can
see them. No ModernUO patch; works with or without `Shardfolk.Parties` (it hears about
parties through the core's `BotEvents`). With the add-on installed, the core no longer writes
"Talked with X." into a bot's memory: the social memory keeps that instead.

### Memory

Per bot and per player character (by serial; the name is kept for prompts), a bot keeps
facts, never guesses:

| Note | When |
|---|---|
| met | the bot first greets or answers the player ("you met in Britain") |
| traded | the bot buys from the player's vendor ("you bought a katana from their vendor for 120 gold") |
| partied | the bot joins the player's party (any add-on that runs parties raises it) |
| fought beside | the player also hurt a creature the bot hunted, or fought for its party, and the fight ended |
| helped by | the player also hurt a creature that attacked the bot (the bot fought back or fled) |
| attacked by | the player, or their pet, attacked or killed the bot |

Each note is at most 80 characters with its place (region) and date; the same fact again only
counts up ("(3 times)"). A pair also keeps its first-met date and how many times the bot
answered the player. Json storage keeps `notesPerPlayer` notes per player (the least
important, then the oldest, go first; importance: met 1, traded 2, partied and fought beside
3, helped and attacked by 4) and `playersPerBot` players per bot (the least recently seen
go first). A player character that is deleted or renamed is forgotten, and so is every
player a deleted or retired bot knew. Offline bots (daily rhythm) keep their memory.

When a player speaks to a bot, the LLM prompt gets one line about that player, after
everything else and inside the prompt's size cap (it is trimmed first, note by note):

```
About Lacey, whom you know (talked 3 times): they helped you against a mongbat, Britain, 14 Dec;
you joined their party, Britain, 14 Dec; you bought a katana from their vendor for 120 gold
(twice), 14 Dec; you met in Britain, 14 Dec.
```

Up to `promptNotes` notes go in, the most important and newest first. Greetings use the
memory too ("Lacey! Thanks again for the help.", "You again, Lacey. Keep your distance.").

### Bot chatter

Every 5 seconds, for each online player, the add-on looks at the bots that player can see.
Two idle bots (standing around: not walking, working, fighting, dead, or run by an add-on such as a party) within 3 tiles
of each other may chat: at most once per `chatterMinutes` per area (the region, or a 32-tile
square outside regions), and only if both pass their Chattiness roll. They face each other
and say 2-4 lines about something they really know: an NPC shop price, a waypoint marked
dangerous, their own latest death, the time of day, their trades. The lines are canned.

With `chatterLlm` (and `llmEnabled`), when no other LLM request is in flight, one request
(at most `chatterMaxTokens`) writes the whole chat instead; each line goes through the same
filter as replies, and canned lines are used if it fails. A player never waits behind it:
a player's request cancels it, tells a KoboldCpp server to stop generating
(`POST /api/extra/abort`; other servers just see the connection close), and then waits up
to 3 seconds for the slot (a canned reply if it is still busy). A cancelled chat is skipped,
not replaced. A player speaking within 4 tiles of either bot, or naming one, ends the chat
at once, and normal chat takes over.

### Storage

`storage` is read at start-up:

- `json` (default): `Data/Shardfolk/social.json`, written with every world save and at
  shutdown by the same writer as `bots.json` (copied on the game loop, written off it, with
  `social.json.bak`). Needs nothing extra.
- `sqlite`: `Data/Shardfolk/social.db` (WAL, `synchronous=NORMAL`), for long memories:
  `sqliteNotesPerPlayer` notes per player, `sqlitePlayersPerBot` players per bot. Only the
  social memory uses it; `bots.json` is unchanged. The game loop never touches the database:
  new notes go on a queue that a background thread saves in one transaction every 5 seconds,
  at each world save (after it) and at shutdown (then the WAL is checkpointed). Reads come
  from a cache in memory (about the json size per player); when a player logs in, a background
  query loads what bots know about them, and bots never wait for it. A crash or kill loses at
  most the last 5 seconds of notes and never damages the file.
  Past `sqliteNotesPerPlayer`, the oldest, least important notes are folded into the player's
  summary line ("earlier: traded 14 times, partied twice since Mar 2026") and deleted; notes
  older than `sqliteMaxDays` are folded the same way (hourly). Above `sqliteMaxMB` (data plus
  `-wal`) it folds harder, forgets the least recently seen players and warns. It vacuums
  weekly; `[BotSocial vacuum` does it now.

ModernUO ships no SQLite, and the module adds no package. To use `sqlite`, add to the shard's
own `Projects/UOContent/UOContent.csproj`:

```xml
<PropertyGroup>
    <DefineConstants>$(DefineConstants);SHARDFOLK_SQLITE</DefineConstants>
</PropertyGroup>
<ItemGroup>
    <PackageReference Include="Microsoft.Data.Sqlite" Version="11.0.1" />
</ItemGroup>
```

and rebuild. The native library (`e_sqlite3`) comes with the package for Windows, Linux and
macOS. If `storage` is `sqlite` but the build has no SQLite, or the library does not load,
start-up logs one warning and uses `social.json`.

`[BotSocial migrate` (Administrator) copies `social.json` into an empty `social.db` in the
background, then renames `social.json` to `social.json.migrated`. It refuses unless storage is
`sqlite` and the database is empty. There is no way back from SQLite to json.

`[BotStats` adds two lines: the storage (and any fallback), the file size (`social.json`, or
`social.db` + `-wal`), pairs and notes stored, the writer queue and last write; and the chats
(canned, LLM, LLM fell back to canned, interrupted).

### Settings (`shardfolk.social.*`)

| Key | Default | Meaning |
|---|---|---|
| `enabled` | `true` | Off = the add-on does not register; the core keeps its own "Talked with" notes. |
| `notesPerPlayer` | `6` | Json storage: notes a bot keeps per player. Also the cache size per player with SQLite. |
| `playersPerBot` | `20` | Json storage: players a bot remembers. |
| `promptNotes` | `6` | Notes about the speaker put in the LLM prompt (0 = none). |
| `chatterMinutes` | `5` | At most one bot chat per area this often. 0 = no chatter. |
| `chatterLlm` | `true` | Let the LLM write a chat when it has nothing else to do. |
| `chatterMaxTokens` | `100` | The most tokens one LLM-written chat may use. |
| `storage` | `json` | `json` or `sqlite` (see "Storage"). Read at start-up. |
| `sqliteNotesPerPlayer` | `200` | SQLite: notes per bot and player before the oldest are folded into the summary. |
| `sqlitePlayersPerBot` | `500` | SQLite: players a bot remembers; the least recently seen go first. |
| `sqliteMaxDays` | `365` | SQLite: notes older than this are folded into the summary. |
| `sqliteMaxMB` | `200` | SQLite: above this, prune harder and warn. |

## GM commands

| Command | Access | What it does |
|---|---|---|
| `[Bots` | GameMaster | Opens the staff panel: every command below as a button, with the reply shown at the top. See "Staff panel ([Bots)" below. |
| `[BotList` | GameMaster | Shows the Shardfolk version and lists active bots: job, location, facet. |
| `[BotStats [fights \| reset]` | GameMaster | What the bots did in the last 60 minutes and since start-up: bots per facet, activity shares (sampled each minute), walks, rescues, fast travel, road routes, chat and LLM results, deaths, fights (fought back, won, fled and fled from the too strong, guards called, bandages), dungeon ratings, hunts and loot from kills, the waypoints marked dangerous, deaths per dungeon and by killer, dungeon exits (left by the gate first, gate-timed trips, walks out with no known gate), gold in and out, full-pack trips, outfits (dressed, re-rolled, pieces given and bought, upgrade gold), items worn by bots, crafters (per speciality: how many, made, exceptional, failed, refused, tools bought, gold in and out over the last hour), items in the world, full-pack trips, tiles where two or more bots stand (and how many a player is near), spots claimed and picked (with the hangout fallbacks and the hangouts full most often), think time (with the slowest bot of the last minute), the last `bots.json` writes, LLM requests made for add-ons, and any add-on's own lines (`Shardfolk.Social`: memory storage and bot chatter). `fights` shows only the fight, hunt, loot and danger lines. `reset` clears the counters. |
| `[BotWatch <name>` / `[BotWatch` / `[BotWatch off` | GameMaster | Records the last 20 decisions of one bot (plans, steps, walk legs and results, chat, fights); `[BotWatch` shows them. Both also show its memory notes (with a death note still waiting for the revive), the waypoints it avoids after dying there, its power against the dungeon it last chose, and its spot and anchor. One bot at a time; nothing is recorded for other bots. |
| `[BotLootTest <bot name> [creature type]` | GameMaster | Spawns a creature (an orc unless a type is given) carrying 100 gold next to the bot, sets it on the bot and starts `[BotWatch` on it, to watch the bot fight, win and loot (or flee). The name may be quoted: `[BotLootTest "Willow Ironhand" OgreLord`. Only with `devCommands`. |
| `[GoBot [name]` | GameMaster | Teleports you to the named bot (the nearest one if several share the name), or with no name to the nearest active bot. Only with `devCommands`. |
| `[BotChatTest` | GameMaster | Checks which chat lines name which bot (see "Chat") against fixed cases and prints pass/fail for each. Only with `devCommands`. |
| `[BotDeleteBody <name>` | Administrator | Deletes the named bot's body as `[remove` would, bypassing `[BotDelete`, to test that the bot and its profile are forgotten (an online bot at its next think, an offline one at the next rhythm tick, within 15 seconds; the console logs "body deleted outside [BotDelete"). Only with `devCommands`. |
| `[BotCreate ["First Last" \| random] [job] [speciality]` | GameMaster | Creates a bot at your feet. No job = the first job not in `disabledJobs`. A crafter takes a speciality (blacksmith, tailor, carpenter, tinker, bowyer); without one it is rolled by `crafterMix`. The name is a first and a last name in quotes (`[BotCreate "Hank Ironhand" crafter`), following "Bot names": a name in use by a bot or player character, with digits, with a job as last name, or one word is refused. No name, `random`, or a job first makes one up. An unknown job or speciality is refused, with the list. |
| `[BotPopulate <count> [here [radius]]` | GameMaster | Creates many bots over the spawn points (by facet target if `autoPopulateFacets` is set), or around you. |
| `[BotDelete <name>` | GameMaster | Deletes a bot and its body. A running bot whose body is deleted another way (`[remove`, `[Delete`) is removed the same way at its next think, and the log says so. |
| `[BotUnstick [range]` | GameMaster | Sends bots near you home. |
| `[BotOutfit <name \| all \| preview>`<br>`[BotOutfit <name> show \| shopnow` | GameMaster | Dresses a bot again for its job and its current skills and Str, free and at once: upgrade pieces it was saving for are given too, its wanted list is cleared, and lowered skills dress it down. It never re-rolls the level (plain clothes with `outfits` off); only outfit items are replaced. `all`: every bot, 25 a second, each when no player can see it. `preview`: what the one-time level re-roll will do, per job, or the levels bots have once it has run (see "Outfits and levels"), and what the one-time crafter speciality upgrade will do: the mix and each speciality's main-skill spread (see "Crafters"). `<name> show`: its level, gold and reserve, each wanted piece with the shop, price and distance, and why it is or is not shopping yet. `<name> shopnow`: drops what it is doing and goes to buy the next piece now, by the normal rules (real walk, the shop's price, its own gold above its reserve). |
| `[BotAddSpawn [radius]` | GameMaster | Adds your location as a spawn point. |
| `[BotAddTownSpawns [radius]` | GameMaster | Adds a spawn point at every town on your facet. |
| `[BotAddWaypoint <kind> [label] [this]` | GameMaster | Adds your location as a waypoint (Mine, Forge, Tree, Dungeon, Hangout, BuildSite): "Both" on Felucca or Trammel unless `this`, this facet only elsewhere. A Forge needs a forge within 1 tile of you, on your side of any wall. |
| `[BotListWaypoints` / `[BotRemoveWaypoint <n>` / `[BotClearWaypoints <kind>` | GameMaster | Manage waypoints. An unknown kind is refused, with the list of kinds. |
| `[BotCheckWaypoints [fix]` | GameMaster | Tests every waypoint and says why one fails: a bot must be able to stand (players, bots and NPCs standing there do not count) there (not on a roof) and walk away from it, a Mine needs mineable ground, a Tree a tree in chopping reach, a guarded town within 15 tiles and a road from that town and a Forge a forge within 1 tile on its side of any wall (see "Forges"). `fix` removes failing ones (or limits a "Both" one to the facet where it works). |
| `[BotLlm [on\|off]` | Administrator | Shows or toggles LLM chat until restart, and any back-off still running. `on` also ends a back-off, e.g. after starting the LLM server. |
| `[BotDeleteFacet [confirm]` | Administrator | Deletes every bot, active or idle, on your facet. Without `confirm` it only counts. |
| `[BotOrphans [delete]` | GameMaster (`delete`: Administrator) | Lists bot bodies with no profile (name, serial, location, facet, house owner). `delete` removes them, except house owners; refused if `bots.json` looks broken. |
| `[BotAutoWaypoints [trees]` | Administrator | Builds waypoints from the world: a hangout at each banker, a Forge waypoint within 1 tile of the forge nearest each smith (within 30 tiles), mines (the nearest mountainside to each banker and miner where a bot can stand on or next to mineable ground and walk there from the town, judged over the road graph when the facet has one; unusable spots are passed over without a report), trees (the nearest choppable trees to each banker, at least 2 within 3 tiles, with one in chopping reach of where a bot stands, reachable from the town, in or within 15 tiles of a guarded town and joined to it by road) and dungeon entrances. `trees` adds Tree waypoints only, and says how many per facet. Never adds one close to an existing waypoint of the same kind, nor one `[BotCheckWaypoints` would reject (it runs the same check, and lists the spots it skipped with the reason). |
| `[BotRoads build [facet]` | Administrator | Builds the road graph of a facet (all facets in `facets` without one), reporting progress; see "Road graph". |
| `[BotRoads info` / `[BotRoads route` / `[BotRoads tile` | GameMaster | What road graphs are loaded; the route from you to a target, shown with markers for 60 s; the land tile id and name under you. |
| `[BotRetireFacet <facet>` | Administrator | Deletes a facet's bots, waypoints and spawn points. Retiring Felucca or Trammel limits "Both" entries to the other one. A name that is not a facet is refused. |
| `[BotResetFacet <facet> [confirm]` | Administrator | Rebuilds a replaced facet's waypoints and spawn points; keeps its bots. |
| `[BotSocial <bot>` | GameMaster | `Shardfolk.Social`: every player the bot remembers, with talks, first met, summary and notes. |
| `[BotSocial forget <bot> [player]` | GameMaster | `Shardfolk.Social`: the bot forgets that player (name or serial), or everyone. |
| `[BotSocial vacuum` | GameMaster | `Shardfolk.Social`, SQLite storage: compacts `social.db` now, in the background. |
| `[BotSocial migrate` | Administrator | `Shardfolk.Social`: copies `social.json` into an empty `social.db` (see "Storage"). |

## Staff panel ([Bots)

`[Bots` (GameMaster) opens a panel for all the commands above, laid out like `[Admin`: pages
down the left, the replies to the last button at the top, the page below. Every button runs the
command named in brackets as if you had typed it, so the access check, the command log and the
reply are the command's own. The reply shows at the top in yellow (red for a refusal), and the
whole of it is in your journal; after a button the panel reopens on the same page. Each page has
a **?** button (top right) with a short version of the text below.

Buttons marked **Admin** here need Administrator access and are not shown to Game Masters; the
`[BotChatTest` button is shown only with `devCommands`. Every button that deletes, removes,
retires, resets, clears or fixes asks first, in a window that names how many things it affects;
the action runs only if you answer Yes, and the panel checks your access again when you do.

### Overview

Bots active and dormant (over `maxActive`), with the `maxBots` and `maxActive` settings; bots per
home facet against the `autoPopulateFacets` target; players online, and **Paused** (yes when
`pauseWhenEmpty` is on and no one is online, so staff online count too); LLM chat state and any
back-off; think time over the last minute; the last `bots.json` write at a world save and any
changes still waiting for the next save. A red line means `bots.json` is read-only. **Refresh**
redraws the page.

### Bots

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
  (fast travel), Chatting, Fighting, Waiting (also paused) or Dead.
- The arrows at the bottom page through the list; between them, "N of M bots, page x of y" counts
  the bots the filter shows against all running bots.

**One bot** (from Open or Target a bot): where it is and its home, what it is doing, what an
add-on reports, persona, chattiness and money limits, and its outfit (level, rolled level and
main skill, pieces still to buy). **Go**, **Watch** / **Watch off**, **Log to journal**
(`[BotWatch`), **Delete** (asks first), **Re-dress** (as `[BotOutfit name`, on that exact bot: free, for its current skills and Str, upgrade pieces included, no re-roll).
While it is watched, its last decisions show on the page. **Back to the list** returns to Inspect.

### Waypoints and spawns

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

### Roads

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

### Stats and debug

- The `[BotStats` report, in a scrolling box.
- **Reset stats**: `[BotStats reset` (asks first).
- **Chat name test**: `[BotChatTest` (only with `devCommands`).
- **Find orphans**: lists bot bodies with no profile, paged. It scans every facet, so it runs only
  when pressed.
- **Delete orphans** (Admin): `[BotOrphans delete` (asks first, with the count; house owners are kept).

### Admin (Administrators only)

- **LLM** + **Status**: the button runs `[BotLlm off` when LLM chat is on and `[BotLlm on` when it
  is off (until restart). The status shows any back-off; turning it on ends one.
- **LLM settings**: the LLM connection: enabled, `llmBaseUrl`, `llmModel`, `llmApiKey`,
  `llmMaxTokens`, `llmTimeoutSeconds`, `llmMaxConcurrent`. **Only an Owner can change them**
  (the base URL decides where every bot's chat goes); Administrators see them read-only, with the
  API key hidden. **Save** refuses anything but an absolute `http://` or `https://` URL with a
  host and no spaces, user name, password, query or fragment, a model with no spaces, an API key
  of printable ASCII with no spaces, max tokens 1-2000, timeout 1-300 seconds and max concurrent
  1-16. It then copies `modernuo.json` to `Backups/Shardfolk/modernuo-<date>-<time>.json` (the
  newest 5 are kept), writes each changed setting through ModernUO's
  `ServerConfiguration.SetSetting`, and uses the new settings at once: new requests get a new HTTP
  client, requests already running finish on the old one (it is disposed after the last), and a
  back-off ends. Each change is logged with who made it and the old and new values; the API key
  is never logged ("llmApiKey changed").
  **Saving here rewrites modernuo.json; hand edits made while the server runs are lost.**
  `SetSetting` rewrites the whole file from the settings the server loaded at start-up (it
  deletes the file, then writes it), once per changed setting. Edit the file by hand only while
  the server is stopped, or restore the backup if a save overwrote an edit.
  In the API key box, an empty box keeps the current key and `-` clears it.
  **Test** sends one tiny request on the values typed in the form, before saving: a throw-away
  client built from them, past any back-off; nothing is saved or applied. It shows OK with the
  reply time, or the error, at the top of the panel. An Administrator's Test uses the saved
  settings. After a save, the panel and your journal show the backup's full path, and the
  console logs it.
- **Delete every bot on my facet**: `[BotDeleteFacet confirm` (asks first, with the count of
  active and dormant bots; nothing is deleted if you change facet before answering).
- **Facet buttons + Retire**: `[BotRetireFacet <facet>` (asks first, with the bot, waypoint and
  spawn-point counts).
- **Reset: preview**: `[BotResetFacet <facet>`. **Reset**: `[BotResetFacet <facet> confirm` (asks
  first, with the number of bots that move).

## Branches

- `main`: stable. What production shards run.
- `dev`: tested work. A release fast-forwards `main` to it and tags it `vX.Y.Z`; see
  `CHANGELOG.md` for what each version contains. The running version is logged at start-up
  ("Shardfolk X.Y.Z loaded") and shown by `[BotList`.
- `feature/<name>`: one per new feature, branched from `dev` and merged back into `dev`
  once it has been tested on a dev shard.

## Known issues

- **Idle bots die like unpatched ones.** Bots over `shardfolk.maxActive` have no running
  brain, so `KeepsBodyOnDeath` is false for them: one that dies is deleted, and one saved as
  a ghost loads as a living, ghost-bodied mobile until it gets a brain again (then it is
  resurrected normally).
- **Saving LLM settings in the panel rewrites `modernuo.json`.** ModernUO's `SetSetting`
  writes the whole file from the settings loaded at start-up, so hand edits made to it while
  the server runs are lost. Edit the file only while the server is stopped, or restore the
  copy the panel leaves in `Backups/Shardfolk/` (see "Admin (Administrators only)").
- **Bots can crowd into a square at busy hangouts.** On a shard with 1000+ bots, many can
  gather in one tight square block at a busy hangout instead of spreading out. The cause is
  not known yet; a fix is planned.

## Security

Report vulnerabilities privately, never in a public issue: see [`SECURITY.md`](SECURITY.md).

## License

Copyright (C) 2026 Kolri

modernuo-shardfolk is free software, licensed under the GNU General Public License,
version 3 (GPL-3.0). The full text is in [`LICENSE`](LICENSE).

It is built for [ModernUO](https://github.com/modernuo/ModernUO), which is also licensed
under GPL-3.0: the module compiles into ModernUO's `UOContent.dll` and uses its APIs.
Code copied or adapted from ModernUO keeps its original copyright notice.

This program is free software: you can redistribute it and/or modify it under the terms
of the GNU General Public License as published by the Free Software Foundation, version 3
of the License.

This program is distributed in the hope that it will be useful, but WITHOUT ANY
WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A
PARTICULAR PURPOSE. See the GNU General Public License for more details.

## Appendix: Upgrading from versions before 2.0.0

Up to v1.7.0 this module was called PlayerBots (`Kol-ri/modernuo-playerbots`, which now
redirects here); v2.0.0 renamed it. **Nothing has to be done**: an existing shard keeps its bots,
profiles, waypoints, spawn points and settings.

- **World save**: the module adds no types to it, so the save loads unchanged.
- **Data**: on the first start, if `Distribution/Data/Shardfolk/` does not exist and
  `Distribution/Data/PlayerBots/` does, the whole folder is copied across and the log says
  so. `Data/PlayerBots/` is left untouched, as a backup, and is not read again. Profile
  snapshots are written to `Distribution/Backups/Shardfolk/` from now on; older ones stay in
  `Distribution/Backups/PlayerBots/`.
- **Settings**: every `shardfolk.*` key falls back to the matching `playerBots.*` key, so an
  old `modernuo.json` keeps working. While any old key is set, start-up logs one warning
  listing them. A `shardfolk.*` key wins over its old one, which is then reported as ignored.
- **Commands** are unchanged (`[BotList`, `[BotCreate`, ...).
- **Code**: the namespace is now `Server.Shardfolk` and the folders are `Shardfolk/` and
  `Shardfolk.Parties/`. Code of your own that uses the module needs `using Server.Shardfolk;`,
  and the two ModernUO patches change in the same way (the commands below).

To upgrade a shard that has the module as a submodule at
`Projects/UOContent/Custom/PlayerBots`, with the server stopped and after backing up
`Distribution/Saves` and `Distribution/Data/PlayerBots`:

```sh
git submodule set-url Projects/UOContent/Custom/PlayerBots https://github.com/Kol-ri/modernuo-shardfolk.git
git -C Projects/UOContent/Custom/PlayerBots fetch origin
git -C Projects/UOContent/Custom/PlayerBots checkout origin/main
git mv Projects/UOContent/Custom/PlayerBots Projects/UOContent/Custom/Shardfolk
git submodule sync
sed -i 's/Server\.PlayerBots/Server.Shardfolk/; s/PlayerBots\.BotManager/Shardfolk.BotManager/; s/installed PlayerBots add-on/installed Shardfolk add-on/' \
  Projects/UOContent/Mobiles/PlayerMobile.cs Projects/UOContent/Engines/Party/AddPartyTarget.cs "Projects/UOContent/Context Menus/AddToParty.cs"
dotnet build Projects/Application/Application.csproj -c Release
```

(Or revert the old patches with `git apply -R` before the update and apply the new ones
after it.) If you copied the module in instead, delete the old folder and copy the new one
to `Projects/UOContent/Custom/Shardfolk`: two copies would both compile and both run.
Other checkouts of your shard that pull this change keep the old folder (git says
`unable to rmdir`) after `git submodule update --init`: delete it there too.
Update your shard's `.gitignore` from `Data/PlayerBots` to `Data/Shardfolk` (see "Data files").

The log then shows `Shardfolk X.Y.Z loaded`, plus the warnings described above.

**Optional clean-up**, all of it with the server stopped (a running ModernUO can write
`modernuo.json` back over your edit, and reads it only at start-up anyway):

- Rename the `playerBots.*` keys in `modernuo.json` to `shardfolk.*`, same values (the
  start-up warning lists them).
- Keep `Distribution/Data/PlayerBots/` until 2.0.0 has run cleanly through several world
  saves (each one writes a snapshot to `Distribution/Backups/Shardfolk/`); then delete it.
  Delete `Distribution/Backups/PlayerBots/` when you no longer need its older snapshots.
