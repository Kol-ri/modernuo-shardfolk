# Shardfolk.Social (add-on)

Bots remember the players they meet, and idle bots chat with each other where a player can
see them. It needs no ModernUO patch of its own, but notices heals and resurrections only with the
bot death and resurrection patches (see [patches](../patches/README.md)). It works with or without
the other add-ons (it hears about parties and trades through the core's `BotEvents`). With the add-on installed, the core no longer writes
"Talked with X." into a bot's memory: the social memory keeps that instead.

## Memory

Per bot and per player character (by serial; the name is kept for prompts), a bot keeps
facts, never guesses:

| Note | When |
|---|---|
| met | the bot first greets or answers the player ("you met in Britain") |
| traded | the bot buys from the player's vendor ("you bought a katana from their vendor for 120 gold"), or trades with the player ("you sold them 40 iron ingots for 199 gold") |
| gave gold | the player lets the bot keep gold over the price in a trade (a tip) |
| partied | the bot joins the player's party (any add-on that runs parties raises it) |
| fought beside | the player also hurt a creature the bot hunted, or fought for its party, and the fight ended |
| helped by | the player also hurt a creature that attacked the bot (the bot fought back or fled) |
| healed | the player gives the bot back health it was missing (once a minute; not after hurting it in the last 10 minutes) |
| resurrected | the player brings the bot back to life (not after hurting it in the last 10 minutes) |
| insulted | the player insults the bot in chat, by name or while talking with it (once a minute) |
| attacked by | the player, or their pet, struck the bot first; once per fight |
| killed | the player, or their pet, killed the bot, having struck first |

Attacks count only for whoever struck first: a companion ordered onto a player starts that fight
itself, so what the player does back is not held against them. Two quiet minutes end a fight. (With
[`standing`](#standing) off, trades and gifts in the trade window, heals, resurrections and insults
leave no note, and any fight with a player, whoever began it, is "attacked by".)

Each note is at most 80 characters with its place (region) and date; the same fact again only
counts up ("(3 times)"). A pair also keeps its first-met date and how many times the bot
answered the player. Json storage keeps `notesPerPlayer` notes per player (the least
important, then the oldest, go first; importance: met 1, traded and gave gold 2, partied, fought
beside, healed and insulted 3, helped, resurrected, attacked by and killed 4; with `standing` on,
attacks and kills outrank everything else) and `playersPerBot` players per bot (the least recently seen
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

## Standing

What a bot remembers adds up to what it thinks of the player: from -100 to 100, 0 for a stranger.
At 40 and up the player is a **friend**, at -20 and down the bot holds a **grudge**.

| Deed | Points | At most, in all |
|---|---|---|
| talked | +1 | 5 |
| traded | +4 | 12 |
| partied | +10 | 12 |
| gave gold | +2 per 100 gold (`giftStandingPerDay` a day) | 20 |
| fought beside | +8 | 24 |
| healed or resurrected | +12 | 24 |
| helped | +15 | 45 |
| insulted | -8 | -40 |
| attacked | -30 | no limit |
| killed | -50 (the attack counts too: -80 in all) | no limit |

Each deed loses half its weight every `standingHalfLifeDays`, from its own day, so both friendships
and grudges wear off. A player's standing with one bot rises by at most `standingGainPerDay` a day
(UTC); losses have no daily limit. Several kills add up below -100, so such a grudge takes longer to
wear off.

What it changes:

- **Greetings.** Warm for a friend, cold for a grudge, and none at all below -50. A bot walks off from
  a player who killed it in the last 24 hours, at most once in 30 minutes, and never out of a fight, a
  trade, a party or something it is doing for someone. A bot that has got over an old attack no longer
  brings it up.
- **Chat.** The LLM prompt says "whom you count a friend" or "against whom you hold a grudge" in place
  of "whom you know". A reply that offers a discount or a gift is dropped for a canned line: prices are
  the market's and bots give nothing away.
- **Trade** (`Shardfolk.Market`). Every friend pays about 4.5% less (`friendSpreadPercent`); at `grudgeRefuseBelow` and
  below the bot does not trade. See [its README](../Shardfolk.Market/README.md#friends-and-grudges).
- **Requests** (`Shardfolk.Mind`). A friend is not refused out of grumpiness; a grudge hears "Get lost."
- **Parties** (`Shardfolk.Parties`). Below -20 the bot does not join.

Insults are a short list of whole words, and count only when aimed at the bot: "you idiot" or "Bob,
idiot", not "that idiot attacked me". `insultWords` adds to the list.

The standing is kept as a small record beside the notes, one fading number per kind of deed, so it
does not change when notes are merged, folded or dropped. For players known from before the record
existed it is worked out once from their notes: roughly, since a repeated note keeps only its newest
date.

`[BotSocial standing <bot> <player>` shows a standing and what it is made of; with `reset` the bot is
neutral again and keeps its memories. `[BotWatch` shows staff their own standing with the bot. With
`standing` off every player is neutral and all of the above is gone; deeds done meanwhile are not
added afterwards for players who already have a record.

**Going back to a version without standing (v2.14.0 or older).** Nothing fails and no note is lost, but
that version does not know the new kinds of note: it shows their text, ranks them as important as an
attack, greets a player whose most important note is one of them in general words, and folds them
(SQLite) as "attacked you". With json storage the standings go with its first save and are worked out
again from the notes when you upgrade (a staff reset is lost); in `social.db` they stay, without the
deeds of the time between.

## Bot chatter

Every 5 seconds, for each online player, the add-on looks at the bots that player can see.
Two idle bots (standing around: not walking, working, fighting, dead, or run by an add-on such as a party) within 3 tiles
of each other may chat: at most once per `chatterMinutes` per area (the region, or a 32-tile
square outside regions), and only if both pass their Chattiness roll. They face each other
and say 2-4 lines about something they really know: an NPC shop price, a waypoint marked
dangerous, their own latest death, the time of day, their trades, or a piece of news (a bot that
died, a place that became dangerous, a new shop, a strong creature slain). The lines are canned.
The first tells only news it knows, something the other has not heard if it can, and the other knows it once it
is said (see [Rumours](../docs/chat-and-llm.md#rumours)); such news may name a player, unless
`shardfolk.rumourPlayerNames` is off.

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
| `standing` | `true` | Bots like or dislike players by what they did (see [Standing](#standing)). Off = every player is neutral. |
| `standingHalfLifeDays` | `14` | A deed counts half as much after this many days. |
| `standingGainPerDay` | `25` | The most a player's standing with one bot rises in a day. |
| `giftStandingPerDay` | `10` | The most of that a day's gifts of gold bring. |
| `friendSpreadPercent` | `25` | How much of the plain gap between bid and ask (twice `shardfolk.market.spreadPercent` of the middle price) any friend gets off: about 4.5% off the ask with both defaults. 0 = no discount. |
| `grudgeRefuseBelow` | `-50` | At or below this standing a bot does not trade with the player (-100 to 0; 0 = refuses anyone below neutral). |
| `insultWords` | *(empty)* | More words or phrases taken as insults, separated by commas. |
