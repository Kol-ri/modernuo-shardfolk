// =====================================================================================
//  Shardfolk.PvP / PvpAddon.cs
//
//  Some bots become player killers and some hunt them, on the facets staff switch on. Off by
//  default, and with no facet on nothing differs from a shard without this folder. A killer
//  does its normal job and reacts to whom it meets; it never seeks players out.
//
//    PvpFacets     where, and the switch          PvpFight      one fight, with its own timer
//    PvpRoles      who                            PvpReactions  human delays, traits
//    PvpTargets    whom, and why not              PvpGuards     guard lines, where to flee
//    PvpMurders    counts, and lying low          PvpStats, PvpCommands  for staff
//    PvpGear       a killer's own armour          PvpShopping   where it buys it
//    PvpLoot       what it carries and takes      PvpScene, PvpSceneGoods  test scenes
//
//  It needs no change to ModernUO and makes no LLM request.
// =====================================================================================

using System;
using System.Collections.Generic;
using ModernUO.CodeGeneratedEvents;
using Server.Items;
using Server.Logging;
using Server.Mobiles;

namespace Server.Shardfolk;

public sealed class PvpAddon : IBotAddon
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(PvpAddon));

    internal static readonly PvpAddon Instance = new();

    /// <summary>Its key in BotProfile.GetAddonData.</summary>
    internal const string DataName = "pvp";

    private const int AssignEveryMinutes = 10;

    /// <summary>Registered. The event handlers below are called either way.</summary>
    internal static bool Running { get; set; }

    public static void Configure()
    {
        BotAddons.Declare("Shardfolk.PvP", "pvp.enabled", PvpConfig.Enabled, "Some bots are killers and some hunt them, on the facets you switch on.");

        if (!BotConfig.Enabled || !PvpConfig.Enabled)
        {
            return;
        }

        Running = true;
        BotAddons.Register(Instance);
        PvpCommands.Register();
        EventSink.AggressiveAction += OnAggressiveAction;
        BotEvents.CorpseReached += OnCorpseReached;
    }

    public static void Initialize()
    {
        // The core loads the profiles in its own Initialize(), which may run after this one.
        if (BotConfig.Enabled && !PvpConfig.Enabled)
        {
            Timer.DelayCall(ClearWhenOff);
        }
    }

    // Switched off for good: its bots must not stay red for ever.
    private static void ClearWhenOff()
    {
        if (!BotManager.ProfilesLoaded)
        {
            return;
        }

        PvpScene.PutBackLeftovers();
        var cleared = PvpMurders.ClearAll();

        if (cleared > 0)
        {
            logger.Information("Shardfolk.PvP is off: took back the murder counts it had given {Bots} bots", cleared);
        }
    }

    public string Name => "Shardfolk.PvP";

    // First: a fight takes a think before anybody else's errands, and speech is only noted.
    public int Order => -10;

    public void OnStarted()
    {
        PvpFacets.Load(PvpConfig.Facets);
        PvpScene.PutBackLeftovers();
        PvpRoles.Load();
        PvpRoles.Assign(true);
        Timer.StartTimer(System.TimeSpan.FromMinutes(AssignEveryMinutes), System.TimeSpan.FromMinutes(AssignEveryMinutes), () => PvpRoles.Assign());

        foreach (var map in PvpFacets.Shown())
        {
            if (PvpFacets.IsOn(map))
            {
                logger.Information(
                    "Shardfolk.PvP: on for {Facet}, {Killers} killers and {Hunters} hunters",
                    map.Name, PvpRoles.Count(map, PvpRole.Killer), PvpRoles.Count(map, PvpRole.Hunter)
                );
            }
        }

        if (PvpFacets.AnyOn)
        {
            logger.Information("Shardfolk.PvP: {Gear}", PvpGear.Overview());
        }
    }

    public bool OnThink(BotBrain brain, PlayerMobile bot)
    {
        if (PvpRoles.Get(brain) is not { } state)
        {
            return false;
        }

        PvpMurders.Tick(state, brain, bot);

        if (state.Fight != null)
        {
            return true;
        }

        // A test scene decides when its bot attacks; struck, the bot defends itself as ever.
        if (PvpScene.Of(brain) is { } scene)
        {
            return scene.Waits(brain) || state.Active && Defends(state, brain, bot);
        }

        return state.Active && (Defends(state, brain, bot) || Attacks(state, brain, bot));
    }

    private static bool Attacks(PvpState state, BotBrain brain, PlayerMobile bot) =>
        PvpTargets.Look(state, brain, bot) is { } target && PvpFight.Start(state, brain, bot, target, false) != null;

    // Struck by a person. In a guarded region, by a creature or a pet, the core's own fight does.
    private static bool Defends(PvpState state, BotBrain brain, PlayerMobile bot)
    {
        if (bot.Aggressors.Count == 0 || !BotConfig.SelfDefence || BotFight.CurrentAttacker(bot) is not PlayerMobile attacker ||
            PvpGuards.IsGuarded(bot.Map, bot.Location))
        {
            return false;
        }

        if (PvpTargets.WhyNotFight(state, bot, attacker) == null)
        {
            return PvpFight.Start(state, brain, bot, attacker, true) != null;
        }

        if (BotManager.IsBot(attacker) && !BotBrain.PlayerCharacterSees(bot.Map, bot.Location))
        {
            PvpFight.CallOff(bot, attacker);
        }

        return false;
    }

    public bool OnSpeech(Mobile speaker, string text)
    {
        if (PvpFacets.AnyOn)
        {
            PvpTargets.NoteActed(speaker);
        }

        return false;
    }

    private static void OnAggressiveAction(AggressiveActionEventArgs e)
    {
        if (PvpFacets.AnyOn)
        {
            PvpTargets.NoteActed(e.Aggressor);
        }
    }

    [OnEvent(nameof(PlayerMobile.PlayerLoginEvent))]
    public static void OnPlayerLogin(PlayerMobile player)
    {
        // Died before a restart, or before the facet was switched on: protected once revived all the same.
        if (Running && PvpFacets.AnyOn && !player.Alive)
        {
            PvpTargets.WatchDead(player);
        }
    }

    public void OnBrainStopped(BotBrain brain)
    {
        PvpScene.Of(brain)?.End($"{brain.Profile.Name} is gone");

        if (PvpRoles.Get(brain) is not { } state)
        {
            return;
        }

        state.Fight?.End("it is gone");
        PvpRoles.Forget(brain.Profile.Serial);
    }

    public BotRepute? Repute(BotBrain brain) =>
        PvpRoles.Get(brain) is { Active: true } state
            ? state.Role == PvpRole.Killer ? new BotRepute("killer", true) : new BotRepute("hunter", false)
            : null;

    public Point3D? FleeTo(BotBrain brain, PlayerMobile bot) =>
        PvpRoles.Get(brain) is { Active: true } && (bot.Criminal || bot.Murderer) ? PvpGuards.FleeTo(bot) : null;

    public bool RunsFrom(BotBrain brain, Mobile foe) =>
        PvpRoles.Get(foe) is { Active: true, Fight: { } fight } && brain.Body is { } bot && fight.IsAfter(bot);

    // A few killers would otherwise empty a dungeon of every bot.
    public bool DeathMarksPlace(BotBrain brain, Mobile killer) => PvpRoles.Get(killer) is not { Active: true };

    // ---- What a killer owns (PvpGear, PvpShopping, PvpLoot) --------------------------------

    public bool BuysOwnKit(BotProfile profile) => PvpGear.Applies(PvpRoles.Get(profile));

    public int? CarriedGold(BotBrain brain, PlayerMobile bot) => PvpGear.Applies(PvpRoles.Get(brain)) ? PvpLoot.Carried(bot) : null;

    public int SavingFor(BotBrain brain) =>
        PvpRoles.Get(brain) is { } state && PvpGear.Applies(state) && brain.Body is { } bot ? PvpGear.SavingFor(state, bot) : 0;

    public bool HoldsItem(BotBrain brain, Item item) =>
        PvpRoles.Get(brain) is { } state && PvpGear.Applies(state) && PvpGear.IsOwn(state, item);

    public bool PlanGoal(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        if (PvpRoles.Get(brain) is not { } state || !PvpGear.Applies(state))
        {
            return false;
        }

        if (PvpScene.Of(brain) is { } scene)
        {
            return scene.PlansTrip(state, brain, bot, plan);
        }

        return PvpShopping.Plan(state, brain, bot, plan) || PvpLoot.PlanBank(state, brain, bot, plan);
    }

    public int ShopDemand(Map map, Point3D shop, Type type) => PvpGear.Demand(map, shop, type);

    // Before it takes its things back: what is missing by now a player has.
    private static void OnCorpseReached(BotBrain brain, Corpse corpse)
    {
        if (PvpRoles.Get(brain) is { } state && state.Corpse == corpse && brain.Body is { } bot)
        {
            PvpMurders.CheckLooted(state, bot);
            state.Corpse = null;
        }
    }

    public BotSwitchGroup Switches()
    {
        var rows = new List<BotSwitch>();

        foreach (var map in PvpFacets.Shown())
        {
            var on = PvpFacets.IsOn(map);
            rows.Add(new BotSwitch(map.Name, PvpFacets.StateOf(map), on, PvpFacets.IsBlocked(map) && !on ? null : $"BotPvp {map.Name} {(on ? "off" : "on")}"));
        }

        return new BotSwitchGroup("PvP by bots (bots only, at once):", rows);
    }

    public void AddStatsLines(List<string> lines) => PvpStats.AddLines(lines);

    public void WatchLines(BotBrain brain, List<string> lines) => PvpStats.AddWatchLines(brain, lines);
}
