# Shardfolk.Market (add-on)

A market between players and bots: every traded item type has a market price that follows
trades with players, players buy from and sell to bots through real secure trades, and
crafter and merchant bots save up for a shop house and keep a player vendor in it. No ModernUO
patch; works with or without the other add-ons.

## The golden rule

Every price a bot pays or asks is strictly between what NPC shops pay players for those
goods and what NPC shops charge players for them. Buying from an NPC to sell to a bot, or
buying from a bot to sell to an NPC, never pays.

- An item type is traded only if some NPC shop sells it (the ceiling: the cheapest NPC price)
  and NPCs pay less for it than they charge (the floor: the best NPC buy price, 0 if no NPC
  buys it). Types NPCs sell for no more than they pay, and types no NPC sells (logs, most
  crafted goods), are never traded. Prices come from the shard's own shop lists, read once
  at start-up. While a faction town has cut its NPC prices (a negative town tax), the ceiling
  is that town's lower price.
- The check is on the whole deal: 100 iron ingots that NPCs buy at 4 and sell at 5 go for 401
  to 499 gold. A lot too small to fit two whole prices strictly inside (one ingot) is not
  traded at all.
- What NPCs pay for the actual goods counts too: an exceptional or magic item is never sold
  for less than an NPC would pay for it.
- Bots buy at `spreadPercent` below the reference price and sell at `spreadPercent` above it, and
  whatever the reference does, no bot pays more than the middle of the NPC prices or asks less
  than it. That line does not move with trades, so buying from one bot to sell to another, or
  the other way round, never pays: not in one lot or many, not with several characters, and not
  by waiting, at any `swingPercent`, `spreadPercent` and `trendUnits`.

## Market prices

Each traded type's reference price starts in the middle of its NPC floor and ceiling, and
moves with the last 7 days of trades between bots and players, by up to `swingPercent`: bots
selling to players pushes it up, bots buying from players pushes it down (so dumping goods on
bots lowers what they pay). `trendUnits` units traded one way move it half of `swingPercent`, and
three times as many three quarters of it, so a few trades barely move it; it never leaves the NPC bounds.
A lot is priced with its own effect on the reference included: a big lot costs more each to buy,
and fetches less each, than a small one, and splitting it up changes little.
Trades between bots (a bot buying at a bot's shop) do not count.

Bots buying at player vendors pay at most the market bid for a traded type. They leave magic
items there, of any type: the market's prices don't count magic. Dyed or exceptional goods they do
buy. (For any item, with or without this add-on, the core never pays the NPC price or more.)

`Data/Shardfolk/market.json` holds the trade history, the goods merchants bought and each
bot's shop; it is written with every world save and at shutdown (crash-safe, previous file
kept as `market.json.bak`). It is runtime data: never commit it. ModernUO reuses serials, so at
start-up a bot's bought goods are dropped if the bot was created after the file's `SavedAt`, and
its shop if the vendor is not its own; a file without `SavedAt` (before 2.11.0) keeps everything.

## Trading with players

Near bots, a player says what they want:

| Line | Meaning |
|---|---|
| `wts 100 iron ingots` / `wts iron ingot 100` | The player wants to sell; one bot that needs them offers its bid. The amount goes before or after the item, which may be singular or plural. |
| `wtb 20 black pearl` / `wtb bandages` | The player wants to buy; one bot that has them offers its ask. The amount is 1 when left out. |
| `deal` / `yes` | While the offer is open (30 s from when it is said): opens a secure trade with that bot. With no offer open, the bot that answered in the last 2 minutes says why (its offer ran out, or it made none); a bare `deal` with no market talk at all gets a short reply from the nearest bot. |
| `how much?` / `what's your price` / `what would you pay` | Within 2 minutes of a bot answering the player's wts/wtb, about that same item and amount: the bot offers again at its price (its ask after its Greed with `Shardfolk.Mind`, or its bid), a real offer `deal` accepts. |
| `50 a board` / `50 each` / `400 for the lot` / `how about 45?` | A counter-offer, in the same 2 minutes. The bot's price does not move: it answers with a canned line saying how the two compare ("Can't go that low.", "No need to pay that much.", "Can't pay that much.", "I'll pay more than that.", "That works.") and offers again at its own price. "each", "per", "apiece" or "a board" mean per item; "total", "for the lot" or "for them" mean the whole lot; a bare number is read whichever way is nearer the bot's price. |
| `who has anything for sale` / `what are you selling` / `anything for sale?` / `who sells iron ingots` | Up to 3 bots within 8 tiles that can sell to the player now answer, nearest first. The nearest opens a real offer for its first goods at once, so "deal" takes it: "40 iron ingots for 199 gold. (say deal)". The others say what they carry and their ask: "I've got 40 iron ingots for 199 gold (about 5 each). Say wtb 40 iron ingots." (a second kind of goods is added with "and"). A bot whose own unasked offer to that player is still open says nothing more, and after the answer no bot offers to that player unasked for 5 minutes (the same wait as after an unasked offer). With an item named, only that item. If none can, one bot says "Nobody nearby has anything to sell right now." A line that starts with "I", "I'm" or "we" (the player's own goods) is not taken. |

With `Shardfolk.Mind` and its `questions` setting on, two of these lines are shared with
[its answers](../Shardfolk.Mind/README.md#questions-about-the-world). "How much is a katana?" is price talk
only if the player's wts or wtb of the last 2 minutes was about katanas; about any other item a bot says what
the shops ask, which is no offer. "Who sells katanas?" is answered as above while a bot nearby can sell some;
if none can, a bot names the nearest shop. "How much?" with no item named is always price talk. No line gets
two answers.

With `Shardfolk.Mind` installed, a player may also ask one bot in plain words, by name or while
talking with it: "Bob, sell me 50 boards" is a wtb to Bob and "Bob, buy my hides" a wts, with the
same prices, limits and trade window. Without an amount the bot asks "How many boards?" and takes
the number as the answer (for 60 seconds). A bot with none of the goods names the nearest bot shop
that stocks them; it offers to lead the player there if it may walk that way, else it gives
directions. These lines are always canned.

With trading on, every line starting with wts or wtb is the market's: it never goes on to the
core's chat or the LLM. A bot answers it with an offer, or the real reason there is none ("Nobody
here is buying black pearls right now.", "1 iron ingot is too small a lot to price between NPC
prices. Make it 3 or more.", or how to say it, for a line it cannot read). A bot that would deal but is
waiting for, following or leading another player (`Shardfolk.Mind`) does not trade meanwhile and says so
in a canned line ("I'm with Lacey just now."), unless another bot nearby can take the line. Questions about what
is for sale, and price questions and counter-offers in the 2 minutes after a wts/wtb, are the
market's too, always with canned lines. Other talk about trading still goes to chat; there the
add-on's prompt text tells the LLM that the bot cannot agree prices or meeting places in chat,
must not say what it has for sale, and should send the player to `wts`/`wtb`. A chat reply that
still claims goods the bot cannot sell ("I have some boards", "I might have boards for sale", or
"I have plenty for sale" from a bot with nothing to sell) is dropped for a polite no; a reply that
denies having them ("I'm out of boards") is kept.

Goods a bot has offered or named to a player are kept for them for `holdGoodsMinutes` (8 by
default): the bot does not take them to an NPC shop or list them in its own shop meanwhile, so a
player who walks over to buy still finds them. The bot can still sell them to any player.

An offer names the count and the total gold and ends with "(say deal)", e.g. "I'll pay 172 gold
for 40 iron ingots. (say deal)". A bot that needs, or has, fewer than asked offers that many
instead ("I only need 40."). The market decides the item, count and price. With the LLM on, the
bot's own voice phrases offers, thanks and refusals (through the core's usual request and reply
filter); the phrasing is used only if it has exactly the plain line's numbers (none missing, none
added) and, for an offer, the item, and does not ask the player's price ("name your price", "make me
an offer") or end in a question the plain line does not ask; else the plain line. "(say deal)" is
always added after it.
Numbers may be digits ("112gp", "112 coins") or words ("fifty", "a hundred and twelve"); any number
not in the plain line ("no one" counts as 1) means the plain line. With every LLM slot busy the
plain line is said at once; LLM off, failed or slower than `llmWaitSeconds`: the plain line. An
offer's 30 s start when it is said. With `log` on (or `[BotMarket log on`) every line is logged
with its source, `llm` or `canned (reason: ...)`: `llm off`, `backing off`, `busy`, `timeout`,
`failed`, `filtered` (the core's reply filter dropped it), `echo`, `missing count`, `missing gold`,
`missing number N`, `extra number N`, `missing item`, `meta text` (talk about the reply, such as
"Let me play Lacey's role:"), with the LLM's own text when it was not used. When no bot takes a
wts or wtb, the log also has each bot in earshot and why not (too far, in another deal, demand
met, does not use it, restarts used up) and the player's own hourly gold left and sell-back rule.

From its offer until the deal completes, is cancelled or runs out, the bot stands still (its job
paused) facing the player, and it says why a deal ends: "Too slow, friend." when the offer (30 s)
or the trade (60 s) runs out, "Changed your mind?" when the player walks away, hides, logs out or
dies. Offers come only from a bot within 8 tiles, the distance an offer lasts. After a completed
deal the bot stays put while it thanks the player and 8 s more (`llmWaitSeconds` + 8 s), so a
quick wts or wtb for the rest still finds it there.

A player who closes the trade window (and is still within 8 tiles) can try again, as with a
player: the bot stays put for 20 s
and asks "Want to try again? (say deal)". "deal" opens the same deal (same count and price,
checked again against the NPC bounds, its goods or purse and the hourly caps), or a fresh wts or
wtb from that player starts a new one; after 20 s it says "Another time, then." and goes back to
work. Each player gets 3 such restarts from one bot in 10 minutes; at the next cancel the bot
declines politely, leaves, and takes no new deal from that player until the 10 minutes are up
(other bots still do). A cancel is no sale: it never starts the 24-hour rule below. A trade
cannot be changed once goods are in (as between players): cancel and redo it.

The goods may be put in as several stacks; they count together, and every stack must pass the
same checks. A bot whose pack is one item short of full asks for them as one stack: ModernUO
checks a pack's item count for each stack it adds, even one that joins a stack already there,
and drops what does not fit at the bot's feet. The same goes for the gold a player pays for a
bot's goods: with a nearly full pack the bot asks for it as one pile. Every ending frees both the bot and the player at once, so a new wts or wtb works
straight away. An offer a bot made unasked lapses without a word.

One bot answers (a bot named in the line, else the bot the player is talking with, else the
nearest one that can deal). What bots buy: crafters their trade's materials (up to 500 held),
mages reagents, adventurers and mages bandages, merchants what is on their want list. What
bots sell: what they made (crafters), iron ore and ingots (miners), what they bought from a
player or at a player vendor (merchants; never a magic item). Non-stacking goods go one at a time. Now and then a crafter, miner or merchant
with goods to spare offers some to a player standing close by, by its Chattiness (at most one
such offer per bot every 15 minutes, and per player every 5).

In the trade window the bot puts in exactly its side (the goods, or the gold) and accepts
only once the player has accepted with exactly theirs: gold coins for the price (no account
gold, nothing else; more than the price only as a [tip](#friends-and-grudges)), or the goods of the offered type, amount, hue and quality (several
stacks are fine). It buys only plain goods: hue 0, ordinary material (iron, regular leather or
wood), regular quality, no magic (properties, skill bonuses, resists, slayers, the old magic
levels), full hit points, not blessed, insured, a quest item or a container. Everything is
checked again in the same moment the trade completes. A bot's pack must have room for what it gets.

The trade is cancelled, and each side gets its goods back, when it runs over 60 s, the bot's
side changes, either trader dies, is deleted or hides, the player logs out, opens another
trade, goes more than 8 tiles away or changes facet. A player who died gets their side in
their corpse; a bot that died keeps its side (gold it put in goes back to its bank), so a bot
killed mid-trade never drops its stake as loot. A bot deals with one player at a time and a player with one bot. Each bot, and
each player, moves at most `tradeGoldPerHour` gold in trades an hour. A player who bought a
type from a bot cannot sell that type to a bot for 24 hours. A crash or restart mid-trade
returns both sides: the player's at their next login, the bot's at start-up (by the core, so
also with this add-on off).

### Friends and grudges

With `Shardfolk.Social` and its `standing` on, a bot's prices and manners depend on the player:

- **A friend** (standing 40 and up) pays less when the bot sells: `friendSpreadPercent` (25) percent of the
  plain gap between what bots pay and ask, which is twice `spreadPercent` of the lot's middle price. That is
  about 4.5% off the normal ask, the same for every friend, and in proportion a little less on big lots, whose
  own gap is wider. It comes on top of a generous bot's own discount (Greed), and never takes the price below the lowest ask
  (see the golden rule). The offer, the answers to counter-offers, "who has anything for sale" and the
  trade all use that price. What the bot pays is the same for everyone, and so are bot shops' prices.
- **A grudge** at `grudgeRefuseBelow` (-50) or below ends trade: "I don't trade with you.", no unasked
  offers, and an open offer or trade is called off.
- **Tips.** When a player accepts with more gold than the price, the bot asks "That's 200 over. Is the rest
  for me?" and takes the player's accept back. Accepting again makes it a gift; cancelling returns
  everything. The tip goes to the bot's bank, counts toward both sides' `tradeGoldPerHour`, and does not
  touch the market price. Without a standing, only the exact price is accepted.

### LLM timing

An offer waits `llmWaitSeconds` (default 4) for the LLM's wording, then uses the canned line;
with every LLM slot busy it uses the canned line at once. A slow or one-at-a-time LLM server
(KoboldCpp on a CPU: about 5-10 s per short reply) needs it raised to about 10-12, at the cost
of a pause before each offer. `[BotMarket test <bot>` shows the LLM's reply time, and with
`log` on the log shows `canned (reason: timeout)` when the wait is too short. The 30 s offer
clock starts only once the offer is said.

## Bot shops

A crafter or merchant bot that owns a house, and has goods to sell, places one player vendor
inside it, while its facet has fewer than `shopsPerFacet` bot shops (its house is made public
if it was not, so players can reach the vendor). About every 20 minutes the bot walks home
and tends it:

- **Wages**: keeps 3 days of the vendor's charge on it, paid from the bot's own bank. A bot
  that cannot pay loses its vendor as a player would (ModernUO puts the stock and the vendor's
  gold in the house's moving crate); at its next visit the bot takes them back: the gold to its
  bank, the goods to its pack, else its bank box. A new shop needs 180 gp in the bot's bank
  (3 days of the smallest charge), so a bot that could not pay does not reopen at once.
- **Takings**: everything above the wages goes to the bot's bank.
- **Shop fee** (`shopFeePercent`, off by default): that share of what was sold since the last visit
  disappears from the takings first, never from the wages. Prices stay the same, so buyers pay
  nothing extra. Sales are known from the bot's last visit, so what sold before a restart, and has
  not been collected, is free. Trades from hand to hand have no fee.
- **Stock**: at most 12 listings, only its own goods (made by it, or bought, for a merchant,
  no more of a stacking type than it bought), priced at the bots' asking price for that lot
  and repriced each visit. A listing that can no longer be priced, or a magic item in a merchant's
  shop, goes back to the bot's pack; with no room there it stays on the vendor, not for sale.
- **Orders**: with `Shardfolk.PvP`, a crafter first makes the armour and weapons killers near its shop
  lack and can pay for, if it earns by it: at most two of a kind. What bots buy there does not count
  in the market's history as sold to a player.
- Sales count in the market's history as bots selling to players.

Each visit is logged: listings sold since the last visit, wages paid, takings banked, listings,
and the gold on the vendor. `[BotMarket shops` lists every bot shop.

A deleted bot's shop is removed with its stock and takings.

### How a bot gets its shop house

A crafter or merchant with no house, and with goods to sell, saves up for one:

- **Price**: `shopHouseCost`. It goes for a plot once it has that, plus the 180 gp for wages and
  its own gold reserve (a quarter of its starting gold).
- **Saving**: until then it buys no outfit pieces, nothing from player vendors or players, and no
  materials just to practise. It still buys what it needs for work that pays.
- **Who saves**: on each facet at most as many bots as there are free shop slots (`shopsPerFacet`
  less the crafters and merchants with a house there), the richest first. One that gains nothing
  in 2 hours of running (time paused by `pauseWhenEmpty` does not count), or has the gold but
  nothing to sell, gives its place to another and may try again 6 hours later. So does one with no
  plot near its home (a small island may have none). `[BotWatch` and `[BotMarket shops` say why.
- **Plot**: the nearest within 120 tiles of its home that ModernUO's placement rules allow, joined to
  its home by road (through doors it may open; never on an island), and more than 10 tiles from any
  waypoint (more for a bigger house). No `BuildSite` waypoint is needed. It walks there, pays and places the house. The gold is taken
  only if the house stands. The shop opens at once.
- **Size**: once it has enough for a small house, the bot settles on that or holds out for a bigger
  one. The price follows ModernUO's deed prices, with `shopHouseCost` for a small house:

  | House | Times `shopHouseCost` | At the default |
  |---|---|---|
  | small (7x7) | 1 | 10,000 |
  | small tower (8x7) | 2.02 | 20,205 |
  | two-story villa (11x11) | 3.12 | 31,164 |
  | two-story house (14x14) | 4.39 | 43,926 |

  It considers a bigger one only with at least half its price in hand, and goes for it the more
  often the more it has: about 1 in 5 with half, 3 in 4 with all of it. With no plot for it near
  home, or no gain in 2 hours, it takes a small one after all. A bot that holds out opens its shop
  later.
- **Kind of house**: each bot has its own, always the same. Small: stone and plaster, fieldstone,
  small brick, wood, wood and plaster, thatched roof, stone workshop or marble workshop.
  Two-story: wood or stone and plaster.
- The house never decays and gets a name ([Bot houses](../docs/install.md#bot-houses)).

Keep shop houses off a facet with `shopHouseFacets`; what already stands there stays. Merchants
get goods only from players (`wts`, player vendors: bot shops ask more than bots pay), so few of them
will save. How long the first shop takes depends on what the crafters earn: with the default price
and 1,000 bots, about 8 to 10 hours with bots running, for a well-placed tinker or bowyer.

The log has a line for each house bought (`bought a shop house for N gp at ...`), and at most
one an hour per facet when a bot finds no plot (`no plot for a shop house within 120 tiles of ...`).
`[BotMarket shops` shows the slots used, houses with no shop yet and who is saving; `[BotWatch`
shows one bot's progress.

### Moving to a bigger house

With `shopUpgrades` on, a crafter or merchant whose shop works, and whose house has stood
`shopUpgradeDays`, saves for the next size in the table above:

- **Price**: the difference between the two sizes, e.g. 10,205 gp from a small house to a small tower
  at the default. It goes for a plot once it has that plus its gold reserve. Nothing is paid back
  for the old house.
- **Who saves**: at most 2 per facet, first come, first served, and only bots with goods to sell and
  no other goal (`Shardfolk.Mind`) at the time. They take no place from bots that save for their
  first shop. The two hours without gain and the 6 hours of rest are as above.
- **The move**: at the plot the bot builds the new house, finds a spot for its vendor, pays, and
  moves the vendor with its stock, prices and gold. Then the old house comes down. If anything
  fails, the bot keeps its old house, its shop and its gold. With no plot it stays where it is.
- **What stops it**: a player in sight of the old house or a player's character or pet in it, and
  anything in it that the end of the house would destroy or that may be somebody else's:
  locked-down or secured things, add-ons, a rental contract, a barkeeper, another vendor, goods in
  its moving crate the bot has no room for, things on its floor. The bot looks again every 10
  minutes and rests after 2 hours of that.

`[BotMarket shops` shows for each shop owner the next size, what it costs, and what the bot waits
for.

## Settings (`shardfolk.market.*`)

| Key | Default | Meaning |
|---|---|---|
| `enabled` | `true` | Off = the add-on does not register; bots buy at player vendors by the core rules only. |
| `swingPercent` | `30` | How far (0-90 %) the last 7 days of trades with players move a reference price from the middle of its NPC prices. |
| `trendUnits` | `200` | How many units traded one way in those 7 days move the price half of `swingPercent` (at least 10). Higher = prices react less, to big lots too; up to 2.14.0 it was fixed at 50. |
| `spreadPercent` | `10` | Bots buy this much (1-45 %) below the reference price and sell this much above it. Prices stay strictly inside the NPC bounds either way. |
| `tradeWithPlayers` | `true` | `wts`/`wtb` offers and secure trades with bots, and bots' own offers. |
| `tradeGoldPerHour` | `5000` | The most gold one bot, and one player, moves in trades between players and bots in an hour. `0` = no limit. |
| `botShops` | `true` | Crafters and merchants buy a shop house and keep a player vendor in it. Off: no new houses, and existing shops are not tended. |
| `shopsPerFacet` | `20` | The most bot shops on one facet, shop houses with no shop yet included. |
| `shopHouseCost` | `10000` | What a crafter or merchant pays for a small shop house (0-1,000,000); bigger ones cost 2 to 4.4 times this (see [How a bot gets its shop house](#how-a-bot-gets-its-shop-house)). Builders pay `shardfolk.houseDeedCost`. |
| `shopHouseFacets` | (empty) | Facets bots buy shop houses on, comma-separated, e.g. `"Trammel,Malas"`. Empty = every facet bots live on; `none` = nowhere. A name that is not a facet is logged at start-up and ignored. Existing houses and shops are not affected. |
| `shopUpgrades` | `true` | Bots with a shop save up and move it to the next bigger house (see [Moving to a bigger house](#moving-to-a-bigger-house)). |
| `shopUpgradeDays` | `7` | Real days a shop house stands before its bot saves for a bigger one. |
| `shopFeePercent` | `0` | This much (0-50 %) of what a bot's own shop sold disappears from its takings. 0 = off. |
| `llmWaitSeconds` | `4` | With the LLM on, how long a bot waits for it to phrase an offer, thanks or refusal before saying the plain line (0-20; 0 = always the plain line). All LLM slots busy: the plain line at once. |
| `holdGoodsMinutes` | `8` | Goods a bot has offered to a player (a wtb offer, a price answer) or named in an answer to "what's for sale" stay in its backpack this long, renewed by each new offer: its NPC sell trips and its shop leave them alone (0-60; 0 = off). `[BotWatch` shows what it keeps. |
| `log` | `false` | Log every market line a bot says with its source (`llm`, or `canned` and why) and the LLM's text when not used. `[BotMarket log on\|off` switches it until restart. |

Out-of-range values are clamped. All are read at start-up.

## Commands

| Command | Access | What it does |
|---|---|---|
| `[BotMarket` | GameMaster | The settings, open offers and trades, trades since start-up, bot shops, and the item types traded in the last 7 days (most traded first): NPC floor and ceiling, reference, bid and ask for a lot of 100 (1 for goods that do not stack), units bots bought and sold. |
| `[BotMarket <item> [amount]` | GameMaster | Any traded item type, with or without trades: what NPC shops pay and charge, the market reference and the last 7 days' trades (or "no trades"), then what bots pay and ask for a lot of that amount, the lowest ask a generous bot makes (with `Shardfolk.Mind`), and what NPCs would pay for the lot (or why it is not traded). |
| `[BotMarket test <bot name>` | GameMaster | A sample offer from that bot (something it needs, else its own goods): the canned line, the LLM's line with how long it took (no time limit here), and which a real offer would use and why. Nothing is offered. |
| `[BotMarket log [on\|off]` | GameMaster | Shows, or switches until restart, the market line log (`shardfolk.market.log`). |
| `[BotMarket shops` | GameMaster | Every bot shop: its owner and trade, the names on its sign and vendor (a player can ask the way by any of these), what kind of house it is in, where its vendor is, listings, the gold on the vendor and its daily charge, and the bot's bank. Then the shop houses per facet, those with no shop in them yet, each bot saving for one with its gold so far, and the shop owners that could have a bigger house, with what they wait for. |
| `[BotMarket shop <bot name>` | GameMaster, `shardfolk.devCommands` | Testing: gives a crafter bot a shop now. Its kind of 7x7 house on the first spot near its home the normal placement rules allow (if it has none), a few goods of its own craft (if it has none), enough bank gold for the 180 gp a new shop needs, then it is moved into its house and tends at once. |
| `[BotMarket tend <bot name>` | GameMaster, `shardfolk.devCommands` | Testing: moves the bot into its house and tends its shop now (wages, takings, stock), and shows what it did. |
| `[BotMarket tend <bot name> payday` | GameMaster, `shardfolk.devCommands` | Testing: one pay day of the bot's vendor, now, through ModernUO's own pay code; run it again for the next day. It shows the outcome: paid (and what the vendor still holds), or quit unpaid, with what came back to the bot from the moving crate and whether anything new lies on the floor. |
| `[BotMarket upgrade <bot name>` | GameMaster, `shardfolk.devCommands` | Testing: a bot with a shop saves for the next size of house from now on, whatever `shopUpgradeDays` and its other goals say. Everything else applies, and it needs the gold. Says why if it cannot. |

`[BotStats` gets a Market line: trades and gold since start-up, cancelled and open trades, bot shops, shop houses bought since start-up, bots saving for one, shops moved to a bigger house, and bots saving for that with the price.
