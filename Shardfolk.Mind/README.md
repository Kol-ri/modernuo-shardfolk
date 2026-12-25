# Shardfolk.Mind (add-on)

Bots get lasting personalities that shape both what they say and what they choose. No ModernUO
patch; works with or without the other add-ons.

## Traits

Each bot has four traits from 0 to 100, with 50 as neutral:

| Trait | Low | High | Where it comes from |
|---|---|---|---|
| Warmth | grumpy | friendly | rolled by Mind |
| Greed | generous | greedy (tight-fisted) | rolled by Mind |
| Nerve | cautious | brave (bold) | rolled by Mind |
| Talk | quiet (curt) | talkative | the bot's `Chattiness`, unchanged |

The core keeps Warmth, Greed and Nerve in `bots.json` (`Warmth`, `Greed`, `Nerve`, `TraitsRolled`),
next to the rest of the profile. A profile without them loads as neutral.

- **Existing bots** get their traits once, at the first start-up with Mind. They come from words in
  the bot's persona plus a spread fixed by the bot's serial. Strong words: "gruff", "arrogant" and
  "blunt" lower Warmth, "friendly", "polite" and "chatty" raise it; "haggles" and "shrewd" raise
  Greed; "battle-scarred", "confident" and "veteran" raise Nerve, "nervous" and "newcomer" lower
  it. Common, mild words ("complains", "superstitious", asking where to find a bargain) move a
  trait only a few points. Words are measured against the average persona of all bots, and their
  pull is capped at 20 points, so a common word does not tip the whole population: friendly and
  grumpy, greedy and generous come out roughly even. The persona text is not changed. The log
  says how many bots were given traits.
- **New bots** get a random temperament before their job is rolled. A brave temperament makes an
  adventurer or mage up to 1.5 times as likely, and a cautious one a crafter, miner or merchant.
  The traits are then fitted to the job: Warmth and Greed stay roughly centred on 50 in every
  job, while Nerve leans by job (for example, a miner's stays between 15 and 65).
- `[BotMind <name> reroll` rolls a bot's traits again, from its persona and a fresh random spread.

## What the traits change

Every change scales with `traitSpread`. A trait at 50 changes nothing.

| Trait | Choices (core decision points) | Speech |
|---|---|---|
| Nerve | Flees at `fleeHealthPercent` minus up to `nerveFleeRange` points when brave, plus as much when cautious. `fleeDanger` and `huntMaxDanger` up to 25% higher when brave or lower when cautious, so a brave bot stands up to and hunts stronger creatures. All read once, when a fight starts or a hunt is looked for. | "bold" / "cautious" in the prompt |
| Warmth | Greet chance (its Chattiness) up to 50% higher when friendly, lower when grumpy. | Warm or gruff canned greetings, thanks, farewells, general replies and polite no's (at 65 and up, or at 35 and below; between those the core's own lines). "friendly" / "grumpy" in the prompt. A grumpy bot's idle emotes are grunts and scowls. |
| Talk | Hangout and stroll time up to 40% longer when talkative, shorter when quiet. | "talkative" / "curt" in the prompt. A quiet bot shrugs and nods; a friendly, talkative one waves and hums. |
| Greed | Gold spent at player vendors per hour (`vendorSpendPerHour`) up to 40% lower when greedy, higher when generous. With `Shardfolk.Market`, a generous bot asks less when it sells (see below). | "tight-fisted" / "generous" in the prompt |

The prompt line goes in the stable part of the bot's LLM prompt, right after its persona, so the
LLM server keeps it cached: "Your manner: grumpy, curt, cautious." A bot that is middling in
every way gets no line. It is trimmed only after the memory notes and the context.

**Prices (with Shardfolk.Market).** A bot with Greed below 50 takes up to half of its margin
off when it sells: its asking price moves from the market ask towards the middle of bid and ask,
never below the middle plus 1 (nor the bid plus 1). It stays inside Market's spread and so
inside the golden rule: strictly above what NPCs pay, strictly below what they charge. Greed 50
and above asks exactly what Market asks, and what bots pay (the bid) never changes. Buying from a
generous bot and selling to another bot still loses money.

With `shardfolk.mind.personality` off, or without this add-on, every bot acts neutral and Market
prices are unchanged, even if `bots.json` still holds traits.

## Requests: words become deeds

A player can ask a bot for something in plain words, by its name ("Bob, wait here please") or while
talking with it. Rules read the line, not the LLM: whole phrases at the start of the line, once the
name and polite words are off, so "I will wait here for Ann" or "don't follow me" ask nothing. The
bot does it, or says no and why. It says yes only once it has started, and every such line is
canned, in its own manner (warm, neutral or gruff). Any other line goes on to chat as before.

| Ask | What the bot does |
|---|---|
| "wait here", "stay here", "wait for me" | Stands there for `waitMinutes`, counted again while the player is within `hearingRange`, 30 minutes at most. Then it goes on with its work where it stopped. |
| "follow me", "come with me" (also "follow me to the bank") | Follows the player for `followMinutes`, inside guarded regions only. |
| "take me to the bank", "show me the way to Minoc", "lead me to Briar's shop" | Leads the way on foot and waits whenever the player is more than 10 tiles behind. Places: the bank, a healer, an NPC trade ("a tailor", "the blacksmith", "the inn"), a bot's shop by its owner's name, the name on its sign ("Needle and Thread") or its trade ("the tailor's shop") (with `Shardfolk.Market`), a town, a dungeon's entrance, or any named waypoint. The time limit is the length of the road plus some slack, 10 minutes at most. |
| "I'm looking for the bank", "where's the bank?", "how do I get to Minoc?", "which way to the inn?", "show me the healer" | Leads the way too, or, if it cannot or will not just now, says where it is. With "can you take me?" added it is the row above. If the bot knows no place of that name, the line is chat ("where's my sword?", "looking for leather"). |
| "go away", "leave me alone" | Walks 10 to 20 tiles off. For 30 minutes it does not greet that player or offer them goods, and answers them only when named. Never refused by mood. |
| "what are you doing?" | Says what it is really doing. |
| "sell me 50 boards", "buy my hides" | With `Shardfolk.Market`: a real offer (see its README). |
| "join my party", "come hunting" | With `Shardfolk.Parties`: joins as a companion, if it would accept an invitation. |
| "stop following me", "you can go", "never mind" | Ends what it is doing for that player. |

**Where it will go.** Every step is checked. The bot never leaves the guards on request, with two
exceptions: a bot's shop up to 25 tiles outside them, and a dungeon's entrance, if the dungeon is
rated, below what the bot would hunt in itself, and not marked dangerous. It never goes inside a
dungeon. Another town is only led to if the whole road there is guarded. When it refuses for
distance or danger it gives real directions: "that's too far for me to walk. Despise? East, about
650 paces, past Yew bank."

**When it says no.** While it fights, flees, trades, is a companion or is doing something for
someone else; when the player already has `requestsPerPlayer` bots busy; and by nature: a grumpy
bot (Warmth 35 or less) may refuse to wait, follow, guide or party up, a cautious one (Nerve 35 or
less) anything outside the guards. The chance is 25 to 75 percent, scaled by `traitSpread`, and the
answer stands for 10 minutes, so asking again does not help.

With `Shardfolk.Social`, the bot's [standing](../Shardfolk.Social/README.md#standing) for the player
counts too, as it is at that moment: a grumpy bot does not refuse a friend (a cautious one still
refuses what is dangerous), and one with a grudge (-20 or below) answers every request with "Get
lost.", except "go away" and ending what it is already doing.

**When it ends.** At once and without a word when the bot is hurt or attacked. Also when the player
is 30 or more tiles away (following and guiding), logs out or dies, or when something else takes the
bot (a trade, a party). Nothing about requests is saved.

`[BotWatch` shows the request a bot is on, and `[BotStats` counts requests by kind, what became of
them and how they ended.

## Questions about the world

A player near a bot can ask what it knows. One bot answers: the one named, else the one the player is
talking with, else the nearest that is free. Rules read the line and the answer is canned, in the bot's
manner; the LLM is not asked. A bot with a grudge (see Requests) says "Get lost."

| Ask | The answer |
|---|---|
| "which dungeon suits me?", "where should I hunt?" | The best match for the asking player's own strength among the dungeon waypoints on the facet, and the way there. Not one marked dangerous. |
| "is Despise dangerous?", "how dangerous is Shame for me?" | How the place measures against the player, and whether bots died there lately. A dungeon with no rating: nobody knows how bad it is. If the bot knows no such place, "is fishing dangerous?" is chat. |
| "who sells boards?", "where can I buy a katana?" | The nearest NPC shop with it in stock, or a bot's shop (with `Shardfolk.Market`), and the way there. With `Shardfolk.Market`, bots nearby that can sell some answer first. A seller outside the player's town is said to be: "nobody in Yew that i know of. Hadara the weaponsmith in Britain sells katanas. South-east, about 750 paces." Outside any town it is "near" the nearest town or waypoint; with none known the name is left out. |
| "how much is a katana?" | What the shops ask and pay, and what it goes for among bots and players (with `Shardfolk.Market`). Never an offer. |
| "any news?", "anyone died lately?" | What this bot saw or was told (see [Rumours](../docs/chat-and-llm.md#rumours)): a bot that died, a place that became dangerous, a bot's first shop, a strong creature slain, and where: in or near which place, else the facet. It says how it knows: "i saw it myself: ...", "Ann told me ...". After two tellings the names are gone. A player in it is named, or "you" if they are the one asking (`shardfolk.rumourPlayerNames`). With `shardfolk.rumours` off every bot knows what happened in the last 3 hours, and players are never named. "What happened to you?" and "what's new with you?" are chat. |
| "what time is it?", "when is it busy?" | The hour and the peak hour of the daily rhythm; with the rhythm off, only the time of day. |

What a bot does not know it says it does not know, so all this works on a map with no waypoints and no
vendors too. When the answer named a place, "take me there" within 90 seconds is a request to lead there,
with the usual limits.

Finding a vendor searches the map around the player once and remembers the answer for 10 minutes;
`[BotStats` shows how many searches there were and what they cost, and the questions by kind.

## Noticing players

With `notice` on, an idle bot within 8 tiles may remark on a player: something new they put on (what they
wore at login is not news; exceptional work gets a better word), a strong creature they killed, standing
still for `idleNoticeMinutes`. The chance is the bot's Talk. At a player's death one bot that saw it says a
kind word and where the healer is; after that only bots that can see the ghost speak to it. An emote
("\*bows\*") is answered with an emote or not at all, and is never chat.

A player gets at most one remark in `noticeMinutes`, whichever bot makes it and emotes included. Bots leave
alone staff, anyone hidden, and a player who is talking with a bot, trading or fighting. Friends hear warmer
lines; a bot with a grudge is cold or says nothing.

With `askPlayers` on, a bot on the friendly and talkative side (Warmth and Talk 50 and up; none with `personality` off)
within 5 tiles now and then asks something it has a reason to ask: the price of a thing it is saving for, a
dungeon nobody has rated or that is too much for it, or what the player wears. It never offers to buy. At
most one question per player in `askMinutes`, never in their first minute and never within a minute of a
remark. The player's answer is ordinary chat with that bot.

A timer looks at the online players every 5 seconds, not at the bots; `[BotStats` shows what it costs and
counts the remarks and questions. `[BotWatch` notes why a bot said nothing. Nothing of this is saved.

## Goals

With `goals` on, a bot works towards something over days, one goal at a time. Rules choose it when the
bot plans its next job, not the LLM. All times below are the bot's own running time: it stands still while
all bots are paused (`pauseWhenEmpty`), and while the daily rhythm has the bot logged out.

| Goal | Who | What the bot does | Reached |
|---|---|---|---|
| **Train** | adventurers, mages, crafters, miners | Learns its trade up to the next level: 55, 70, 85 or 100 in its main skill (journeyman, veteran, master, grandmaster). | when the skill has it |
| **Armour** | adventurers, mages | Saves for the [better pieces of its level](../docs/outfits.md): no player vendors and no lessons until it has them. | when the last piece is bought |
| **Dungeon** | adventurers, mages with Nerve 35 and up | One trip to a rated dungeon harder than any it goes to by itself. | when it did all its rounds there and is home alive |

A shop or a house a bot is saving for (`Shardfolk.Market`, builders) goes first: its own goal waits, and it
takes no lessons. Socialites, merchants and builders have no other goals. A bot in a party keeps its goal and
does nothing for it; what it learns there counts.

**Which goal.** Better pieces first, if it wants any. Then a harder dungeon, with a chance of half its Nerve
in percent if there is one for it. Else training, up to a lasting limit of its own: `goalAims` says how many
percent of the bots are content with the level they have, or want to become veterans, masters or grandmasters.
The limit is fixed by the bot's serial. A bot at its limit, or whose skill locks or caps leave no room, has no
goal. A goal that comes no nearer in 24 hours of running is dropped, and that kind is left alone for the next 24.

**Learning from work.** An adventurer or mage learns from each dungeon round no player watches, for the time
since its last round, 10 minutes at most. A round a player watches teaches it nothing extra: it fights real
creatures there and learns from those. From work alone the first level step takes `goalHoursPerLevel` hours,
the later ones up to twice that:

| Level step | novice to journeyman | to veteran | to master | to grandmaster |
|---|---|---|---|---|
| Hours at the default 20 | 20 | 27 | 33 | 40 |

A fighter learns its best weapon skill and Tactics together, a mage Magery and Evaluating Intelligence. Str or
Int rise in step, to where the next level's own range starts, so that its armour fits. A stat that cannot rise
does not hold the level up; the bot then wears the best its Str allows. Crafters and miners learn by the game's
own skill gain, as before; a crafter with this goal practises more (35% of its choices instead of
`crafterTrainPercent`), but only on items that also earn gold. Skill locks, skill caps and the stat total are kept to.

**Lessons.** At most once an hour a bot that trains walks to an NPC within `vendorSearchRange` of its home that
teaches its trade (60 or more in the skill; it need not know more than its pupil), listens, and pays. A trip
teaches up to one point in each skill that is behind, so a fighter can learn two. A point costs `lessonGoldPerSkill`
times the skill it has: 600 gold at 60. A trip never costs more than a tenth of the gold the bot has above what it
keeps, and one that would teach less than half a point is not made. At most half a level comes from lessons. One
teacher has one pupil at a time.

**The harder dungeon.** The target is the least dangerous of the rated ones in range that are too much for the
bot otherwise. For that trip only, it dares hunt `goalDungeonStretch` times its usual danger, but never what it
would flee from. However the trip ends, its usual limit is back at once. If it dies on the way it gives the goal
up, and after any such trip it makes no other for 24 hours.

**Told.** "What are you working towards?", "what are you saving for?", "what are you training?" and "any plans?"
get a canned answer in the bot's manner (with `questions` on). The prompt has a line for it ("Your goal: to become
a veteran of swordsmanship."), so the LLM knows it too. When a goal is reached the bot says so if a player is near,
and remembers it. A new grandmaster and a harder dungeon survived are news other bots tell ("any news?"), at most
one such item in 10 minutes.

A goal is kept with the bot in `bots.json`; a trip under way at a restart starts over. `[BotWatch` shows the goal,
and `[BotStats` counts goals by kind, the bots per level, goals reached and dropped, and the gold paid for lessons.
With `goals` off everything is as without them, and what bots have learned they keep.

## Commands

| Command | Access | What it does |
|---|---|---|
| `[BotMind <name>` | GameMaster | The bot's traits, persona, and the values they give it: when it flees, what it hunts, greet chance, hangout length and vendor spend, each next to its setting, and its prompt line. Every line starts with the bot's name ("Oda Oakley: Mind: Warmth 33, ..."). |
| `[BotMind <name> reroll` | GameMaster | Rolls its traits again (saved with the next world save). |
| `[BotMind <name> dungeons` | GameMaster | The 5 nearest dungeon entrances on the bot's facet: how dangerous each is for it, and whether it would lead a player there from where it stands, or why not (its mood aside). |
| `[BotMind <name> goal` | GameMaster | The bot's goal, how far it is, the level it stops at, and what it does next: when it takes a lesson and what that costs, or why it takes none. |
| `[BotMind <name> goal <train\|armour\|dungeon\|none>` | GameMaster | Gives it that goal, or says why it can't have it. `train` takes a bot past its own limit; `none` takes the goal away, and it chooses no other until you give it one or the server restarts. |
| `[BotMind find <friendly\|grumpy\|bold\|cautious\|greedy\|generous> [range]` | GameMaster | The 5 nearest running bots with that trait (65 and up, or 35 and below, the same lines as the tone and `[BotStats`): name, distance, direction and the trait's value. Range in tiles, 100 by default and at most. With none in range, the 5 nearest on the facet, with distance and direction. |
| `[BotMindTest fast\|normal\|reset` | GameMaster | Only with `devCommands`. `fast`: the minutes of `noticeMinutes`, `askMinutes` and `idleNoticeMinutes` count as seconds, until `normal` or a restart. All three forget every player's limits and what they wore. Test with a normal player character: staff are never remarked on or asked. |
| `[BotMindTest ask` | GameMaster | Only with `devCommands`. Target a player (yourself, too): the nearest bot that would ask them something asks now, without the chance and the time limits, or you are told why each bot near them would not. |
| `[BotMindTest learn fast\|learn normal` | GameMaster | Only with `devCommands`. `fast`: every bot with a Train goal learns 100 times faster from dungeon rounds and takes one lesson after another, with all the gold above what it keeps, until `learn normal` or a restart. What bots learn this way they keep: use it on a test shard. |

`[BotWatch` shows the traits too, and `[BotStats` adds a line counting friendly and grumpy, bold
and cautious, greedy and generous bots.

## Settings (`shardfolk.mind.*`)

| Key | Default | Meaning |
|---|---|---|
| `enabled` | `true` | Off = the add-on does not register. |
| `personality` | `true` | Off = no traits are rolled or used: every bot acts neutral. |
| `traitSpread` | `100` | How far traits move behaviour, in percent: 0 = not at all, 200 = twice as far. |
| `nerveFleeRange` | `15` | Points of `fleeHealthPercent` the bravest or most cautious bot moves (0-50). |
| `requests` | `true` | Bots do what players ask in plain words. Off = such lines are chat. |
| `waitMinutes` | `5` | How long a bot asked to wait stays once the player has gone (1-10). |
| `followMinutes` | `3` | How long a bot follows a player who asked (1-10). Leading the way has its own limit. |
| `requestsPerPlayer` | `2` | How many bots may be waiting, following or leading for one player at a time (1-10). |
| `questions` | `true` | Bots answer questions about the world. Off = such lines are chat, or Market's. |
| `notice` | `true` | Bots remark on what a player wears, slays, suffers and does. Off = emotes are chat. |
| `noticeMinutes` | `5` | A player gets at most one remark in this long, from any bot (1-240). |
| `idleNoticeMinutes` | `10` | How long a player stands still before a bot remarks on it (1-240). |
| `askPlayers` | `true` | Friendly, talkative bots now and then ask a player something. |
| `askMinutes` | `15` | A player is asked at most once in this long, by any bot (1-240). |
| `goals` | `true` | Bots work towards something over days. Off = as without goals. |
| `goalHoursPerLevel` | `20` | Hours of dungeon work an adventurer or mage needs for its first level step; the last takes twice that (1-1000). |
| `lessonGoldPerSkill` | `10` | What a lesson costs per point learned, times the skill the bot has (0-1000). 0 = no lessons. |
| `goalDungeonStretch` | `1.25` | How many times its usual danger a bot dares on a trip to a harder dungeon (1-3), never more than what it flees from. |
| `goalAims` | `"content:20, veteran:30, master:30, grandmaster:20"` | How many percent of bots want to reach which level in life (`journeyman` works too); `content` = the one they have. A bot keeps the limit it got; a change counts for bots without one. |
