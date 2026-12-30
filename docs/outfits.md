# Outfits and levels

Bots wear real ModernUO items, under the same rules as players: each piece's Str requirement
and gender rule as the item class defines them (the AOS values on an AOS shard). Bot bodies
lack the `Mobile.Player` flag, so ModernUO's own equip check skips those rules for them;
Shardfolk checks them itself before anything is equipped. Everything given is blessed and
cannot be moved: it stays on through death, is never looted, sold, banked or traded, and a
re-dress replaces only these outfit items, never what a bot bought or made. Deleting a bot
deletes what it wears.

**Levels.** Adventurers, mages, crafters, miners and builders roll a level when they are
created (40% novice, 35% journeyman, 20% veteran, 5% master). It sets the main skill; no
skill starts above 95. A novice's main skill starts at 40, the default `shardfolk.parties.minCombatSkill`,
so every adventurer and mage can join a party. These levels are not the words in a bot's title
("the Expert Swordsman"), which are ModernUO's: see [Skill titles](jobs.md#skill-titles).

| Level | Main skill | Adventurer Str | Mage Int |
|---|---|---|---|
| novice | 40–54 | 50–65 | 55–70 |
| journeyman | 55–69 | 60–75 | 65–80 |
| veteran | 70–84 | 75–90 | 75–90 |
| master | 85–95 | 95–100 | 85–95 |

- Adventurers roll a weapon skill (Swords 40%, Macing 25%, Fencing 20%, Archery 15%) and
  Tactics in the same band.
- Mages: Magery.
- Crafters: their speciality's main skill, with its side skills about 15 lower (never below
  30); see [Crafters](jobs.md#crafters).
- Miners: Mining, with Lumberjacking about 15 lower.
- Builders: Carpentry.
- Other stats stay in the job's range (see [Job stats](jobs.md#job-stats)). Socialites and merchants have no
  level and keep their skills.

The roll is stored in `bots.json` (`OutfitLevel`, `MainSkill`). With
`outfitRelevelExisting`, bots made before levels existed roll once at their first outfit
pass, even if that lowers their skills or stats; a re-rolled adventurer's Swords moves to its
rolled weapon skill. The start-up log (and `[BotOutfit preview`) shows, per job, the levels
that will be rolled and the main skills and stats before and after; once every bot has rolled,
`[BotOutfit preview` shows the levels they have now.

**What they wear.** A fighter's level is the lower of its best weapon skill and Tactics; a
mage's is its Magery. A piece the bot is too weak for falls back one material at a time
(plate, chain, ringmail, studded, leather); female bots wear the female chest pieces.

| Level | Fighter armour | Fighter weapon (Swords / Macing / Fencing / Archery) | Shield (Parry 30+, one-handed weapon) | Mage armour (leather only: full meditation) |
|---|---|---|---|---|
| novice | leather | Cutlass / Club / Kryss / Bow | Buckler | none |
| journeyman | studded, leather cap | Katana / Mace / Kryss / Bow | Bronze shield | gloves, gorget |
| veteran | chain chest, legs and coif; ringmail arms and gloves; plate gorget | Longsword / Hammer pick / War fork / Crossbow | Metal kite shield | + arms, legs |
| master | plate; plate helm or close helm | Viking sword / War mace / War fork / Heavy crossbow | Heater shield | + cap, chest |

Fighters also wear a shirt and boots, plus a cloak from veteran. Mages wear a robe and
sandals and hold a spellbook, never a shield. The other jobs wear job clothes:

| Job | Clothes | In hand (`outfitTools`) |
|---|---|---|
| socialite | fancy shirt, long pants, doublet or surcoat, boots, feathered or tricorne hat, cloak; women a fancy dress, shoes, feathered hat or bonnet, cloak | |
| merchant | fancy shirt, long pants, surcoat (women a plain dress), shoes, wide-brim hat | |
| crafter (blacksmith) | full apron, shirt, long pants, boots | smith's hammer |
| crafter (tailor) | dyed fancy shirt, long pants and doublet, shoes | sewing kit |
| crafter (carpenter) | shirt, long pants, full apron, boots | saw |
| crafter (tinker) | shirt, long pants, half apron, shoes | tinker's tools |
| crafter (bowyer) | shirt, long pants, tunic, boots | fletcher's tools |
| miner | shirt, long pants, thigh boots, bandana, full apron | pickaxe |
| builder | shirt, kilt or long pants, boots, straw hat | hatchet |

Hues come from the bot's serial, so they survive restarts: dye-tub hues for clothes, neutral
hues for work clothes and footwear, natural colour for armour, weapons and tools.

A worker holds the tool for the work it is doing, as a player swaps tools: a smith short of
ingots takes up a pickaxe at the mine and its hammer again for everything else. The tool in
hand is put in the pack, not deleted, and taken out again next time. The free outfit tool is
for show only: a crafter crafts with a real tool it bought, and chops with a real axe it
bought (see [Crafters](jobs.md#crafters)); while it works, that tool is in its hand and the outfit tool in its
pack.

**When.**

- A new bot is dressed when it is created.
- Existing bots get their outfit once after an upgrade (`OutfitVersion` in `bots.json`): 25 a
  second, each only while no player can see it, and a ghost when it is alive again. That pass
  deletes worn, movable plain clothes (`Shirt`, `LongPants`, `Shoes`) and moves any other worn
  movable item to the pack; the pack and bank are not touched.
- After any resurrection (its own revive, staff `[res`, a healer, an ankh or a spell) a bot wears
  its death robe, and its outfit goes back on, with any missing pieces, when it reaches its corpse
  or a little later (`deathRobe`, see [Death](death-and-fights.md#death)). With `deathRobe` off, only
  missing pieces are given, at once, and the death robe that resurrection made is removed.
- Staff can re-dress a bot (or all of them) for free with `[BotOutfit` or the `[Bots` panel: it
  gets the outfit for its current skills and Str at once, upgrade pieces included, and never
  re-rolls its level.

**Upgrades.** The first outfit is free. When an adventurer's or mage's skills reach a new
level, it notes the better pieces (`OutfitWanted` in `bots.json`; `[Bots` shows them) and buys
them one at a time, chest and legs first, from the nearest NPC shop that sells them within
`vendorSearchRange` of its home; a piece no shop there sells waits while it buys the rest. When
none of them is sold there, it travels up to `maxWorkDistance` for the first one (only
weaponsmiths sell a war fork; some towns have no armourer). It pays
the shop's price from its pack, then its bank, and only if it keeps its gold reserve. The new
piece goes on at once, and the old piece is deleted (never sold back, since it was free).
Without enough gold, or with no shop in reach, it keeps its old pieces and tries again ten
minutes later. With `Shardfolk.Mind`, bots train for the next level by themselves over days, and save
for its pieces first (see [Goals](../Shardfolk.Mind/README.md#goals)). Party companions gain skills from fights (see [Growth](../Shardfolk.Parties/README.md#growth)) and notice a new
level right away. They do not shop on their own while in a party: with
`shardfolk.parties.companionUpgrades` on they buy while their master waits in town and the shop
is close (see [Shopping in town](../Shardfolk.Parties/README.md#shopping-in-town)), by the same
rules; otherwise after they leave the party. Any other bot notices a new level at its next shopping decision, for example after a GM `[set`:
that is when its current plan ends (an adventurer in a dungeon finishes its fight there and
heads back first). A bot that gets stronger notes the pieces it was too weak for at its tier.
`[BotOutfit <name> show` says what it wants and when it will shop; `[BotOutfit <name> shopnow`
sends it at once.
A fighter whose best weapon skill changes at the same level (staff `[set`, growth) buys the
weapon for its new skill and keeps the rest; a two-handed weapon replaces both the weapon and
the shield.
`[BotStats` counts dressing, re-rolls, pieces given and bought, the gold spent on them, and the
items bots wear.

With `outfits` off, new bots get plain blessed clothes and `[BotOutfit all` puts every bot back
in them; turning it on again dresses each bot once more.
