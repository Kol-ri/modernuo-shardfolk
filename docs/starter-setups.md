# Starter setups

Three setups to start from. Each block lists only the settings that differ from the defaults; add them to
the `"settings"` part of `Distribution/Configuration/modernuo.json` while the server is stopped (values are
strings), then start it. The numbers are starting points: they come from one shard, and not a public one.
Every setting is explained in [Settings](settings.md).

Do steps 1 to 3 of the [Quick start](../README.md#quick-start) first. `autoPopulateTarget` makes the bots
at start-up and needs spawn points; it replaces step 4.

## Solo or a few friends

For playing by yourself or with a handful of people, on any machine that runs ModernUO.

```json
"shardfolk.autoPopulateTarget": "200"
```

Bots freeze while nobody is online (`shardfolk.pauseWhenEmpty`, on by default), so the world waits for you
and costs next to nothing meanwhile.

If it doesn't feel right, change first:

- **Too quiet or too crowded**: `shardfolk.autoPopulateTarget`. It only tops up: to go down, lower it and
  delete bots with `[BotDelete`. Above 500, raise `shardfolk.maxBots` too.
- **Bots too thinly spread**: list one facet in `shardfolk.facets`, before you make the bots.

## Small public shard

For a shard with strangers on it that runs for months.

```json
"shardfolk.maxBots": "600",
"shardfolk.autoPopulateTarget": "600",
"shardfolk.dailyRhythm": "true",
"shardfolk.rhythmTimeZone": "Europe/London",
"shardfolk.livingCostPercent": "4",
"shardfolk.market.shopFeePercent": "10"
```

- **Daily rhythm**: with `dailyRhythm` on, about 75 % of the bots are online at 20:00 and 25 % at 05:00
  (see [Daily rhythm](daily-life.md#daily-rhythm)). Set `rhythmTimeZone` to where most of your players live.
- **Gold**: bots create gold by hunting. `livingCostPercent` and `market.shopFeePercent` (needs
  `Shardfolk.Market`) take some out again.

If it doesn't feel right, change first:

- **Too few bots about**: `shardfolk.rhythmPeakPercent` and `shardfolk.rhythmLowPercent`, then more bots.
- **The server is slow**: look at the think time in `[BotStats`, and make fewer bots.
- **"Gold held by bots" in `[BotStats` keeps climbing** from day to day: raise `shardfolk.livingCostPercent`
  a little at a time (at most 25).

**A choice: `"shardfolk.pauseWhenEmpty": "false"`.** By default the bots stand still until somebody logs in.
With `false` they live on, so a player who logs in finds a world that kept going. In return the server
works around the clock, and so do the bots: more gold is made, and more living costs are paid. Look at the
gold again after a day.

## PvP facet

For a public shard where one facet is dangerous: the small public setup, plus `Shardfolk.PvP`.

```json
"shardfolk.maxBots": "600",
"shardfolk.autoPopulateTarget": "600",
"shardfolk.dailyRhythm": "true",
"shardfolk.rhythmTimeZone": "Europe/London",
"shardfolk.livingCostPercent": "4",
"shardfolk.market.shopFeePercent": "10",
"shardfolk.pvp.enabled": "true"
```

Then switch the facet on:

1. Start the server and log in as an Administrator.
2. `[BotPvp` lists the facets. One with Trammel rules shows "blocked by facet rules" and cannot be used.
3. `[BotPvp Felucca on` (or another facet that is not blocked). It works at once and is saved.
4. `[BotPvp` again: the facet is on, with its killers and hunters. A new killer attacks nobody until it has
   bought a whole set of gear, so the first attacks take a while.

If it doesn't feel right, change first (see [Shardfolk.PvP](../Shardfolk.PvP/README.md)):

- **Too many or too few killers**: `shardfolk.pvp.killerPercent`; for bots that hunt them,
  `shardfolk.pvp.hunterPercent`.
- **Players are ganged up on**: `shardfolk.pvp.maxAttackersPerTarget`.
- **Enough of it**: `[BotPvp Felucca off` ends it at once.
