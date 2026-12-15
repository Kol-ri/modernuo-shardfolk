# Shardfolk.Parties (add-on)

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
death patch, see [Death](../docs/death-and-fights.md#death)) follows its master as a ghost, takes no orders, says nothing,
and is revived where it stands after `reviveSeconds`.

On joining, the bot banks its gold and loose items, and everything it is given (weapon,
shield, armor, spellbook, supplies) is blessed and immovable, so a dead companion leaves
nothing worth looting.

## Orders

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

## Danger judgement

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

## Growth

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
A gain that lifts the bot to a new level makes it note the better gear to buy (see [Outfits and levels](../docs/outfits.md), Upgrades).

## Settings (`shardfolk.parties.*`)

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
| `outfit` / `armor` | `true` / `true` | Give a combat kit on joining / with armour in it, from the core's outfit builder (see [Outfits and levels](../docs/outfits.md)): weapon and shield by best weapon skill and level, spellbook, armour for its level (leather only for pure mages). With `shardfolk.outfits` on, adventurers and mages that have had their outfit pass already wear theirs and get no kit; other bots get the kit on layers their job clothes leave free. With `shardfolk.outfits` off, the kit replaces earlier kit pieces. |
| `freeSupplies` | `true` | Keep bandages, reagents and arrows topped up (blessed). |
| `supplySeconds` | `30` | How often supplies are checked. |
| `bandages` / `reagents` / `arrows` | `30` / `20` / `100` | Amounts kept. |
| `growthRate` | `1.0` | Scales what a companion learns from kills (see [Growth](#growth)). 0 = off. |
| `danger` | `true` | Off = no danger rating: no warnings, and hopeless foes are fought like any other. |
| `dangerWarn` | `1.0` | Rating at which a companion warns its master (see [Danger judgement](#danger-judgement)). |
| `dangerRefuse` | `3.0` | Rating at which a foe is hopeless: not auto-picked, and an order must be given twice. |
