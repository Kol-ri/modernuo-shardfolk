// =====================================================================================
//  Shardfolk / BotAddons.cs
//
//  The extension point for optional add-ons (e.g. Shardfolk.Parties). An add-on
//  implements IBotAddon and, from its own Configure(), calls BotAddons.Declare (on or off)
//  and BotAddons.Register (only when on). The core only ever calls through this interface,
//  so it builds and runs with no add-on present.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Mobiles;

namespace Server.Shardfolk;

public interface IBotAddon
{
    /// <summary>Name used in the start-up log.</summary>
    string Name { get; }

    /// <summary>True if bots may be invited to parties (ModernUO's party checks consult
    /// <see cref="BotManager.AcceptsPartyInvites"/>).</summary>
    bool AcceptsPartyInvites => false;

    /// <summary>Runs on each think of a living bot that is not under an add-on's control,
    /// before the idle and pause checks. Return true to take this tick from the job.</summary>
    bool OnThink(BotBrain brain, PlayerMobile bot) => false;

    /// <summary>Player speech heard by the bot system, before bots chat about it. Return true
    /// if the add-on consumed it.</summary>
    bool OnSpeech(Mobile speaker, string text) => false;

    /// <summary>
    /// What the core calls for each spoken line: <see cref="OnSpeech(Mobile, string)"/> with how it was said
    /// (<see cref="MessageType.Emote"/>, a whisper, a yell). Implement this one instead to tell them apart.
    /// </summary>
    bool OnSpeech(Mobile speaker, string text, MessageType type) => OnSpeech(speaker, text);

    /// <summary>The brain is stopping because its bot is deleted or retired.</summary>
    void OnBrainStopped(BotBrain brain)
    {
    }

    /// <summary>Extra text for [BotList, or null.</summary>
    string Describe(BotBrain brain) => null;

    /// <summary>
    /// Game loop, before an LLM request answering <paramref name="speaker"/>: text for the
    /// changing end of the system prompt, or null. Counted inside BotPrompt.MaxChars and
    /// trimmed before anything else (BotPrompt.Parts.Extra).
    /// </summary>
    string PromptExtra(BotBrain brain, Mobile speaker) => null;

    /// <summary>Game loop: the bot answered <paramref name="speaker"/> (LLM, canned or where-answer); the line is about to be typed.</summary>
    void OnAnswered(BotBrain brain, Mobile speaker, string heard, string said)
    {
    }

    /// <summary>True if the add-on keeps its own notes about players: the core then stops writing
    /// "Talked with X." into BotProfile.Memory.</summary>
    bool KeepsPlayerNotes => false;

    /// <summary>Game loop: a greeting for <paramref name="player"/> in place of the core's canned one, or null.</summary>
    string Greeting(BotBrain brain, PlayerMobile player) => null;

    /// <summary>
    /// Game loop, when the bot notices a player it could greet (every few seconds near one: keep it cheap):
    /// greet as usual, say nothing, or walk off. The first add-on that says other than Greet decides.
    /// </summary>
    BotWelcome Welcome(BotBrain brain, PlayerMobile player) => BotWelcome.Greet;

    /// <summary>
    /// Game loop: what the bot thinks of this player, -100 to 100 (<see cref="BotStanding"/>), or null if the
    /// add-on keeps no score. Read it through <see cref="BotAddons.StandingOf"/>.
    /// </summary>
    int? Standing(BotBrain brain, Mobile player) => null;

    /// <summary>
    /// Game loop: how much of the plain gap between bid and ask the bot lets this player off when it sells to them, in
    /// percent (0 to 100). The add-on that prices keeps its own floor under it.
    /// </summary>
    int SpreadOff(BotBrain brain, Mobile player) => 0;

    /// <summary>Game loop: true if the bot will not trade with this player, nor offer them anything.</summary>
    bool RefusesTrade(BotBrain brain, Mobile player) => false;

    /// <summary>Lines for [BotStats (keep each short enough for a client line).</summary>
    void AddStatsLines(List<string> lines)
    {
    }

    /// <summary>
    /// Game loop, at a decision point (never per tick): the value the bot should use for
    /// <paramref name="knob"/>, given the value so far (the setting, or what an earlier add-on
    /// returned). Return <paramref name="value"/> unchanged to leave it alone.
    /// </summary>
    double Tune(BotBrain brain, BotKnob knob, double value) => value;

    /// <summary>
    /// Game loop, before an LLM request: text for the stable part of the system prompt, right after
    /// the bot's persona and trade (kept in the LLM server's cache), or null. It stays the same for a
    /// bot from one request to the next; trimmed only after the memory notes and the context extras.
    /// </summary>
    string PromptStable(BotBrain brain) => null;

    /// <summary>Game loop, building [BotWatch for this bot: add lines (each short enough for a client line).</summary>
    void WatchLines(BotBrain brain, List<string> lines)
    {
    }

    /// <summary>
    /// Game loop: a canned line of this kind in the bot's own manner, in place of the core's, or null.
    /// A <see cref="BotLineKind.Decline"/> line must never agree to anything.
    /// </summary>
    string CannedLine(BotBrain brain, BotLineKind kind) => null;

    /// <summary>True if the add-on rolls and uses personality traits: <see cref="BotTraits.Of"/> then reports the stored ones.</summary>
    bool ProvidesTraits => false;

    /// <summary>
    /// Game loop, before a new bot's job is rolled (auto-populate, [BotPopulate): a temperament for it,
    /// or null. The first non-null wins; it is passed to <see cref="JobWeight"/> and <see cref="OnBotCreated"/>.
    /// </summary>
    BotTraits? Temperament() => null;

    /// <summary>Game loop: the weight of <paramref name="job"/> in a new bot's job roll, given its temperament. Return <paramref name="weight"/> to leave it.</summary>
    int JobWeight(BotTraits temperament, string job, int weight) => weight;

    /// <summary>
    /// Game loop: a bot was just created and its job set. <paramref name="temperament"/> is what
    /// <see cref="Temperament"/> gave before its job roll, or null ([BotCreate, or no add-on gave one).
    /// </summary>
    void OnBotCreated(BotProfile profile, BotTraits? temperament)
    {
    }

    /// <summary>Game loop, once at start-up after the bots have started: every profile is loaded (<see cref="BotManager.AllBotProfiles"/>).</summary>
    void OnStarted()
    {
    }

    /// <summary>
    /// Game loop: true if this bot is following <paramref name="player"/> right now because the add-on
    /// runs it that way (a party companion and its master). Its replies to that player may then talk
    /// about following, coming or waiting without being taken for an empty promise.
    /// </summary>
    bool FollowsPlayer(BotBrain brain, Mobile player) => false;

    /// <summary>
    /// Game loop: true if the add-on controls this bot only to keep it standing with <paramref name="player"/> (an
    /// offer to them is open), so that it can still answer that player's questions about the world.
    /// </summary>
    bool WaitsOnPlayer(BotBrain brain, Mobile player) => false;

    /// <summary>
    /// Game loop: true if the bot must keep <paramref name="item"/> for now (an add-on has offered it to
    /// a player), so its NPC sell trips leave it in the backpack.
    /// </summary>
    bool HoldsItem(BotBrain brain, Item item) => false;

    /// <summary>
    /// Game loop: the gold (pack and bank) the bot must have left after buying something it can do
    /// without (outfit pieces, player vendors, practice materials), or 0. Materials and tools for paying
    /// work ignore it: they are what earns the gold.
    /// </summary>
    int SavingFor(BotBrain brain) => 0;

    /// <summary>
    /// Game loop, before an LLM chat reply to <paramref name="speaker"/> is said (after the core's own
    /// filter): why the reply must not be said, or null. For claims the add-on knows to be false
    /// (Market: "I have boards for sale" from a bot with none to sell). A rejected reply is replaced
    /// by a polite no, as for a dropped promise.
    /// </summary>
    string RejectReply(BotBrain brain, Mobile speaker, string reply) => null;

    /// <summary>
    /// Game loop: a player asked this bot to do something (<see cref="BotRequests.Ask"/>). Take it - start
    /// the deed, or refuse - and say so yourself with a canned line (<see cref="BotRequests.Reply"/>), a yes
    /// only once the deed has started; or return <see cref="BotRequestResult.NotHandled"/> to leave it to
    /// the next add-on. With <see cref="BotRequest.Probe"/>, only answer whether you would: start and say nothing.
    /// </summary>
    BotRequestResult TryRequest(BotBrain brain, PlayerMobile player, BotRequest request) => BotRequestResult.NotHandled;

    /// <summary>
    /// Game loop: the place <paramref name="name"/> means, if it is one of this add-on's (Market: "briar's
    /// shop"), or null. Lower case, without "the" and the like (<see cref="BotPlaces.CleanName"/>).
    /// </summary>
    BotPlace? FindPlace(BotBrain brain, string name) => null;

    /// <summary>True if the add-on turns players' spoken requests to bots into <see cref="BotRequests.Ask"/> (Mind).</summary>
    bool TakesRequests => false;

    /// <summary>
    /// True if the add-on answers players' questions about the world (Mind): whenever
    /// <see cref="BotKnowledge.Ask"/> finds a question in a line, it must have that line answered.
    /// </summary>
    bool AnswersQuestions => false;

    /// <summary>
    /// Game loop: the nearest place of this add-on's, on the bot's facet, where <paramref name="type"/> is for sale
    /// now (Market: a bot's shop), or null. Only when a player asks.
    /// </summary>
    BotPlace? FindSeller(BotBrain brain, Type type) => null;

    /// <summary>Game loop: what one <paramref name="type"/> goes for between bots and players, or null if the add-on keeps no such price.</summary>
    int? GoingPrice(Type type) => null;

    /// <summary>
    /// Game loop: what this add-on has the bot working towards over days (Market: a shop house it saves for), or
    /// null. For telling it: ask <see cref="BotAddons.GoalOf"/>. A pure read.
    /// </summary>
    BotGoal? Goal(BotBrain brain) => null;

    /// <summary>
    /// Game loop, when a bot with an empty plan picks its next job (not merchants): add steps for the add-on's own
    /// goal and return true to do that now, or return false. After outfit upgrades, before the player vendors.
    /// </summary>
    bool PlanGoal(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan) => false;

    /// <summary>Game loop, when it is due to browse player vendors: true to put that off for a goal (it saves for armour).</summary>
    bool HoldsOffShopping(BotBrain brain) => false;

    /// <summary>
    /// Game loop, when an adventurer or mage sets out for a dungeon: the location of the Dungeon waypoint this trip
    /// goes to, on the bot's facet, or null for its usual choice.
    /// </summary>
    Point3D? ChooseDungeon(BotBrain brain, PlayerMobile bot) => null;

    /// <summary>
    /// Game loop: an adventurer or mage finished a round of dungeon work. <paramref name="watched"/>: a player saw
    /// it, so it hunted real creatures, or waited for some, and learned from those.
    /// </summary>
    void OnDungeonRound(BotBrain brain, PlayerMobile bot, bool watched)
    {
    }

    /// <summary>
    /// True if the add-on answers players who ask a bot about its goal (<see cref="BotQuestionKind.Goal"/>); while
    /// none does, such a line is no question. Needs <see cref="AnswersQuestions"/> too.
    /// </summary>
    bool AnswersGoals => false;

    /// <summary>
    /// Game loop, whenever a bot is named as a foe or a killer: what this bot is known as ("killer"), or null for
    /// an ordinary bot. News, memories and [BotStats then name it; without one it is "a player" there.
    /// </summary>
    BotRepute? Repute(BotBrain brain) => null;

    /// <summary>Game loop, when a bot starts to flee: where this one must run instead of the nearest guarded town, on its facet, or null.</summary>
    Point3D? FleeTo(BotBrain brain, PlayerMobile bot) => null;

    /// <summary>
    /// Game loop, each think of a fleeing bot: true while <paramref name="foe"/> runs after it at a player's running
    /// pace, so that it may run as fast (a step every 200 ms) instead of a step each think.
    /// </summary>
    bool RunsFrom(BotBrain brain, Mobile foe) => false;

    /// <summary>
    /// Game loop, when a bot died at a waypoint: false if this death says nothing about the place, so it does not
    /// count towards marking it dangerous for all bots. The dead bot avoids the place all the same.
    /// </summary>
    bool DeathMarksPlace(BotBrain brain, Mobile killer) => true;

    /// <summary>
    /// Game loop: true if this bot buys its armour, shield, weapon and bandages itself: the core then gives it none
    /// free on any path, buys it no outfit upgrades and leaves what it wears alone. Clothes and a mage's spellbook
    /// are still given. Asked for every bot that is dressed or revived: keep it cheap.
    /// </summary>
    bool BuysOwnKit(BotProfile profile) => false;

    /// <summary>
    /// Game loop, when the bot deals with its gold at a bank: the gold it keeps in its pack, in place of the usual
    /// amount, or null. With an answer it banks and draws gold only beside a banker, and pays NPC shops from pack and bank.
    /// </summary>
    int? CarriedGold(BotBrain brain, PlayerMobile bot) => null;

    /// <summary>Game loop: how many of <paramref name="type"/> bots that live near this shop lack and would buy there, or 0.</summary>
    int ShopDemand(Map map, Point3D shop, Type type) => 0;

    /// <summary>
    /// Game loop, when a crafter picks what to make: what its own shop would ask for one <paramref name="type"/> that
    /// bots nearby lack (<see cref="ShopDemand"/>), or 0 if it has no shop or that has enough of them.
    /// </summary>
    int ShopPrice(BotBrain brain, Type type) => 0;

    /// <summary>Game loop, drawing the [Bots panel's Modules page: switches of the add-on's own that work at once, or null.</summary>
    BotSwitchGroup Switches() => null;

    /// <summary>
    /// Where the add-on stands among the others, lowest first; the same number keeps registration order. An
    /// add-on that reads ordinary speech goes after those with commands of their own (orders, wts and wtb).
    /// </summary>
    int Order => 0;
}

public enum BotGoalKind
{
    Train,
    Armour,
    Dungeon,
    Shop,
    House,
    Other
}

/// <summary>What a bot works towards over days.</summary>
/// <param name="What">As the bot would say it after "i'm saving for" or the like: "a shop of my own". No numbers.</param>
/// <param name="Progress">For staff: "a shop house, 1200 of 9000 gp".</param>
public readonly record struct BotGoal(BotGoalKind Kind, string What, string Progress);

/// <summary>What a bot is known as.</summary>
/// <param name="Title">One word that goes before its name: "killer".</param>
/// <param name="Murders">Its kills are told as murders.</param>
public readonly record struct BotRepute(string Title, bool Murders);

/// <summary>One of an add-on's own switches.</summary>
/// <param name="Label">What it switches: a facet's name.</param>
/// <param name="State">In a few words: "on", "off", "blocked by facet rules".</param>
/// <param name="On">Drawn green.</param>
/// <param name="Command">The command its button runs, without the prefix, or null for no button. The command checks who may.</param>
public readonly record struct BotSwitch(string Label, string State, bool On, string Command);

public sealed record BotSwitchGroup(string Title, IReadOnlyList<BotSwitch> Rows);

public static class BotAddons
{
    /// <summary>What <paramref name="m"/> is known as (<see cref="IBotAddon.Repute"/>); null for anyone but a bot, and for an ordinary bot.</summary>
    public static BotRepute? ReputeOf(Mobile m)
    {
        if (_addons.Count == 0 || m is not PlayerMobile || BotManager.GetBrain(m) is not { } brain)
        {
            return null;
        }

        foreach (var addon in _addons)
        {
            if (addon.Repute(brain) is { } repute)
            {
                return repute;
            }
        }

        return null;
    }

    /// <summary>The first add-on's place to flee to (<see cref="IBotAddon.FleeTo"/>), or null.</summary>
    internal static Point3D? FleeTo(BotBrain brain, PlayerMobile bot)
    {
        foreach (var addon in _addons)
        {
            if (addon.FleeTo(brain, bot) is { } goal)
            {
                return goal;
            }
        }

        return null;
    }

    /// <summary>True if the bot may run from <paramref name="foe"/> as fast as a player (<see cref="IBotAddon.RunsFrom"/>).</summary>
    internal static bool RunsFrom(BotBrain brain, Mobile foe)
    {
        if (foe == null)
        {
            return false;
        }

        foreach (var addon in _addons)
        {
            if (addon.RunsFrom(brain, foe))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>False if an add-on says this death does not speak against the place (<see cref="IBotAddon.DeathMarksPlace"/>).</summary>
    internal static bool DeathMarksPlace(BotBrain brain, Mobile killer)
    {
        foreach (var addon in _addons)
        {
            if (!addon.DeathMarksPlace(brain, killer))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>True if the bot buys its own armour, weapon and bandages (<see cref="IBotAddon.BuysOwnKit"/>).</summary>
    public static bool BuysOwnKit(BotProfile profile)
    {
        if (profile == null)
        {
            return false;
        }

        foreach (var addon in _addons)
        {
            if (addon.BuysOwnKit(profile))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The same for a body.</summary>
    public static bool BuysOwnKit(PlayerMobile bot) =>
        _addons.Count > 0 && bot != null && BuysOwnKit(BotManager.ProfileOf(bot.Serial.Value));

    /// <summary>The gold the first add-on has the bot carry (<see cref="IBotAddon.CarriedGold"/>), or null.</summary>
    internal static int? CarriedGold(PlayerMobile bot)
    {
        if (_addons.Count == 0 || BotManager.GetBrain(bot) is not { } brain)
        {
            return null;
        }

        foreach (var addon in _addons)
        {
            if (addon.CarriedGold(brain, bot) is { } gold)
            {
                return Math.Max(0, gold);
            }
        }

        return null;
    }

    /// <summary>What bots near a shop lack of this type, over all add-ons (<see cref="IBotAddon.ShopDemand"/>).</summary>
    public static int ShopDemand(Map map, Point3D shop, Type type)
    {
        var demand = 0;

        foreach (var addon in _addons)
        {
            demand += addon.ShopDemand(map, shop, type);
        }

        return demand;
    }

    /// <summary>What the crafter's own shop would ask for one of these now (<see cref="IBotAddon.ShopPrice"/>), or 0.</summary>
    internal static int ShopPrice(BotBrain brain, Type type)
    {
        if (brain == null)
        {
            return 0;
        }

        foreach (var addon in _addons)
        {
            if (addon.ShopPrice(brain, type) is var price and > 0)
            {
                return price;
            }
        }

        return 0;
    }

    /// <summary>
    /// What the bot works towards: a builder's own house, else the first add-on's goal (<see cref="IBotAddon.Goal"/>),
    /// or null. <paramref name="except"/>: an add-on that wants to know what the others have it do.
    /// </summary>
    public static BotGoal? GoalOf(BotBrain brain, Type except = null)
    {
        if (brain == null)
        {
            return null;
        }

        if (BotJobs.HouseGoal(brain) is { } house)
        {
            return house;
        }

        foreach (var addon in _addons)
        {
            if (addon.GetType() != except && addon.Goal(brain) is { } goal)
            {
                return goal;
            }
        }

        return null;
    }

    /// <summary>The first add-on's plan for its goal (<see cref="IBotAddon.PlanGoal"/>); false if none made one.</summary>
    internal static bool PlanGoal(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        foreach (var addon in _addons)
        {
            if (addon.PlanGoal(brain, bot, plan))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True if a goal puts off the player vendors (<see cref="IBotAddon.HoldsOffShopping"/>).</summary>
    internal static bool HoldsOffShopping(BotBrain brain)
    {
        foreach (var addon in _addons)
        {
            if (addon.HoldsOffShopping(brain))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The dungeon the first add-on sends the bot to (<see cref="IBotAddon.ChooseDungeon"/>), or null.</summary>
    internal static Point3D? ChooseDungeon(BotBrain brain, PlayerMobile bot)
    {
        foreach (var addon in _addons)
        {
            if (addon.ChooseDungeon(brain, bot) is { } dungeon)
            {
                return dungeon;
            }
        }

        return null;
    }

    /// <summary>Tells every add-on that a dungeon round is done (<see cref="IBotAddon.OnDungeonRound"/>).</summary>
    internal static void DungeonRound(BotBrain brain, PlayerMobile bot, bool watched)
    {
        if (brain == null)
        {
            return;
        }

        foreach (var addon in _addons)
        {
            addon.OnDungeonRound(brain, bot, watched);
        }
    }

    /// <summary>True if an installed add-on answers questions about a bot's goal (<see cref="IBotAddon.AnswersGoals"/>).</summary>
    public static bool GoalsAnswered
    {
        get
        {
            foreach (var addon in _addons)
            {
                if (addon.AnswersGoals)
                {
                    return true;
                }
            }

            return false;
        }
    }

    private static readonly List<IBotAddon> _addons = new();

    internal static IReadOnlyList<IBotAddon> All => _addons;

    /// <summary>True if an installed add-on keeps per-player notes (<see cref="IBotAddon.KeepsPlayerNotes"/>).</summary>
    public static bool PlayerNotesTaken
    {
        get
        {
            foreach (var addon in _addons)
            {
                if (addon.KeepsPlayerNotes)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>Call from the add-on's Configure(); the core starts bots in Initialize().</summary>
    public static void Register(IBotAddon addon)
    {
        if (_addons.Contains(addon))
        {
            return;
        }

        var at = _addons.Count;

        while (at > 0 && _addons[at - 1].Order > addon.Order)
        {
            at--;
        }

        _addons.Insert(at, addon);
    }

    /// <summary>The first add-on's answer to a player's request; NotHandled if none takes it. Use <see cref="BotRequests.Ask"/>.</summary>
    internal static BotRequestResult TryRequest(BotBrain brain, PlayerMobile player, BotRequest request)
    {
        foreach (var addon in _addons)
        {
            var result = addon.TryRequest(brain, player, request);

            if (result.Outcome != BotRequestOutcome.NotHandled)
            {
                return result;
            }
        }

        return BotRequestResult.NotHandled;
    }

    /// <summary>The first add-on's place of this name (<see cref="IBotAddon.FindPlace"/>), or null.</summary>
    internal static BotPlace? FindPlace(BotBrain brain, string name)
    {
        foreach (var addon in _addons)
        {
            if (addon.FindPlace(brain, name) is { } place)
            {
                return place;
            }
        }

        return null;
    }

    /// <summary>True if an installed add-on turns spoken requests into deeds (<see cref="IBotAddon.TakesRequests"/>).</summary>
    public static bool RequestsTaken
    {
        get
        {
            foreach (var addon in _addons)
            {
                if (addon.TakesRequests)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>True if an installed add-on answers questions about the world (<see cref="IBotAddon.AnswersQuestions"/>).</summary>
    public static bool QuestionsTaken
    {
        get
        {
            foreach (var addon in _addons)
            {
                if (addon.AnswersQuestions)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>The first add-on's place that sells this (<see cref="IBotAddon.FindSeller"/>), or null.</summary>
    internal static BotPlace? FindSeller(BotBrain brain, Type type)
    {
        foreach (var addon in _addons)
        {
            if (addon.FindSeller(brain, type) is { } place)
            {
                return place;
            }
        }

        return null;
    }

    /// <summary>The first add-on's going price (<see cref="IBotAddon.GoingPrice"/>), or null.</summary>
    internal static int? GoingPrice(Type type)
    {
        foreach (var addon in _addons)
        {
            if (addon.GoingPrice(type) is { } price)
            {
                return price;
            }
        }

        return null;
    }

    // Every installed add-on that said so, on or off.
    private static readonly List<AddonInfo> _declared = new();

    internal static IReadOnlyList<AddonInfo> Declared => _declared;

    /// <summary>
    /// Call first in the add-on's Configure(), before its enabled check, so that staff see it and can
    /// switch it on while it is off ([BotModules, the [Bots panel's Modules page).
    /// </summary>
    /// <param name="name">The add-on's name, as <see cref="IBotAddon.Name"/>.</param>
    /// <param name="settingKey">Its on/off setting without "shardfolk.", e.g. "market.enabled".</param>
    /// <param name="enabled">That setting's value now (not combined with shardfolk.enabled).</param>
    /// <param name="summary">One line on what it does.</param>
    public static void Declare(string name, string settingKey, bool enabled, string summary)
    {
        if (BotModules.IndexOf(_declared, name) < 0)
        {
            _declared.Add(new AddonInfo(name, settingKey, true, enabled, summary));
        }
    }

    /// <summary>Notes what an add-on's setting was saved as, null if that is what is running.</summary>
    internal static void SetPending(string name, bool? pending)
    {
        var i = BotModules.IndexOf(_declared, name);

        if (i >= 0)
        {
            _declared[i] = _declared[i] with { Pending = pending };
        }
    }

    /// <summary>Tests only: forgets every declared add-on and returns them, for <see cref="RestoreDeclaredForTests"/>.</summary>
    internal static AddonInfo[] TakeDeclaredForTests()
    {
        var all = _declared.ToArray();
        _declared.Clear();
        return all;
    }

    /// <summary>Tests only: puts back exactly what <see cref="TakeDeclaredForTests"/> returned.</summary>
    internal static void RestoreDeclaredForTests(AddonInfo[] declared)
    {
        _declared.Clear();
        _declared.AddRange(declared);
    }

    /// <summary>Tests only: removes every add-on and returns them, for <see cref="RestoreForTests"/>.</summary>
    internal static IBotAddon[] TakeAllForTests()
    {
        var all = _addons.ToArray();
        _addons.Clear();
        return all;
    }

    /// <summary>Tests only: puts back exactly the add-ons <see cref="TakeAllForTests"/> returned.</summary>
    internal static void RestoreForTests(IBotAddon[] addons)
    {
        _addons.Clear();
        _addons.AddRange(addons);
    }

    /// <summary>
    /// <paramref name="value"/> passed through every add-on's <see cref="IBotAddon.Tune"/> in order;
    /// unchanged when no add-on is installed or the brain is null. A result that is not a number
    /// (NaN, infinity) is ignored. Game loop.
    /// </summary>
    public static double Tune(BotBrain brain, BotKnob knob, double value)
    {
        if (brain == null)
        {
            return value;
        }

        foreach (var addon in _addons)
        {
            var tuned = addon.Tune(brain, knob, value);

            if (double.IsFinite(tuned))
            {
                value = tuned;
            }
        }

        return value;
    }

    /// <summary>True if an installed add-on provides personality traits (<see cref="IBotAddon.ProvidesTraits"/>).</summary>
    public static bool TraitsActive
    {
        get
        {
            foreach (var addon in _addons)
            {
                if (addon.ProvidesTraits)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>The first add-on's canned line of this kind, or null (the core then uses its own).</summary>
    public static string CannedLine(BotBrain brain, BotLineKind kind)
    {
        foreach (var addon in _addons)
        {
            if (addon.CannedLine(brain, kind) is { Length: > 0 } line)
            {
                return line;
            }
        }

        return null;
    }

    /// <summary>Every add-on's stable prompt text, or null if there is none.</summary>
    internal static List<string> PromptStable(BotBrain brain)
    {
        List<string> result = null;

        foreach (var addon in _addons)
        {
            if (addon.PromptStable(brain) is { } text && !string.IsNullOrWhiteSpace(text))
            {
                (result ??= new List<string>()).Add(text.Trim());
            }
        }

        return result;
    }

    /// <summary>The first temperament an add-on gives for a new bot, or null.</summary>
    internal static BotTraits? Temperament()
    {
        foreach (var addon in _addons)
        {
            if (addon.Temperament() is { } t)
            {
                return t;
            }
        }

        return null;
    }

    /// <summary>A job's weight in a new bot's roll after every add-on's <see cref="IBotAddon.JobWeight"/>; unchanged without a temperament. Never negative.</summary>
    internal static int JobWeight(BotTraits? temperament, string job, int weight)
    {
        if (temperament is not { } t)
        {
            return weight;
        }

        foreach (var addon in _addons)
        {
            weight = addon.JobWeight(t, job, weight);
        }

        return Math.Max(0, weight);
    }

    /// <summary>True if an add-on runs this bot as following <paramref name="player"/> (<see cref="IBotAddon.FollowsPlayer"/>).</summary>
    public static bool FollowsPlayer(BotBrain brain, Mobile player)
    {
        if (brain == null || player == null)
        {
            return false;
        }

        foreach (var addon in _addons)
        {
            if (addon.FollowsPlayer(brain, player))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True if an add-on keeps this bot standing with <paramref name="player"/> (<see cref="IBotAddon.WaitsOnPlayer"/>).</summary>
    public static bool WaitsOnPlayer(BotBrain brain, Mobile player)
    {
        if (brain == null || player == null)
        {
            return false;
        }

        foreach (var addon in _addons)
        {
            if (addon.WaitsOnPlayer(brain, player))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The most any add-on wants the bot to have left after a purchase it can do without (<see cref="IBotAddon.SavingFor"/>); 0 = nothing.</summary>
    public static int SavingFor(BotBrain brain)
    {
        var most = 0;

        if (brain == null)
        {
            return most;
        }

        foreach (var addon in _addons)
        {
            most = Math.Max(most, addon.SavingFor(brain));
        }

        return most;
    }

    /// <summary>True if an add-on wants the bot to keep <paramref name="item"/> for now (<see cref="IBotAddon.HoldsItem"/>).</summary>
    public static bool HoldsItem(BotBrain brain, Item item)
    {
        if (brain == null || item == null)
        {
            return false;
        }

        foreach (var addon in _addons)
        {
            if (addon.HoldsItem(brain, item))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The first add-on's reason to drop this chat reply (<see cref="IBotAddon.RejectReply"/>), or null.</summary>
    public static string RejectReply(BotBrain brain, Mobile speaker, string reply)
    {
        if (brain == null || string.IsNullOrEmpty(reply))
        {
            return null;
        }

        foreach (var addon in _addons)
        {
            if (addon.RejectReply(brain, speaker, reply) is { } why)
            {
                return why;
            }
        }

        return null;
    }

    /// <summary>
    /// What the bot thinks of this player, -100 to 100 (<see cref="BotStanding"/>), from the first add-on that
    /// keeps count (<see cref="IBotAddon.Standing"/>). Null = nobody does: treat it as neutral. Compared with a
    /// number, null is neither above nor below it. Ask when it matters; do not keep it.
    /// </summary>
    public static int? StandingOf(BotBrain brain, Mobile player)
    {
        if (brain == null || player == null)
        {
            return null;
        }

        foreach (var addon in _addons)
        {
            if (addon.Standing(brain, player) is { } standing)
            {
                return standing;
            }
        }

        return null;
    }

    /// <summary>How the bot receives this player: the first add-on's say other than Greet (<see cref="IBotAddon.Welcome"/>).</summary>
    internal static BotWelcome Welcome(BotBrain brain, PlayerMobile player)
    {
        foreach (var addon in _addons)
        {
            var welcome = addon.Welcome(brain, player);

            if (welcome != BotWelcome.Greet)
            {
                return welcome;
            }
        }

        return BotWelcome.Greet;
    }

    /// <summary>The most any add-on takes off the price spread for this player, in percent (<see cref="IBotAddon.SpreadOff"/>), 0 to 100.</summary>
    public static int SpreadOff(BotBrain brain, Mobile player)
    {
        var most = 0;

        if (brain != null && player != null)
        {
            foreach (var addon in _addons)
            {
                most = Math.Max(most, addon.SpreadOff(brain, player));
            }
        }

        return Math.Min(100, most);
    }

    /// <summary>True if the bot will not trade with this player at all (<see cref="IBotAddon.RefusesTrade"/>).</summary>
    public static bool RefusesTrade(BotBrain brain, Mobile player)
    {
        if (brain != null && player != null)
        {
            foreach (var addon in _addons)
            {
                if (addon.RefusesTrade(brain, player))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
