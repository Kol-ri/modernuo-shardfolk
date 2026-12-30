# Bot names and jobs

## Bot names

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

## Jobs

A new bot gets a job at random, weighted as below (jobs in `disabledJobs` are skipped);
existing bots keep theirs. `[BotCreate "First Last" <job>` picks one.

| Job | Weight | Main skills (±10) | What it does |
|---|---|---|---|
| crafter | 20 | By speciality (see [Crafters](#crafters)) | Buys materials and a tool from NPCs (or gathers its own), crafts with the real craft system, sells to NPCs |
| adventurer | 20 | Swords 70, Tactics 70, Anatomy 60, Healing 60, Parry 50 | Travels to a dungeon waypoint, hunts for gold and gems, sells the gems. Skips a dungeon it [cannot get into](walking.md#walking) |
| merchant | 15 | Item ID 60, Arms Lore 55 | Browses player vendors and buys what it wants; sells leftovers to NPCs |
| miner | 10 | Mining 75, Lumberjacking 50 | Mines ore, smelts it at a forge, sells the ingots |
| mage | 10 | Magery 75, Eval Int 70, Meditation 65, Resisting Spells 50, Wrestling 40 | Hunts like an adventurer but casts, uses up reagents, and restocks them (`mageReagentsWanted` of each) at an NPC shop that sells them |
| builder | 5 | Carpentry 65 | Saves up for a house deed and places it at a build site (a `BuildSite` waypoint, which is used up once the house stands) |
| socialite | 3 | Musicianship 50, Peacemaking 40 | Hangs around town and window-shops; every job does this when it has nothing to do |

With `Shardfolk.Market`, crafters and merchants also save for a house of their own to keep a shop
in; see [How a bot gets its shop house](../Shardfolk.Market/README.md#how-a-bot-gets-its-shop-house).

## Skill titles

A bot shows its profession and how good it is at it after its name, on the paperdoll and in the
mouse-over text: "Oda Fern Expert Swordswoman". The skill goes by job:

| Job | Skill | Profession |
|---|---|---|
| adventurer | the best of Swordsmanship, Mace Fighting, Fencing and Archery | Swordsman, Armsman, Fencer, Archer |
| mage | Magery | Mage |
| crafter | its speciality's: Blacksmithy, Tailoring, Carpentry, Tinkering, Fletching | Blacksmith, Tailor, Carpenter, Tinker, Bowyer |
| miner | Mining | Miner |
| builder | Carpentry | Carpenter |
| merchant | Item Identification | Merchant |
| socialite | Musicianship | Bard |
| any other | its highest skill | that skill's |

The professions are ModernUO's (`Data/skills.json`); one that ends in "man" ends in "woman" for a
female bot. The level words are ModernUO's too, by the skill without bonuses:

| Skill | Word | Skill | Word |
|---|---|---|---|
| 30 | Neophyte | 80 | Adept |
| 40 | Novice | 90 | Master |
| 50 | Apprentice | 100 | Grandmaster |
| 60 | Journeyman | 110 | Elder |
| 70 | Expert | 120 | Legendary |

Below 30 there is no title. **These words are not the outfit levels** novice, journeyman, veteran and
master (see [Outfits and levels](outfits.md)), which have wider bands: a bot of outfit level
journeyman (55–69) is an Apprentice or a Journeyman here, a veteran (70–84) an Expert or an Adept.

- Existing bots get their title at the first start, new ones when they are created. It follows the
  skill, at most 30 seconds behind while the bot is active.
- A title that is not exactly a level word and a profession was given by staff and is never changed. If staff clear
  a bot's title, the skill title comes back.
- The paperdoll has room for 60 characters: a famous bot ("The Distinguished Lord ...") with a long
  name can lose the last letters there. The mouse-over text shows all of it.
- `skillTitles` off removes the titles at the next start. They are saved with the world, so before
  you set `enabled` to `false` and keep the bots, start once with `skillTitles` off.

## Living costs

Off by default. With `livingCostPercent` above 0, a bot pays that much of its gold above a free
amount for each hour it runs, so rich bots stop getting ever richer: at 4 % a bot that earns
500 gp an hour levels off about 12,500 gp above the free amount.

- **Free** is the highest of `livingCostFree`, the bot's own reserve, what it saves for a shop house
  ([Shardfolk.Market](../Shardfolk.Market/README.md#how-a-bot-gets-its-shop-house)), and for a
  builder with neither a house nor a deed `houseDeedCost`.
- The gold in its pack counts, but only its bank pays. A bot that keeps all its gold in its pack, as
  merchants and socialites do, pays nothing.
- It pays when it plans its next job, once an hour of its own running time. Time while bots are
  paused, while it is logged out, or while it is with a player (a party, a trade) is free. One
  payment covers at most 4 hours.
- After a restart the first payment falls at a random moment of the first hour; the unpaid part of
  the hour before is forgotten.

`[BotStats` shows the gold paid and the gold bots hold per job, `[BotWatch` one bot's last payment.

## Build sites

A builder with a house deed needs a plot: stand where you would click with the deed and use
`[BotAddWaypoint BuildSite "Plot 1"`. The plot is for the facet you are on.

- A builder buys its deed by itself as soon as it has `houseDeedCost`, plot or no plot.
- The plot goes to the nearest builder on that facet with a deed, no house and nothing else to do. If
  that one does not take it within 3 minutes, any builder within `buildSiteMaxTiles` (1,000) tiles
  may. With no such builder the plot waits, and `[BotListWaypoints` says who is nearest and how
  far: put plots near towns where builders live, or raise the setting.
- The builder walks there: about 6 minutes per 1,000 tiles (`farTravelMsPerTile`), and only while
  bots run, so not while `pauseWhenEmpty` has them paused. The log has a line when it sets out,
  with the distance and the minutes, and one when the house stands. `[BotListWaypoints` shows
  whether a plot is free, waits for a builder near enough, has one on the way, or was refused.
- A builder that fails to reach its plot three times leaves it to the others for half an hour.
- Once the house stands the plot is removed from the list. One where no house may stand stays, but
  is skipped until a restart, with a warning in the log.
- Each bot has its own kind of 7x7 house, always the same (small stone, brick, wood, plaster and
  thatched houses, stone and marble workshops), so leave room for 7x7 tiles and the steps.

## Job stats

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
| crafter | by speciality | | | See [Crafters](#crafters) |
| merchant | 25–40 | 25–40 | 55–75 | Lore skills train Int |
| adventurer | 50–100 | 50–70 | 25–40 | Warrior; Str is set by its level (see [Outfits and levels](outfits.md)) |
| mage | 35–50 | 25–40 | 55–95 | Caster; Int is set by its level; full leather needs 25 Str at most |
| miner | 70–90 | 30–45 | 20–35 | Mining and lumberjacking train Str |
| builder | 50–70 | 35–50 | 35–50 | Carpentry trains Str, then Dex |

## Full packs

Before a bot plans gathering, work or shopping, and after each round of work, it checks its
backpack. Over `packFullPercent` of the pack's item or weight limit, it drops the rest of the
trip and unloads like a player would. A miner, smith or tinker carrying ore first smelts it at a
forge (ore is heavy, ingots light). Otherwise it walks to an NPC vendor and sells its job's
surplus (ore and ingots for a miner, its own goods for a crafter, gems for adventurers and
mages, weapons and armor for a merchant), then banks the takings. If no vendor will buy, it
walks to a banker and deposits the surplus and any gold above twice its reserve, or above what
weighs half of a full pack if that is less (gold has weight). A builder's gold for its deed fills
its pack: it buys the deed and builds all the same. With nothing
to unload, or nowhere to take it, it hangs out instead of working, and its job's warning is
logged once.

Nothing is dropped on the ground. If an item still does not fit in the pack, it goes to the
bot's bank box from wherever it stands, and if that is full too it is deleted; `[BotStats`
counts both, and the log (and `[BotWatch`) names the bot, the item and the pack's load. Both
should be rare.

## Forges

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

A smith works at the nearest such Forge waypoint within `maxWorkDistance` of home that the road
graph joins to home. With none, it goes to one up to twice as far, if the route planner finds a
road there; a forge across the water never counts. `[BotAutoWaypoints` (or `[BotAutoWaypoints
forges`, Forge waypoints only) adds a Forge waypoint by every forge with an anvil a smith can work
at in a guarded town or within 30 tiles of a Hangout waypoint, NPC smith or not, at most one per
15 tiles. `[BotStats` counts the smiths with no forge in reach and those with only a far one, and
names each facet with smiths that have none.

**Smiths with no forge in reach.** A new crafter is a blacksmith only where a smith forge is in
reach of its home. A smith with none at all (one made before, or whose forge went) stays idle and
says so in the log. `[BotOutfit smiths` lists such smiths with what each would become: the trade
it would roll now among those open at its home, by the same seeded roll as at creation.
`[BotOutfit smiths apply` changes them, once per bot: the new trade takes over its blacksmith
level (the skill moves across, as for a crafter whose trade is not open), it gets the new trade's
tool and outfit, and its smith goods, ingots, ore and smith's tools go to its bank. It keeps its
gold. A smith with no other trade open at home stays a smith, as does every smith on a facet with
no smith forge at all (place a forge and an anvil and `[BotAddWaypoint Forge` there). Nothing
changes at start-up: place forges first, then apply.

## Crafters

Each crafter has a speciality (`Speciality` in `bots.json`), rolled by `crafterMix` among the
trades whose tool an NPC within `maxWorkDistance` of its home, and reachable from it by road,
sells, where the facet has a road graph (a crafter could never work at the others; fletcher's
tools, for one, are sold only by Bowyers). Blacksmith is open where a smith forge is in reach
(see Forges above), and takes the whole weight where nothing else is open. Where no trade at all
is open, a new bot takes another job than crafter. The job is still `crafter`; `[BotList` and the `[Bots` panel show it as "crafter (tailor)", and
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
another speciality. It picks what to make by the expected sale against the material cost, at
random among the profitable items, the better ones more often.

**Prices in reach.** What counts is what the NPCs it can walk to really pay and ask, not the best
price on any NPC's list: the best payer within `vendorSearchRange` of home, else one within
`maxWorkDistance` by road, for four fifths of its price (the walk). Material it bought costs what it
paid; material it gathered counts as what an NPC would give for it. Prices are looked up again every ten
minutes. An item no NPC in reach buys, or that went unsold on its last trip, is not made, so such
goods do not pile up in the bank; a crafter with nobody to sell anything to does no work.

**Practice.** While something pays, `crafterTrainPercent` of its choices (default 20%) go to the
cheapest item that pays and that it can still gain skill on with a raw success chance of 0.5 or
more: items far below its skill pay best but, as for a player, give no gain. A crafter that trains
for its next level (`Shardfolk.Mind`, see [Goals](../Shardfolk.Mind/README.md#goals)) does so more
often. A crafter with nothing that pays practises at a loss: it makes the item that loses least
among those it can gain on, and buys materials for it only within `crafterPractiseGold` a day (kept
in `bots.json`, so a restart does not renew it), only above its gold reserve and only from a shop
within four times `vendorSearchRange`. Like a player using "make last", it makes the same item up to
5 times in a row while it still can, then chooses again.

**Tools and materials are bought.** A crafter buys its tool from an NPC, and a new one when it
wears out; with no NPC selling one within `vendorSearchRange` of home it goes up to four times
as far, then as far as `maxWorkDistance` (fletcher's tools are sold only by Bowyers, which many
towns lack), and if none sells one even there, or it cannot pay, it looks again ten minutes later.
It uses its most worn tool first (as a player uses up the old one before the new), so tools in
the pack are worn out before it buys another, and it keeps at most one spare: further tools of
its trade go with its goods to an NPC or the bank. A tool breaks on the craft that uses its last
use (ModernUO's own wear).
Materials come from NPC shops at their real prices. It buys only what goes into goods that pay even
at the shop's price: a tailor that can make leather goods that pay buys hides and leather, and no
cloth (no cloth item pays at NPC prices). It picks the shop where the load earns most for the walk,
within `maxWorkDistance` by road, or twice that if it cannot gather its own. What counts is what the
shop has left once other bots on their way there are served, what the bot can pay, and what it can carry
and still work (hides weigh 5 stones each). Beyond `vendorSearchRange` it goes only for 10 units or
more, and one more for every 40 tiles past 400. If no shop in reach sells what pays, it practises
on the rest (see above), but never while an add-on has it saving for something (a house, say). Only a
shop with a road route from home counts (the road graph, where the facet has one): never one on an
island such as Skara Brae. A shop refills
for bots as it does for players: an hour after its last refill, and an item that sold out comes
back doubled, up to 999 (ModernUO's own restock), so supply grows where bots buy most.

As a player, a crafter pays for materials from its pack. It keeps a quarter of its gold reserve there;
if the rest does not cover the load and its bank has the gold, it stops at a banker within
`vendorSearchRange` of home first and withdraws what it needs. With no banker in reach it buys what
its pack allows. Gold paid to NPCs leaves the economy.

If nothing it could buy pays, smiths and tinkers mine and smelt their own ingots, carpenters and bowyers chop
logs at a Tree waypoint (with an axe they bought, held in hand as lumberjacking requires: only one
by a guarded town, in its guarded area or within 15 tiles of it, that the road graph joins to
home, since bots chop with no thought of monsters), and
a tailor waits. Gathering is simulated as for miners: each chop or mining cycle makes one real
skill check (Lumberjacking or Mining over 0-100, as for ordinary logs and iron ore, with the
shard's anti-macro limits) for gain, and yields the same either way. They gather only when short of
that very material and with a use for it: a tinker with ingots and no boards does not go mining. Only smiths
and tinkers smelt or mine because they hold ore; a full pack of a crafter's own material, more
than twice `crafterIngotsWanted`, goes to the bank.

**Selling.** It sells its own work (items its speciality makes, made by a craft) to NPCs once it
has 6 an NPC buys. Never sold: anything worn, its work tool, or a free outfit item (in hand or
in the pack). A trip goes to the NPC that pays most for the load, less the walk. One beyond
`vendorSearchRange` (up to `maxWorkDistance`, by road) it visits only when the load brings a gold
piece for every 4 tiles more than a near one would, or when its pack is full, and then not again until it
has worked three times as long as the walk there and back takes. What an NPC does not buy
waits for a trip to another one in reach that does, and only goods no NPC in reach buys count as
unsold. When it banks its takings it keeps the gold for its next full load of materials in the
pack, besides twice its reserve. As NPCs buy only empty containers, it empties the boxes and crates
it made first: the key a crafted box holds is thrown away with it, anything else goes in the pack
and is sold too. `[BotStats` shows, per speciality, how many crafters there are, items made,
exceptional, failed and refused, tools bought, gold in and out (and how much went on materials and
practice), trips to buy material and how many came back empty, and crafters with no NPC in reach that
buys what they make.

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
