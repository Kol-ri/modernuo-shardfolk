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
`bots.json.broken-<date-time>` (see [Keeping bots.json safe](#keeping-botsjson-safe)),
`bots.json.mismatch-<date-time>` (see [the check at start-up](#the-check-at-start-up)), and the profile snapshots and
`mismatch-<date-time>` folders in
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
/Distribution/Data/Shardfolk/manifest.json
/Distribution/Saves
/Distribution/Archives
/Distribution/Backups
```

(`manifest.json` lands there only when you copy a world save's whole `Shardfolk` folder back; nothing reads it there.)

`bots.json` is written with every world save (see [Keeping bots.json safe](#keeping-botsjson-safe)), so a stop
without a save brings back bodies and profiles together. They still drift apart if one is
restored without the other (a world save from one time with a `bots.json` from another), or
if the server dies in the moment between writing the world save and writing `bots.json`.
[Start-up tells you](#the-check-at-start-up), and every world save holds [the files that match it](#in-the-world-save).
Before 2.9.0, `bots.json` was also written at shutdown: bots deleted after the last world
save (`[BotDelete`, `[BotDeleteFacet`) and then a stop without a save left their bodies as
orphans.
Start-up logs every orphan it finds, and
deletes them if `shardfolk.removeOrphans` is on; `[BotOrphans` lists them and
`[BotOrphans delete` removes them by hand, those logged out on the internal map too. An orphan is a `PlayerMobile` with no account and
no `Player` flag that is not in `bots.json`, so a real player's character can never be one.
Nothing is deleted if `bots.json` was not loaded, has no profiles, does not match the world save
([the check at start-up](#the-check-at-start-up); until the next world save), or there are at least as
many orphans as bots (that means a broken or replaced `bots.json`). An Administrator who knows
`bots.json` is right passes all but the first check with `[BotOrphans delete force` (or the staff
panel's confirm, which shows the count and facets first), and the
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

To recover, use the files in the world save you run: stop the server, copy those in
`Distribution/Saves/Shardfolk/` over those in `Distribution/Data/Shardfolk/`, and start it. In
read-only mode the world saves that follow hold no such folder: take the one in the newest folder of
`Distribution/Backups/Automatic/` that has it. For a save from before 2.22.0, see
[Older saves](#older-saves).

Edit `bots.json` only while the server is stopped, and keep a copy: one JSON mistake makes the file
unreadable. The next start then reports that it does not match the world save, which is expected.

## In the world save

Each world save also holds the bots' files as they were at that moment, in its own `Shardfolk` folder
(`Distribution/Saves/Shardfolk/`): `bots.json`, and `market.json`, `social.json` and `rumours.json` if
they are in use, the same bytes as in `Data/Shardfolk/`. ModernUO's backups and its hourly, daily and
monthly archives carry the folder with the world, so each of them has its own matching `bots.json`.
ModernUO itself ignores the folder: the save loads with or without it, and with or without the module.

`manifest.json`, written last, says what is there: the module version, when the world was saved
(UTC), the number of profiles, and a SHA-256 of each file.

- It costs about 1.2 MB per save at 1,000 bots (6 % of a 20 MB save) and grows with the number of
  bots. The archives are compressed; the folders in `Backups/Automatic` are not.
- If one of the files cannot be written, the log says so and the world save goes on without it.
- `shardfolk.copyIntoWorldSave` off: nothing is written into the save, and start-up compares nothing.
- **`social.db` is not in it.** The SQLite storage has a writer of its own. Back it up by hand: stop the
  server, then copy `social.db`, and `social.db-wal` and `social.db-shm` if they are there, together
  with `Saves`. A `social.db` that is newer than the world does no harm: bots only remember a
  little more than has happened.
- The waypoints, spawn points and road graphs are not in it either: they change only by command.

### The check at start-up

Start-up compares `bots.json` with the manifest in `Saves/Shardfolk/`. When they match, the log has one
line saying so. A save without a manifest (from before 2.22.0) is not compared. When they differ, a
warning gives both times and profile counts, and both sides are set aside at once, before the next world
save replaces them:

| Kept | Where |
|---|---|
| the files that belong to the world | `Distribution/Backups/Shardfolk/mismatch-<date-time>/` |
| the `bots.json` that was loaded | `Distribution/Data/Shardfolk/bots.json.mismatch-<date-time>` |

Nothing is swapped for you, since there are two reasons for a difference:

- **You restored one without the other.** Stop the server, copy the files from the `mismatch-` folder the
  warning names over those in `Data/Shardfolk/`, and start again. Do it before the next autosave if you
  can. Later works too, but the world has moved on: a bot made since then is left as an orphan, and one
  deleted since then loses its profile. The start after that says once more that the two differ and that
  there is nothing more to do.
- **You edited `bots.json` by hand.** Leave it: the next world save makes the two match again.

Until the next world save, `[BotStats` and the `[Bots` panel's Overview show it in red,
`shardfolk.removeOrphans` deletes nothing and `[BotOrphans delete` warns and asks for `force`. The kept
files are never deleted by themselves: remove them when you no longer need them.

Only `bots.json` counts. `market.json` and `social.json` are also written when the server stops, so they
may be newer than the save's copies.

## Restoring a backup

Restore the world and the bots' files together. The times in the names of ModernUO's backups and archives
are UTC, and a backup is made when the *next* save is written: the folder `2026-05-01-12-05-00` holds
the world as it was saved before that, about 12:00. `SavedAt` in its `Shardfolk/manifest.json` is the
exact time.

**From an automatic backup** (`Distribution/Backups/Automatic/<date-time>/`):

1. Stop the server.
2. Move `Distribution/Saves` and `Distribution/Data/Shardfolk` somewhere safe, and copy the latter back:
   your waypoints, spawn points and road graphs are only there.
3. Copy the backup folder to `Distribution/Saves`.
4. Copy the files in `Distribution/Saves/Shardfolk/` over those in `Distribution/Data/Shardfolk/`.
5. Start the server. The log should say `bots.json matches the world save of ...`.

**From an hourly, daily or monthly archive** (`Distribution/Archives/<period>/<date>.tar.zst`):

1. Stop the server.
2. Unpack the archive into an empty folder, with a tool that reads `.tar.zst` (on Linux
   `tar --zstd -xf <file>`; 7-Zip or a similar tool elsewhere). It holds one folder per backup.
3. Go on with step 2 above, using the folder you want.

ModernUO can also do it: started with an empty `Distribution/Saves`, it lists the backups and archives on the
console and restores the one you pick. It then starts at once with your present `bots.json`, so the
start-up check warns: follow its steps.

### Older saves

A save from before 2.22.0, or made with `shardfolk.copyIntoWorldSave` off, has no `Shardfolk` folder. Its
`bots.json` is one of the snapshots in `Distribution/Backups/Shardfolk/`, if it is still there: the
newest 20 (`shardfolk.profileBackups`), which is under two hours at one save every 5 minutes. Mind
the names when you pair them:

- a backup folder is named after the moment the next save was written, a snapshot after its own save. So
  take the newest snapshot from *before* the backup's time;
- the backup's time is UTC, the snapshot's is the server's local time.

Copy that snapshot to `Distribution/Data/Shardfolk/bots.json` while the server is stopped. With none left,
start with the `bots.json` you have: the profiles of bots that are not in that world are dropped, and
`[BotOrphans` lists the bots that have no profile.
