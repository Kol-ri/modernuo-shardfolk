# Shardfolk.Social (add-on)

Bots remember the players they meet, and idle bots chat with each other where a player can
see them. No ModernUO patch; works with or without `Shardfolk.Parties` (it hears about
parties through the core's `BotEvents`). With the add-on installed, the core no longer writes
"Talked with X." into a bot's memory: the social memory keeps that instead.

## Memory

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
player a deleted or retired bot knew. Offline bots (daily rhythm) keep their memory. If a bot
was deleted while this add-on was off, a new bot with its serial does not inherit its memory:
pairs first met before the bot was created are forgotten at start-up.

When a player speaks to a bot, the LLM prompt gets one line about that player, after
everything else and inside the prompt's size cap (it is trimmed first, note by note):

```
About Lacey, whom you know (talked 3 times): they helped you against a mongbat, Britain, 14 Dec;
you joined their party, Britain, 14 Dec; you bought a katana from their vendor for 120 gold
(twice), 14 Dec; you met in Britain, 14 Dec.
```

Up to `promptNotes` notes go in, the most important and newest first. Greetings use the
memory too ("Lacey! Thanks again for the help.", "You again, Lacey. Keep your distance.").

## Bot chatter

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

## Storage

`storage` is read at start-up:

- `json` (default): `Data/Shardfolk/social.json`, written with every world save and at
  shutdown (copied on the game loop, written off it, crash-safe like `bots.json`, with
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

## Settings (`shardfolk.social.*`)

| Key | Default | Meaning |
|---|---|---|
| `enabled` | `true` | Off = the add-on does not register; the core keeps its own "Talked with" notes. |
| `notesPerPlayer` | `6` | Json storage: notes a bot keeps per player. Also the cache size per player with SQLite. |
| `playersPerBot` | `20` | Json storage: players a bot remembers. |
| `promptNotes` | `6` | Notes about the speaker put in the LLM prompt (0 = none). |
| `chatterMinutes` | `5` | At most one bot chat per area this often. 0 = no chatter. |
| `chatterLlm` | `true` | Let the LLM write a chat when it has nothing else to do. |
| `chatterMaxTokens` | `100` | The most tokens one LLM-written chat may use. |
| `storage` | `json` | `json` or `sqlite` (see [Storage](#storage)). Read at start-up. |
| `sqliteNotesPerPlayer` | `200` | SQLite: notes per bot and player before the oldest are folded into the summary. |
| `sqlitePlayersPerBot` | `500` | SQLite: players a bot remembers; the least recently seen go first. |
| `sqliteMaxDays` | `365` | SQLite: notes older than this are folded into the summary. |
| `sqliteMaxMB` | `200` | SQLite: above this, prune harder and warn. |
