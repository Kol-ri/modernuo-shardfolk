# Writing add-ons

An add-on adds optional behaviour to Shardfolk without the core knowing it exists. The core
calls add-ons only through `IBotAddon` (`Shardfolk/BotAddons.cs`) and tells them what
happens to bots through `BotEvents` (`Shardfolk/BotEvents.cs`). The shipped add-ons,
[Shardfolk.Parties](../Shardfolk.Parties/README.md),
[Shardfolk.Social](../Shardfolk.Social/README.md),
[Shardfolk.Market](../Shardfolk.Market/README.md),
[Shardfolk.Mind](../Shardfolk.Mind/README.md) and
[Shardfolk.PvP](../Shardfolk.PvP/README.md), are the worked examples on this page.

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
  `shardfolk.enabled`) is off. It calls `BotAddons.Declare` before that check, so staff can see it
  and switch it on while it is off.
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

The add-on class implements `IBotAddon`, declares itself and, when on, registers one instance:

```csharp
public sealed class BotParties : IBotAddon
{
    private static readonly BotParties Instance = new();

    public static void Configure()
    {
        BotAddons.Declare(
            "Shardfolk.Parties", "parties.enabled", PartyConfig.Enabled, "Players can invite bots into their party as companions."
        );

        if (BotConfig.Enabled && PartyConfig.Enabled)
        {
            BotAddons.Register(Instance);
        }
    }

    public string Name => "Shardfolk.Parties";
}
```

`BotAddons.Declare(name, settingKey, enabled, summary)` puts the add-on on the `[Bots` panel's
[Modules](staff-panel.md#modules) page and in `[BotModules`, on or off. `name` is the same as
`IBotAddon.Name`; `settingKey` is the on/off setting **without** `shardfolk.`; `enabled` is that
setting's value alone, not combined with `shardfolk.enabled`; `summary` is one short line. The
switch saves the setting for the next restart: nothing calls the add-on when it is switched. An
add-on that registers without declaring is listed as "On (no switch)", and not at all while off.

`BotAddons.Register` ignores an instance already registered. Set-up that needs more than the
settings (opening a data file, subscribing to events) can go in the add-on's own
`Initialize()`, behind the same check: `BotSocial.Initialize` opens its store and subscribes
to `BotEvents` there.

## IBotAddon reference

Every member except `Name` has a default, so an add-on implements only what it uses. All are
called on the game loop. The core keeps add-ons by `Order`, lowest first, and within one number in
registration order (the order ModernUO runs their `Configure()` in, so do not rely on it), and
walks that list at each call site.

| Member | When the core calls it | Return value | Default | Several add-ons |
|---|---|---|---|---|
| `Name` | At start-up, after the bots start: logs `Shardfolk: add-on {Name} loaded`. | Name for the log. | none | each logged |
| `AcceptsPartyInvites` | `BotManager.AcceptsPartyInvites(m)`, from the party invite patch, for a living bot. | True: the bot may be invited to a party. | `false` | any true wins |
| `OnThink(brain, bot)` | Each think of a living bot that is not `IsControlled`, after the death and resurrection handling, before the empty-shard pause, fights and the job. | True: this tick is taken; the core does nothing more with the bot this tick. | `false` | first true wins; later add-ons are not called |
| `OnSpeech(speaker, text)` | A real player (with a client, on a map) says something, before any bot answers. | True: consumed; no later add-on sees it and no bot answers. | `false` | first true wins; later add-ons are not called |
| `OnSpeech(speaker, text, type)` | The one the core calls, with how it was said (`MessageType.Emote`, `Whisper`, `Yell`). Implement it instead of the one above to tell them apart. | As above. | calls `OnSpeech(speaker, text)` | as above |
| `OnBrainStopped(brain)` | `BotBrain.Stop()`: the bot is deleted or retired. After the brain's timer is cancelled, before `IsControlled` is cleared. | none | does nothing | all called |
| `Describe(brain)` | Building `[BotList` and the `[Bots` panel. | Text about this bot, or null. | `null` | first non-null wins |
| `PromptExtra(brain, speaker)` | Before an LLM request answering `speaker`. | Text for the changing end of the system prompt, or null. Counted inside `BotPrompt.MaxChars` and trimmed before anything else. | `null` | all called; every non-empty text is added |
| `OnAnswered(brain, speaker, heard, said)` | The bot answered `speaker` (LLM, canned or where-answer) and the line is about to be typed; skipped if the speaker no longer exists. | none | does nothing | all called |
| `KeepsPlayerNotes` | Read through `BotAddons.PlayerNotesTaken` after each answer (Parties also reads it when a bot joins or leaves). | True: the core stops writing "Talked with X." into `BotProfile.Memory`. | `false` | any true wins |
| `Greeting(brain, player)` | The bot greets a player. | A greeting in place of the core's canned one, or null. | `null` | first non-empty wins |
| `Welcome(brain, player)` | A bot notices a player it could greet, every few seconds near one: keep it cheap. | `Greet`, `Silent` (say nothing) or `StepAway` (walk off if it is free to, at most once in 30 minutes). | `Greet` | first other than `Greet` wins |
| `Standing(brain, player)` | Through `BotAddons.StandingOf`, whenever something depends on what the bot thinks of the player. | -100 to 100 (`BotStanding`: friend from 40, grudge from -20), or null if the add-on keeps no score. | `null` | first non-null wins |
| `SpreadOff(brain, player)` | Through `BotAddons.SpreadOff`, when a bot names a selling price to a player (Market). | How much of the plain gap between bid and ask this player gets off, in percent. | `0` | the highest wins |
| `RefusesTrade(brain, player)` | Through `BotAddons.RefusesTrade`, before an offer, at "deal" and while the trade is open (Market). | True: the bot does not trade with this player. | `false` | any true wins |
| `AddStatsLines(lines)` | Building `[BotStats`, after the core's own lines. | Add lines to `lines`, each short enough for one client line. | does nothing | all called |
| `Tune(brain, knob, value)` | Through `BotAddons.Tune`, at a decision point, never per tick: a fight starting (`FleeHealthPercent`, `FleeDanger`), a hunt scan, dungeon choice or corpse trip (`HuntMaxDanger`), a greeting roll (`GreetChance`, the bot's Chattiness), a hangout or stroll (`HangoutSeconds`), a player-vendor visit (`VendorSpendPerHour`; not asked when that setting is 0), a crafter choosing what to make (`CrafterTrainPercent`: what is added to the setting goes only to items that earn gold). | The value to use; return `value` to leave it. A result that is not a number is ignored. | returns `value` | each in turn, fed the previous result |
| `PromptStable(brain)` | Before an LLM request. | Text for the stable part of the system prompt, right after the persona and trade (kept in the LLM server's cache), or null. Keep it the same from one request to the next. Trimmed only after the memory notes and the context line's extras. | `null` | all called; every non-empty text is added |
| `WatchLines(brain, lines)` | Building `[BotWatch` for the bot, after the memory, avoided waypoints and spot. | Add lines to `lines`. | does nothing | all called |
| `CannedLine(brain, kind)` | The core needs a canned line: a greeting (after `Greeting`), a reply to a greeting, thanks, farewell or general line, an idle emote, or a decline (`BotLineKind`). | A line in place of the core's, or null. A general or decline line may use `{0}` (what the bot is doing) and `{1}` (its trade). A `Decline` line must never agree to anything: it replaces a reply that promised a deed. | `null` | first non-empty wins |
| `ProvidesTraits` | Read through `BotAddons.TraitsActive` by `BotTraits.Of`. | True: `BotTraits.Of` reports the traits stored in the profile; while no add-on says so, every bot is neutral. | `false` | any true wins |
| `Temperament()` | Auto-populate and `[BotPopulate`, before a new bot's job is rolled. | A `BotTraits` temperament for it, or null. | `null` | first non-null wins |
| `JobWeight(temperament, job, weight)` | For each job in that roll, when a temperament was given. | The job's weight; return `weight` to leave it. Below 0 counts as 0. | returns `weight` | each in turn |
| `OnBotCreated(profile, temperament)` | A bot was created (`SpawnBot`: auto-populate, `[BotPopulate`, `[BotCreate`), its job and template set, before its brain starts. `temperament` is null for `[BotCreate`. | none | does nothing | all called |
| `OnStarted()` | Once at start-up, after the bots have started and the "add-on loaded" lines. `BotManager.AllBotProfiles` holds every profile. | none | does nothing | all called |
| `FollowsPlayer(brain, player)` | Before an LLM reply to `player`, through `BotAddons.FollowsPlayer`. | True: the add-on runs this bot as following that player (a party companion and its master), so the reply may talk about following, coming, leading or waiting (`PromiseCheck.AllowFollow`). | `false` | any true wins |
| `RejectReply(brain, speaker, reply)` | Through `BotAddons.RejectReply`, on the game loop, before an LLM chat reply is said (after the core's filter). | Why the reply must not be said (a claim the add-on knows is false), or null. A rejected reply is replaced by a polite no and logged at Debug. Market rejects claims of goods the bot cannot sell. | `null` | first non-null wins |
| `HoldsItem(brain, item)` | Through `BotAddons.HoldsItem`, on the game loop, when the core plans an NPC sell trip and sells. | True: the bot keeps this item for now; sell trips leave it in the backpack, and a trip with nothing else to sell is not made. Market holds goods it has offered to a player. | `false` | any true wins |
| `SavingFor(brain)` | Through `BotAddons.SavingFor`, on the game loop, when the bot is about to buy something it can do without: outfit pieces, player-vendor goods, materials only to practise with. | The gold (pack and bank) it must have left afterwards, or 0. While it is above 0 no practice materials are bought. Materials and tools for paying work ignore it. Living costs (`livingCostPercent`) leave this much alone too. Market: a bot saving for its shop house, or for a bigger one. | `0` | the highest wins |
| `TryRequest(brain, player, request)` | Through `BotRequests.Ask`: a player asked this bot to do something (`BotRequest.Kind`: Follow, Guide, Wait, GoAway, Buy, Sell, PartyUp, WhatAreYouDoing; Buy is the player buying). Take it, start the deed or refuse, and say so with `BotRequests.Reply` and a canned line: a yes only once the deed has started. With `request.Probe`, only answer whether you would. | `Started`, `Refused(why)`, `Asked` (the bot asked something back) or `NotHandled`. If nobody handles it, the core says a polite no. | `NotHandled` | first that handles it wins |
| `FindPlace(brain, name)` | Through `BotPlaces.TryFind`, when a bot is asked the way to a place. `name` is lower case, without "the" and the like. | The place, if it is one of the add-on's (Market: "briar's shop"), or null. | `null` | first non-null wins |
| `TakesRequests` | Read through `BotAddons.RequestsTaken`. | True: the add-on turns what players say into `BotRequests.Ask` (Mind). Market then leaves "Bob, sell me boards" to it. | `false` | any true wins |
| `WaitsOnPlayer(brain, player)` | Through `BotAddons.WaitsOnPlayer`, when a player asks a question about the world. | True: the add-on controls this bot only to keep it standing with that player (Market: an open offer to them), so it may still answer. | `false` | any true wins |
| `AnswersQuestions` | Read through `BotAddons.QuestionsTaken`. | True: the add-on answers players' questions about the world (Mind): whenever `BotKnowledge.Ask` finds a question in a line, it must have that line answered. While none does, `Ask` finds nothing. | `false` | any true wins |
| `FindSeller(brain, type)` | A player asks who sells `type`, after the NPC shops. | The nearest place of the add-on's, on the bot's facet, with some for sale now (Market: a bot's shop), or null. | `null` | first non-null wins |
| `GoingPrice(type)` | A player asks what `type` goes for. | What one goes for between bots and players, or null. | `null` | first non-null wins |
| `Goal(brain)` | Through `BotAddons.GoalOf`, whenever a bot's goal is told or matters to another add-on. | What the add-on has the bot working towards over days (`BotGoal`: kind, in the bot's words, progress for staff), or null. A pure read. Market: the shop it saves for. | `null` | a builder's own house, then first non-null wins |
| `PlanGoal(brain, bot, plan)` | A bot with an empty plan picks its next job (not merchants), after outfit upgrades and before the player vendors. | True after adding steps for the add-on's goal to `plan`; false to let the bot go on. | `false` | first true wins |
| `HoldsOffShopping(brain)` | The bot is due to browse player vendors. | True: not now, it saves for a goal. | `false` | any true wins |
| `ChooseDungeon(brain, bot)` | An adventurer or mage sets out for a dungeon. | The location of the Dungeon waypoint to go to on this trip, on the bot's facet, or null for its usual choice. | `null` | first non-null wins |
| `OnDungeonRound(brain, bot, watched)` | An adventurer or mage finished a round of dungeon work. `watched`: a player saw it, so it hunted real creatures. | none | does nothing | all called |
| `AnswersGoals` | Read through `BotAddons.GoalsAnswered`. | True: the add-on answers "what are you working towards?" (`BotQuestionKind.Goal`; needs `AnswersQuestions` too). While none does, such a line is no question. | `false` | any true wins |
| `Repute(brain)` | Through `BotAddons.ReputeOf`, whenever a bot is named as a foe or a killer. | What the bot is known as (`BotRepute`: a title such as "killer", and whether its kills are told as murders), or null for an ordinary bot, which is "a player" there. | `null` | first non-null wins |
| `FleeTo(brain, bot)` | A bot starts to flee. | Where it runs instead of the nearest guarded town, on its facet, or null (PvP: a criminal keeps away from the guards). | `null` | first non-null wins |
| `RunsFrom(brain, foe)` | Each think of a fleeing bot. | True: `foe` runs after it at a player's pace, so it steps every 200 ms instead of once a think. | `false` | any true wins |
| `DeathMarksPlace(brain, killer)` | A bot died near a waypoint. | False: this death does not count towards marking the place dangerous for every bot. | `true` | any false wins |
| `Switches()` | Drawing the `[Bots` panel's Modules page. | The add-on's own switches that work at once (`BotSwitchGroup` of `BotSwitch`: label, state, on, the command its button runs, which checks the access itself), or null. | `null` | all shown, while there is room |
| `BuysOwnKit(profile)` | Through `BotAddons.BuysOwnKit`, for every bot that is dressed, revived or buys: keep it cheap. | True: the bot buys its armour, shield, weapon and bandages itself. The core gives it none free on any path, buys it no outfit upgrades and leaves what it wears alone; clothes and a mage's spellbook are still given (PvP's killers). | `false` | any true wins |
| `CarriedGold(brain, bot)` | The bot deals with its gold at a bank. | The gold it keeps in its pack in place of the usual amount, or null. It then banks and draws gold only beside a banker, and pays NPC shops from pack and bank. | `null` | first non-null wins |
| `ShopDemand(map, shop, type)` | Through `BotAddons.ShopDemand`, when a bot's shop is stocked. | How many of `type` bots that live near this place lack and would buy there. | `0` | the sum |
| `ShopPrice(brain, type)` | A crafter picks what to make, for each item it could. | What its own shop would ask for one `type` that bots nearby lack, or 0 without a shop or with enough of them (Market). The crafter makes the best paid of these first, if it earns by it. | `0` | first above 0 wins |
| `Order` | When the add-on registers. | Its place among the add-ons. One that reads ordinary speech goes after those with commands of their own (Mind: 100). | `0` | lowest first |

Because `Describe`, `Greeting` and `CannedLine` take the first answer, return null whenever the
add-on has nothing to say about that bot, so another add-on's text can show.

## Personality traits

`BotProfile` stores `Warmth`, `Greed` and `Nerve` (0-100, 50 = neutral, also for profiles saved
before them) and `TraitsRolled` in `bots.json`; Talk is the profile's `Chattiness`. The core
only stores them. Read them with `BotTraits.Of(profile)`: it returns the stored values while an
installed add-on provides traits (`ProvidesTraits`), and 50s otherwise (Talk is always the
Chattiness), so values left behind by a removed add-on change nothing. `BotTraits.Stored(profile)`
returns them regardless, for staff commands. [Shardfolk.Mind](../Shardfolk.Mind/README.md) rolls
them and tunes the knobs; Market reads Greed through `BotTraits.Of` for its selling price
(`MarketPrices.AskFor`), so it never names Mind.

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
| `CorpseReached` | `(BotBrain brain, Corpse corpse)` | core | A bot stands at its own corpse and is about to take its belongings back: what is missing now, somebody took. |
| `PlayerDeed` | `(BotBrain brain, PlayerMobile player, BotPlayerDeed deed)` | core, and add-ons with `BotEvents.RaisePlayerDeed` | A real player did something to or for the bot. `deed.Kind`: `Attacked` (struck first, once per fight), `Killed` (after an attack; both by the player's pet too: `ByPet`), `Healed`, `Resurrected` (these two need the ModernUO patches), `Traded` (`What` in words) or `GaveGold` (`Gold`). Market raises the last two. An add-on that handles its bots' deaths itself calls `BotDeeds.NoteDeath`, as Parties does. |

Only those three `Raise` methods are public; the core raises the other events. Social
subscribes in its `Initialize()`:

```csharp
BotEvents.VendorBought += OnVendorBought;
BotEvents.PartyChanged += OnPartyChanged;
BotEvents.FightEnded += OnFightEnded;
BotEvents.Died += OnDied;
BotEvents.PlayerDeed += OnPlayerDeed;
```

`BotAddons.StandingOf(brain, player)` is how an add-on asks what a bot thinks of a player without naming
the one that keeps the score. It returns null when nobody does: treat that as neutral. Ask when it matters
and do not store the answer.

## Other core hooks

| Member | What it is for |
|---|---|
| `BotManager.PickListener(speaker, text, accepts, ignoreReplyCooldown)` | The one bot that should answer a spoken line, by chat's own order (named, then talking with, then nearest), among bots that can reply and that `accepts`; with `ignoreReplyCooldown`, bots still on their reply cooldown too (for request lines, not chat). For an add-on that answers lines itself (Market's `wts`/`wtb`). |
| `BotBrain.RequestPhrasing(listener, situation, meaning, onReply)` | Asks the LLM to say `meaning` in the bot's own voice (its usual system prompt) through the usual request path and reply filter; `onReply(line, outcome, raw)` gets the line (outcome `ok`) or null and why (`llm off`, `backing off`, `busy`, `timeout`, `failed`, `filtered`, `cancelled`, `echo`), and the text before the filter. Checking the line still means `meaning` is the caller's job. It skips the promise filter (`PromiseCheck.Off`): use it only to phrase something the bot is really doing, such as an offer it has made. |
| `BotLlm.RequestReply(..., PromiseCheck promises, onReply)` / `BotLlm.IsPromise(line, check)` | The reply filter drops a line that promises a deed ("I'll follow you", "meet you at the bank", "I'll sell you", "on my way", "let's go"). `PromiseCheck.All` is the default (chat replies, Social chatter through `CleanLine`); `AllowFollow` lets following, coming and waiting through (a companion and its master); `AllowLead` lets "I'll show you the way" through too (a bot on a guide request); `Off` skips the check. A reply dropped this way reaches the callback as null with `BotLlm.LastOutcome` = `BotLlm.PromiseOutcome`; the core then says a decline line, never a yes. |
| `BotLlm.ForegroundFull` | True when a player's request now would find every LLM slot taken (a background request does not count: it is cancelled for it). For an add-on that would rather not wait. |
| `BotBrain.StartErrand(description, map, place, range, atArrival)` | Sends an idle, unplanned bot to a place by its normal walking, then runs `atArrival`; the job planner goes on afterwards. False if the bot is busy. |
| `BotBrain.StartWait` / `StartFollow` / `StartGuide` / `StartMoveOn` | What a bot does for a player who asked; each returns false if it cannot start (`BusyWith` says why). One request at a time (`BotBrain.Request`); `EndRequest(why)` ends it, and `onEnd` is told how it ended. Every step is checked with `BotPlaces.MayWalk`: inside the guards, except to a bot's shop just outside or a dungeon's entrance. An attack, death, `TakeControl` or a dropped plan ends it. |
| `BotIntent.Parse(text, botName)` / `IsRelease` | What a spoken line asks of a bot, by rules, or null. Pass the bot's name if the line names it. |
| `BotPlaces.TryFind` / `CheckWay` / `Directions` / `Way` | The place a player named, whether this bot may lead there and how long it may take, and real directions (compass, paces, a landmark); `Way` leaves the place's name out. `CheckWay` searches the road graph: call it for a player's request, never per tick. |
| `BotPlaces.TownAt(map, p)` / `Near(map, p)` / `Area(map, p)` | Where a spot is, in words: the town it is in, or null; "near" the nearest town or waypoint within 150 tiles, or null; and the named region it is in, else the same as `Near`. |
| `BotKnowledge.Ask(speaker, text, out listener)` | If the line is a question about the world: what is asked (`BotQuestion`: kind, item, place) and the one bot to answer it, else null. An add-on that takes speech before Mind (Market) asks it first and leaves the line alone unless it knows better. `Dungeons`, `TryFindSeller`, `TryGetPrices`, `TimeOfDay` and the rest are the facts; each says when it does not know. `NotePlace(player, place)` is what "take me there" means for the next 90 seconds. |
| `BotNews.Latest(map, from, only, notAbout)` / `Items` / `Add` | What happened lately (`BotNewsKind`: a bot died, a murder by a bot known for it (`BotNews.PlayerMurdered(killer, victim)` for a player it killed, called while the corpse is there; `MurderNear` asks for one in the last hour), a place became dangerous, a first shop, a strong creature slain near a bot, a goal reached: `BotNews.GoalReached`, at most one in 10 minutes): at most 50 items of the last 3 hours, on every facet. The text never names a player. This is all the news there is, not what a bot knows: for that, `BotRumours` below. `Add` gives an item of yours to the bot it is about and to those that could see the spot, and a vague text for later tellings. An add-on that handles its bots' deaths itself calls `BotNews.BotDied` (Parties); one that runs shops calls `BotNews.ShopOpened` (Market); one whose bot speaks of a strong kill calls `BotNews.AddKill(kill, brain)` with what `BotNews.KillOf` gave at the death (Mind), and one kill is never two items. |
| `BotRumours.Latest(brain, only)` / `HeldBy(brain)` / `TextFor(rumour, listener)` / `TellerName(rumour)` | What this bot knows of the news ([Rumours](chat-and-llm.md#rumours)): what it would tell somebody who asks, everything it holds, the words for it (with `listener`, "you" for the player it names) and who told it. The words may name a player: put them in canned lines and prompts as plain data, and never in a log or a bot's memory. All empty or null with `shardfolk.rumours` off: use `BotNews.Latest` then. |
| `BotRumours.ForChat(a, b)` / `Said(a, b, rumour)` | What `a` would tell `b` aloud (Social's chatter), and that it has said it: from then on `b` knows it, by the usual limits. |
| `BotGrowth.RaiseSkill` / `RaiseStat` / `SkillRoom` / `TotalRoom` | The one place that raises a bot's skills and stats, and how much they may still rise: locks, each skill's cap, the skill total and the stat total are kept to. |
| `BotProfile.GetAddonData(name)` / `SetAddonData(name, text)` | A short text of the add-on's own, kept with the bot in `bots.json`; null removes it. Call `BotManager.SaveProfiles()` after a change: the next world save writes it. |
| `BotBrain.StartAddonFight(activity)` / `EndAddonFight()` | The add-on fights with the bot itself, on its own timer, without taking it over: the core's fight, a request and a trip on the road end, the job waits and goes on afterwards. Return true from `OnThink` in between. False if the bot is dead, logged out or controlled; its death ends it (PvP). |
| `BotBrain.StayInWorld(ms)` / `MustStay` | The bot cannot vanish for this long: no fast travel, logout or rescue, it walks everywhere (PvP: until 5 minutes after a fight). 0 ends it, and so does its death. |
| `BotBrain.Rooted` | The bot takes no step while it is set; it can still turn, fight and cast (PvP's test scenes). Only in memory, unlike `Mobile.CantWalk`, which is saved with the world: clear it yourself. |
| `BotBrain.RunningMs` | How long this bot has been running since the server started, in milliseconds: it stands still while all bots are paused and while the bot is logged out or under an add-on's control. For anything that should take a bot days. |
| `BotBrain.PlanId` | Changes with every new, dropped or replaced plan. Keep it to know later whether the bot is still on the plan you saw. |
| `BotManager.IsInTalk(player)` / `HoldGreetings(player)` | True if a bot spoke with this player within `chatFollowUpSeconds`; and no greeting on top of something an add-on's bot is about to say to them. |
| `BotEconomy.PlayerVendorPriceCap` | A `Func<Item, long?>` an add-on sets to lower what bots pay at player vendors (null = no opinion). It can only lower the core cap, never raise it. |
| `BotPrices.TryGetNpcBuyPrice(type)` / `NpcBuyPriceFor(item)` / `NpcSoldTypes` | What NPC shops pay for a type or for an item as it is (quality included), and every type an NPC shop sells, next to `TryGetNpcPrice` (what they charge). |

## Core members an add-on uses

The shipped add-ons use these public members of `BotManager`, all on the game loop:
`IsBot(m)` (true if the mobile is a bot), `GetBrain(m)` (its brain, or null),
`FindBrainByName(name)` (a running or offline bot by full name, case-insensitive, or null),
`PlayersOnline` (real players online), `OnlinePlayers` (a span of players with a client,
refreshed every 2 s and at each login and logout: check `NetState` before use),
`Say(brain, line, ...)` (the bot says a line with the normal typing delay),
`ResurrectAndDress(bot)`, `AllBotProfiles` (every profile, online, offline and dormant; read
only) and `SaveProfiles()` (a profile changed: written with the next world save). From
`BotBrain`: `Profile`, `Body` (null if the bot was deleted), `TakeControl`, `ReleaseControl`
and `IsControlled`.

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

A `BotSaveJob` that belongs with the world gives its `FilePath` (in `ShardfolkPaths.DataDir`) and makes
the text in `ToText`. Each world save then carries a copy of the file, listed in its manifest (see
[In the world save](data-files.md#in-the-world-save)), and the same text is written to `FilePath`:

| Member | Runs on | What it does |
|---|---|---|
| `Capture()` | the game loop | A copy of what to write, or null when the file is up to date: the save then gets the file as it is on disk. |
| `ToText(state)` | the save writer thread | The file's text, from the copy only. Called once per save. |
| `Written(state, text, ok, ms)` | the save writer thread | After the write. If `ok` is false, return a copy from the next `Capture` even if nothing changed. |
| `Discard(state)` | the game loop | The writer never took the copy; a new one follows. |
| `WriteAtShutdown()` | the game loop | Write now, or nothing if the file has to match the saved world. |

A job without `FilePath` writes its own file in `Write(state)`, and no copy goes into the save.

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
        BotAddons.Declare("Shardfolk.Hello", "hello.enabled", Enabled, "Counts bot deaths.");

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
