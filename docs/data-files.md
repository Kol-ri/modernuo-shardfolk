# Data files

Written to `Distribution/Data/Shardfolk/` (next to `ModernUO.dll`):

| File | Holds | Written by |
|---|---|---|
| `bots.json` | Bot profiles: persona, job, memory, home, and a short text per add-on (`AddonData`: `Shardfolk.Mind` keeps the bot's goal there, `Shardfolk.PvP` its role and murder counts). The bodies themselves are in the world save. | the server, with every world save and only then, in step with the bodies (safely, with `bots.json.bak`; see [Keeping bots.json safe](#keeping-botsjson-safe)) |
| `spawnpoints.json` | Where new bots may appear | `[BotAddSpawn`, `[BotAddTownSpawns`, `[BotResetFacet`, `[BotRetireFacet` |
| `waypoints.json` | Places bots go to work | `[BotAddWaypoint`, `[BotAutoWaypoints`, `[BotCheckWaypoints fix`, ... |
| `roads-<facet>.bin` | A facet's road graph (see [Road graph](walking.md#road-graph)) | `[BotRoads build` |
| `social.json` | What bots remember about players (`Shardfolk.Social`, json storage) | the server, with every world save and at shutdown, crash-safe like `bots.json` (with `social.json.bak`) |
| `social.db` (+ `-wal`, `-shm`) | The same, SQLite storage (`Shardfolk.Social`, optional) | the server's background writer, every few seconds |
| `market.json` | Trade history of the last 7 days, the goods merchants bought, and each bot's shop (`Shardfolk.Market`) | the server, with every world save and at shutdown, crash-safe like `bots.json` (with `market.json.bak`) |
| `rumours.json` | The news of the last hours and which bot knows it, with players' names (see [Rumours](chat-and-llm.md#rumours)). Ages, not times: while the server is off nothing gets older. A missing or broken file means the bots start with no news (a broken one is kept as `rumours.json.broken-<date-time>`). Not read or written with `rumours` off. | the server, with every world save and only then, crash-safe like `bots.json` (with `rumours.json.bak`) |
| `renames-<yyyy-MM-dd>.txt` | Bots renamed that day: serial, old name, new name, reason (see [Bot names](jobs.md#bot-names)) | the server at start-up, only when it renames bots (`fixBotNames`) |

The waypoints marked dangerous and the LLM chat history are kept in memory only: a restart forgets
them. So is the news bots tell when `rumours` is off.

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
`bots.json.broken-<date-time>` (see [Keeping bots.json safe](#keeping-botsjson-safe)) and the profile snapshots in
`Distribution/Backups/Shardfolk/`. They hold the same shard-specific profiles. The same
folder also holds the `modernuo-<date>-<time>.json` copies made before the staff
panel saves LLM settings, an add-on is switched on or off, or `[BotUninstall confirm` runs; they contain `llmApiKey` in plain text. `rumours.json` and its copies (`.bak`, `.tmp`,
`.broken-<date-time>`) hold players' names and what they did: never commit those either. A shard should gitignore all of
them, and the other files in the table above, for example:

```gitignore
/Distribution/Data/Shardfolk/bots.json
/Distribution/Data/Shardfolk/bots.json.*
/Distribution/Data/Shardfolk/spawnpoints.json*
/Distribution/Data/Shardfolk/waypoints.json*
/Distribution/Data/Shardfolk/roads-*.bin*
/Distribution/Data/Shardfolk/social.json*
/Distribution/Data/Shardfolk/social.db*
/Distribution/Data/Shardfolk/market.json*
/Distribution/Data/Shardfolk/rumours.json*
/Distribution/Data/Shardfolk/renames-*.txt
/Distribution/Backups
```

`bots.json` is written with every world save (see [Keeping bots.json safe](#keeping-botsjson-safe)), so a stop
without a save brings back bodies and profiles together. They still drift apart if one is
restored without the other (a world save from one time with a `bots.json` from another), or
if the server dies in the moment between writing the world save and writing `bots.json`.
Before 2.9.0, `bots.json` was also written at shutdown: bots deleted after the last world
save (`[BotDelete`, `[BotDeleteFacet`) and then a stop without a save left their bodies as
orphans.
Start-up logs every orphan it finds, and
deletes them if `shardfolk.removeOrphans` is on; `[BotOrphans` lists them and
`[BotOrphans delete` removes them by hand, those logged out on the internal map too. An orphan is a `PlayerMobile` with no account and
no `Player` flag that is not in `bots.json`, so a real player's character can never be one.
Nothing is deleted if `bots.json` was not loaded, has no profiles, or there are at least as
many orphans as bots (that means a broken or replaced `bots.json`). An Administrator who knows
`bots.json` is right passes the last two checks with `[BotOrphans delete force` (or the staff
panel's confirm, which shows the count and facets first); it never passes the first, and the
log records who did it. An orphan that owns a house is always kept (deleting it would leave the house without an owner). A deletion,
like any change, only lasts once the world has been saved.

## Keeping bots.json safe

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
  save, like the bodies, so after a crash or a stop without a save (ModernUO saves no world
  at shutdown) profiles and bodies still match. `[BotStats` shows the last writes and their times.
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
