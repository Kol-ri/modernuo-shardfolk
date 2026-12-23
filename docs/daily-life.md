# Daily life

## Daily rhythm

With `dailyRhythm` on, the share of each home facet's bots that is online follows a smooth curve
over the day: `rhythmLowPercent` at `rhythmLowHour`, rising to `rhythmPeakPercent` at
`rhythmPeakHour` and falling back, on the `rhythmTimeZone` clock. Only bots with a brain follow it
(dormant bots over `maxActive` stay as they are until they wake). Each bot has a play style saved in `bots.json`
(`PlayStyle`: early 30%, evening 50%, night 20%, fixed by its serial), so the same bots are on at
the same times. Every 15 seconds the least keen online bots are asked to log out, or the keenest
offline bots to log in, at most 1 per 400 bots of a facet at a time, so changes and the catch-up
after a `pauseWhenEmpty` pause are spread out.

`[BotRhythm on|off` (Administrator; also the **Daily rhythm** button on the `[Bots` panel's Admin
page) switches the rhythm until restart. Switched on, the curve takes over at once, with the same
per-tick cap, so bots log out a few at a time. Switched off (or with `dailyRhythm` off), every
logged-out bot comes back over about 3 minutes, and a bot asked to log out stays; each switch
starts that count afresh.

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
`[BotOrphans` also lists bot bodies with no profile that wait on the internal map, and
`[BotOrphans delete` removes those too.

## Idle life

While a player can see it, a bot that is standing around (or waiting for a rescue or for a watched goal to clear) does one small thing every 6-20 s: turns, looks at a player within 6 tiles, shuffles one tile (never more than `idleWanderTiles` from where it started, and never while a rescue waits), bows or salutes, or rarely emotes (`idleEmotePercent`). A bot that is standing or working may greet a player who comes within `greetRange`: one bot per player per `greetCooldownSeconds`, the same bot at most once per `greetRepeatMinutes`, and only if its Chattiness roll passes. A reply to the greeting goes to the bot that greeted. A bot answering or greeting turns to the player; a working bot turns back to its work afterwards. Bots no player is near do none of this. Party companions are not affected.

With `Shardfolk.Mind`, idle bots also remark on what a player near them wears, slays or does, and now and then ask a player something (see [Noticing players](../Shardfolk.Mind/README.md#noticing-players)); with `Shardfolk.Social`, two idle bots may chat with each other (see [Bot chatter](../Shardfolk.Social/README.md#bot-chatter)).

## Personal spots

With `spotSpread` on, bots stand on their own tiles, as players do, instead of piling onto the
first tile in range. A walk to a bank, shop, forge, mine, tree, dungeon, hangout or home names
what the bot is going to use (its anchor: the waypoint, or the NPC where it stands when the walk
starts). The bot picks a tile in rings around it, nearest ring first:

| Going to | Rings (tiles from the anchor) | Tiles that count |
|---|---|---|
| Banker, vendor, healer, mage shop, player vendor, a crafter's trade NPC | 1-4 | in sight of the NPC |
| Hangout | 1-6 (`spotHangoutRingTiles`) | in sight of the waypoint, not on a doorstep or the walk from a door to a banker, about a third skipped; small groups (see below) |
| Dungeon entrance, a dungeon gate's landing tile | 1-6 (`spotDungeonRingTiles`) | in sight of the waypoint or landing tile |
| Mine | 0-3 | in sight; tiles next to mineable rock first |
| Tree | 0-2 | in sight; tiles with a tree in chopping reach first |
| Home (a house sign or the bot's home spot) | 1-3 | in sight |
| A stroll spot near home (no hangout) | 0-1 | in sight |
| Forge (smelting) / forge and anvil (smithing) | 0-3 | only tiles from which the forge (and an anvil) is in reach, by the same rule the smelt and smith steps check |

Every ring also leaves out tiles a mobile could not stand on (ignoring mobiles), tiles off the
anchor's level, door tiles (shut or swung open), teleporters and moongates. Inside a ring the
order depends on the bot and the anchor, so a bot tends to get the same tile each time. A tile
another mobile stands on, or that another bot has claimed, is skipped.

A hangout is a crowd, not a queue, so it has its own rules. It takes about one bot per 7 tiles of
its ring (at least 2); bots that come later go elsewhere (below). The bots there stand in groups of
2 or 3: a bot either starts a group, with two empty tiles between it and any other group, or joins
a group next to one of its members and faces that member, and in idle moments the group's members
turn to each other instead of shuffling about. About a third of a hangout's tiles, fixed per
hangout, is never used, so the groups never line up in a grid. No bot stands next to a player (an
NPC next to a tile does not count). The ring also leaves out the four tiles beside each door and
the shortest walk from each door to a banker within reach, so the way in to the banker stays open.

The picked tile is claimed
until the bot walks somewhere else, its plan ends or is dropped (death, rescue, an add-on taking
over), it stops, or `spotClaimSeconds` pass. A bot that arrives to find another mobile on its tile
moves to a free one at most 2 steps away; it then faces what it came for (the NPC, the forge, the
rock or tree). Idle shuffling (see [Idle life](#idle-life)) steps only onto free, unclaimed tiles of the
bot's ring (never at a hangout). A bot that fast-travels is put on its own spot. A bot that finds its
hangout full goes to the next Hangout waypoint in range with room (the ones the planner chooses
from, nearest first), else to a stroll spot near home, else home. A bot whose dungeon ring is full (some
landing tiles stand in corridors with a handful of tiles in sight) walks onto any free tile within
`spotDungeonRingTiles` of it. With every tile of a ring taken (and for a hangout, nowhere else
free), the bot walks as it did before spots (to within the step's range, crowd penalty and "goal crowded"
included). Dungeon gates, build sites and running for safety never use spots; a bot that goes
through a dungeon gate lands on the gate's one destination tile, then steps off it to a spot of its
own (Dungeon rings around the landing tile).

The rings are worked out once per anchor and kept for 30 minutes; `[BotCheckWaypoints fix` and a
road build clear them. A walk that cannot reach its spot leaves that tile out until then.
`[BotStats` shows the tiles where two or more bots stand (sampled each minute, and how many of
them a player is near), the 5 busiest 8x8-tile areas on each facet (bots, nearest waypoint,
what they are doing and which spots they hold), the claims held, spots picked and, per kind, picks that found no free tile, the hangout
fallbacks taken and the 5 Hangout waypoints whose ring was full most often (where another
Hangout waypoint would help); `[BotWatch` shows the bot's spot and anchor.
