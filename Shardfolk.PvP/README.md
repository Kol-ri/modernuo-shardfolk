# Shardfolk.PvP (add-on)

Some bots become player killers and some hunt them, on the facets you switch on. Off by default.
No ModernUO patch and no LLM requests; works with or without the other add-ons.

A killer does its normal job and reacts to whom it meets. It never travels to look for players, and
bots never fight each other where no player character sees them.

## Switching it on

1. Set `shardfolk.pvp.enabled` to `"true"` in `modernuo.json` (or `[BotModules pvp on`) and restart.
2. As an Administrator, `[BotPvp <facet> on`, or the button on the `[Bots` panel's Modules page. It
   works at once and is saved in `shardfolk.pvp.facets`.

The switch controls bots only; what players may do to each other stays with the map's rules. A facet
whose rules forbid harming the innocent (Trammel rules) shows "blocked by facet rules" and cannot be
switched on. ModernUO's `pvp_combat` feature flag counts too: while it is off, no bot attacks anyone.

`[BotPvp <facet> off` ends the fights there and makes killers and hunters ordinary bots at once.
Their murder counts keep wearing off, and they take up their roles again when it is switched on.
With `shardfolk.pvp.enabled` off, the next start takes back every murder count (and T2A ping-pong)
the add-on gave, and none that staff or anything else gave.

## Who

Adventurers and mages above novice whose home is on a facet that is on. `killerPercent` of them are
killers and `hunterPercent` are hunters, so the numbers grow with the population. With
personalities (`Shardfolk.Mind`) the brave and cold become killers and the brave and warm hunters;
without them it is a fixed pick. A role lasts: it is kept in `bots.json`, and only free places are
filled, every 10 minutes. A restart lets the least suited go when the settings now ask for clearly fewer.

## Whom they attack

A killer looks around every 10 to 20 seconds while a player character (not staff) sees it, within
12 tiles, and weighs up who is there: skills, health, armour, and the pets and party members beside
them. It goes only for somebody it thinks it can beat, and not every time. A grudge
(`Shardfolk.Social`) makes it likelier. Hunters do the same, but only against criminals and murderers.

Never attacked:

- staff, Young players, the hidden, anybody in a house or in a trade
- anybody who has not moved, spoken or fought for 10 minutes
- anybody revived in the last 5 minutes, or killed by a bot in the last `victimRestMinutes`
- friends of the bot
- anybody within 8 tiles of a guarded region, or when the bot is
- anybody `maxAttackersPerTarget` bots are already on

A killer also stays its hand while it is hurt, a mage low on mana or reagents, in its death robe,
on its way to its corpse, busy with a player, in a party, or lying low. And it attacks nobody before
it wears a whole set of gear it bought.

## Gear and gold

A killer's armour, shield and weapon are ordinary items it paid for, so a player who kills it can take
them. Its clothes and a mage's spellbook stay on: they were free. Killers get nothing else free, not
when they are revived either: no gear and no bandages.

- **The first set.** A new killer keeps its free outfit, which never drops, and works at its job until
  it can pay for the whole set and still have its reserve. Each bought piece replaces a free one, which
  is deleted. What it finds or is given does not count.
- **Buying.** One piece at a time: at another bot's shop if that asks less than the NPCs, else at an
  NPC (`gearFrom`). Never from a player's own vendor. The nearest shop first, then further by road up
  to `gearSearchTiles`. A trip that fails is tried again after 10 minutes, then after twice as long
  each time, up to 2 hours; after three failures the next best piece will do. Red and criminal killers
  keep out of guarded towns where the guards would kill them.
- **Upgrades.** When a killer's level rises, or it gets strong enough for a piece it was too weak for,
  it buys the better pieces its level now asks for, also in places its set did not cover yet. One per
  trip, most important first, by the same rules, and only when nothing is missing and it keeps its
  reserve. It attacks all the while: only a piece it has lost stops it. It only ever steps up: plate for
  chain, never the other way or like for like, and a weapon of another skill only if it is a level better
  with that skill or the weapon ranks higher. The old piece is deleted once the new one is on, with a
  shield the new weapon leaves no hand for. An upgrade it cannot wear is kept as goods, and it wears the
  old piece on. Trips for upgrades that fail wait longer each time too, but never hold up a lost piece. A
  piece it settled for is good enough until its next level.
- **No farming.** A killer wears nothing that an NPC buys for as much as NPCs sell it.
- **Shops.** Crafters with a shop (`Shardfolk.Market`) make what killers near them lack, or want as an upgrade, and can pay
  for, if it earns them something: at most two of a kind, and never more than are wanted.
- **Gold.** Each killer carries its own fixed share of its gold, between `carryGoldMinPercent` and
  `carryGoldMaxPercent`, and at most `carryGoldCap`. The rest is in the bank. It moves gold only at a
  banker. Living costs and other shopping leave it the price of what it lacks.
- **Looting.** From somebody it killed it takes gold up to `lootGoldMax`, reagents and bandages, and
  nothing else; from a Young player nothing. It is flagged for it as a player would be. It takes 3 to 8
  seconds, a greedy one up to 15, and an attack stops it. Then it leaves; it does not wait at the body
  or chase ghosts. The loot stays in its pack until it walks to a bank.

When a bot stops being a killer (role, facet or add-on switched off) its bought gear becomes its
ordinary outfit, which does not drop. If it becomes one again it has to buy a new set first.

## The fight

They fight by the game's rules: weapon, real spells, real bandages, and the criminal flag. They run
at a player's pace on foot (a step each 200 ms), never faster. Everything they do waits a fresh
random moment between `reactionMinMs` and `reactionMaxMs`; now and then it takes twice as long, or
they miss it and try again. Brave bots react quicker, greedy ones chase longer, warm ones may let
somebody go who runs, talkative ones may lose a moment to a taunt.

A bot that is losing runs, and so does one that is shot at from where it cannot get to. A chase stops
at the guard line. The one exception is a guard dive (`guardDive`): a killer whose Nerve and Greed are
both 65 or more may follow somebody nearly dead past the line, seldom, and at most once an hour.

From the first moment until 5 minutes after the last fight a bot cannot vanish: no fast travel, no
logout, no rescue. It goes everywhere on foot, so its victim can come back for it. A criminal or
murderer runs for an unguarded place, not to the guards.

Ordinary bots run from a killer at a player's pace too while it is really after them. They flee
creatures and players as before.

**Party companions** defend their master, and themselves, against a killer from the moment it goes for
them, also when the master is a criminal or murderer. A criminal or red bot, or one just out of a
fight, joins no party, and nobody kills while in one.

## Murder counts

Killing an innocent gives a killer a real ModernUO murder count, and it turns red at five. It is given
when the victim dies, as neither a bot nor a player can report a bot. ModernUO's own limits hold: none
for a criminal or a red, and one per victim in 10 minutes.

ModernUO wears counts off by time online, which stands still for a bot, so here one wears off for each
`murderDecayHours` the bot runs. At `maxMurders`, or once a player has looted its corpse, a killer lies
low: it attacks nobody and a count wears off each `lieLowDecayHours`, until it has fewer than five.
One that is looted with fewer than five counts has nothing to wait for and does not lie low. Where
guards kill murderers on sight (before AOS), killers stop at 4 counts.

## What others hear

Bots that saw a murder tell it as news ("Vic was murdered by the killer Ada at ...") and it goes round from bot
to bot (see [Rumours](../docs/chat-and-llm.md#rumours)); the killer never tells of it, and one nobody saw stays untold,
except by a bot that was the victim. Every bot warns of a place where somebody was murdered within the last
hour. A killer or hunter bot is named; a murdered player is too, by the name others saw, unless
`shardfolk.rumourPlayerNames` is off. Memories, logs and `[BotStats` never name one. A
death by a killer does not count towards marking a place dangerous for every bot; the dead bot avoids it
all the same.

## Commands

| Command | Access | What it does |
|---|---|---|
| `[BotPvp` | GameMaster | Each facet: on, off or blocked, its killers and hunters; which are red or lying low, for how long; and how many killers have a whole set of gear, can pay for one, or still save; and, apart from that, how many with a whole set want upgrades and can pay for one now. |
| `[BotPvp <facet> on\|off` | Administrator | Switches a facet at once and saves it to `modernuo.json` (backed up first). |
| `[BotPvpTest killer\|hunter\|none <bot>` | GameMaster, `devCommands` | Gives a bot that role, for good; `none` keeps it from getting one. |
| `[BotPvpTest attack <bot>` | GameMaster, `devCommands` | Click a target: the bot goes for it, or says which rule stops it. Every safety rule counts; its own doubts (too strong, the dice) do not. |
| `[BotPvpTest murders <bot> <counts>` | GameMaster, `devCommands` | Sets its murder counts. Fewer takes off only those the add-on gave. |
| `[BotPvpTest fast\|normal` | GameMaster, `devCommands` | An hour of running lasts a minute for the murder counts, until restart. |

### Test scenes (`devCommands`)

For one GameMaster and one player character, anywhere on a facet that is on. A scene brings a fitting
bot to the player, so nobody has to look for one or run after it.

| Command | What it does |
|---|---|
| `[BotPvpTest scene <name>` | Takes the one player character within 12 tiles of you, brings a bot to about 6 tiles from them, heals and restocks it, and holds it for a countdown of 10 seconds. Then the scene starts. |
| `[BotPvpTest hurt` | The scene's bot drops to 10% health, so that it runs. |
| `[BotPvpTest back` | Brings it back beside the player: its fight ended, healed. It starts nothing until the next scene. |
| `[BotPvpTest done` | Ends the scene and puts everything back. |

| Scene | What happens |
|---|---|
| `attack` | A killer attacks the player, by the same checks as `[BotPvpTest attack`. Never one that got a murder count for this player in the last 10 minutes, so a kill counts. |
| `hunter` | A hunter tries the player and refuses; 10 seconds later the scene flags the player criminal and it tries again. |
| `red` | A killer gets 6 murder counts, stands at half health and takes no step; it fights back when struck. To kill and loot: it wears a set it bought (its own, or bought for the scene at NPC prices with its own gold) and carries its share of gold. |
| `loot` | A killer attacks the player, who must carry loose gold or reagents. If it wins you are told what it takes from the body and what it leaves. |
| `shop` | A killer lacks one piece, as if it had been looted, and is done lying low. After the countdown it walks to a shop and buys it: which shop, bot or NPC, the piece and the price. Needs such a shop near the player. |
| `upgrade` | A killer in a whole set, one piece of it from a lower level, walks to a shop after the countdown, buys the better piece and puts it on; the old one is gone. You are told both pieces, the shop and the price. If no killer really wears such a piece the scene lends it one, which is deleted at the end. Needs such a shop near the player. |
| `friend` | A fighter that joins players waits 2 minutes for your party invitation. |
| `bots` | A killer attacks an ordinary bot before the player's eyes. |

- **Refused:** nothing happens if the player is dead, Young, hidden, idle, trading, in a house or
  within reach of guards, and you are told which. A scene lifts no protection but the rest times (just
  revived, killed by a bot lately) between its own bot and that player.
- **Told:** each thing that happens is one line to you and one in the console log, with `PvP test:`
  before it. A real player is never named.
- **Put back:** place, role, murder counts, gear, gold and supplies (also what the player looted, taken
  from their pack), what it took from the player, purchases, and the criminal flag it gave the player. What
  cannot be put back is named (`not put back: ...`). It happens at `done`, at the next
  scene, and when the player logs out, PvP is switched off or the shard stops. A companion the player
  invited stays when `attack` comes next, to help, and goes home before any other scene. A world save in
  the middle of a scene does no harm: the next start puts its bots back.

`[BotWatch <bot>` shows its role, its counts, why it attacks nobody just now, the gear it lacks and
why, the upgrades it wants and why it has not bought them, and the gold it carries. `[BotStats` counts roles, fights, kills, deaths and murder counts, gold
and gear lost to players, gold taken from them, and what was paid for gear at bots' shops and at NPCs.

## Settings (`shardfolk.pvp.*`)

Values in `modernuo.json` are quoted strings. All but `facets` are read at start-up.

| Key | Default | Meaning |
|---|---|---|
| `enabled` | `false` | The whole add-on. |
| `facets` | *(empty)* | Facets with PvP by bots, comma separated. Empty: none. |
| `killerPercent` | `10` | This share of a facet's adventurers and mages above novice are killers (0-100, decimals allowed, rounded). |
| `hunterPercent` | `5` | The same for hunters. |
| `maxKillersPerFacet` | `0` | Never more killers than this on a facet; 0 = no limit. |
| `victimRestMinutes` | `30` | Bots leave somebody a bot killed alone for this long. |
| `maxAttackersPerTarget` | `2` | At most this many bots start on one target. |
| `reactionMinMs` | `400` | The quickest reaction. |
| `reactionMaxMs` | `1200` | The slowest, but for a slip. Never below `reactionMinMs`. |
| `guardDive` | `true` | Allows guard dives. |
| `murderDecayHours` | `40` | A murder count wears off per this many hours the bot runs. |
| `lieLowDecayHours` | `2` | The same while it lies low. |
| `maxMurders` | `10` | A killer with this many counts lies low. |
| `carryGoldMinPercent` | `5` | The smallest share of its gold a killer carries. |
| `carryGoldMaxPercent` | `10` | The largest. Never below the smallest. |
| `carryGoldCap` | `0` | Never more gold than this; 0 = no limit. |
| `gearFrom` | `both` | Where killers buy gear: `both`, `bots` (bots' shops only) or `npc`. |
| `gearSearchTiles` | `0` | How far from home by road; 0 = `shardfolk.maxWorkDistance`. |
| `lootGoldMax` | `1000` | The most gold a killer takes from one body; 0 = none. |
