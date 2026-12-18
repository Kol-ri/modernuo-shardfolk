# Writing add-ons

An add-on adds optional behaviour to Shardfolk without the core knowing it exists. The core
calls add-ons only through `IBotAddon` (`Shardfolk/BotAddons.cs`) and tells them what
happens to bots through `BotEvents` (`Shardfolk/BotEvents.cs`). The shipped add-ons,
[Shardfolk.Parties](../Shardfolk.Parties/README.md),
[Shardfolk.Social](../Shardfolk.Social/README.md) and
[Shardfolk.Market](../Shardfolk.Market/README.md), are the worked examples on this page.

Shardfolk is compiled as part of ModernUO's `UOContent.dll`, so an add-on follows
ModernUO's own `CLAUDE.md` code rules and `dev-docs/` like everything else in it.

## Rules

- It lives in its own `Shardfolk.<Name>/` folder and depends only on the core. It never
  names another add-on; add-ons hear about each other only through `BotEvents`.
- It reaches the core only through `IBotAddon` / `BotAddons` and the public members of
  `BotBrain` and `BotManager`.
- It registers from its own `Configure()`. The core starts bots in its `Initialize()`,
  which ModernUO runs after every `Configure()`, so the add-on is in the list before any
  bot thinks.
- It has a `shardfolk.<name>.enabled` setting, and does not register when that (or
  `shardfolk.enabled`) is off.
- It reads settings with `ServerConfiguration.GetSetting`, never `GetOrUpdateSetting`
  (which writes defaults into the shard's config), with generic defaults: no shard-specific
  values in code.
- It lists its settings and commands in its own `README.md`, and gets a row in the
  [Parts](../README.md#parts) table.
- Deleting its folder removes it completely: the core and the other add-ons still build.

## Registering

A config class reads every setting once at start-up. `ShardfolkSettings.Key("parties.leash")`
gives the full key, `shardfolk.parties.leash` (or the pre-2.0 name when only that is set):

```csharp
public static class PartyConfig
{
    private static bool Bool(string key, bool defaultValue) =>
        ServerConfiguration.GetSetting(ShardfolkSettings.Key("parties." + key), defaultValue);

    /// <summary>shardfolk.parties.enabled: off = the add-on does not register.</summary>
    public static readonly bool Enabled = Bool("enabled", true);
}
```

The add-on class implements `IBotAddon` and registers one instance:

```csharp
public sealed class BotParties : IBotAddon
{
    private static readonly BotParties Instance = new();

    public static void Configure()
    {
        if (BotConfig.Enabled && PartyConfig.Enabled)
        {
            BotAddons.Register(Instance);
        }
    }

    public string Name => "Shardfolk.Parties";
}
```

`BotAddons.Register` ignores an instance already registered. Set-up that needs more than the
settings (opening a data file, subscribing to events) can go in the add-on's own
`Initialize()`, behind the same check: `BotSocial.Initialize` opens its store and subscribes
to `BotEvents` there.

## IBotAddon reference

Every member except `Name` has a default, so an add-on implements only what it uses. All are
called on the game loop. The core keeps add-ons in registration order (the order ModernUO
runs their `Configure()` in, so do not rely on it) and walks that list at each call site.

| Member | When the core calls it | Return value | Default | Several add-ons |
|---|---|---|---|---|
| `Name` | At start-up, after the bots start: logs `Shardfolk: add-on {Name} loaded`. | Name for the log. | none | each logged |
| `AcceptsPartyInvites` | `BotManager.AcceptsPartyInvites(m)`, from the party invite patch, for a living bot. | True: the bot may be invited to a party. | `false` | any true wins |
| `OnThink(brain, bot)` | Each think of a living bot that is not `IsControlled`, after the death and resurrection handling, before the empty-shard pause, fights and the job. | True: this tick is taken; the core does nothing more with the bot this tick. | `false` | first true wins; later add-ons are not called |
| `OnSpeech(speaker, text)` | A real player (with a client, on a map) says something, before any bot answers. | True: consumed; no later add-on sees it and no bot answers. | `false` | first true wins; later add-ons are not called |
| `OnBrainStopped(brain)` | `BotBrain.Stop()`: the bot is deleted or retired. After the brain's timer is cancelled, before `IsControlled` is cleared. | none | does nothing | all called |
| `Describe(brain)` | Building `[BotList` and the `[Bots` panel. | Text about this bot, or null. | `null` | first non-null wins |
| `PromptExtra(brain, speaker)` | Before an LLM request answering `speaker`. | Text for the changing end of the system prompt, or null. Counted inside `BotPrompt.MaxChars` and trimmed before anything else. | `null` | all called; every non-empty text is added |
| `OnAnswered(brain, speaker, heard, said)` | The bot answered `speaker` (LLM, canned or where-answer) and the line is about to be typed; skipped if the speaker no longer exists. | none | does nothing | all called |
| `KeepsPlayerNotes` | Read through `BotAddons.PlayerNotesTaken` after each answer (Parties also reads it when a bot joins or leaves). | True: the core stops writing "Talked with X." into `BotProfile.Memory`. | `false` | any true wins |
| `Greeting(brain, player)` | The bot greets a player. | A greeting in place of the core's canned one, or null. | `null` | first non-empty wins |
| `AddStatsLines(lines)` | Building `[BotStats`, after the core's own lines. | Add lines to `lines`, each short enough for one client line. | does nothing | all called |

Because `Describe` and `Greeting` take the first answer, return null whenever the add-on has
nothing to say about that bot, so another add-on's text can show.

## Taking over a bot

`brain.TakeControl(activity)` hands a bot to the add-on: the core ends any fight, drops the
current plan, sets `IsControlled` and uses `activity` as the bot's activity in the LLM
prompt. While `IsControlled` is true the core's think returns early (after dressing a
revived bot back): no job, no `OnThink`, no death handling, no fights, hunts or loot runs,
no outfit shopping, no daily-rhythm logout, and replies do not turn the bot to face the
speaker. `CurrentActivity` reports `AddonControl`. The add-on drives the bot with its own
timer, death and resurrection included (`BotManager.ResurrectAndDress` is the shared
revive). `BotEvents.Died` is raised by the core's death handling, so it does not fire for a
controlled bot.

`brain.ReleaseControl()` gives the bot back: the plan is dropped and the planner starts
fresh on the next think.

The Parties companion is the example. `BotCompanion.Begin` calls
`brain.TakeControl($"adventuring in {master.Name}'s party")` and starts its own timer;
`BotCompanion.End` cancels that timer, leaves the party, raises `PartyChanged` and calls
`ReleaseControl`. `BotParties.OnBrainStopped` calls `End(null)`.

Release in `OnBrainStopped`: `Stop()` clears `IsControlled` itself, but only the add-on can
cancel its own timer and drop its state for that brain. Left alone, the timer keeps driving
a bot that has been deleted or retired, and the add-on keeps the stopped brain alive.

## BotEvents

Static C# events. Each is raised on the game loop, inside the step that caused it, and every
handler runs inside a `try`/`catch` that logs `Shardfolk: a bot event listener failed`, so a
listener's bug cannot break the bot's step. Keep handlers cheap: they run in the middle of a
bot's think.

| Event | Arguments | Raised by | When |
|---|---|---|---|
| `VendorBought` | `(BotBrain brain, Mobile vendor, Mobile owner, string item, int amount, int price)` | core | A bot bought from a vendor. `owner` is the player who owns a player vendor, null for an NPC shop; `price` is the total. |
| `ItemBought` | `(BotBrain brain, Mobile vendor, Mobile owner, Item item, int price)` | core | Right after `VendorBought` for a player vendor: the item the bot now holds and the total paid. Market uses it for merchant stock and prices. |
| `PartyChanged` | `(BotBrain brain, Mobile player, bool joined)` | an add-on, with `BotEvents.RaisePartyChanged` | A bot joined (`true`) or left (`false`) a player's party. Parties raises it. |
| `FightEnded` | `(BotBrain brain, Mobile foe, BotFightOutcome outcome, bool killed)` | core, and add-ons with `BotEvents.RaiseFightEnded` | A fight is over. The core raises `Defended`, `Hunted` or `Fled`; Parties raises `Controlled` for its companions. |
| `Died` | `(BotBrain brain, Mobile killer, string place)` | core | A bot died. `killer` may be null; `place` is text such as "at Britain Mine". Not raised for a controlled bot. |

Only those two `Raise` methods are public; the core raises the other events. Social
subscribes in its `Initialize()`:

```csharp
BotEvents.VendorBought += OnVendorBought;
BotEvents.PartyChanged += OnPartyChanged;
BotEvents.FightEnded += OnFightEnded;
BotEvents.Died += OnDied;
```

## Other core hooks

| Member | What it is for |
|---|---|
| `BotManager.PickListener(speaker, text, accepts, ignoreReplyCooldown)` | The one bot that should answer a spoken line, by chat's own order (named, then talking with, then nearest), among bots that can reply and that `accepts`; with `ignoreReplyCooldown`, bots still on their reply cooldown too (for request lines, not chat). For an add-on that answers lines itself (Market's `wts`/`wtb`). |
| `BotBrain.RequestPhrasing(listener, situation, meaning, onReply)` | Asks the LLM to say `meaning` in the bot's own voice (its usual system prompt) through the usual request path and reply filter; `onReply(line, outcome, raw)` gets the line (outcome `ok`) or null and why (`llm off`, `backing off`, `busy`, `timeout`, `failed`, `filtered`, `cancelled`, `echo`), and the text before the filter. Checking the line still means `meaning` is the caller's job. |
| `BotLlm.ForegroundFull` | True when a player's request now would find every LLM slot taken (a background request does not count: it is cancelled for it). For an add-on that would rather not wait. |
| `BotBrain.StartErrand(description, map, place, range, atArrival)` | Sends an idle, unplanned bot to a place by its normal walking, then runs `atArrival`; the job planner goes on afterwards. False if the bot is busy. |
| `BotEconomy.PlayerVendorPriceCap` | A `Func<Item, long?>` an add-on sets to lower what bots pay at player vendors (null = no opinion). It can only lower the core cap, never raise it. |
| `BotPrices.TryGetNpcBuyPrice(type)` / `NpcBuyPriceFor(item)` / `NpcSoldTypes` | What NPC shops pay for a type or for an item as it is (quality included), and every type an NPC shop sells, next to `TryGetNpcPrice` (what they charge). |

## Core members an add-on uses

The shipped add-ons use these public members of `BotManager`, all on the game loop:
`IsBot(m)` (true if the mobile is a bot), `GetBrain(m)` (its brain, or null),
`FindBrainByName(name)` (a running or offline bot by full name, case-insensitive, or null),
`PlayersOnline` (real players online), `OnlinePlayers` (a span of players with a client,
refreshed every 2 s and at each login and logout: check `NetState` before use),
`Say(brain, line, ...)` (the bot says a line with the normal typing delay) and
`ResurrectAndDress(bot)`. From `BotBrain`: `Profile`, `Body` (null if the bot was deleted),
`TakeControl`, `ReleaseControl` and `IsControlled`.

## Threading and data

Game state (mobiles, items, maps, timers, brains) is touched only on the game loop; every
`IBotAddon` call and `BotEvents` handler already runs there. Heavy work that does not need
game state, such as file or database I/O, goes on a background thread that yields to world
saves and hands its results back to the loop explicitly, as ModernUO's `CLAUDE.md` rules 3
and 10 describe: an immutable snapshot swapped through one `volatile` reference, or
`Core.LoopContext.Post`. Social's SQLite store (`SqliteSocialStore.cs`) is the example: the
loop reads a cache and queues writes; one writer thread owns the connection, holds off while
`World.WorldState` is `PendingSave` or `Saving`, posts login query results back with
`Core.LoopContext.Post`, and publishes its `[BotStats` figures as a record swapped through a
`volatile` field. Social's JSON store instead registers a job with `BotSaveWriter`, which
writes it on the world-save writer thread, as it does `bots.json`.

An add-on's data files go in `ShardfolkPaths.DataDir` (`Distribution/Data/Shardfolk/`). They
describe one shard's world: shards keep them out of git, and they are never committed to the
module. The code's defaults must work without them.

## Patches

If an add-on needs a change to ModernUO's own files, ship it as `patches/<name>.patch`, with
a section in [patches/README.md](../patches/README.md) saying what it changes, what happens
without it and how to reverse it. Keep the patched code harmless when the add-on is absent.
The party invite patch is the example: ModernUO's party "Add" checks also admit mobiles for
which `BotManager.AcceptsPartyInvites` is true, and that stays false unless an installed
add-on returns true from `AcceptsPartyInvites`.

## A minimal add-on

`Shardfolk.Hello/BotHello.cs` registers when `shardfolk.hello.enabled` is on (default on),
counts `BotEvents.Died`, adds a line to `[BotStats`, and describes bots that have died in
`[BotList`. Its `README.md` would list `shardfolk.hello.enabled`.

```csharp
using System.Collections.Generic;
using Server.Logging;

namespace Server.Shardfolk;

public sealed class BotHello : IBotAddon
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotHello));

    private static readonly BotHello Instance = new();

    /// <summary>shardfolk.hello.enabled: off = the add-on does not register.</summary>
    private static readonly bool Enabled = ServerConfiguration.GetSetting(ShardfolkSettings.Key("hello.enabled"), true);

    // Bot brain -> deaths seen since start-up; dropped when the brain stops.
    private static readonly Dictionary<BotBrain, int> _deathsByBot = new();
    private static int _deaths;

    public static void Configure()
    {
        if (!BotConfig.Enabled || !Enabled)
        {
            return;
        }

        BotAddons.Register(Instance);
        BotEvents.Died += OnDied;
    }

    public string Name => "Shardfolk.Hello";

    // Null for bots that have not died, so another add-on's text can show.
    public string Describe(BotBrain brain) =>
        _deathsByBot.TryGetValue(brain, out var n) ? $"died {n} times since start-up" : null;

    public void AddStatsLines(List<string> lines) => lines.Add($"Hello: {_deaths} bot deaths since start-up");

    public void OnBrainStopped(BotBrain brain) => _deathsByBot.Remove(brain);

    private static void OnDied(BotBrain brain, Mobile killer, string place)
    {
        _deaths++;
        _deathsByBot[brain] = _deathsByBot.TryGetValue(brain, out var n) ? n + 1 : 1;
        logger.Debug("Shardfolk.Hello: {Name} died {Place}", brain.Profile.Name, place);
    }
}
```
