# Shardfolk.Parties (add-on)

A player adds a bot to their party with the normal party "Add" (context menu or the party
target cursor). After 1–3 seconds the bot answers on its own:

- It **joins** if a weapon skill or Magery is at least `minCombatSkill`, the inviter is a
  real player within `inviteRange`, the player has fewer than `maxPerPlayer` bot
  companions, and the player is not a murderer. With `Shardfolk.Social`, a bot whose
  [standing](../Shardfolk.Social/README.md#standing) for the player is below -20 refuses ("With you?
  After what you did? No."). A player attacked by a companion loses no standing with it by hitting back.
- Otherwise it **declines** with a line of speech (most crafters, miners and merchants
  are not fighters).

**Whom to invite.** Mouse over a bot or open its paperdoll: its [title](../docs/jobs.md#skill-titles)
says what it does and how well. Fighters are a Swordsman or Swordswoman, an Armsman or Armswoman
(maces), a Fencer or an Archer; casters are a Mage. With `minCombatSkill` at 40, any of them that is a
Novice or higher has the skill to join; a Neophyte (30–39) has not. The order is Neophyte, Novice,
Apprentice, Journeyman, Expert, Adept, Master, Grandmaster.

A companion stops its job and follows its master on its own faster timer: it fights what
attacks the party (and, in the Aggressive stance, hostile monsters near the master), casts
real spells with real reagents, bandages and cures the party, catches up after a
recall, and shops for better gear while its master waits in town. It leaves when told to, when removed from the party, or when the master logs out.
Parties are not saved, so companions end at a restart. A companion that dies (with the bot
death patch, see [Death](../docs/death-and-fights.md#death)) follows its master as a ghost, takes no orders, says nothing,
and is revived where it stands after `reviveSeconds`. With the bot resurrection patch, a player
can resurrect it sooner (spell or bandage); it thanks them, and its outfit goes back on as after
its own revive.

On joining, the bot banks its gold and loose items, and everything it is given (weapon,
shield, armor, spellbook, supplies) is blessed and immovable, so a dead companion leaves
nothing worth looting.

## Moving and fighting

- **Unreachable foes.** Chasing a foe it cannot attack yet, a companion that gets no closer
  for `chaseStuckSeconds` (or finds no path to it at all, across water or up on a ledge) gives
  it up and leaves it alone for `unreachableSeconds`, then picks another foe or comes back. A
  foe it was told to attack is given up the same way, out loud ("I can't get to it from
  here!"); ordering the attack again gives it a fresh try. A foe hitting the companion from
  melee range is always fought, and an archer or mage within range with line of sight never
  counts as stuck.
- **Casters keep their distance.** A pure mage with mana above `manaReservePercent` stands
  and faces its foe anywhere within `spellRange` with line of sight, and casts from there. Out
  of range it closes in to `rangedDistance`. Each attack spell is one of the three strongest
  its Magery and mana allow, picked at random with 60/30/10 odds favouring the strongest, so a
  Magery 70 mage mixes Lightning with Fireball and Harm. Below `manaReservePercent` it stops
  attacking: it stays by its master (`followDistance`), keeps healing, and fists only a foe
  that is hitting it from melee range; it never walks into a fight to punch.
- **No teleports.** A companion wedged on its way (behind a fence, in a doorway crowd) takes a
  real step to one side and tries a fresh path every `stuckSeconds`. After three times that, it
  tells its master ("I'm stuck, I can't get through here!") once and keeps trying. Only
  `CatchUp` (master past `catchUpRange` or on another facet) moves it beside its master.

## Shopping in town

With `companionUpgrades` on, a companion with an outfit upgrade waiting (see [Growth](#growth)
and [Outfits and levels](../docs/outfits.md), Upgrades) buys it while its master waits in
town. Once the master has stood within 2 tiles of one spot for `upgradeIdleSeconds` in a
town or guarded region, out of combat, a companion that can pay for its next wanted piece at a
shop within `upgradeShopRange` of the master says so ("Back in a moment, I need better
armour."), walks to the vendor, buys the piece and comes back. It buys exactly as a bot on its
own does: the shop's price, from its bank (its gold went there when it joined), only above its
gold reserve, the new piece worn at once and the old free one deleted. One companion of a party
goes at a time. A fight, any order (not `status` or `help`), or the master moving more than 2
tiles from the spot cancels the trip. A shop it cannot reach is skipped for
`unreachableSeconds`. With `companionUpgrades` off, companions buy only after they leave the
party.

## Orders

From the master only. In party chat (`/` in the client) an unaddressed order goes to every
companion (`/follow`); `/Bob stay` goes to one. Spoken aloud, an order must be addressed:
`Bob follow`, `all attack`.

| Order | Effect |
|---|---|
| `follow`, `follow me` | Follow the master (default). |
| `stay`, `stay here`, `hold`, `wait`, `stop` | Hold the current spot; still fights within the leash. |
| `come`, `come here`, `regroup`, `to me` | Break off any fight and come back. |
| `attack`, `attack that`, `attack this`, `kill`, `kill that`, `get`, `get them` | The master gets a target cursor to pick the foe. |
| `heal`, `heal me`, `cure`, `cure me` | Heal or cure the master first. |
| `aggressive`, `attack at will` | Aggressive stance. |
| `defensive`, `defend`, `guard`, `guard me`, `protect me` | Defensive stance. |
| `passive`, `peace`, `hold fire` | Passive stance. |
| `status`, `report` | Hits, mana, bandages, stance. |
| `leave`, `dismiss`, `go home`, `you're dismissed` | Leave the party and go back to work. |
| `help`, `orders`, `commands` | List the orders. |

Follow, stay, come and status also work in looser words, with the name anywhere in the line: "Bob,
follow me to the bank", "Bob, wait here please", "please come here, Bob", "Bob, what are you doing?".
The other orders need the name (or `all`) first, so "heal Bob" is not an order to Bob.

With `Shardfolk.Mind` installed, a player can also ask a bot to join in plain words ("Bob, join my
party", "want to go hunting, Bob?"). It is the same invitation as the party menu's Add, with the
same rules: the bot joins a moment later, or says why not.

Anything else said in party chat that names a companion goes to normal bot chat, so
companions can be talked to as well as ordered about.

## Danger judgement

A companion rates every creature it might fight as one number, the creature's threat
divided by its own power:

- threat = HitsMax / 10 + 2 × average melee damage + Fame / 250 + spells + breath
  - spells = Magery / 5 for a creature that casts, times its maximum mana / 100 when that is below 100;
    a creature with Magery whose AI never casts gets nothing for it
  - breath = a quarter of the damage one fire breath does at full health (cold and chaos breaths too)
- power = HitsMax / 10 + (best weapon skill or Magery + Tactics) / 4; a pure mage counts
  Evaluating Intelligence instead of Tactics, so it rates about the same as an equally
  skilled fighter

For a typical adventurer an orc rates about 0.6, an ogre 1.0, a lich 2.5 and a dragon 4.0;
a grandmaster warrior rates the dragon about 2.9. Players and bots always rate 0.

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
stat total all apply. Only wild creatures teach: pets (bonded or not), creatures tamed once and
released, summoned and no-award creatures teach nothing. Kills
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
| `rangedDistance` | `6` | Archers fight from here; mages close in to it when out of spell range. |
| `spellRange` | `10` | Range of its spells; a mage with mana holds still anywhere within it. |
| `healSearchRange` | `12` | Out of combat, walks this far to bandage a friend. |
| `healPercent` / `selfHealPercent` | `70` / `60` | Heal others / itself at or below this % of hits. |
| `manaReservePercent` | `30` | Mana kept for healing; attack spells stop below it. |
| `catchUpRange` / `catchUpDelaySeconds` | `30` / `4` | Master this far (or on another facet) this long: the bot recalls to them. |
| `stuckSeconds` | `8` | No progress this long: a sidestep and a fresh path; three times this long: it says it's stuck (see [Moving and fighting](#moving-and-fighting)). |
| `chaseStuckSeconds` | `4` | Chasing a foe out of attack range and no closer for this long: it gives the foe up. |
| `unreachableSeconds` | `30` | How long a foe or shop it gave up on is left alone. |
| `companionUpgrades` | `true` | Buy outfit upgrades while the master waits in town (see [Shopping in town](#shopping-in-town)). Off = only after leaving the party. |
| `upgradeIdleSeconds` | `20` | How long the master must stand still in town before a companion goes shopping. |
| `upgradeShopRange` | `15` | The shop must be this close to the master. |
| `reviveSeconds` | `45` | Ghost time before a dead companion revives (needs the bot death patch). |
| `outfit` / `armor` | `true` / `true` | Give a combat kit on joining / with armour in it, from the core's outfit builder (see [Outfits and levels](../docs/outfits.md)): weapon and shield by best weapon skill and level, spellbook, armour for its level (leather only for pure mages). With `shardfolk.outfits` on, adventurers and mages that have had their outfit pass already wear theirs and get no kit; other bots get the kit on layers their job clothes leave free. With `shardfolk.outfits` off, the kit replaces earlier kit pieces. |
| `freeSupplies` | `true` | Keep bandages, reagents and arrows topped up (blessed). |
| `supplySeconds` | `30` | How often supplies are checked. |
| `bandages` / `reagents` / `arrows` | `30` / `20` / `100` | Amounts kept. |
| `growthRate` | `1.0` | Scales what a companion learns from kills (see [Growth](#growth)). 0 = off. |
| `danger` | `true` | Off = no danger rating: no warnings, and hopeless foes are fought like any other. |
| `dangerWarn` | `1.0` | Rating at which a companion warns its master (see [Danger judgement](#danger-judgement)). |
| `dangerRefuse` | `3.0` | Rating at which a foe is hopeless: not auto-picked, and an order must be given twice. |
