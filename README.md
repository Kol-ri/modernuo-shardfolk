# Shardfolk

Simulated players for a [ModernUO](https://github.com/modernuo/ModernUO) shard. Bots are
real `PlayerMobile` characters that live in the world: they have jobs, walk between
towns, mines, forges and dungeons, trade with NPC and player vendors, die and get
resurrected, and chat with nearby players, optionally through a local LLM (KoboldCpp).

## Parts

| Folder | What it does | Depends on |
|---|---|---|
| `Shardfolk/` (core) | Bot bodies and profiles, the think loop, jobs (socialite, crafter, miner, adventurer, mage, merchant, builder) shown as a title ("Expert Swordsman"), economy, travel, chat and LLM replies, GM commands. Works completely on its own. | ModernUO, plus two small patches so dying bots become ghosts and players can resurrect them (recommended) |
| `Shardfolk.Parties/` (add-on) | Players invite bots into their party; a bot with combat skill joins as a companion that follows, fights, heals and takes orders. | the core, plus a two-file ModernUO patch |
| `Shardfolk.Social/` (add-on) | Bots remember the players they meet (talks, trades, parties, fights) and use it in LLM replies and greetings; they make friends and hold grudges, which the other add-ons follow (prices, trades, favours, parties); idle bots chat with each other where players can see them. Memory in `social.json`, or optionally SQLite. | the core (SQLite storage: one package in the shard, see [Storage](Shardfolk.Social/README.md#storage)) |
| `Shardfolk.Market/` (add-on) | Market prices that follow trades with players, always strictly between NPC buy and sell prices; players buy from and sell to bots with "wts"/"wtb" and a real secure trade; crafter and merchant bots save up for a shop house and keep a player vendor in it. Trade history in `market.json`. | the core |
| `Shardfolk.Mind/` (add-on) | Lasting personalities: each bot is friendly or grumpy, greedy or generous, brave or cautious, talkative or quiet. Traits shape its canned lines, emotes and LLM prompt, and its choices: when it flees, what it dares hunt, how often it greets, how long it lingers, how freely it spends, and (with Market) what it asks. Bots also do what players ask in plain words (wait, follow, lead the way, go away), answer questions about the world (dungeons, shops, prices, news), and notice players and now and then ask them something. They work towards goals over days: the next level of their trade, better armour, a harder dungeon. | the core |
| `Shardfolk.PvP/` (add-on) | Some bots become player killers and some hunt them, on the facets staff switch on; real murder counts, no fights near guards or with the protected. Off by default. | the core |
| `Shardfolk.<Name>/` (add-ons) | Optional behaviour that plugs into the core. Each add-on lives in its own folder and is switched on or off with its own setting. | the core |

How add-ons plug into the core: [docs/writing-addons.md](docs/writing-addons.md).

## Requirements

- A ModernUO source checkout and the .NET SDK it targets. Tested with:
  - ModernUO 0.15.6 (tag `0.15.6.292`, 2026-11-21);
  - ModernUO upstream `main` at commit `3cfadc18b6f1` (2026-12-14);
  - ModernUO upstream `main` at commit `ad44b97a5866` (2026-12-23);
  - .NET SDK 11.0.100 (ModernUO targets `net11.0`).

  It runs wherever ModernUO runs (Windows, macOS, Linux): it is plain C# with no
  platform-specific code. It has been tested on Linux, in Docker. Reports from Windows and
  macOS users are welcome.

  Clone ModernUO with its full history (not `--depth 1`): its build computes the version
  from git history and fails on a shallow clone. ModernUO compiles content into
  `UOContent.dll`; it does not load scripts at start-up, so every change needs a rebuild
  and a restart.
- Optional: [KoboldCpp](https://github.com/LostRuins/koboldcpp), or any server with an
  OpenAI-compatible `/v1/chat/completions` endpoint, for LLM chat. Without it, bots
  answer with canned lines.
- Bots only work where there are spawn points and waypoints, and none are built in (town
  coordinates differ between eras and custom maps). `[BotAutoWaypoints` and
  `[BotAddTownSpawns` create a starting set from the world (see [First run](docs/install.md#first-run)).

## Quick start

From the root of a ModernUO checkout, with the server stopped:

```sh
git submodule add -b main https://github.com/Kol-ri/modernuo-shardfolk Projects/UOContent/Custom/Shardfolk
git apply Projects/UOContent/Custom/Shardfolk/patches/modernuo-bot-death.patch
git apply Projects/UOContent/Custom/Shardfolk/patches/modernuo-bot-resurrect.patch
git apply Projects/UOContent/Custom/Shardfolk/patches/modernuo-party-invite.patch
dotnet build Projects/Application/Application.csproj -c Release
cd Distribution && dotnet ModernUO.dll
```

The log shows `Shardfolk X.Y.Z loaded` and one line per add-on, such as
`Shardfolk: add-on Shardfolk.Parties loaded` (the others are `Shardfolk.Social`,
`Shardfolk.Market`, `Shardfolk.Mind` and, once switched on, `Shardfolk.PvP`).
Then, in game with an Owner account (the one ModernUO offers to create at first start):

1. **A new ModernUO world is empty**: no NPCs, no forges. Bots find their towns, vendors,
   forges and mines from what is in the world, so on a new shard generate it first (skip
   this on a shard that already has its world). Both commands are ModernUO's own and need
   Developer access or higher:
   - `[Decorate`;
   - `[ImportSpawners Data/Spawns/shared/**/*.json`, plus the spawner folder for your
     expansion: `Data/Spawns/post-uoml/**/*.json` or `Data/Spawns/uoml/**/*.json` (see
     ModernUO's documentation for which one fits your era). `[GenerateSpawners` is another
     name for the same command.
2. `[BotAutoWaypoints`: waypoints on each facet in `shardfolk.facets` (default Felucca
   and Trammel), from that facet's own NPCs, mountains and dungeons.
3. `[BotAddTownSpawns`: spawn points at every town on the facet you stand on. Run it once
   on each facet in `shardfolk.facets`.
4. `[BotPopulate 10`: ten bots spread over those spawn points (or over the facets in
   `shardfolk.autoPopulateFacets`, if set).

Bots freeze while no player is online (`shardfolk.pauseWhenEmpty`). A bot whose job finds
nothing near its home (no mine, no reagent vendor) logs a warning naming what is missing.

> **Gold.** Bots create gold by hunting while a player is online, and living costs and shop fees are off
> by default. For a shard that runs for long, set `shardfolk.livingCostPercent` to `4` and
> `shardfolk.market.shopFeePercent` to `10`, and look at "Gold held by bots" in `[BotStats` after a day.

> **Backups.** Restore the world save and `Data/Shardfolk/` together: `bots.json` must match the world.
> Each world save holds the files that match it; see [Restoring a backup](docs/data-files.md#restoring-a-backup).

> **Testing.** Use a normal player character. Staff don't count as watchers of a hunt, and bots with
> `Shardfolk.Mind` never remark on staff or ask them anything.

[Starter setups](docs/starter-setups.md) has ready settings for three kinds of shard.

No LLM server is needed: without one, bots answer with canned lines (see `llmEnabled` and
`llmBackoffSeconds` in [Settings](docs/settings.md#chat-and-llm)). [Install](docs/install.md)
covers each step in more detail.

## Documentation

| Page | What it covers |
|---|---|
| [Install](docs/install.md) | Core only, core + add-ons, first run, bot houses, uninstall |
| [Starter setups](docs/starter-setups.md) | Ready settings for a few friends, a small public shard, and a PvP facet |
| [Data files](docs/data-files.md) | The files bots write, keeping `bots.json` safe, and restoring a backup |
| [Settings](docs/settings.md) | Every `shardfolk.*` setting, by area |
| [Bot names and jobs](docs/jobs.md) | Names, jobs, skill titles ("Expert Swordsman"), job stats, full packs, forges, crafters |
| [Outfits and levels](docs/outfits.md) | Levels, what bots wear, upgrades |
| [Death and fights](docs/death-and-fights.md) | Ghosts, death robes, corpse runs, self-defence, hunting, danger |
| [Chat and LLM](docs/chat-and-llm.md) | Who answers, reply cleaning, where-answers, the prompt, rumours, setting up an LLM |
| [Daily life](docs/daily-life.md) | Daily rhythm, idle life, personal spots |
| [Walking and travel](docs/walking.md) | Walking, fast travel, doors, the road graph, the walk log |
| [GM commands](docs/commands.md) | Every command and its access level |
| [Staff panel](docs/staff-panel.md) | The `[Bots` panel, page by page |
| [Upgrading from 1.x](docs/upgrading-from-1.x.md) | Moving a shard from PlayerBots (before 2.0.0) to Shardfolk |
| [Writing add-ons](docs/writing-addons.md) | Rules for an add-on, the `IBotAddon` and `BotEvents` reference, a minimal example |
| [ModernUO patches](patches/README.md) | The bot death patch, the bot resurrection patch and the party invite patch |
| [Shardfolk.Parties](Shardfolk.Parties/README.md) | Bot companions in player parties, orders, danger, growth, settings |
| [Shardfolk.Social](Shardfolk.Social/README.md) | Bot memory of players, friends and grudges, bot chatter, storage, settings |
| [Shardfolk.Market](Shardfolk.Market/README.md) | Market prices, wts/wtb trades with bots, bot shops and shop houses, settings, commands |
| [Shardfolk.Mind](Shardfolk.Mind/README.md) | Bot personalities, requests in plain words, questions about the world, noticing players, goals, settings, commands |
| [Shardfolk.PvP](Shardfolk.PvP/README.md) | Killer and hunter bots: the switch per facet, whom they attack, murder counts, settings, commands |

## Versions and branches

- `main` is stable: each release fast-forwards it to `dev` and tags it `vX.Y.Z`. What each
  version contains is in [`CHANGELOG.md`](CHANGELOG.md).
- `dev` is tested work; `feature/<name>` branches start from `dev` and are merged back into it.
- The running version is logged at start-up ("Shardfolk X.Y.Z loaded") and shown by `[BotList`.

## Known issues

- **ModernUO itself can overwrite hand edits to `modernuo.json`.** Shardfolk changes only its own
  keys in the file, but some of ModernUO's own commands (switching factions or ethics, for
  example) still write the whole file from the settings loaded at start-up, so hand edits
  made while the server runs are lost then. Editing it while the server is stopped is always safe.
- **`shardfolk.maxActive` is not applied to new bots until a restart.** `[BotCreate` and
  `[BotPopulate` give each bot they make a brain, even over the cap; the next start-up leaves
  the ones over it dormant.
- **Before AOS, a bot's vendor that cannot be paid drops its stock and gold on the ground** in a
  backpack, as a player's would: houses have no moving crate there for the bot to take them from.
- **Before AOS, bots do not open the doors of houses that are not their own**, not even a shop's:
  houses have no public setting there. They cannot reach a vendor behind a closed house door.
- **A blacksmith with no usable forge in reach never makes anything.** New crafters are blacksmiths only
  where a smith forge is in reach, but smiths made before (or whose forge went) stay idle until a Forge
  waypoint with an anvil is in reach, or until `[BotOutfit smiths apply` changes their trade. `[BotStats`
  counts them per facet and `[BotOutfit smiths` lists them. A smith with no other trade open at home
  keeps waiting: place a forge and an anvil and `[BotAddWaypoint Forge` there.
- **Cloth tailors still lose some gold.** No cloth item pays at NPC prices. Tailors buy hides and
  leather where those pay and no cloth, but a tailor with nothing that pays yet, or with no leather
  seller in reach, spends its daily practise allowance (`crafterPractiseGold`) on cloth.
- **Bots do not use what they bank.** Goods and materials a bot with a full pack puts in its bank box
  stay there, so bank boxes slowly fill. Once one is full, an item that no longer fits in the pack
  either is deleted (`[BotStats` counts these). Gold in the bank is used as normal.
- **Bots on small islands may never get a shop** (`Shardfolk.Market`). A bot looks for a plot within
  120 tiles of its home, by road; with none there it gives up and tries again every 6 hours.

## Security

Report vulnerabilities privately, never in a public issue: see [`SECURITY.md`](SECURITY.md).

## License

Copyright (C) 2026 Kolri

modernuo-shardfolk is free software, licensed under the GNU General Public License,
version 3 (GPL-3.0). The full text is in [`LICENSE`](LICENSE).

It is built for [ModernUO](https://github.com/modernuo/ModernUO), which is also licensed
under GPL-3.0: the module compiles into ModernUO's `UOContent.dll` and uses its APIs.
Code copied or adapted from ModernUO keeps its original copyright notice.

