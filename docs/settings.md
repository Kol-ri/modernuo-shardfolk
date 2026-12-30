# Settings

Every setting is optional. Add the ones you want to change to the `"settings"` block of
`Distribution/Configuration/modernuo.json` (values are strings, like every ModernUO
setting) and restart. The code only reads these keys, so the file only holds what you
override. Three staff actions write to it, each changing only its own keys, after a backup: the LLM
connection, which an Owner can change in the staff panel (see [Admin (Administrators only)](staff-panel.md#admin-administrators-only)),
switching an add-on on or off (see [Modules](staff-panel.md#modules)), and `[BotUninstall confirm`. Old
setting names from before 2.0.0 are still read; see [Upgrading from versions before 2.0.0](upgrading-from-1.x.md).

```json
"shardfolk.facets": "Trammel",
"shardfolk.autoPopulateTarget": "200",
"shardfolk.llmBaseUrl": "http://192.168.1.10:5001/v1",
```

## Core (`shardfolk.*`)

### [General and population](install.md#first-run)

| Key | Default | Meaning |
|---|---|---|
| `enabled` | `true` | Master switch. Off = no bots start and the speech hook is not installed. |
| `maxBots` | `500` | Most bots `[BotCreate`, `[BotPopulate` and auto-populate will create. Dormant bots (`maxActive`) count. |
| `autoPopulateTarget` | `0` | At start-up, create bots until this many exist (never above `maxBots`). Only tops up. 0 = off. Not used while `autoPopulateFacets` is set. |
| `autoPopulateFacets` | *(empty)* | A bot target per facet, e.g. `Felucca=1000,Trammel=1000,Malas=400,Tokuno=300,TerMur=300,Ilshenar=300`. At start-up each facet is topped up to its target (by the bots whose home is there, dormant ones included; never above `maxBots` or `maxActive`), and each bot `[BotPopulate` makes (without `here`) goes to the facet furthest below its target. A facet must be in `facets` and have spawn points; others are skipped with a warning. Empty = `autoPopulateTarget`, with bots spread over all spawn points. |
| `maxActive` | `0` | At start-up only this many bots get a brain (logged-out bots count); the rest are dormant: hidden, blessed (nothing can kill them) and idle. When an active bot is deleted and fewer than this many are left, a dormant one wakes within 2 seconds, in `bots.json` order. Raising the cap wakes more at the next restart. Bots made with `[BotCreate` or `[BotPopulate` are active until the next restart even over the cap. For a test shard. 0 = no cap. |
| `devCommands` | `false` | Registers test-only commands (`[GoBot`, `[BotChatTest`, `[BotLootTest`, `[BotCostTest`, `[BotDeleteBody`, `[BotMindTest` with `Shardfolk.Mind` and `[BotPvpTest` with `Shardfolk.PvP`) and allows `[BotMarket shop`, `[BotMarket tend` and `[BotMarket upgrade` (`Shardfolk.Market`). |
| `facets` | `Felucca,Trammel` | Comma-separated facets bots live on. "Both" spawn points and waypoints apply to Felucca and Trammel only, if listed here. The first one is also the fallback facet wherever a bot, spawn point or profile has none of its own. |
| `removeOrphans` | `false` | At start-up, delete orphan bot bodies (bodies with no profile, see [Data files](data-files.md)) instead of only logging them. Orphans that own a house are kept, and none are deleted at a start where `bots.json` does not match the world save ([the check at start-up](data-files.md#the-check-at-start-up)). |
| `copyIntoWorldSave` | `true` | Each world save also holds the bots' files, in its own `Shardfolk` folder, so any ModernUO backup or archive has the `bots.json` that matches it, and start-up warns when the two differ (see [In the world save](data-files.md#in-the-world-save)). Off = nothing is written into the save, and nothing is compared. |
| `profileBackups` | `20` | Profile snapshots kept in `Backups/Shardfolk`, one written with every world save (see [Keeping bots.json safe](data-files.md#keeping-botsjson-safe)). 0 = off. |
| `pauseWhenEmpty` | `true` | Bots freeze while no player is online. |
| `resumeSpreadSeconds` | `10` | At start-up, and when the first player logs in to an empty shard, each bot waits a random 0 to this many seconds before it walks or plans again, so they don't all plan on the same tick. A bot a player can see resumes at once. 0 = no spread. |
| `statsLogMinutes` | `0` | Logs a one-line `[BotStats` summary every this many minutes. 0 = off. |
| `statsHighlight` | *(empty)* | For a test shard, ignored unless `devCommands` is on: texts separated by `\|`, e.g. `Living costs\|shop fee`. Staff replies (`[BotStats`, `[BotWatch`, `[BotMarket shops` and the others) that contain one, in any case, are shown in yellow; lines with a colour of their own keep it. The `[Bots` panel's STATS box shows them in yellow too, and first once more under "To check:". |
| `thinkIntervalMs` | `400` | How often each bot thinks. |
| `idleThinkMultiplier` | `10` | With no player within `playerNearbyRange`, think this many times less often. 0 = off. |
| `playerNearbyRange` | `40` | Tiles. A player this near makes bots think at full rate (see `idleThinkMultiplier`). |
| `playerSightRange` | `24` | Tiles. A player this near can see a bot or a spot: bots never start or end fast travel, get rescued or appear at an approach spot within it. A seen bot on a long trip walks (away from the player if it makes no headway toward its goal) and fast-travels once nobody sees it; one standing in for a fast trip checks every 2 s and starts walking when seen. |

### [Names and jobs](jobs.md)

| Key | Default | Meaning |
|---|---|---|
| `fixBotNames` | `true` | At start-up, renames bots whose name has a digit, has a job or trade as last name, fails ModernUO's player-name check (over 16 characters with the space, a filtered word), is a real player character's, or repeats another bot's (the lowest serial keeps it). See [Bot names](jobs.md#bot-names). Off: names are left as they are. |
| `skillTitles` | `true` | Bots show their profession and level as a title, e.g. "the Expert Swordsman" (see [Skill titles](jobs.md#skill-titles)). Off: these titles are removed at the next start. Titles given by staff stay either way. |
| `disabledJobs` | *(empty)* | Comma-separated jobs never given to new bots, e.g. `socialite`. Existing bots keep theirs. |
| `raiseStatsOnStartup` | `true` | At start-up, raise any bot's Str/Dex/Int below its job's range (see [Job stats](jobs.md#job-stats)) up to the range minimum. Never lowers a stat or exceeds the stat cap. Logs how many bots changed. |
| `packFullPercent` | `85` | A bot whose backpack holds this share of its item or weight limit stops gathering, working and shopping: it sells its job's surplus (crafters keep their ingots, mages their reagents) and banks the takings, or carries the surplus and gold above twice its reserve (or above half a full pack's weight, if less) to a banker; with nothing to unload it hangs out. See [Full packs](jobs.md#full-packs). |
| `maxWorkDistance` | `800` | How far from home a waypoint may be. |
| `pickFromAllWaypoints` | `Mine` | Waypoint kinds picked from every waypoint in range, not the 3 nearest. |
| `waypointSpreadTiles` | `40` | Other kinds pick among the 3 nearest waypoints, but only those at most this many tiles farther than the nearest, so a town with one hangout or forge doesn't send its bots to the next town. |
| `workCycleSeconds` | `12` | One mining swing / craft / hunt round. |
| `minerCyclesPerTrip` | `12` | |
| `adventurerCyclesPerTrip` | `12` | |
| `oreToSmelt` | `24` | |
| `mageReagentsWanted` | `20` | Of each of the eight reagents a mage keeps; it restocks at an NPC shop when any falls below a quarter of this. 0 = never buys. |

### [Economy and vendors](jobs.md#jobs)

| Key | Default | Meaning |
|---|---|---|
| `goldPayoutPercent` | `100` | Scales all gold bots earn. The main lever against inflation. |
| `livingCostPercent` | `0` | For each hour a bot runs, it pays this much (0-25 %, decimals allowed) of its gold above `livingCostFree`, from its bank. The gold disappears. 0 = off. See [Living costs](jobs.md#living-costs). |
| `livingCostFree` | `12000` | The gold, pack and bank together, that no living costs are asked for. Keep it above `shardfolk.market.shopHouseCost` (10,000) plus the 180 gp and the reserve a first shop also needs, or crafters that wait for their turn to save lose what they earned towards it. |
| `adventurerGoldMin` / `adventurerGoldMax` | `10` / `60` | Gold per hunting round, before `goldPayoutPercent`. |
| `ingotsToSell` | `30` | A miner sells once it holds this many. |
| `shopRange` | `2` | How close a bot must be to a player vendor to buy. |
| `vendorSearchRange` | `80` | How far from home to look for vendors, bankers and player shops. |
| `houseDeedCost` | `45000` | What a builder pays for a house deed. Shop houses have their own price, `shardfolk.market.shopHouseCost` ([Shardfolk.Market](../Shardfolk.Market/README.md#settings-shardfolkmarket)). |
| `buildSiteMaxTiles` | `1000` | A builder takes no `BuildSite` plot farther away than this (1,000 tiles is about 6 minutes' walk); the plot waits for a nearer builder. `0` = any distance. See [Build sites](jobs.md#build-sites). |
| `vendorPriceMultiplier` | `3` | Bots skip a player-vendor listing that costs more than this many times what an NPC shop charges for the same item (times its amount), and never pay that NPC price or more (at most the NPC price less 1 gp), so values of 1 and above all mean "below the NPC price". NPC prices come from the shard's own shop lists. |
| `vendorFlatPriceCap` | `500` | The most a bot pays for one player-vendor listing of an item that no NPC shop sells. |
| `vendorSpendPerHour` | `2000` | The most gold one bot spends at player vendors in an hour; a listing over it is never bought. `0` = no limit. |

### [Crafters](jobs.md#crafters)

| Key | Default | Meaning |
|---|---|---|
| `crafterCyclesPerTrip` | `8` | |
| `crafterIngotsWanted` | `100` | How much of each material a crafter buys at once (ingots, cloth, leather or boards); it buys again when one falls below a quarter of this. |
| `crafterPractiseGold` | `500` | Gold a day a crafter with nothing that pays at its skill may spend on materials to practise (only above its gold reserve); it then makes the item that loses least of those it can still gain skill on. 0 = such crafters buy no materials. What is spent is kept in `bots.json`, so a restart does not renew it. |
| `crafterTrainPercent` | `20` | While a crafter has something that pays, this share of its choices goes to the cheapest item that pays and that it can still gain skill on (raw success chance 0.5 to 1), so its skill keeps rising. 0 = off. |
| `crafterSpecialities` | `true` | Crafters have a speciality (see [Crafters](jobs.md#crafters)). This is a rollout switch, not an undo: off, new crafters are blacksmiths and crafters without a speciality are not upgraded, but crafters that already have one keep it, with their moved skills. |
| `crafterMix` | `blacksmith:35,tailor:25,carpenter:20,tinker:12,bowyer:8` | How often each speciality is rolled, for new crafters and at the one-time upgrade: `name:weight` pairs, weights relative. Trades whose tool no NPC within `maxWorkDistance` of a crafter's home, reachable by road, sells weigh 0 for that crafter (blacksmith never does). A bad value falls back to the default, with a warning in the log. |

### [Outfits](outfits.md)

| Key | Default | Meaning |
|---|---|---|
| `outfits` | `true` | Dress bots by job and level (see [Outfits and levels](outfits.md)): armour, weapon and shield or spellbook for adventurers and mages, job clothes for the rest. Off = plain shirt, long pants and shoes. Everything given is blessed and cannot be moved. |
| `outfitTools` | `true` | Workers hold their tool: a smith's hammer (crafters), pickaxe (miners), hatchet (builders). |
| `outfitRelevelExisting` | `true` | Existing adventurers, mages, crafters, miners and builders roll a level once, at their first outfit pass, which sets their main skills and stat even if that lowers them. Off = they keep their skills and are dressed for them. |
| `outfitUpgrades` | `true` | An adventurer or mage whose skills reach a new level buys the better pieces from an NPC shop with its own gold, never below its gold reserve. Off = it keeps its outfit until staff re-dress it. |

### [Death](death-and-fights.md#death)

| Key | Default | Meaning |
|---|---|---|
| `reviveDelaySeconds` | `30` | Time spent as a ghost before resurrection (see [Death](death-and-fights.md#death)). |
| `reviveGoldLossPercent` | `10` | Fee taken from pack gold on resurrection. |
| `deathRobe` | `true` | A revived bot wears its death robe until it reaches its corpse; its outfit waits in a bag in its bank box (see [Death](death-and-fights.md#death)). Off: dressed at once, as before. |
| `deathRobeSeconds` | `30` | How soon a robed bot dresses when it is not going back for its corpse, or gave up on the way. |
| `reviveBandages` | `5` | A revived bot with fewer bandages is given enough to have this many. `0` = none. |

### [Fights and danger](death-and-fights.md#fights-and-danger)

| Key | Default | Meaning |
|---|---|---|
| `selfDefence` | `true` | Attacked fighters (adventurers, mages, anyone holding a real weapon) fight back; everyone flees when low, non-fighters at once (see [Fights and danger](death-and-fights.md#fights-and-danger)). Off: an attacked bot stands, as before. |
| `fleeHealthPercent` | `35` | A bot flees at or below this share of its max hits. |
| `fleeDanger` | `1.5` | A fighter flees at once from an attacker whose threat/power ratio is at or above this, instead of fighting it (as a player runs from a troll). 0 = never. |
| `fleeGiveUpSeconds` | `30` | A fleeing bot stops running once its attacker has been out of reach this long (at once if it is dead, deleted or on another facet), and goes on from where it stands. |
| `watchedHunting` | `true` | An adventurer or mage a player character (not staff) watches at a Dungeon waypoint fights real creatures nobody else is fighting, and loots gold and gems from the kills it has looting rights to. |
| `huntRange` | `24` | Tiles from the Dungeon waypoint a watched bot looks for a creature to hunt. It walks out to it and back; a hunt is given up past this plus 4 tiles from the waypoint, or if the creature cannot be reached in 30 seconds. |
| `huntLog` | `false` | Logs every dungeon cycle a player character watches: whether the bot found a creature to hunt, or how many creatures in range each rule passed over (not hostile, a player's fight, not attackable unflagged, too dangerous with the least dangerous one's rating, given up on lately), and whether the cycle paid simulated loot. For testing; `[BotWatch` shows the same lines for the watched bot. |
| `huntMaxDanger` | `1.0` | Creatures whose threat/power ratio is at or above this are not hunted (for an average adventurer an orc is about 0.6, an ogre 1.0, a lich 2.5, a dragon 4.0; spells and fire breath count, see [Fights and danger](death-and-fights.md#fights-and-danger)). |
| `bandagesWanted` | `20` | Bandages an adventurer or mage with Healing keeps for its fights, bought from an NPC when below a quarter of this. 0 = never buys any. |
| `dangerHours` | `6` | A bot avoids the waypoint it died at for this long, if it has another choice. 0 = off. |
| `dangerRadius` | `24` | A death counts against the nearest waypoint within this many tiles. |
| `dangerDeaths` | `3` | This many bot deaths at one waypoint within `dangerWindowMinutes` mark it dangerous for every bot for that long. 0 = off. |
| `dangerWindowMinutes` | `60` | The window for `dangerDeaths`, and how long the mark lasts. |

### [Chat and LLM](chat-and-llm.md)

| Key | Default | Meaning |
|---|---|---|
| `llmEnabled` | `true` | LLM chat. Off = canned lines. `[BotLlm on\|off` overrides it until restart. |
| `llmBaseUrl` | `http://127.0.0.1:5001/v1` | **KoboldCpp address**: its OpenAI-compatible API root. From inside Docker use the host's LAN IP or the container name, not 127.0.0.1. |
| `llmModel` | `koboldcpp` | Model name sent in requests; KoboldCpp ignores it. |
| `llmApiKey` | *(empty)* | Sent as `Authorization: Bearer <key>` to servers that need one; empty sends none (KoboldCpp needs none). Stored in plain text in `modernuo.json`: keep that file out of git (ModernUO's own `.gitignore` already ignores `Distribution/Configuration/modernuo.json`; check your fork's does too) and out of shared backups. |
| `llmMaxTokens` | `60` | Reply length cap. |
| `llmTemperature` | `0.8` | |
| `llmTimeoutSeconds` | `30` | |
| `llmMaxConcurrent` | `1` | Requests in flight across all bots. Extra requests are dropped, not queued. KoboldCpp answers one request at a time: raise this only if the LLM server runs requests in parallel. |
| `llmBackoffSeconds` | `300` | After a failed request (no server, timeout, HTTP error, bad reply), send none for this long and use canned lines. One warning per back-off, and one line when the server answers again. 0 = retry on every message. |
| `llmWorldNote` | *(empty)* | A short note about the shard put first in every bot's prompt, the same for all bots (the LLM server can keep it cached). |
| `llmHistoryLines` | `3` | The last exchanges between a bot and one speaker sent with each request as chat messages (0-10). Memory only, dropped after 10 minutes of silence. 0 = none. |
| `llmBlockedWords` | `""` | Comma-separated extra words or phrases. An LLM reply that contains one as a whole word is dropped for a canned line, like the built-in list (AI, assistant, bot, NPC, OOC, ...). |
| `whereAnswers` | `true` | "where is Minoc bank?" or "how do I get to Despise" naming a waypoint label, town or dungeon on the speaker's facet gets an instant canned answer with direction and rough distance, no LLM call. See [Chat](chat-and-llm.md#chat). |
| `hearingRange` | `12` | Tiles within which bots hear speech. |
| `replyCooldownSeconds` | `6` | Minimum time between replies from one bot. |
| `chatFollowUpSeconds` | `30` | A player who speaks again within this long without naming a bot is answered by the bot that answered them last, if it can still hear them. See [Chat](chat-and-llm.md#chat). |
| `chatHoldSeconds` | `30` | A bot a player talks to (by name, or as their conversation partner) stops its errand, faces them and waits until this long after their last line, or until they walk out of `hearingRange`. 0 = off. See [Chat](chat-and-llm.md#chat). |
| `chatAmbientCooldownSeconds` | `20` | After a bot answers a line from a player that named no bot and followed no conversation, no bot answers such a line from that player for this long. |
| `typingMsPerChar` | `60` | Fake typing delay. |
| `maxMemoryNotes` | `12` | Remembered events per bot. The same note again moves to the newest place instead of being added twice. |

### [Rumours](chat-and-llm.md#rumours)

| Key | Default | Meaning |
|---|---|---|
| `rumours` | `true` | A bot knows only the news it saw or was told, and bots pass it on where they gather. Off = every bot knows all the news of its facet at once, and nothing about it is saved. |
| `rumourTellings` | `4` | How often a piece of news is passed on, counted from the bot that saw it (1-10). More = it travels farther. |
| `rumourHours` | `3` | Bots forget a piece of news this many hours after it happened (1-24). Time in which all bots are paused (`pauseWhenEmpty`) or the server is off does not count. |
| `rumourPlayerNames` | `true` | A rumour told in full names the player in it, by the name others saw. Off = "a player", and no name is kept. |

### [Daily rhythm](daily-life.md#daily-rhythm)

| Key | Default | Meaning |
|---|---|---|
| `dailyRhythm` | `false` | Bots log out and in over the day (see [Daily rhythm](daily-life.md#daily-rhythm)). Turning it off brings every logged-out bot back over a few minutes. `[BotRhythm on\|off` overrides it until restart. |
| `rhythmPeakPercent` | `75` | Share of each home facet's bots online at `rhythmPeakHour`. |
| `rhythmPeakHour` | `20` | Hour (0-23) with the most bots online. |
| `rhythmLowPercent` | `25` | Share of each home facet's bots online at `rhythmLowHour`. |
| `rhythmLowHour` | `5` | Hour (0-23) with the fewest bots online. |
| `rhythmTimeZone` | *(empty)* | The clock for the rhythm hours and the time of day in prompts: a time zone id such as `Europe/London`. Empty = the server's local time; an unknown id logs one warning and uses local time. |

### [Idle life and personal spots](daily-life.md#idle-life)

| Key | Default | Meaning |
|---|---|---|
| `idleLife` | `true` | Bots a player can see while they wait (standing around, a deferred rescue, a watched goal) turn, glance at players, shuffle, bow or emote now and then; standing or working bots greet players who come close. See [Idle life](daily-life.md#idle-life). Bots always face a player they answer (unless walking). |
| `idleWanderTiles` | `2` | How far an idle bot may shuffle from the spot where its wait began. 0 = never shuffles. |
| `idleEmotePercent` | `3` | Chance, in percent at Chattiness 100, that an idle action is a text emote (*yawns*); quieter bots emote less. 0 = none. |
| `greetRange` | `5` | Tiles within which a standing or working bot may greet a player. |
| `greetRepeatMinutes` | `30` | A bot greets (or decides not to greet) the same player at most once in this long. |
| `greetCooldownSeconds` | `60` | After any bot greets a player, no bot greets that player for this long. |
| `spotSpread` | `true` | Bots at a bank, shop, healer, player vendor, forge, mine, tree, dungeon, hangout or home each pick their own tile around it and keep it while they use it. `false` = every bot stops on the first tile in range, as before. See [Personal spots](daily-life.md#personal-spots). |
| `spotRingTiles` | `4` | The farthest (tiles, 0-4) a spot may be from what it is for; each kind has its own limit too (see [Personal spots](daily-life.md#personal-spots)). Hangouts and dungeons use the two settings below instead. |
| `spotHangoutRingTiles` | `6` | The farthest (tiles, 0-8) a spot may be from a Hangout waypoint. A hangout takes about one bot per 7 usable tiles of its ring (at least 2), standing in groups of 2-3, so a wider ring also holds more bots; see [Personal spots](daily-life.md#personal-spots). |
| `spotDungeonRingTiles` | `6` | The farthest (tiles, 0-8) a spot may be from a Dungeon waypoint or a dungeon gate's landing tile. |
| `spotClaimSeconds` | `180` | A spot's claim lapses after this long if nothing renews or releases it (a backstop: each step renews it, and the bot gives it up when it walks on or its plan ends). At least 10. |

### [Walking and roads](walking.md)

| Key | Default | Meaning |
|---|---|---|
| `farTravelTiles` | `40` | Trips longer than this are fast travel when nobody can see the bot. A bot nobody sees whose goal has a player near it fast-travels to a spot just outside `playerSightRange` of everyone, then walks in (see [Walking and travel](walking.md)); only if there is no such spot does it stand still and retry every 15 s. |
| `farTravelMsPerTile` | `350` | Fast-travel time per tile. |
| `walkTimeoutSeconds` | `150` | Give up a walk step and re-plan after this much walking, counted in think ticks (so a bot thinking 1 tick in N gets N times as long; fast-travel waits don't count). A goal that stays watched this long while its bot waits (no unseen spot to walk in from) is blocked for `walkBlockMinutes`. A walk with a road graph route gets the longer of this and 30 s + 0.6 s per route step (see [Road graph](walking.md#road-graph)). |
| `walkLegTiles` | `20` | Walks farther than this go in legs of about this many tiles, each checked with the pathfinder first (it searches only 38 tiles, so keep this well under that). If the straight leg can't be reached, the bot tries turning up to 180°, then 10- and 6-tile legs, and doesn't double back to where an earlier leg started (its first give-up on a walk forgets the starts so far, so it can back out of a dead end). `0` = no legs. |
| `walkStuckSeconds` | `10` | A walk gives up when it has not got a tile closer in this long (counted in think ticks, like `walkTimeoutSeconds`); the bot sidesteps and tries once more. A bot a player sees, stuck on the way to a goal more than `farTravelTiles` away, walks out of sight instead and fast-travels. |
| `walkBlockMinutes` | `10` | A goal a bot still could not reach after sidestepping, that stayed watched too long, or that was too crowded with other mobiles to stand within 3 tiles of its range at the end of a fast trip, is skipped by that bot for this long. A shopkeeper it fails to reach, or a dungeon it fails to get into, again and again is skipped for longer each time, up to four hours ([Walking](walking.md#walking)). |
| `walkLog` | `false` | Logs one line per walk event, with the step it belongs to (see [Walking and travel](walking.md) for the lines). For diagnosing pathing. |
| `vendorLog` | `false` | Logs what a bot decided at each player vendor it browses: what it bought, or why nothing (out of reach, not on its want list, over its price cap with the cap, listed under a minute ago, too little gold above a quarter of its reserve, pack full). `[BotWatch` shows the same lines. |
| `openDoors` | `true` | Bots open closed doors in their way, by player rules: never a locked door, and a house door only in a house the bot owns or co-owns or a public one it may enter. Off = doors are walls to bots (and count as walls in the walk-away test). See [Walking and travel](walking.md). |
| `roadGraph` | `true` | A bot a player sees, walking farther than `walkLegTiles`, follows a route over the facet's road graph. Off, or with no graph file for the facet, bots walk with legs alone. See [Road graph](walking.md#road-graph). |
| `roadGridTiles` | `16` | One graph node per this many tiles. A file built with another value is not loaded: run `[BotRoads build` after changing it. |
| `roadCostFactor` | `0.6` | What a step on a road land tile costs in a route, against 1 for any other step. Baked into the file: rebuild after changing it. |
| `roadTileIds` | `""` | Land tile ids counted as road **in addition to** the built-in list, as ids and ranges: `"0x547-0x556,0x5A0"`. `[BotRoads tile` shows the id under you. Baked into the file: rebuild after changing it. |
| `roadMaxExpand` | `20000` | A route search gives up after expanding this many graph nodes. |
| `roadSearchesPerTick` | `2` | At most this many route searches per server tick, across all bots; the others wait a think. |
| `roadPenaltyMinutes` | `30` | A route edge a bot gave up on costs 4 times as much for every bot for this long, doubling each time it fails again meanwhile. |

## Add-on settings

- [Shardfolk.Parties settings (`shardfolk.parties.*`)](../Shardfolk.Parties/README.md#settings-shardfolkparties)
- [Shardfolk.Social settings (`shardfolk.social.*`)](../Shardfolk.Social/README.md#settings-shardfolksocial), with those for friends and grudges (`standing`, `friendSpreadPercent`, `grudgeRefuseBelow` and others)
- [Shardfolk.Market settings (`shardfolk.market.*`)](../Shardfolk.Market/README.md#settings-shardfolkmarket)
- [Shardfolk.Mind settings (`shardfolk.mind.*`)](../Shardfolk.Mind/README.md#settings-shardfolkmind)
- [Shardfolk.PvP settings (`shardfolk.pvp.*`)](../Shardfolk.PvP/README.md#settings-shardfolkpvp)
