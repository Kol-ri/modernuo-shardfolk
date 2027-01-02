# Changelog

All notable changes to Shardfolk (modernuo-shardfolk), called PlayerBots up to v1.7.0.
Versions follow `vMAJOR.MINOR.PATCH` (see `CLAUDE.md`, "Versions and releases"); each
version here matches the annotated tag `vX.Y.Z` on `main`.

## Unreleased

## v2.23.1 (2027-01-02)

- Fix (`Shardfolk.Market`): bots no longer buy magic items at the plain price. A ring with luck or a sword with hit spells is refused in the trade window and left on a player's vendor, and merchants no longer sell the ones they have. The same goes, in a trade, for weapons, armour, clothing and jewellery of a special material dyed back to no colour, and for damaged clothing. Crafters sell their exceptional goods as before.
- Fix (`Shardfolk.Market`): a merchant can sell again the single items (a ring, a sword) it bought from a player in a trade. Until now only goods that stack counted as its stock.

## v2.23.0 (2026-12-30)

- Skill titles: bots show their profession and how good they are at it on the paperdoll and in the mouse-over text, such as "Oda Fern Expert Swordswoman", so a player can find the right bot for a party. The level words are ModernUO's; the skill goes by job (a fighter's best weapon skill, Magery for a mage, a crafter's trade). Existing bots get theirs at the first start, and it follows their skill. A title given by staff is never changed. See `docs/jobs.md`, "Skill titles".
- New setting: `shardfolk.skillTitles` (true; false = the skill titles are removed at the next start).
- `[BotUninstall`: a bot that is kept because it owns a house loses its skill title.

## v2.22.1 (2026-12-26)

- Fix: bots name the town they are in, not the shop. Newer ModernUO versions give shops, inns and guild halls named regions of their own, so a bot in a bank said it was at "The First Bank of Britain". Chat, the LLM prompt, rumours, warnings, memory notes and the labels of new `[BotAutoWaypoints` waypoints use the town's name again, and bots' chatter is limited per town, not per shop. Dungeons and other regions keep their own names; labels and notes already saved are not changed.

## v2.22.0 (2026-12-26)

There is no v2.21.0: its changes (rumours) are in this release.

- Rumours: a bot now knows only the news it saw or was told, and bots pass it on where they gather, so news travels from town to town instead of being known everywhere at once. Asked "any news?" a bot says how it knows ("i saw it myself: ...", "Ann told me ..."); after two tellings the names and details are gone, after four tellings or three hours it stops. A murder nobody saw stays untold, and a killer never tells of its own. Warnings of dangerous places are still known to every bot. See `docs/chat-and-llm.md`, "Rumours".
- Rumours name the player in them, by the name others saw (never staff or a hidden player), and say "you" to that player. `shardfolk.rumourPlayerNames` off: "a player", as before.
- News and rumours survive a restart, in `Data/Shardfolk/rumours.json`. It holds players' names: add `rumours.json*` to your shard's `.gitignore`.
- New settings: `shardfolk.rumours` (true; false = every bot knows all the news, as in v2.20.0), `shardfolk.rumourTellings` (4), `shardfolk.rumourHours` (3), `shardfolk.rumourPlayerNames` (true).
- New commands: `[BotRumours` shows what is going round, how many bots know it and how far, `[BotRumours <bot>` what one bot knows (both on the `[Bots` panel too), and `[BotRumourTest` (dev) plants, passes on and clears made-up news. `[BotWatch` and `[BotStats` show rumours too.
- For add-ons: `BotRumours` says what a bot knows; `BotNews.PlayerMurdered(killer, victim)` and `BotNews.AddKill(kill, brain)` are new. `BotNews.Latest` and `Items` work as before and never name a player.
- Matched backups: each world save now also holds the bots' files (`bots.json`, and `market.json`, `social.json` and `rumours.json` if in use) in its own `Shardfolk` folder, with a manifest. Every ModernUO backup and archive so has the `bots.json` that matches it. `social.db` is not included. See `docs/data-files.md`, "In the world save" and "Restoring a backup".
- Start-up compares `bots.json` with the world save. When they come from different moments it warns, keeps both (`Backups/Shardfolk/mismatch-<date-time>/` and `bots.json.mismatch-<date-time>`) and says what to do; it never swaps files. `[BotStats` and the `[Bots` panel's Overview show it in red until the next world save. Meanwhile `shardfolk.removeOrphans` deletes nothing, and `[BotOrphans delete` warns and needs `force`.
- New setting: `shardfolk.copyIntoWorldSave` (true; false = nothing in the save and no check).
- For add-ons: `BotSaveJob` has `FilePath`, `ToText` and `Written`, for a file that goes into the world save too. Jobs that override `Write` work as before, without a copy in the save.
- Fix (`Shardfolk.Market`): after a failed write of `market.json`, the next world save writes it again even if nothing changed since.
- Docs: new page `docs/starter-setups.md` with three ready setups, and short notes on gold, backups and testing in the README's Quick start. Add `/Distribution/Data/Shardfolk/manifest.json` to your shard's `.gitignore`.
- Fix: `[BotModules` and the `[Bots` panel's Modules page did not list `Shardfolk.PvP` as "Not installed" when its folder is not in the build.
- Fix: the messages after an uninstall said to reverse "both" patches; they now say the patches you applied.
- Fix: the usage message of `[BotAddWaypoint` left out `BuildSite`.
- Docs: checked against the v2.20.0 code. `Shardfolk.PvP` is added where it was missing (`docs/install.md`, `docs/commands.md`, `docs/staff-panel.md`, `docs/data-files.md`), and so are the walk log events not yet listed in `docs/walking.md`, the panel's Offline state, and the waypoint and spawn point files in the `.gitignore` example.

## v2.20.0 (2026-12-25)

- Bots count a creature's spells and fire breath when they judge how dangerous it is, so an evil mage now rates above an ogre and a dragon above an ogre lord. Hunting, fleeing, dungeon ratings, companions, player killers and news all go by the new rating; plain melee creatures rate as before, and no setting changed. Companions now rate a dragon hopeless (`dangerRefuse`) unless they are close to grandmaster.
- Fix: bots kept beside the road on long walks, because the road graph's points were at the centre of their squares. Where a road crosses a square its point is now on the road. Needs a `[BotRoads build` on every facet.
- Fix: `[BotRoads build` left a waypoint out when a crowd filled the tiles round it. Players, bots, NPCs and creatures standing about during the build no longer count; walls and locked doors still do. A build takes a little longer.
- Fix: a forge on a raised floor with walkable ground under it, such as a smithy on stilts, got no Forge waypoint. It does now: run `[BotAutoWaypoints forges`, then `[BotRoads build`.

## v2.19.1 (2026-12-25)

- Fix (`Shardfolk.PvP`): killers replace their bought gear with better pieces as they level or get stronger; before, they kept their first set until a player looted it. They buy one piece per trip with their own gold, only when nothing is missing, and keep attacking meanwhile, also when the new level adds a place to their set. The old piece is deleted once the new one is on. `[BotPvp` and `[BotWatch` show upgrades apart from missing pieces, and the new dev scene `[BotPvpTest scene upgrade` plays it.

## v2.19.0 (2026-12-25)

- New add-on `Shardfolk.PvP`, off by default (`shardfolk.pvp.enabled`): on the facets staff switch on, a share of the adventurers and mages above novice become player killers, and a smaller share hunt criminals and murderers. They attack only where a player character sees them, only whom they think they can beat, and never the Young, hidden, idle, housed, trading, just revived, lately killed or befriended, nor anybody near guards. They fight at a player's pace with human reactions, stay in the world for 5 minutes after a fight, and get real murder counts that wear off while they run. See `Shardfolk.PvP/README.md`.
- `Shardfolk.PvP`: killers buy their own armour, weapon and shield, at bots' shops or NPCs, and attack nobody before they have a whole set. Players can loot it, with the share of its gold a killer carries; it then buys what it lacks. Killers get no free gear or bandages. From a body they take only gold up to `lootGoldMax`, reagents and bandages. Crafters' shops (`Shardfolk.Market`) stock what killers near them lack. New settings `carryGoldMinPercent`, `carryGoldMaxPercent`, `carryGoldCap`, `gearFrom`, `gearSearchTiles` and `lootGoldMax`.
- New commands (`Shardfolk.PvP`): `[BotPvp` shows the facets, killers and hunters, `[BotPvp <facet> on|off` switches one at once (also on the `[Bots` panel's Modules page), and `[BotPvpTest` (dev) tries it out: also as ready-made scenes for one GameMaster and one player character, which bring a fitting bot, tell what happens and put everything back.
- With `Shardfolk.PvP` on: bots tell of murders and warn of the place, a killer or hunter bot is named in news and memories (a real player never), ordinary bots run from a killer at a player's pace, and party companions (`Shardfolk.Parties`) defend a master who is a criminal or a murderer against one too. Bots that are criminals or murderers join no party.
- For add-ons: `IBotAddon` members `Repute`, `FleeTo`, `RunsFrom`, `DeathMarksPlace`, `Switches`, `BuysOwnKit`, `CarriedGold`, `ShopDemand` and `ShopPrice`; `BotBrain.StartAddonFight` and `StayInWorld`; the event `BotEvents.CorpseReached`.

## v2.18.1 (2026-12-24)

- Fix: a crafter living inside a shop, or next to a road node joined to nothing (a closed room, a roof), found no shop, forge or tree and only strolled. Its home now counts as on the road it can walk to, through doors it may open. Islands stay cut off, also those close to the shore, and crafters share a price list only with neighbours on the same road.
- Fix: a shopkeeper a bot cannot get to (behind a locked door, or with no free tile near it) is now skipped by that bot, so it uses another shop. Before, a fast trip to one was planned again ten seconds later, for hours. Only that shopkeeper is skipped, longer after each failure (`walkBlockMinutes`, then up to four hours), until the bot gets there once. Players near a shop no longer make a bot avoid it, nor does a walk that ran out of time close to where it started: the bot was shut in there, so that counts towards its rescue instead. The log names each such shopkeeper once.
- Fix: crafters earn gold. They now reckon with what the NPCs they can reach really pay and ask, instead of the best price on any NPC's list:
  - goods no NPC in reach buys are no longer made (they went to the bank), and training no longer costs an earning crafter gold;
  - a sale goes to the NPC that pays most for the load, and further away by road when the load is worth the walk;
  - materials are bought where the load earns most for the walk, never a handful from far away, and never stock another bot is already on its way to buy.
- Fix: a crafter short of gold in its pack walked to the shop and came back with nothing while its bank had the gold. It now withdraws what it needs at a banker near home first, and keeps the gold for its next load when it banks its takings. One with no more than its reserve no longer stands idle: it buys materials that pay for themselves.
- Fix: a tailor bought more hides than its pack could take, and they went to its bank. It now buys what it can carry.
- Fix: tinkers with plenty of ingots but no boards went mining again and again. Crafters now gather only the material they are short of.
- Fix: a bot seen by a player could pace up and down a closed room for minutes. It tried two doors only, and the two halves of a double door it could not get to used up both; after its first give-up it walked back and forth between the same spots. It now counts a double door as one, tries up to four doors, and does not walk back to where a leg started, so it runs out of ways and takes the door. It still backs out of a dead end.
- Fix: an adventurer or mage that reached a dungeon's waypoint but not its gate, more than 3 tiles on, chose the same dungeon again every few seconds and earned nothing. A dungeon it cannot get into is now skipped, longer after each failure in a row, by the rule for shopkeepers, and the bot goes to the nearest other one in range that suits it, however much farther it is (`waypointSpreadTiles` no longer counts from a dungeon it skips). Getting in clears it.
- Fix (`Shardfolk.Market`): a crafter or merchant living inside a shop, or next to a road node joined to nothing, could find no plot for its shop house. Plots now go by the same rule as shops and forges. One on an island is still refused.
- `[BotStats` shows what crafters spend on materials and on practice, their trips to buy material and how many came back empty, and crafters with nobody to sell to.

## v2.18.0 (2026-12-23)

- New: living costs, a gold sink. For each hour a bot runs it pays `shardfolk.livingCostPercent` (0 = off, 0-25, decimals allowed) of its gold above a free amount, from its bank only. Free are `shardfolk.livingCostFree` (12000), its own reserve, what it saves for a shop house, and a builder's deed until it has one. Nothing is asked for time the bots are paused, logged out or with a player, and never for more than 4 hours at once. See `docs/jobs.md`, "Living costs".
- New (`Shardfolk.Market`): a shop fee, `shardfolk.market.shopFeePercent` (0 = off, 0-50): that share of what a bot's own shop sold disappears from its takings when the bot tends it. Buyers pay the same.
- New (`Shardfolk.Market`): bots with a shop save up and move it to the next bigger house, for the difference between the two prices. The vendor moves with its stock, prices and gold, then the old house comes down; never while a player could see it or with anything in it that belongs to somebody else. Settings `shardfolk.market.shopUpgrades` (true; false = as before) and `.shopUpgradeDays` (7).
- New command (dev): `[BotCostTest fast|normal` makes an hour last a minute for living costs, `[BotCostTest gold <bot> <amount>` puts gold in a bot's bank, and `[BotMarket upgrade <bot>` makes a shop owner save for a bigger house now.
- `[BotStats` shows living costs and shop fees as gold out, and the gold bots hold: the total, and the average and median per job. `[BotWatch` shows a bot's last living costs and when the next are due.
- New setting for test shards: `shardfolk.statsHighlight` (empty; only with `devCommands`) shows staff replies that contain one of its texts in yellow, and lists those lines first in the `[Bots` panel's STATS box.
- A bot that owns more than one house is named in the log at start-up; no house is removed.

## v2.17.0 (2026-12-23)

- New (`Shardfolk.Mind`): bots work towards something over days: the next level of their trade, the better armour of their level, or a trip to a dungeon harder than their usual ones and back alive. Adventurers and mages now get better from dungeon work no player sees: 20 hours of running for the first level step, 40 for the last. Bots also pay NPCs near home for lessons, with at most a tenth of the gold they can spare a trip and at most half a level in all. Each bot has a lasting limit, so not all become grandmasters. Ask them: "what are you working towards?", "what are you saving for?", "any plans?". Settings `shardfolk.mind.goals` (true; false = as before), `.goalHoursPerLevel` (20), `.lessonGoldPerSkill` (10; 0 = no lessons), `.goalDungeonStretch` (1.25) and `.goalAims`.
- New command (`Shardfolk.Mind`): `[BotMind <bot> goal` shows a bot's goal, its limit and what it does next, and `[BotMind <bot> goal train|armour|dungeon|none` sets it. Dev: `[BotMindTest learn fast|learn normal`. `[BotWatch` and `[BotStats` show goals, levels and the gold paid for lessons.
- Add-ons: `IBotAddon.Goal`, `PlanGoal`, `HoldsOffShopping`, `ChooseDungeon`, `OnDungeonRound` and `AnswersGoals`, the knob `CrafterTrainPercent`, the news `GoalReached`, `BotProfile.GetAddonData`/`SetAddonData`, `BotBrain.RunningMs`/`PlanId`, and `BotGrowth`, the one place that raises a bot's skills and stats (see `docs/writing-addons.md`).
- Docs: the READMEs and `docs/` pages are checked against the v2.16.0 code and brought up to date: what a revived bot wears (`docs/outfits.md`), which creatures give no loot or growth, every dev command, what `[BotStats` and `[BotWatch` show for add-ons, which commands the `[Bots` panel does not have, the `renames-<date>.txt` files, and the patches when upgrading from 1.x.

## v2.16.0 (2026-12-23)

- New (`Shardfolk.Mind`): bots answer questions about the world: "which dungeon suits me?", "is Despise dangerous?", "who sells boards?", "how much is a katana?", "any news?", "anyone died lately?", "what time is it?", "when is it busy?". One bot answers, from what the server really knows and by the asking player's own strength, never through the LLM; what it does not know it says it does not know, and a dungeon nobody has rated is never called safe. When it names a place, "take me there" leads to it. Setting `shardfolk.mind.questions` (true).
- New (`Shardfolk.Mind`): bots notice players: something new or exceptional they wear, a strong creature they slew, their death (one kind word and the way to a healer), an emote, or standing still for long. At most one remark per player in `shardfolk.mind.noticeMinutes` (5), whichever bot makes it; idle after `.idleNoticeMinutes` (10). Never to staff, to someone hidden, or to a player who is talking with a bot, trading or fighting. While `shardfolk.mind.notice` (true) is on, a player's emote is answered with an emote or not at all, and no longer goes to chat or the LLM.
- New (`Shardfolk.Mind`): friendly, talkative bots now and then ask a player something they really wonder about: a price, a dungeon, the player's gear. At most one question per player in `shardfolk.mind.askMinutes` (15). Setting `shardfolk.mind.askPlayers` (true).
- New: the core keeps a short list of news in memory (bots that died, places that became dangerous, first shops, strong creatures slain near a bot or remarked on by one), never with a player's name and never saved. Bots tell it when asked, and in `Shardfolk.Social`'s chatter.
- Changed (`Shardfolk.Market`): with `shardfolk.mind.questions` on, "who sells X" with no seller nearby and "how much is X" about other goods than the player's last wts or wtb are answered by `Shardfolk.Mind`. Everything else, and with it off all of it, is as before.
- Fixed: bots answered the chat of a player's ghost they could not see. Now only bots that can see the ghost answer it. Orders to party companions work as before.
- Fixed: a slain pet that was not bonded counted as a wild creature: a bot that killed one could loot its corpse, and a companion (`Shardfolk.Parties`) learned from it. Now neither does. A creature that was tamed once and later released no longer counts as wild either, so it gives no loot and no growth.
- New command (dev): `[BotMindTest fast|normal|reset` makes the limits on remarks and questions count in seconds, for testing, and `[BotMindTest ask` makes a bot ask the targeted player something now or says why none would.
- Changed: a bot's death with no waypoint near is said to be in the named region there, else near the nearest town or waypoint, and only then on the facet.
- Add-ons: `IBotAddon.OnSpeech` with the message type, `WaitsOnPlayer`, `AnswersQuestions`, `FindSeller` and `GoingPrice`; core `BotKnowledge` and `BotNews` (see `docs/writing-addons.md`).

## v2.15.0 (2026-12-23)

- Fixed (`Shardfolk.Market`): buying goods from bots to sell to other bots, or selling goods to bots to buy them back, could pay, because a lot was priced as if it did not move the price itself. A lot now carries its own effect: big lots cost more each to buy and fetch less each than small ones. And no bot pays more than the middle of the NPC prices or asks less than it, so no such round trip pays at any `swingPercent` and `spreadPercent`. `[BotMarket` shows the bid and ask for a lot of 100 (1 for goods that do not stack) instead of per unit.
- Changed (`Shardfolk.Market`): prices react less to trades. New setting `shardfolk.market.trendUnits` (200, at least 10): how many units traded one way in 7 days move a price half of `swingPercent`. It was fixed at 50; set 50 for the old reaction.
- New (`Shardfolk.Social`): friends and grudges. Bots like or dislike a player, from -100 to 100, by what the player did: talk, trades, parties, fights, help, heals, resurrections and gifts of gold raise it, insults, attacks and kills lower it. Deeds lose half their weight every 14 days. Friends get warm greetings and grudges cold ones or none, and a bot steps away from a player who killed it in the last day. An attack counts only against whoever struck first. Players a bot already knows start from an estimate of its notes. Settings `shardfolk.social.standing` (true; false = as before), `.standingHalfLifeDays` (14), `.standingGainPerDay` (25), `.giftStandingPerDay` (10), `.friendSpreadPercent` (25), `.grudgeRefuseBelow` (-50) and `.insultWords`. `[BotSocial standing <bot> <player> [reset]` shows or resets it, and `[BotWatch` shows your own.
- New (`Shardfolk.Market`): with `Shardfolk.Social`, bots sell to any friend (standing 40 and up) for about 4.5% less (`friendSpreadPercent`, 25, of the plain gap between bid and ask), never below their lowest ask, and do not trade with a player they hold a deep grudge against. Gold over the price is no longer refused: the bot asks whether the rest is for it and takes it as a tip when the player accepts again.
- Fixed (`Shardfolk.Market`): a bot that would take a player's wts or wtb but is busy with a request for another player says so ("I'm with Lacey just now.") instead of "Nobody here has iron ingots to sell right now." It still does not trade until it is free, and another bot nearby that can trade answers as before.
- New (`Shardfolk.Mind`, `Shardfolk.Parties`): with `Shardfolk.Social`, a grumpy bot does a friend's favour, one with a grudge says "Get lost.", and bots do not join the party of a player they hold a grudge against.
- Changed: `patches/modernuo-bot-death.patch` and `patches/modernuo-bot-resurrect.patch` also tell the module who healed or resurrected a bot. Reverse the old ones and apply the new ones (see `patches/README.md`); with the old ones everything else works, but heals and resurrections earn no standing.
- Going back to v2.14.0 is safe for the memory files; see "Going back" in the `Shardfolk.Social` README for what it does with the new notes.
- Add-ons: `IBotAddon.Standing`, `Welcome`, `SpreadOff` and `RefusesTrade`, `BotAddons.StandingOf`, and `BotEvents.PlayerDeed` (see `docs/writing-addons.md`).

## v2.14.0 (2026-12-22)

- New (`Shardfolk.Mind`): words become deeds. A player can ask a bot, by name or while talking with it, to wait here, follow, lead the way ("take me to the bank", "to Briar's shop", "to Minoc"), go away, or say what it is doing. Rules read the line, not the LLM; the bot says yes only once it has started, and a no comes with the reason, in its own manner. Following stays inside the guards; leading does too, except to a bot's shop up to 25 tiles outside them or to the entrance of a dungeon the bot would dare hunt in, never inside. When it is too far or not safe, the bot gives real directions with a landmark. Grumpy and cautious bots may refuse. An attack ends a request at once. Settings `shardfolk.mind.requests` (true), `.waitMinutes` (5), `.followMinutes` (3) and `.requestsPerPlayer` (2). `[BotWatch` shows a bot's request and `[BotStats` counts them.
- New (`Shardfolk.Market`): "Bob, sell me 50 boards" and "Bob, buy my hides" are that bot's wtb and wts, with the same prices and trade window (needs `Shardfolk.Mind`). With no amount it asks how many; a bot with none names a bot shop that has some and offers to lead the way.
- New (`Shardfolk.Parties`): "join my party" in plain words (needs `Shardfolk.Mind`), and looser wording for companion orders: "Bob, follow me to the bank", "please wait here, Bob". The old orders work as before.
- New (`Shardfolk.Mind`): questions about a place lead there too: "I'm looking for the bank, can you take me?", "where's the bank?", "how do I get to Minoc?", "which way to the inn?", "show me the healer". A bot that cannot come says where it is. `[BotMind <bot> dungeons` shows how dangerous the nearest dungeons are for a bot and whether it would lead there.
- New (`Shardfolk.Market`): a bot shop can also be asked for by its sign ("Needle and Thread") or trade ("the tailor's shop"), and `[BotMarket shops` shows both.
- Fixed: LLM replies that agree to lead, follow, wait or fetch in other words than the listed ones ("Yes, yes, I can show you the way") are dropped when the bot is not doing it.
- Fixed: a bot leading a player went round a building from door to door, or stopped outside its back wall and called that there. The last 20 tiles or so of such a walk now go straight to a tile beside the goal and in sight of it, or to the door of its building, which the bot opens. On the way it passes over road nodes it cannot reach, and goes round a corner the pathfinder cuts though no player may (a lamp post by the road near Vesper stopped every walk to Covetous).
- Add-ons: `IBotAddon.TryRequest`, `FindPlace`, `TakesRequests` and `Order`; core `BotRequests`, `BotIntent` and `BotPlaces` (see `docs/writing-addons.md`).

## v2.13.0 (2026-12-22)

- Fixed: blacksmiths who could never work for want of a forge. A new crafter is a blacksmith only where a smith forge (a Forge waypoint with an anvil) is in reach of its home, by road; with no trade at all open there it takes another job. A smith with no forge near goes to one up to twice `maxWorkDistance` away, if the route planner finds a road there. `[BotAutoWaypoints` adds a Forge waypoint by every workable forge with an anvil in a guarded town or near a Hangout waypoint, not only by NPC smiths, and `[BotAutoWaypoints forges` adds those only. `[BotStats` counts smiths with no forge in reach, and with only a far one, and names the facet in its warning. Smiths made before with no forge in reach at all: `[BotOutfit smiths` lists them with the trade each would take, and `[BotOutfit smiths apply` changes it once (level kept, smith goods, ingots, ore and tools banked, gold kept); it never runs on its own, so a shard can place forges first. Smiths with no other trade open at home stay smiths.

- Fixed: tailors losing gold. While something pays at its skill, a crafter restocks only the materials that go into what pays and has not gone unsold, so tailors who can make leather goods that pay buy hides and leather and no cloth (no cloth item pays at NPC prices). Only with no shop in reach for what pays does it buy the rest, out of the daily `crafterPractiseGold`, as while practising, and not while saving for a house. That daily allowance is now kept in `bots.json`, so a restart no longer renews it.

## v2.12.1 (2026-12-22)

- Fixed: bots no longer describe their own actions in the first person in chat ("I turn toward the sound of my name. Oh, it's you."): the reply filter cuts such a stage direction at the start or end of a reply and keeps the speech, and the prompt asks for no "I nod" or "I turn toward". Real speech with those verbs stays ("I turn 30 next week", "I walk to Minoc every week", "I look forward to it").

- Fixed: players can resurrect bots. A bot ghost, party companion or not, accepts a resurrection offered to it (the Resurrection spell, a bandage, a healer NPC, Noble Sacrifice) a second later, as a player clicking CONTINUE would (a healer's fee comes from its bank); before, the spell said "Target is not a being" and every other offer was lost, as a bot has no client to click the gump. A companion thanks its rescuer and puts its outfit back on as after its own revive. Needs the new `patches/modernuo-bot-resurrect.patch` (three ModernUO files; see `patches/README.md`): apply it with `git apply`, and reverse it before removing the module.

- Fixed: a bot back on its feet no longer leaves gold, gems and loose items on its corpse. The daily rhythm logged it out (or walked it to a bank to log out) before it got there; now the trip back comes first, and a trip dropped on the way (a fight, a rescue, a walk that gave up) is planned again, at most 3 times. What a full pack refuses goes to its bank box instead of staying on the corpse.

- Docs: the READMEs are checked against the code and brought up to date (`Shardfolk.Mind`, shop houses, every wording of the companion orders, reversing the patches), and Known issues lists six more: house doors before AOS, blacksmiths with no forge, tailors losing gold, banked goods that are never used, islands with no plot for a shop, and first-person narration in LLM replies.

## v2.12.0 (2026-12-21)

- New (`Shardfolk.Market`): crafters and merchants buy their own shop house. Until now only builders got houses and only crafters and merchants open shops, so no bot shop ever appeared without the dev command. A crafter or merchant with goods to sell saves for a house (holding its gold back from outfits, player vendors, players' offers and practice materials), finds a plot near home by ModernUO's placement rules, pays and opens its shop. No waypoint is needed. On each facet no more bots save than there are free shop slots (`shopsPerFacet`), and one that gains nothing for 2 hours makes way for another. Settings `shardfolk.market.shopHouseCost` (10000) and `shardfolk.market.shopHouseFacets` (empty = every facet bots live on). `[BotMarket shops`, `[BotWatch` and `[BotStats` show savers and shop houses; each purchase is logged. Add-ons: optional `IBotAddon.SavingFor`.
- Fixed: a builder's build site was used up when the builder set out, even if no house was ever placed. It is now kept for that builder on the way and removed only once the house stands. A plot the placement rules refuse stays in the list but is skipped until a restart, with one warning naming it; a plot a builder fails to reach three times goes to the others, and it may try again half an hour later.
- New (`Shardfolk.Market`): shop houses come in sizes: a small house, small tower, two-story villa or two-story house. Bigger ones cost 2 to 4.4 times `shopHouseCost`, by ModernUO's deed prices. With enough for a small house a bot may hold out for a bigger one, the likelier the more gold it has (never below half the price); with no plot for it, or no gain in 2 hours, it takes a small one. `[BotMarket shops` shows each shop's kind of house.
- Fixed: bots could not open the doors of public houses that were not their own. A bot visiting a player's or bot's shop house stood shut in while a player watched, until it was rescued as "sealed in", and its walks from there failed. From AOS on bots now open a public house's doors by the rules players have (not banned, and the door's access level).
- Fixed: bots queued at shop doors. One whose path went through an open door that then shut, or that others stood in, walked at the wall beside it for up to 10 seconds; it now opens the door itself, or walks through past them.
- Fixed: rich builders never bought a deed or built. The gold for the deed filled their pack, a full pack goes before the job, and the reserve they kept from the bank was itself a full pack, so they idled for good. A builder now buys its deed and builds with a full pack, and any bot with a full pack banks its gold down to half a full pack's weight.
- Changed: a build site goes to the nearest builder that can take it. The first to ask got it, often one more than ten minutes' walk away; a builder now leaves a plot for a nearer one for up to 3 minutes, and takes the nearest of several. No builder goes farther than the new setting `shardfolk.buildSiteMaxTiles` (1000; 0 = any distance): a plot with none that near waits, and `[BotListWaypoints` says who is nearest and how far. The log says who sets out, how far and about how long, and when the house stands; `[BotListWaypoints` shows whether a plot is free, has a builder on the way, or was refused. `[BotAddWaypoint BuildSite` always stores the plot for your current facet only: one for "Both" could be used up by a builder on the other facet.
- Changed: builders' and shop houses are no longer all small brick. Each bot has its own kind of 7x7 house, always the same for that bot: stone and plaster, fieldstone, small brick, wood, wood and plaster, thatched roof, stone workshop or marble workshop. Houses that already stand stay as they are.

## v2.11.0 (2026-12-21)

- New: a **Modules** page in the `[Bots` panel, and `[BotModules [<name> on|off]`: which add-ons are installed and on. An Administrator can switch an installed one on or off; the choice is saved to `modernuo.json` (only that key changes, after a backup) and takes effect at the next restart. Game Masters see the page without the buttons. The Overview page has an add-ons line. Add-ons of your own: call `BotAddons.Declare` before the enabled check to be listed with a switch (see `docs/writing-addons.md`).
- New: bots name their houses, when they place one and at start-up for any whose sign has no name: after themselves ("Briar's Rest", "Halloran Lodge"), a made-up name ("The Oak Hearth"), or, for crafters and merchants, mostly after their trade ("Elin's Forge"). Canned patterns, no LLM; a bot's choice is always the same, and a house that already has a name is never renamed.
- Fixed: bots' houses no longer decay. From AOS on, ModernUO condemns a house whose owner has no account, so a bot's house fell 4.5 to 9 days after it was placed (5 on AOS and SE), with its vendor's stock left on the ground and its moving crate deleted. Bot houses are now set to never decay (`RestrictDecay`) when placed and at every start-up; a house already due to fall when the server starts still falls, but its vendor's stock and takings and its moving crate go to the bot's bank first. Start-up logs `Shardfolk: protected N bot houses, rescued goods from M`. See "Bot houses" in `docs/install.md` for the limits.
- Fixed: a trade box left on a bot by a save taken mid-trade is emptied into its pack at start-up even with `Shardfolk.Market` off (it stayed stuck until Market was on again).
- Fixed: a new bot that gets the serial of a deleted one no longer takes over its social memories, its bought-goods records or its shop, and a bot's end no longer deletes a vendor that is not its own. `market.json` now stores when it was saved (`SavedAt`). Records are dropped only when the bot is known to be newer than they are; a `market.json` from an older version keeps every record.

## v2.10.1 (2026-12-21)

- Fixed: saving LLM settings in the `[Bots` panel, and `[BotUninstall`, no longer rewrite `modernuo.json` from the settings loaded at start-up, which lost hand edits made while the server ran. The file is read again and only the `shardfolk.*` values being saved change (comments and layout stay); it is written to a temporary file and renamed into place, after the usual backup. A file that is not valid JSON is refused and left alone.
- Fixed: dormant bots (over `maxActive`) are blessed while dormant, so nothing can kill them, and one saved as a ghost stays a ghost until it wakes; they count toward `maxBots` for `[BotCreate`, `[BotPopulate` and auto-populate; `[BotDelete` finds them, and `[BotRetireFacet` and `[BotResetFacet` include them. When an active bot is deleted and leaves a free slot, a dormant bot wakes within 2 seconds instead of at the next restart. `[BotList` and the `[BotStats` "Bots:" line show how many are dormant. `bots.json` stores `BlessedWhileDormant`.

## v2.10.0 (2026-12-21)

- New add-on `Shardfolk.Mind`: lasting personalities. Each bot has Warmth, Greed and Nerve (0-100, 50 = neutral) next to its Chattiness. Existing bots get traits once, from words in their persona (against the average persona, so friendly and grumpy, greedy and generous come out roughly even) and their serial; new bots from a temperament that also tilts their job roll (brave towards adventurer and mage, cautious towards crafter, miner and merchant). Traits move when a bot flees, what it dares hunt, how often it greets, how long it lingers, how much it spends at player vendors, and its canned lines, emotes and a "Your manner: ..." prompt line. `[BotMind <name> [reroll]`, `[BotMind find <trait> [range]` (the nearest bots with a trait), a `[BotWatch` line and a `[BotStats` line. Settings `shardfolk.mind.*` (`enabled`, `personality`, `traitSpread`, `nerveFleeRange`).
- With `Shardfolk.Market`, a generous bot (Greed below 50) asks less when it sells, never below the middle of bid and ask plus 1, so prices stay inside the spread and the golden rule. Without Mind, prices are unchanged.
- Market: within 2 minutes of a wts/wtb, "how much?", "what's your price" and similar get the bot's price as a real offer ("deal" accepts it), and counter-offers ("50 a board", "50 each", "400 for the lot", "how about 45?") get a canned answer saying how they compare, with the bot's own price as a fresh offer: its ask when it sells, its bid when it buys. Prices never move for a counter-offer. These lines no longer go to chat, where the LLM answered without knowing the offer.
- Market: an LLM-worded offer that asks the player's price or ends in a question is not used; the plain offer line is said instead.
- `[BotMarket <item>` says what NPC shops pay and charge and when an item has had no trades, and shows the lowest ask a generous bot makes and what NPCs would pay for the lot.
- Market: "who has anything for sale", "what are you selling", "anything for sale?" and "who sells iron ingots" get canned answers from up to 3 nearby bots that can really sell: the nearest opens its offer at once ("... (say deal)"), the others say what they carry and their ask, then "Say wtb ..."; or "Nobody nearby has anything to sell right now." After such an answer no bot pitches to that player unasked for 5 minutes, and a bot whose unasked offer to them is still open doesn't answer twice. These lines never go to the LLM.
- Market: an LLM chat reply that claims goods the bot cannot sell ("I have some boards", "I might have boards for sale") is dropped for a polite no (new optional `IBotAddon.RejectReply`).
- `[BotMind find` searches 100 tiles by default, and with none in range lists the 5 nearest on the facet.
- LLM replies (and bot chatter) that promise a deed the bot will not do ("I'll follow you", "meet you at the bank", "I'll sell you", "on my way", "let's go") are dropped for a polite no. A party companion may still say it follows its own master. Request lines ("follow me", "sell me ...") answered without the LLM also get a polite no instead of a general line.
- `bots.json` stores `Warmth`, `Greed`, `Nerve` and `TraitsRolled`; profiles without them load neutral.
- Add-ons: new `IBotAddon` members `Tune`, `PromptStable`, `WatchLines`, `CannedLine`, `ProvidesTraits`, `Temperament`, `JobWeight`, `OnBotCreated`, `OnStarted` and `FollowsPlayer`, all optional; `BotTraits.Of`, `BotManager.AllBotProfiles`, and `PromiseCheck` on `BotLlm.RequestReply` (see `docs/writing-addons.md`).
- Chat: while a player's conversation partner is in range and alive but still thinking up or typing its answer, no other bot answers their unnamed lines.
- Chat: a bot a player talks to (by name, or as their conversation partner) stops its errand, faces them and waits until 30 s after their last line or until they walk out of hearing range, then carries on; it also waits until its own answer is said. Never while fighting, fleeing, controlled or following that player as a companion. New setting `chatHoldSeconds` (30, 0 = off).
- Market: goods a bot has offered or named to a player ("I've got 1 crossbow for 40 gold", a wtb offer) are kept for them for 8 minutes: no NPC sell trip or shop listing takes them meanwhile. New setting `market.holdGoodsMinutes` (8, 0 = off), new optional `IBotAddon.HoldsItem`; `[BotWatch` shows what a bot keeps.

## v2.9.2 (2026-12-20)

- Fixed: bots no longer narrate actions in chat ("Kaelen nods and starts walking..."): the prompt asks for spoken words only and the reply filter drops narration, keeping any quoted speech.

## v2.9.1 (2026-12-19)

- Fixed: a bot's memory no longer fills with the same note (such as "Talked with Lacey." repeated): a repeated note moves to the newest place, and repeats saved before are merged once at start-up. Docs: the README lists the Shardfolk.Market page; settings and chat pages describe the memory rule.

## v2.9.0 (2026-12-19)

- New `[BotRhythm [on|off]` (Administrator) and a **Daily rhythm** button + status line on the `[Bots` panel's Admin page, under the LLM rows: switch the daily rhythm on or off until restart, like `[BotLlm` (`shardfolk.dailyRhythm` still sets it for good and is what a restart goes back to); with no argument the command shows the state, the `shardfolk.dailyRhythm` value and the online/offline counts. Each switch is logged with who made it. Switched on, bots log out by the curve at the usual per-tick cap and a bring-back in progress ends; switched off, the logged-out bots come back over about 3 minutes, counted afresh. The Admin page's rows below moved down a little (your facet now shows beside its Delete button).

- New optional add-on **Shardfolk.Market** (`shardfolk.market.enabled`, on by default; settings in its README): bots trade with players. A player says `wts <item> <amount>` or `wtb <item> <amount>` near bots; one bot that needs (or has) the goods offers a lot with its count and total gold, and `deal` opens a real secure trade, which the bot accepts only when both sides are exactly right. Prices come from the NPC shop lists, always strictly between what NPCs pay and charge, moved by the last 7 days of bot-player trades (`market.json`, written with world saves). Hourly gold caps per bot and player, no selling a type back to bots within 24 h, at most 3 restarts after a cancel; offers and thanks are phrased by the LLM in the bot's voice when it keeps the exact numbers, else a plain line. Crafters and merchants with a house run a shop: one player vendor stocked with their own goods, wages paid from the bot's bank (a vendor that quits unpaid gives its stock and gold back to the bot; a new shop needs 180 gp in the bank). `[BotMarket` (GameMaster) shows prices, volumes and shops; with `shardfolk.devCommands`, `[BotMarket shop|tend <bot> [payday]` set up, tend or pay a bot's shop now for testing.

- Bots buying at player vendors never pay the NPC shop price or more for an item, whatever `vendorPriceMultiplier` says; with the Market add-on they also pay no more than its bid for that lot. New `vendorLog` (off) logs what a bot decided at each vendor it browses, also shown by `[BotWatch`.

- The LLM reply filter also rejects meta text (a bot talking about roles or "my response", or a line ending in `:`), and the phrasing prompt asks for the spoken words only. Core additions for add-ons: `BotManager.PickListener`, `BotBrain.StartErrand` and `RequestPhrasing`, `BotEconomy.PlayerVendorPriceCap`, `BotEvents.ItemBought`.

- Fixed: bot bodies were left without a profile (orphans) when bots were deleted after the last world save and the server then stopped without saving. `bots.json` was also written at shutdown, when ModernUO saves no world. It is now written only with world saves, so after any stop the profiles and bodies come from the same save. New `[BotOrphans delete force` (Administrator) deletes orphans past the safety guard when you know `bots.json` is right (never when it was not loaded). The `[Bots` panel's Delete orphans asks first, showing the count per facet and house owners, and the guard's reason when it refuses. Orphans logged out on the internal map are now deleted too, and every deletion is logged with who did it.

## v2.8.0 (2026-12-17)

- Better party companions (Shardfolk.Parties): a companion gives up for `unreachableSeconds` (30) on a foe it gets no closer to for `chaseStuckSeconds` (4) or has no path to, and says so when it was ordered to attack it; a pure mage holds still and casts anywhere within `spellRange`, and below `manaReservePercent` stays by its master and heals instead of punching (it only fists what hits it in melee); a stuck companion no longer pops beside its master but sidesteps, tries a fresh path and says it's stuck (`CatchUp` is unchanged); with `companionUpgrades` (on), a companion buys its next outfit upgrade while its master stands still in town for `upgradeIdleSeconds` (20) and the shop is within `upgradeShopRange` (15), by the core rules (NPC price, gold reserve, old piece deleted), cancelled by a fight, an order or the master moving away. Core: bots' attack spells are one of the three strongest they can cast, picked 60/30/10, instead of always the strongest; new public `BotOutfits.TryFindUpgradeNear` / `BuyUpgrade` for add-ons that control a bot.

## v2.7.0 (2026-12-16)

- New `[BotUninstall [confirm] [houses]` (Administrator), for removing the module: reports the bots per facet (dormant, logged-out and dead ones included), orphan bodies, `[BotRoads route` markers and house-owning bots; `confirm` within 2 minutes of that report deletes them, sets `shardfolk.enabled` false in `modernuo.json` (backed up first), refuses bot creation until restart and saves the world. House owners are kept unless `houses` is given. `docs/install.md` "Uninstall" now starts with it, keeps the manual route as a fallback (on every facet that has bots, not only those in `shardfolk.facets`), says the `[BotRoads route` marker is the only Shardfolk type a world save can hold, and mentions a shard's own extras to remove. The `[Bots` panel's Admin page has the same as an Uninstall section: **Survey** (the report, with long lists cut short), an "Also delete bots that own houses" box and **Uninstall**, which asks first and runs the same code as `[BotUninstall confirm`; afterwards the panel shows only that Shardfolk is uninstalled and what to do next. The `[Bots` panel's LLM settings page has its Back button at the bottom, like the other pages, and it and the bot page's Back to the list show a left arrow.

## v2.6.4 (2026-12-16)

- Fix: a bot on a far trip no longer walks in circles when a player follows it. Leaving sight
  (a watched bot that is stuck or gets no closer) lasts at most 3 legs: still seen after 2 legs
  by the player who followed, after 3 legs, when an escape leg is stuck or once within
  `farTravelTiles` of the goal, the bot walks on toward its goal (direct path or road graph
  route), and that player can't make it leave sight again on that walk while they still see
  it; a walk leaves sight at most twice. Escape legs prefer to end out of sight, then not to go
  back the way the bot came, then to lead toward the goal. On a road graph route, reaching its
  next nodes counts as headway, so a route that bends away from the goal no longer sets the bot
  leaving sight. Unseen bots still fast-travel as before. `[BotWatch` marks escape legs
  "(leaving sight)" and the walk log says why leaving sight ended.
- Bots no longer fill a busy bank or hangout in a solid square. A hangout takes about one bot
  per 7 tiles of its ring; the bots there stand in groups of 2-3 facing each other, with two
  empty tiles between groups, and about a third of the tiles (fixed per hangout) is never used,
  so the groups do not line up in a grid. Hangout rings leave out the tiles beside each door and
  the shortest walk from each door to a banker, so the way in stays open. This fixes a busy
  Yew bank being blocked from its south door: the crowd stood on the tiles inside it, so bots
  and players coming from the street south could not reach the bankers. Bots that do not fit
  go to the next hangout in range, stroll near home, or else go home, instead of standing at
  the full hangout without a spot; bots at a hangout no longer shuffle out of their group.
  `[BotWatch` shows the bot's spot (with how full its hangout is) under its current step,
  starts its log with what the bot is doing, and says why a bot holds no spot. `[BotStats`
  (and the `[Bots` Stats page) lists the 5 busiest 8x8-tile areas per facet with the nearest
  waypoint, what the bots there are doing and which spots they hold.
- Docs: the Quick start says what access each step needs and uses the spawner command's main
  name (`[ImportSpawners`); the README no longer starts with two stray table rows, and says
  `bots.json` is written with world saves, that the panel's LLM settings save rewrites
  `modernuo.json`, and that `devCommands` also registers `[BotLootTest`. Known issues lists
  bots crowding into a square at busy hangouts on large shards.
- Docs: the README is split into short pages under docs/, with add-on and patch docs in their
  own folders.
- Docs: docs/writing-addons.md is now a guide to writing an add-on, with a reference for each
  IBotAddon member and BotEvents event and a minimal example.

## v2.6.3 (2026-12-15)

- A revived bot comes back in its death robe, as a player does, with bandages to have
  `reviveBandages` (5). Its outfit (clothes, armour, weapon, tools) waits out of reach in a bag
  in its bank box and goes back on when it reaches its corpse, `deathRobeSeconds` (30) after the
  resurrection when it is not going back or gave up on the way, and at the latest after 15
  minutes. The bag is saved with the world: a bot robed when the shard stops dresses at its
  first think after the restart. New settings `deathRobe` (on), `deathRobeSeconds`,
  `reviveBandages`: new settings in a patch release, by the maintainer's choice, as reviving
  bots fully dressed was an oversight in the corpse return.

## v2.6.2 (2026-12-15)

- Fix: a revived bot goes back for its corpse and takes its belongings (what it wore goes back
  on, the rest into its pack). It leaves the corpse when it is gone, empty, on another facet or
  beyond `maxWorkDistance`, when it lies in or by a dungeon rated at or above `huntMaxDanger`
  for the bot or at a waypoint marked dangerous, or when what killed it (a player, or a
  creature rated at or above `huntMaxDanger`) is still nearby; a corpse that decayed on the way
  is given up, and so is one the bot cannot get out to (shut in where it stands). A walk back
  that gives up drops the trip once (counted in `[BotStats`, reason in `[BotWatch`) and the bot
  goes back to its job. `[BotStats` shows the trips. Reported by Couls (#4).
- Bots walk straight to a goal within 36 tiles that the pathfinder reaches, instead of along
  the road graph route, which in Britain was up to ten times longer. A route search that finds
  nothing (from inside a building with shut doors) is made again once the bot has moved 8 tiles.
- `[BotLootTest` accepts a quoted bot name, as `[GoBot` does (`[BotLootTest "Willow Ironhand" OgreLord`),
  and says when the last word is a misspelt creature type instead of "No bot named …".

## v2.6.1 (2026-12-15)

- Fix: `BotCrafting.RollNew` no longer calls `Utility.RandomMinMax(0, int.MaxValue)` (overflows on ModernUO 0.15.6.292), so `[BotPopulate` creates crafter bots again.
- Fix: a fleeing bot stops running when the flee ends instead of carrying on to the guarded
  town (or dungeon entrance) it ran for, and goes on from where it stands. The flee ends at
  once when the attacker is dead, deleted or on another facet; an attacker only out of reach
  still gets `fleeGiveUpSeconds`.

## v2.6.0 (2026-12-14)

- Novice level: a novice's main skill now starts at 40 (was 35), the default
  `shardfolk.parties.minCombatSkill`, so every new adventurer and mage can join a party.
- Shardfolk.Social add-on (`shardfolk.social.*`): bots remember the players they meet (talks,
  vendor buys, parties, fights) for LLM replies and greetings; idle bots chat with each other
  where players can see them (canned, or one background LLM request that never delays a
  player). Storage in `social.json`, or `social.db` with SQLite in the shard's build.
  `[BotSocial`, `[BotStats` lines. Core: new `IBotAddon` hooks (PromptExtra, OnAnswered,
  KeepsPlayerNotes, Greeting, AddStatsLines), `BotEvents`, `BotManager.Say`, background LLM
  requests, and a shared world-save writer for `bots.json`.

## v2.5.0 (2026-12-13)

- Daily rhythm (`dailyRhythm`, off by default; `rhythmPeakPercent`, `rhythmPeakHour`,
  `rhythmLowPercent`, `rhythmLowHour`, `rhythmTimeZone`): the share of each home facet's bots
  that is online follows a smooth curve over the day. Each bot has a fixed play style (early,
  evening or night, saved in `bots.json`). A bot logs out after its current step, never while
  fighting, controlled by an add-on or inside a dungeon a player watches; seen by a player, it
  first walks to its house, an inn, a bank or a hangout. It logs back in where it left, never in
  a player's sight. Turning the setting off brings every logged-out bot back over a few minutes.
  `[BotList`, `[BotStats`, `[BotWatch`, `[GoBot` and the `[Bots` panel show online and offline
  bots; `[BotOrphans` also lists bodies with no profile waiting on the internal map.
- LLM context: the system prompt puts the stable parts first (`llmWorldNote`, the rules, the
  persona and trade), then one context line (time of day, place and nearest waypoint, activity,
  something it sells and wants, its latest death) and its memory, under about 350 tokens. The
  last `llmHistoryLines` exchanges with the same speaker go along as chat messages. `[BotStats`
  shows the average LLM reply time and prompt length.
- Where-answers (`whereAnswers`, on by default): "where is Minoc bank?" naming a known place on
  the speaker's facet gets an instant answer with direction and distance, without the LLM.
- `[Bots` panel LLM settings (Admin page): Owners edit the LLM connection, Administrators see it
  read-only. Save validates, backs up `modernuo.json` (the last 5 copies) and applies without a
  restart; Test tries the typed values before saving. New setting `llmApiKey`.
- Start-up warns about bots whose job is not a known job (made by `[BotCreate` before v1.7.0).
- New dev command `[BotDeleteBody` (with `devCommands`).

## v2.4.5 (2026-12-13)

- Unique bot names. Every new bot gets a first and a last name, unique among bots and real
  player characters, never numbered (no more Hank2): 110 first names per gender and 112
  descriptive last names, then one-word compounds (Iron + hand). A last name is never a job or
  trade (a job or trade word, or one ending in smith, maker or monger); Fletcher, Cooper and
  Wainwright are kept. Every name passes ModernUO's own player-name check (at most 16
  characters with the space). At start-up, bots with a digit, a job last name, a name ModernUO
  would refuse, a player character's name, or another bot's name (the lowest serial keeps it)
  are renamed, keeping a real first name; their maker's marks and memory notes follow. The log
  says "Shardfolk: renamed N bots (...)" and the renames go to
  `Data/Shardfolk/renames-<date>.txt`. New setting `fixBotNames` (default `true`) turns the
  clean-up off: a new setting in a patch release, as in v1.4.1, because it only switches off a fix.
- `[BotCreate` takes a quoted first and last name (`[BotCreate "Hank Ironhand" crafter`) and
  refuses a one-word name, a name in use by a bot or player character, digits, or a job last
  name; no name, `random`, or a job first makes one up. The `[Bots` panel's New bot box takes a
  first and last name, or blank for a made-up one. Existing unique one-word bots stay.
- Fix: a party order naming a companion by full name goes to that companion, even when an
  earlier companion shares its first name. `[GoBot "First Last"` accepts quotes.

## v2.4.4 (2026-12-09)

- Fix: a bot that finds its hangout and the next one full now always strolls to a free tile of
  its own near home, instead of giving up (about half the time in a crowd) and walking onto the
  full hangout. It skips stroll spots whose tiles are all taken, and if its random tries find
  none, takes the nearest free one to home.

## v2.4.3 (2026-12-09)

- `[Bots` panel decluttered: the Bots page has Create and Inspect tabs (Inspect lists 13 bots a
  page, crafters show their speciality, and the count sits between the page arrows), and the
  Waypoints page has Waypoints and Spawns tabs, each with only its own fields. Overview lines no
  longer run past the panel (the think line is split in two), and the nav labels are shortened
  to WAYPOINTS and STATS. Each tab's '?' help says what it shows.
- Fix: closing the `[Bots` help, or switching tabs, no longer clears the "here" and "this facet
  only" boxes.

## v2.4.2 (2026-12-09)

- Dungeon exits: any walk that starts inside a dungeon reached by teleporter and goes outside it
  (a trip to a healer, shop or bank, another dungeon, home after fleeing, a plan begun in there
  after a restart or a dropped plan) first leaves by the dungeon's exit teleporter, or straight
  out with none, as a player would; fast travel across a gate is timed as the walk to the gate
  plus the walk on from the entrance, never the straight line, so bots no longer stand for
  minutes on a dungeon's landing tile. A bot already inside the dungeon it chooses hunts on in
  there; vendors are chosen by their distance from the entrance; a death inside counts against
  the dungeon's waypoint (as meant since v2.4.0), and `[BotStats` lists deaths per dungeon and
  the exits taken.
- Busy hangouts: new settings `spotHangoutRingTiles` and `spotDungeonRingTiles` (6, at most 8)
  widen the spot rings at hangouts and dungeons; a bot that finds its hangout full goes to the
  next hangout in range, else strolls near home, before the walk made before spots; with a full
  dungeon ring it walks onto any free tile within reach instead of staying on the landing tile,
  and a bot coming out of a dungeon steps off the exit teleporter's destination tile. `[BotStats`
  lists the 5 hangouts whose ring was full most often.

## v2.4.1 (2026-12-08)

- Personal spots: bots at a bank, shop, healer, player vendor, forge, mine, tree, dungeon, hangout
  or home each pick their own tile in rings around it (in sight of it; for a forge, only tiles in
  reach of it), claim it while they use it, face what they came for, and move off a tile another
  mobile shares; fast travel puts them on their spot, bots step off a dungeon gate's landing tile,
  and idle shuffling never steps onto a taken tile. New settings `spotSpread` (true; false = as
  before), `spotRingTiles` (4) and `spotClaimSeconds` (180). `[BotStats` shows the tiles where two
  or more bots stand, the spots claimed and the picks that found no free tile; `[BotWatch` shows
  the bot's spot.

## v2.4.0 (2026-12-08)

- Combat and danger. Attacked fighters (adventurers, mages, anyone holding a real weapon)
  fight back with ModernUO's own combat, bandages and healing spells; non-fighters, fighters
  at or below `fleeHealthPercent` and fighters attacked by something rated at or above
  `fleeDanger` run for a guarded town (or out of the dungeon), calling the guards in town.
  Bots never start a fight with a player. Watched hunting: an adventurer or mage that a player
  character watches fights real creatures within `huntRange` of its dungeon spot that no
  player has touched and that rate below `huntMaxDanger`, walking out to them and back; such
  rounds pay no simulated loot. Bots loot their kills at once (gold and gems) when they would
  have looting rights as a player, never a corpse a real player has rights to. Deaths are
  remembered: a bot avoids the waypoint it died at for `dangerHours`, and `dangerDeaths` bot
  deaths at one waypoint mark it dangerous for all. Dungeon waypoints are rated by their
  spawn, inside the dungeon too (found through the entrance teleporter): bots pick dungeons
  that fit their power, then unrated ones (no hostile spawn found), then the least dangerous;
  they go in through the entrance, hunt inside and come back out. A watched round with nothing
  to hunt is spent on idle actions instead of swinging at air. New settings `selfDefence`,
  `fleeHealthPercent`, `fleeDanger`, `fleeGiveUpSeconds`, `watchedHunting`, `huntRange`,
  `huntMaxDanger`, `huntLog`, `bandagesWanted`, `dangerHours`, `dangerRadius`, `dangerDeaths`,
  `dangerWindowMinutes`; `[BotStats fights` (fights, hunts, loot, dangerous waypoints, dungeon
  ratings), `[BotStats reset`; `[BotWatch` shows a bot's memory, avoided waypoints and its
  power against its dungeon; `[BotLootTest` (with `devCommands`).

## v2.3.6 (2026-12-07)

- `[BotCheckWaypoints` (and the `[Bots` panel's check) no longer counts players, bots or NPCs
  standing at a waypoint: a crowded bank or mine was reported as "nowhere to stand" and `fix`
  removed it. The road graph build likewise links a waypoint into the graph even while a crowd
  stands on it.

## v2.3.5 (2026-12-07)

- Crafter specialities: each crafter is a blacksmith, tailor, carpenter, tinker or bowyer
  (`crafterSpecialities`, `crafterMix`), with its own skills, stats, persona, wants and work
  clothes. Crafters use ModernUO's own craft code: real items, success and exceptional chances,
  material loss on failure, skill gains and tool wear. They buy their tools and materials from
  NPCs (only above their gold reserve), mine or chop their own when they cannot, and sell
  their work to NPCs; items nobody buys are kept to 3. Existing crafters get a speciality once,
  keeping their level. New Tree waypoints (`[BotAutoWaypoints trees`) for chopping with a
  bought axe; `[BotCreate <name> crafter <speciality>`, a speciality picker in `[Bots`, and
  crafter lines per speciality in `[BotStats`. Outfit tools are now put in the pack and reused
  instead of being deleted and made again.
- Crafter specialities follow the tool sellers: a crafter only rolls a trade whose tool an NPC
  within `maxWorkDistance` of its home sells (blacksmith always), and a crafter that has one with
  no seller in reach changes trade once, keeping its level. Crafters go as far as
  `maxWorkDistance` for a tool, and make the same item up to 5 times in a row ("make last").
- Crafters look as far as for a tool for a shop with materials in stock, and keep at most 10
  goods that nobody buys or that went unsold (3 of any one). Crafters with nothing that pays at
  their skill practise on the cheapest item they can still gain skill on, buying its materials
  only within the new `crafterPractiseGold` a day (default 500). Bots going to smelt pass over
  Forge waypoints with no forge by them, and a smith or tinker with no ingots and no Mine
  waypoint says so in the log.
- Crafters clear out what an old trade left in their pack once (after a trade change, and once
  for every crafter): another trade's goods and materials go to an NPC that buys them, the rest to
  the bank. Only smiths and tinkers smelt or mine because they hold ore; crafters gather materials
  only when short of them, bank a full pack of their own material, and buy materials up to twice
  `maxWorkDistance` away when none nearer has them.
- Crafters buy tools and materials only from a shop they can reach by road from home (where the
  facet has a road graph), never from one on an island. The tool-seller rule for rolling a trade
  uses the same road check.
- Bots gain skill while gathering: each chop or mining cycle (crafters and miners) makes a real
  Lumberjacking or Mining check, with yields as before. While something pays, crafters spend the
  new `crafterTrainPercent` (default 20) of their choices on an item they can still gain on.
- Bots chop only at Tree waypoints by a guarded town (in it or within 15 tiles) that the road
  graph joins to their home; `[BotCheckWaypoints` flags the others (`fix` removes them) and
  `[BotAutoWaypoints trees` no longer makes them. Materials beyond `maxWorkDistance` are bought
  only by a crafter that cannot gather its own. A tool purchase that fails (no gold after a death,
  say) waits ten minutes instead of walking back to the shop every few seconds. Crafters use their
  most worn tool first and keep at most one spare; extra tools are sold or banked with their goods.
- Crafters empty the boxes and crates they made before selling or banking them, as NPCs buy
  only empty ones (a crafted box holds its key; the key is thrown away with it, anything else goes
  in the pack and sells too). Goods the nearest shop does not buy are taken to another NPC in reach
  that does, and count as unsold only if none buys them. Together these stopped carpenters from
  selling any containers and then from crafting at all.
- Bots know more greetings ("hai", "hiya", "heya", "howdy", "ahoy"): "Hai Finn" now speaks to
  Finn rather than to whoever is near.
- NPC shops bots buy from refill as they do for players (hourly; sold-out items come back doubled,
  up to 999). Before, only a player opening the shop's buy list refilled it, so a shop bots emptied
  stayed empty.

## v2.3.4 (2026-12-07)

- Outfits and levels: bots wear real items by job and level, under the items' own Str and
  gender rules. Adventurers wear leather, studded, chain and ringmail, or plate with a weapon
  for their rolled weapon skill and a shield with Parry; mages wear a robe and leather that allows
  full meditation, and hold a spellbook; the other jobs wear job clothes, and workers hold their
  tool. Hues come from the bot's serial. Everything given is blessed and cannot be moved, so it
  stays on through death and is never looted, sold or banked. New adventurers, mages, crafters,
  miners and builders roll a level (40/35/20/5% novice to master) that sets their main skills
  and stat; existing ones roll once and are dressed once, a few a second while no player can see
  them (the start-up log previews the re-roll). Adventurers now roll Swords, Macing, Fencing or
  Archery. A fighter or mage that reaches a new level buys the better pieces from an NPC shop
  with its own gold, above its reserve. New settings `outfits`, `outfitTools`,
  `outfitRelevelExisting`, `outfitUpgrades`; new command `[BotOutfit <name|all|preview>`
  (and `[BotOutfit <name> show|shopnow` to see a bot's wanted pieces, shops, prices and
  shopping state, or send it shopping now) and Re-dress buttons on the `[Bots` panel; `[BotStats` counts outfits and the items bots wear. The
  `Shardfolk.Parties` companion kit now comes from the same builder. Adventurer Str now ranges
  50-100 and mage Int 55-95 (set by level), and no skill starts above 95.
- Upgrades: a piece no shop near home sells no longer holds up the rest, and when none is sold
  near home the bot travels up to `maxWorkDistance` for it (war forks are sold by weaponsmiths
  only). A fighter whose best weapon skill changes buys the weapon for it, and a new weapon
  replaces the one in the other hand.
- A bot that gets stronger buys the pieces it was too weak for at its level. Every purchase is
  logged with the shop and price.
- Workers swap tools for the work at hand: a crafter mining its own ore holds a pickaxe, and its
  hammer again afterwards.
- Every resurrection of a bot (staff `[res`, healers, ankhs, spells), not only its own revive,
  removes the death robe it made and gives back missing outfit pieces.
- Smiths no longer stand idle in a town whose nearest Forge waypoint has no anvil: such a
  waypoint no longer keeps them from the town's smithy that has one.
- Bots get into shops and houses behind closed doors: within a leg of the goal a bot with no
  path walks to the door on the way (the shop's own or the street door before it), on the
  outside, opens it and goes in. Before, a watched bot walked into the wall and gave up. A
  shop a player is standing near also gets a walk-in spot again: a bot no longer waits and
  gives up on it because the closed door hid every path in.

## v2.3.3 (2026-12-06)

- Road graph builds keep one line per facet: when a build of one or more facets ends, the `[Bots`
  Roads page lists each ("Felucca: done, 34,840 nodes, 2.9 s"), failed or skipped ones in red with
  the reason, and the same lines go to the journal and the log. Before, only the last facet's
  result was shown. A failed file save is reported instead of being overwritten by the "done"
  line, and `facets` names that are not a map on the server are listed as skipped.

## v2.3.2 (2026-12-06)

- `[Bots` (GameMaster): a staff control panel for every Shardfolk command, laid out like
  `[Admin`, with pages for the overview, bots, waypoints and spawns, roads, stats and debug,
  and admin (Administrators only). Buttons run the existing commands and show their reply;
  deletes, retires, resets, clears and fixes ask first, naming the count. The Waypoints page lists
  waypoints (Del, Go, #, Kind, Label, Location, Facet) and spawn points (Del, Go, #, Label,
  Location, Facet, Radius) in columns, with kind and facet filters and paging. Road builds show
  their progress; the "Build all" button names the facets it builds (those in `facets`, one after
  the other). A '?' help on each page, and a README guide ("Staff panel ([Bots)").
- `[BotAutoWaypoints` adds a Mine only where a bot can stand on or next to mineable ground and walk
  there from the town (over the road graph, when the facet has one). A spot that fails is passed
  over for the next one instead of ending the search, and is no longer reported on every run.
- `[BotClearWaypoints` refuses an unknown kind and `[BotRetireFacet` a name that is not a
  facet; no other command changes.

## v2.3.1 (2026-12-06)

- Text only, no behaviour change: the start-up line is now `Shardfolk X.Y.Z loaded`, the
  read-only error names only `Backups/Shardfolk`, and the README moves the upgrade notes for
  shards set up before 2.0.0 to an appendix, "Upgrading from versions before 2.0.0". Old
  setting names and the old data folder are still read and copied as before; the start-up
  warning now calls them "old pre-2.0 setting names".

## v2.3.0 (2026-12-06)

- `[BotStats [reset]` (GameMaster): what the bots did in the last 60 minutes and since start-up:
  bots per facet, activity shares, walks, rescues, fast travel, road routes, chat and LLM,
  banking, think time, and the bots.json save times. New setting `statsLogMinutes` logs a
  one-line summary every so many minutes (0 = off). `[BotList` shows the think time over the
  last minute.
- `[BotWatch <name>` / `[BotWatch` / `[BotWatch off` (GameMaster): records the last 20
  decisions of one bot (plans, steps, walk legs and their results, chat).
- `[GoBot [name]`: an optional name goes to that bot (the nearest one if several share it).
- Player checks (sight, nearest player, greetings) use a list of online players instead of
  range scans. New setting `resumeSpreadSeconds` (default 10): at start-up, and when the first
  player logs in to an empty shard, bots resume over that many seconds instead of all at once;
  a bot a player can see resumes at once.
- Full packs: new setting `packFullPercent` (default 85). A bot over it stops gathering,
  working and shopping: a miner smelts its ore first, then it sells its job's surplus, else
  carries it and extra gold to a banker (deposits work within 12 tiles of the banker, as for
  players), else hangs out. An item its pack refuses goes to its bank box, else is deleted;
  both are counted in `[BotStats` and logged with the bot, item and pack weight.
- bots.json is written only with world saves and at shutdown, in step with the bodies: the
  profiles are copied on the world thread (reusing the copies from save to save) and
  serialized and written on the world-save writer thread.
- Fixed: at a crowded goal (10,000 bots at one mine) a fast-travelling bot dropped its plan as
  "nowhere to stand" and replanned the same trip every 10 s, warning that the waypoint was
  outdated. It now stands up to 3 tiles further out, else skips the goal for
  `walkBlockMinutes`; only a goal unstandable without the mobiles is reported.
- Fixed: bots smelted and smithed at any Forge waypoint, or anywhere at all with none in
  range, through walls included. A smelt step now needs a forge within 2 tiles and a smithing
  step a forge and an anvil (ModernUO's own check), and the forge must be on the bot's side of
  any wall: a walk of at most 3 steps reaches a tile next to it. Without one the bot drops the
  plan and avoids that waypoint for `walkBlockMinutes` (never a replan loop), and uses another
  forge, the bank or other work; `[BotStats` counts "no forge in range". Forge picks are the
  waypoint itself, not spread around it, and smiths only use Forge waypoints with an anvil.
- Fixed: `[BotAutoWaypoints` put Forge waypoints next to smith NPCs, often nowhere near a
  forge; they now go within 1 tile of the nearest real forge (within 30 tiles), preferring
  one with an anvil. `[BotCheckWaypoints` says why each waypoint fails and `fix` removes Forge
  waypoints with no workable forge within 1 tile; `[BotAddWaypoint Forge` refuses such a spot.
  `[BotAutoWaypoints` (and `[BotResetFacet`) run the same check before adding any waypoint
  and list the spots they skip, so auto no longer re-adds what `fix` removed.
- Fixed: a bot whose body was deleted with `[remove` or `[Delete` stayed in the bot list (map
  "(none)", counted toward `maxBots`) and in bots.json until the next start-up; it is now
  removed with its profile at its next think, as `[BotDelete` does.

## v2.2.0 (2026-12-04)

- Multi-facet: `"Both"` on waypoints and spawn points now means Felucca and Trammel only (those
  listed in `shardfolk.facets`), not every facet, so Malas, Ilshenar, Tokuno, Ter Mur and custom
  facets never get Britannia's coordinates; `[BotAddWaypoint` stores the facet's own name there,
  and `[BotCheckWaypoints` narrows a "Both" waypoint that fails on one of the two. New setting
  `autoPopulateFacets` (e.g. `Felucca=1000,Trammel=1000,Malas=400`): start-up tops each facet up
  to its target and `[BotPopulate` sends each new bot to the facet furthest below its target.
  Empty keeps the old behaviour (`autoPopulateTarget`).

## v2.1.0 (2026-12-04)

- Road graph: a bot a player sees, walking to a goal more than `walkLegTiles` away, follows a
  route over a per-facet walking graph, so it goes round lakes and mountains and out of walled
  towns; its legs head for the route's next node, and the leg, stuck, sidestep, door and
  leave-sight rules stay as they were. `[BotRoads build [facet]` (Administrator) builds
  `Data/Shardfolk/roads-<facet>.bin` on the world thread in ~20 ms slices; with no file a facet
  walks exactly as before. Nodes every `roadGridTiles` tiles plus one per waypoint (linked
  through doors a bot may open), edges checked both ways with ModernUO's pathfinder, road land
  tiles cheaper. A failed route leg makes that edge cost more for every bot for a while and the
  bot replans once; a second failure drops the route. A routed walk's timeout is at least 30 s
  plus 0.6 s per route step. `[BotRoads info`, `route` (markers for 60 s) and `tile`
  (GameMaster). New settings `roadGraph`, `roadGridTiles`, `roadCostFactor`, `roadTileIds`
  (added to the built-in road tiles), `roadMaxExpand`, `roadSearchesPerTick`,
  `roadPenaltyMinutes`. See the README, "Road graph". Roads files are shard data: don't commit
  them.

## v2.0.1 (2026-12-03)

- `shardfolk.llmMaxConcurrent` now defaults to 1 (was 2): KoboldCpp answers one request at a
  time. Raise it only if the LLM server runs requests in parallel. A shard that sets the key
  keeps its value.
- Chat: a bot whose first name is also a common word (Will, Rose, Mark, Willow, Rowan,
  Sable, Finn, ... about 65 built in) is named by that first name only when the line is
  addressed to it: the line is just the name, the name is followed by `,` `:` `!` or `?`, or
  a greeting, thanks or farewell word or `@` comes before it. "I will go" no longer calls
  Will; "hail Will", "Will, ore?" and the full name "Will Cooper" still do. Other names keep
  the whole-word rule. Also applies to party chat (Parties add-on).
- `[BotChatTest` (GameMaster, only with `devCommands`): checks the naming rules against fixed
  cases and prints pass/fail for each.

## v2.0.0 (2026-12-03)

- **Renamed to Shardfolk** (breaking for code, not for data or settings). The repository is
  now `Kol-ri/modernuo-shardfolk` (the old URL redirects), the namespace is
  `Server.Shardfolk`, the folders are `Shardfolk/` and `Shardfolk.Parties/`, and the
  ModernUO patches use the new namespace. Bot classes and every `[Bot*` command keep their
  names; the module adds no types to the world save, so saves load unchanged.
- Settings are `shardfolk.*` and `shardfolk.parties.*`. Old `playerBots.*` keys are still
  read when the new key is missing; start-up logs one warning listing every old key to
  rename (and any old key ignored because its new one is set too).
- Data moves to `Data/Shardfolk/`: on the first start without it, `Data/PlayerBots/` is
  copied across (the old folder is left as a backup and not read again). Profile snapshots
  go to `Backups/Shardfolk/`.
- The start-up line is now "Shardfolk X.Y.Z loaded (formerly PlayerBots)", and log lines
  start with `Shardfolk:`.

## v1.7.0 (2026-12-03)

- Doors: bots open closed doors in their way the way players do (`playerBots.openDoors`,
  true): a step blocked by a door opens it, and a bot that finds no path walks to the nearest
  door it may open. Bots never open a locked door, and open a house door only in a house they
  own or co-own. See the README, "Doors".
- The walk-away test for places bots are put now needs a tile 12 tiles away, reached through
  doors the bot may open, so a room whose only exits are locked doors counts as sealed:
  `[BotCheckWaypoints` reports such waypoints, start-up re-homes such homes, and a bot sealed
  in one is rescued once nobody watches.
- Hangouts, forges and other non-mine waypoints are picked only among those within
  `playerBots.waypointSpreadTiles` (40) of the nearest, so a town with one hangout no longer
  sends bots strolling to the next town (they could be ~380 tiles away).
- `[BotCreate` refuses an unknown job and lists the valid ones.
- Idle life: a bot a player can see while it waits (standing around, a deferred rescue, a
  watched goal) turns, glances at players, shuffles a tile or two, now and then bows or salutes,
  and rarely emotes; a standing or working bot greets a player who comes close (one bot per
  player per minute, the same bot once per half hour), and a reply to the greeting goes to that
  bot. Bots face whoever they answer, and a working bot turns back to its work afterwards. Bots
  no player is near do none of this. See the README, "Idle life". New settings:
  `playerBots.idleLife` (true), `idleWanderTiles` (2), `idleEmotePercent` (3), `greetRange` (5),
  `greetRepeatMinutes` (30) and `greetCooldownSeconds` (60).

## v1.6.0 (2026-12-03)

- Chat: at most one bot answers each spoken line: the nearest bot named in it (full or first
  name as a whole word: "thanks" no longer wakes Hank); none if the line names only someone in
  range who can't answer; else the bot the player is talking with; else one bot that passes its
  Chattiness roll. LLM replies are cleaned (first line only; no name prefixes, *actions*,
  markdown or emojis; AI talk, blocked words, links and echoes dropped; long lines cut at a
  sentence or word), and canned lines fit what was said (greeting, thanks, farewell, trade,
  question). Party chat names companions the same way. See the README, "Chat". New settings:
  `playerBots.chatFollowUpSeconds` (30), `chatAmbientCooldownSeconds` (20) and
  `llmBlockedWords` (empty).

## v1.5.0 (2026-12-03)

- Pathing: bots walk long distances in pathfinder-checked legs. A walk that gets no closer
  sidesteps, then blocks that goal (or that NPC, wherever it wanders) for the bot; three
  blocked walks in a row lead to a rescue. A bot never appears, vanishes or is moved in a
  player's sight: a seen bot walks out of sight before it fast-travels (away from the player
  if it is stuck), a bot standing in for a fast trip starts walking when a player comes near,
  and a bot whose goal is watched appears at an out-of-sight approach spot with a path to the
  goal and walks in. Bots are never put where they can't walk away from (inside a wall, a
  sealed nook, on a roof); bots stuck there are moved, and homes there are replaced at
  start-up. See the README, "Walking and travel". New settings: `playerBots.walkLegTiles`
  (20), `walkStuckSeconds` (10), `walkBlockMinutes` (10), `playerSightRange` (24) and
  `walkLog` (false: logs one line per walk event, for diagnosing pathing).

## v1.4.3 (2026-12-02)

- `SECURITY.md`: report vulnerabilities privately through the repository's Security tab;
  only the latest release gets fixes. Linked from the README.

## v1.4.2 (2026-12-02)

- Bot profiles are saved with every world save and at shutdown. Until now `bots.json` was
  written only when bots were created, deleted or moved, so memory notes and every other
  change to a profile were lost at each restart. The world-save copy is written after the
  save, off the game loop, also when `playerBots.profileBackups` is 0.

## v1.4.1 (2026-12-02)

- Bots pay sensible prices at player vendors. A listing is skipped when it costs more than
  `playerBots.vendorPriceMultiplier` (default 3) times what an NPC shop charges for that item
  and amount, or more than `playerBots.vendorFlatPriceCap` (default 500) for an item no NPC
  shop sells. NPC prices come from the shard's own shop lists, read once at start-up (logged
  as "NPC prices for N item types"). Each bot spends at most `playerBots.vendorSpendPerHour`
  (default 2000, 0 = no limit) at player vendors in an hour.
- Want-list entries match whole words of an item's type name: "Hat" matches WideBrimHat but
  not Hatchet, and "Sword" no longer matches Longsword or Broadsword (add those to a bot's
  want list to keep buying them). An empty entry matches nothing.
- Payments that use both pack and bank gold are correct: a builder whose gold was partly in
  the bank could lose gold without getting a house deed, and a player-vendor purchase is now
  paid before the item moves, so a failed payment leaves it on the vendor. Account gold, bank
  gold and bank cheques are all handled.

## v1.4.0 (2026-12-02)

- LLM back-off: when the LLM server fails (not running, timeout, HTTP error, bad reply),
  PlayerBots sends no requests for `playerBots.llmBackoffSeconds` (default 300) and bots use
  canned lines; one warning per back-off instead of one per message, and one line when the
  server answers again. `[BotLlm` shows a running back-off; `[BotLlm on` ends it.
  `llmEnabled` still defaults to on.
- Facet fallback: wherever a bot, spawn point or profile has no usable facet, the first
  facet in `playerBots.facets` is used instead of Felucca.
- No built-in spawn points: a new shard starts with none and adds them with
  `[BotAddTownSpawns` or `[BotAddSpawn` (`[BotPopulate` says so when there are none). The
  old built-in list (seven approximate town centres, one of them invalid on a fresh world)
  is gone; a shard that already has `spawnpoints.json` keeps its own. Loading no longer
  writes `spawnpoints.json`, so an unreadable one is not replaced.
- README for public use: tested versions (ModernUO 0.15.6 and upstream `main` `bc2c054`,
  .NET SDK 11.0.100), a Quick start (including generating a new ModernUO world first), an
  Uninstall section, supported platforms (wherever ModernUO runs; tested on Linux in
  Docker), and general notes in place of host-specific ones.
- `CLAUDE.md` keeps only general contributor rules (structure, runtime data, branches,
  versions and releases); a shard's own procedure belongs in that shard's `CLAUDE.md`.

## v1.3.0 (2026-12-02)

- The module version is in the code (`PlayerBots/BotVersion.cs`), logged at start-up as
  "PlayerBots X.Y.Z loaded" and shown in the `[BotList` header. This changelog and a
  release procedure (`CLAUDE.md`) were added.
- Orphan bot bodies (a body whose profile is gone, left by a stop without a save after
  deleting bots): start-up logs them, and deletes them with the new setting
  `playerBots.removeOrphans` (default off). `[BotOrphans` lists them, `[BotOrphans delete`
  removes them. Never deleted when `bots.json` looks broken, or when the orphan owns a house.
- `bots.json` is kept safe: written through a temporary file and swapped in atomically,
  keeping `bots.json.bak`; start-up falls back to `.bak` if `bots.json` cannot be read; if
  neither can be read (or both are missing while bot bodies exist) PlayerBots starts
  read-only instead of auto-populating over the lost profiles. Each world save also writes a
  profile snapshot to `Backups/PlayerBots`, keeping the newest `playerBots.profileBackups`
  (default 20), so profiles and bodies can be restored from the same save.
- README: `bots.json` and its copies (`.bak`, `.tmp`, `.broken-*`, the snapshots in
  `Backups/PlayerBots`) must never be committed; it lists the gitignore lines a shard needs.

## v1.2.0 (2026-12-01)

- Mage job: a new job template (Magery, Evaluating Intelligence, Meditation, Resisting
  Spells, Wrestling; Int-heavy stats). Mages hunt like adventurers but cast, use up
  reagents and restock them at an NPC shop (`playerBots.mageReagentsWanted`). As party
  companions they rate danger and learn like mages (Eval Int instead of Tactics; Eval Int
  and Meditation gains).
- Leather kit for mage companions: pure-mage companions wear full leather (cap, gorget,
  sleeves, gloves, tunic, leggings) instead of studded, so they meditate at the full rate;
  fighters keep studded. Mages still in an older studded kit switch on their next join.
- Death robe removal after revive: the death robe ModernUO puts on a resurrected bot is
  deleted once it is dressed again (core healer revive and companion revive), never
  dropped; a death robe the bot already owned is kept.

## v1.1.0 (2026-12-01)

- PlayerBots.Parties add-on: players add bots to their party; fighters and mages join as
  companions that follow, fight, heal and take orders. Ships
  `patches/modernuo-party-invite.patch` for ModernUO's party "Add" checks. Settings under
  `playerBots.parties.*`.
- Job-based stats: each job rolls Str/Dex/Int within a range shaped by its skills; existing
  bots are raised to their job's minimum at start-up (`playerBots.raiseStatsOnStartup`).
- Bots survive death: with `patches/modernuo-bot-death.patch` a dying bot becomes a ghost
  and is resurrected (at a healer, or by its party as a companion) instead of being deleted.
  Ghosts do no job, trade, chat or take orders.
- Companion growth and danger warnings: companions learn from tough kills
  (`playerBots.parties.growthRate`), warn about dangerous foes and refuse hopeless ones
  unless ordered twice (`danger`, `dangerWarn`, `dangerRefuse`).
- Socialite is the rarest job for new bots.

## v1.0.0 (2026-12-01)

First release from the standalone repository.

- Standalone core (`PlayerBots/`) with an add-on interface (`IBotAddon`, `BotAddons`).
- Every setting is read from `modernuo.json` (`playerBots.*`) with generic defaults.
- `playerBots.maxActive` caps running bots; `playerBots.disabledJobs` keeps jobs away from
  new bots.
- `[BotLlm on|off`, `[BotDeleteFacet [confirm]`, and `[GoBot` (with
  `playerBots.devCommands`).
- README, CLAUDE.md and the GPL-3.0 license.
