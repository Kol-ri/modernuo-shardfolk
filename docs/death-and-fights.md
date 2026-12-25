# Death and fights

## Death

With the [bot death patch](../patches/README.md#bot-death-patch), a bot that dies becomes a ghost like a player: its corpse holds
everything in its pack (gold, ore, crafted goods); the backpack itself, its outfit (blessed and
immovable, so it stays worn) and other blessed items stay with the bot. While a ghost it does no job, trades nothing, does not
chat (LLM or canned), refuses party invites and takes no party orders. After
`reviveDelaySeconds` it is resurrected at the healer nearest its home (or at home if there
is none), with `reviveGoldLossPercent` of its pack gold taken (usually none: the gold is on the
corpse), and given bandages to have `reviveBandages`. Its bank is untouched, so its job carries
on. Resurrected any other way (staff `[res`, a player's spell or bandage, a healer NPC), it gets the
same at its next think. (With `Shardfolk.PvP`, a killer bot's armour, shield and weapon are its own purchases: they
drop to its corpse, and it gets no bandages or gear when it is revived.) With the [bot resurrection patch](../patches/README.md#bot-resurrection-patch),
a bot ghost accepts a resurrection offered to it (the Resurrection spell, a bandage, a healer NPC it
passes, Noble Sacrifice) a second later, as a player clicking CONTINUE would, paying a healer's fee
from its bank; without the patch nobody can resurrect a bot and it waits for its own revive.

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
back on where the layer is free, the rest (gold, gems, loose items) into its pack, and what a full
pack refuses into its bank box; only what the bank refuses too stays. It leaves the
corpse to decay when the corpse is gone or empty, on another facet, or more than
`maxWorkDistance` away; when it lies in or by a
dungeon rated at or above `huntMaxDanger` for the bot, or at a waypoint marked dangerous (see
[Fights and danger](#fights-and-danger)); or when what killed it, a player, a player's pet or a creature rated at
or above `huntMaxDanger`, is still within 15 tiles of it. Its own avoidance of the waypoint it
died at does not keep it away: every death sets that. A corpse that decayed or was emptied
before it got there is given up, and so is a corpse it cannot get out to (shut in where it
stands; doors it may open count as open). The walk back is an ordinary walk (legs, road graph,
doors, stuck checks). Until it gets there the trip comes first: the daily rhythm does not log it
out, and a trip dropped on the way (the walk gave up, a fight or a rescue took over) is planned
again, at most 3 times in all, before it gives up and goes back to its job. `[BotStats` counts the trips and how they ended; `[BotWatch` shows why a bot left
its corpse or gave up on the way.

A bot remembers who killed it and where ("Was killed by an orc at Covetous"): a creature by its
name, "a player" for a player or a player's pet (never a name), "something" when there is no
killer (poison, a trap, a field). See [Fights and danger](#fights-and-danger) for what it learns from that.

Murder counts are unchanged by a bot's death: ModernUO only counts a murder when the victim
reports it, and a bot has no client to answer the report. A player who kills a bot gets the
same fame as for killing a player with that fame (`fame / 100`, plus 30% on Felucca); bots
only have fame they earned as companions.

## Fights and danger

Bots are attacked like players: most monsters attack anything that is not a creature, so a
bot walking past spawn or working at a Dungeon waypoint near a player gets attacked. (Creatures
only act near players: a bot nobody is near is never attacked, and none of this runs for it.)

- **Self-defence** (`selfDefence`). An attacked fighter (adventurer, mage, or anyone holding a
  real weapon; a pickaxe or hatchet does not count) fights back at whoever is attacking it,
  including a player who hit first: with its weapon, and a mage with real spells (mana,
  reagents, fizzles). Each attack spell is one of the three strongest its Magery and mana
  allow (Energy Bolt, Lightning, Fireball, Harm, Magic Arrow), picked at random with 60/30/10
  odds favouring the strongest. Bots never start a fight with a player, unless
  [Shardfolk.PvP](../Shardfolk.PvP/README.md) is on for the facet.
- **How dangerous a creature is.** Its threat divided by the bot's power. Threat is a tenth of its
  hits, plus twice its average melee damage, plus fame / 250, plus Magery / 5 if it casts (less when
  it has under 100 mana), plus a quarter of one full-health fire breath. It counts maximum hits and
  mana, so it stays the same during a fight. For an average adventurer an orc is about 0.6, an ogre 1.0,
  a lich 2.5 and a dragon 4.0. `fleeDanger`, `huntMaxDanger`, dungeon ratings and party companions all
  go by it; the exact formula is in
  [Shardfolk.Parties](../Shardfolk.Parties/README.md#danger-judgement).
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
  range, to a dungeon that is not rated; with none of those, to the least dangerous rated one. One it
  recently [could not get into](walking.md#walking) is left out. With
  `Shardfolk.Mind`, a bot may now and then make one trip to a harder one (see
  [Goals](../Shardfolk.Mind/README.md#goals)). `[BotStats fights` lists every rating and way in;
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
  and carries on. It never loots a corpse a real player has looting rights to, nor that of a
  creature that is not wild: a pet (bonded or not), one that was tamed once and released, or a
  summoned one.
- **Learning from deaths.** A bot avoids the waypoint it died at (the nearest within
  `dangerRadius`) for `dangerHours`, if another one will do; `dangerDeaths` bot deaths at one
  waypoint within `dangerWindowMinutes` mark it dangerous for every bot for that long (not
  saved: a restart forgets it). With nothing else left, a dangerous waypoint is still used.
  A death inside a dungeon with a way in counts against that dungeon's waypoint at its entrance.
  Deaths count however the bot died, also with no killer (`[kill`, poison, a field): the
  killer is then "something". `[BotStats` (or just its fight lines, `[BotStats fights`) lists
  fights, flees, guard calls, hunts and loot, the waypoints marked dangerous, deaths per
  dungeon (how many inside it, and whether it is marked) and deaths by killer; `[BotWatch <name>` shows a bot's memory notes and the waypoints it avoids.

With `Shardfolk.PvP`, a bot killed by a killer or hunter bot avoids the place itself, but the death does
not count towards marking it dangerous for every bot.

Party companions are driven by the Shardfolk.Parties add-on and none of this applies to them.
