// =====================================================================================
//  Shardfolk.Mind / BotMind.cs
//
//  The Mind add-on: lasting personalities. Each bot has Warmth, Greed and Nerve (stored by
//  the core in its profile, BotTraits) and its Chattiness as Talk. Mind rolls them, and they
//  shape what a bot says (canned lines, emotes, a line in the stable part of its LLM prompt)
//  and what it chooses (when it flees, what it dares hunt, how often it greets, how long it
//  lingers, how freely it spends; Market reads Greed through the core for its prices).
//  It also turns what players ask for in plain words into deeds (MindRequests), answers their
//  questions about the world (MindQuestions), and lets bots remark on the players near them
//  (MindNotice) and ask them something (MindAsk). And it gives bots something to work towards
//  over days (MindGoals): the next level of their trade, better armour, a harder dungeon.
//  Registers only with shardfolk.mind.enabled; with shardfolk.mind.personality off it stays
//  registered but provides no traits, so every bot acts exactly as without it.
// =====================================================================================

using System.Collections.Generic;
using Server.Logging;
using Server.Mobiles;

namespace Server.Shardfolk;

public sealed class BotMind : IBotAddon
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotMind));

    private static readonly BotMind Instance = new();

    public static void Configure()
    {
        BotAddons.Declare(
            "Shardfolk.Mind", "mind.enabled", MindConfig.Enabled,
            $"Lasting personalities that shape what bots say and choose (personality {(MindConfig.Personality ? "on" : "off")})."
        );

        if (!BotConfig.Enabled || !MindConfig.Enabled)
        {
            return;
        }

        BotAddons.Register(Instance);
        MindCommands.Register();
    }

    public string Name => "Shardfolk.Mind";

    public bool ProvidesTraits => MindConfig.Personality;

    // It reads ordinary speech, so orders to companions and wts/wtb lines go first.
    public int Order => 100;

    public bool TakesRequests => MindConfig.Requests;

    public bool AnswersQuestions => MindConfig.Questions;

    public bool OnSpeech(Mobile speaker, string text) => OnSpeech(speaker, text, MessageType.Regular);

    public bool OnSpeech(Mobile speaker, string text, MessageType type)
    {
        if (MindConfig.Notice && speaker is PlayerMobile player && MindNotice.IsEmote(text, type))
        {
            MindNotice.OnEmote(player);
            return true;
        }

        return MindQuestions.OnSpeech(speaker, text) || MindRequests.OnSpeech(speaker, text);
    }

    public BotRequestResult TryRequest(BotBrain brain, PlayerMobile player, BotRequest request) =>
        MindConfig.Requests ? MindRequests.TryRequest(brain, player, request) : BotRequestResult.NotHandled;

    // While it follows or leads this player, it may say so.
    public bool FollowsPlayer(BotBrain brain, Mobile player) =>
        brain.Request is { Kind: BotRequestKind.Follow or BotRequestKind.Guide } request && request.Player == player;

    // Bots without traits (from before this add-on, or created while it was off) get theirs now,
    // against the average persona of every bot.
    public void OnStarted()
    {
        MindNotice.Start();
        EventSink.Logout += BotKnowledge.ForgetPlace;
        BotEvents.Died += MindGoals.OnDied;

        if (!MindConfig.Personality)
        {
            return;
        }

        MindTraits.ResetCentre();

        foreach (var profile in BotManager.AllBotProfiles)
        {
            MindTraits.NoteLean(profile.Persona);
        }

        var rolled = RollMissing();

        if (rolled > 0)
        {
            logger.Information("Shardfolk.Mind: rolled personality traits for {Count} bots", rolled);
        }
    }

    /// <summary>Rolls traits for every profile that has none, from its persona and serial. Returns how many. Game loop.</summary>
    internal static int RollMissing()
    {
        var rolled = 0;

        foreach (var profile in BotManager.AllBotProfiles)
        {
            if (profile.TraitsRolled)
            {
                continue;
            }

            MindTraits.Apply(profile, MindTraits.Roll(profile.Persona, MindTraits.SeedOf(profile.Serial), profile.Chattiness));
            rolled++;
        }

        if (rolled > 0)
        {
            BotManager.SaveProfiles();
        }

        return rolled;
    }

    public BotTraits? Temperament() => MindConfig.Personality ? MindTraits.Temperament() : null;

    public int JobWeight(BotTraits temperament, string job, int weight) =>
        MindConfig.Personality ? MindTraits.JobWeight(temperament, job, weight) : weight;

    public void OnBotCreated(BotProfile profile, BotTraits? temperament)
    {
        if (MindConfig.Personality)
        {
            MindTraits.NoteLean(profile.Persona);
            MindTraits.Apply(profile, MindTraits.ForNewBot(profile, temperament));
        }
    }

    public double Tune(BotBrain brain, BotKnob knob, double value) =>
        MindGoals.Tune(
            brain, knob,
            MindConfig.Personality
                ? MindTune.Apply(BotTraits.Of(brain.Profile), knob, value, MindConfig.TraitSpread, MindConfig.NerveFleeRange)
                : value
        );

    public BotGoal? Goal(BotBrain brain) => MindGoals.GoalOf(brain);

    public bool PlanGoal(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan) => MindGoals.Plan(brain, bot, plan);

    public bool HoldsOffShopping(BotBrain brain) => MindGoals.HoldsOffShopping(brain);

    public Point3D? ChooseDungeon(BotBrain brain, PlayerMobile bot) => MindGoals.ChooseDungeon(brain, bot);

    public void OnDungeonRound(BotBrain brain, PlayerMobile bot, bool watched) => MindGoals.OnRound(brain, bot, watched);

    public bool AnswersGoals => MindConfig.Goals && MindConfig.Questions;

    public void OnBrainStopped(BotBrain brain) => MindGoals.OnBrainStopped(brain);

    public string CannedLine(BotBrain brain, BotLineKind kind) =>
        MindConfig.Personality ? MindTone.Line(BotTraits.Of(brain.Profile), kind) : null;

    public string PromptStable(BotBrain brain)
    {
        var manner = MindConfig.Personality ? MindTone.PromptLine(BotTraits.Of(brain.Profile)) : null;
        var goal = MindGoals.PromptLine(brain);
        return manner == null || goal == null ? manner ?? goal : $"{manner} {goal}";
    }

    public void WatchLines(BotBrain brain, List<string> lines)
    {
        if (MindConfig.Personality)
        {
            lines.Add(MindCommands.TraitsLine(brain.Profile));
        }

        if (MindConfig.Goals)
        {
            lines.Add(MindGoals.WatchLine(brain));
        }
    }

    public void AddStatsLines(List<string> lines)
    {
        if (MindConfig.Goals)
        {
            MindGoals.AddStatsLines(lines);
        }

        if (MindConfig.Questions)
        {
            lines.Add(MindQuestions.StatsLine());
            lines.Add(BotKnowledge.SearchStatsLine());
        }

        if (MindConfig.Notice || MindConfig.AskPlayers)
        {
            lines.Add(MindNotice.StatsLine());
            lines.Add(MindNotice.CostLine());
        }

        if (!MindConfig.Personality)
        {
            lines.Add("Mind: personality off");
            return;
        }

        int grumpy = 0, friendly = 0, cautious = 0, bold = 0, generous = 0, greedy = 0, total = 0;

        foreach (var p in BotManager.AllBotProfiles)
        {
            var t = BotTraits.Of(p);
            total++;
            grumpy += t.Warmth <= MindTone.Low ? 1 : 0;
            friendly += t.Warmth >= MindTone.High ? 1 : 0;
            cautious += t.Nerve <= MindTone.Low ? 1 : 0;
            bold += t.Nerve >= MindTone.High ? 1 : 0;
            generous += t.Greed <= MindTone.Low ? 1 : 0;
            greedy += t.Greed >= MindTone.High ? 1 : 0;
        }

        lines.Add(
            $"Mind: {total} bots: {friendly} friendly/{grumpy} grumpy, {bold} bold/{cautious} cautious, {greedy} greedy/{generous} generous (spread {MindConfig.TraitSpread}%)"
        );
    }
}
