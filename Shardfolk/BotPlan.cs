// =====================================================================================
//  Shardfolk / BotPlan.cs
//
//  A bot's day is a queue of STEPS. When the queue is empty, BotJobs.PlanNext() fills it
//  with the next few steps for that bot's job; the brain then runs them one at a time.
//
//  There are four kinds of step:
//    Walk  go to a place (real walking, or invisible "fast travel" for long trips)
//    Work  stand still for a while, playing a sound/animation every few seconds, then
//          run a "finished" action (e.g. add the ore that was mined)
//    Do    run an action immediately (sell items, buy items, deposit gold, ...)
//    Wait  stand around for a while (socialising)
//
//  The Description is shown to the LLM, so a bot can say "just hauling ore back to town".
//
//  TO ADD A NEW KIND OF WORK you do NOT touch this file: write a planner method in
//  BotJobs.cs that enqueues steps, and add a case for the job name in PlanNext().
// =====================================================================================

using System;
using Server.Mobiles;

namespace Server.Shardfolk;

public enum StepKind
{
    Walk,
    Work,
    Do,
    Wait,
}

public sealed class BotStep
{
    public StepKind Kind;

    /// <summary>Plain-English activity, e.g. "mining ore". Fed to the LLM prompt.</summary>
    public string Description = "";

    // Walk
    public Map Map;
    public Point3D Target;
    public int Range = 1;

    /// <summary>The NPC this walk goes to, if any. A give-up blocks the NPC itself, since it wanders.</summary>
    public Mobile TargetMobile;

    /// <summary>
    /// With spotSpread on, what the walk's spot is for (BotSpots): when the walk starts the bot
    /// picks its own tile around <see cref="Anchor"/>, and walks to that with range 0. None = an
    /// ordinary walk to <see cref="Target"/>.
    /// </summary>
    public SpotKind SpotKind;

    /// <summary>The waypoint or NPC the action at the end of the walk uses (an NPC's is read again when the walk starts).</summary>
    public Point3D Anchor;

    /// <summary>Set when the walk starts: a spot was picked, and <see cref="Target"/> is that spot.</summary>
    public bool HasSpot;

    /// <summary>What the bot faces on arrival at its spot: the anchor, or the rock, tree or forge it works.</summary>
    public Point3D Face;

    // Set when the walk starts and when the arrival check has moved the bot once.
    internal bool SpotPicked;
    internal bool Nudged;

    // The step's own range, for the walk made without a spot when the ring turns out full.
    internal int RangeBefore;

    // Set once the walk start has checked whether the bot must first leave a dungeon (BotBrain.ExitFirst).
    internal bool ExitChecked;

    // The run for safety of a flee (BotBrain.PlanFlee): dropped as soon as the flee ends.
    internal bool Flee;

    // This walk is really walked, watched or not: never a fast travel, never out of a player's sight
    // on purpose (a request: BotBrainRequests).
    internal bool OnFoot;

    /// <summary>This walk goes to the gate of a dungeon. One that fails blocks the dungeon (BotBrain.IsDungeonBlocked).</summary>
    public bool ToGate;

    // Runs if the plan is dropped (BotBrain.AbortPlan) before this step is done: the first
    // such step of the dropped plan, current or queued, runs it.
    internal Action<PlayerMobile> OnDropped;

    /// <summary>If above 0, the walk happens only when the bot already stands within this many tiles of <see cref="Target"/> on <see cref="Map"/>; otherwise the step is skipped.</summary>
    public int OnlyWithin;

    // Work / Wait
    public int DurationMs;
    public int TickMs = 2500;                // How often OnTick runs during Work
    public Action<PlayerMobile> OnTick;      // Animation + sound
    public Action<PlayerMobile> Action;      // Runs when a Work step finishes, or immediately for Do

    /// <summary>What a Work step needs in reach when it starts, as a player would (BotForges).</summary>
    public BotStation Needs;

    /// <summary>The waypoint the step works at: blocked for this bot if <see cref="Needs"/> is not met there.</summary>
    public Point3D Site;

    /// <summary>
    /// The tool a Work step is done with (an outfit type name, e.g. "Pickaxe"). A worker swaps
    /// to it when the step starts and back to its job's own tool for other steps (BotOutfits).
    /// </summary>
    public string Tool;

    /// <summary>The real tool a Work step is done with, if it needs one the bot owns (a crafter's sewing kit, a
    /// lumberjack's axe): put in the bot's hands when the step starts, in place of the outfit <see cref="Tool"/>.</summary>
    public Func<PlayerMobile, Item> RealTool;

    /// <summary>A Wait spent chatting with whoever is around (the [Bots panel shows "Chatting").</summary>
    public bool Social;

    public static BotStep WalkTo(string description, Map map, Point3D target, int range = 1) =>
        new() { Kind = StepKind.Walk, Description = description, Map = map, Target = target, Range = range };

    /// <summary>Walk to where <paramref name="target"/> stands now.</summary>
    public static BotStep WalkTo(string description, Map map, Mobile target, int range = 1) =>
        new()
        {
            Kind = StepKind.Walk, Description = description, Map = map, Target = target.Location, Range = range,
            TargetMobile = target
        };

    /// <summary>Walk to the gate of <paramref name="site"/>, which has one.</summary>
    internal static BotStep WalkToGate(string description, BotDungeons.Rating site)
    {
        var step = WalkTo(description, site.Map, site.Gate, 1);
        step.ToGate = true;
        return step;
    }

    /// <summary>
    /// This walk ends on a spot of its own around its target (BotSpots), when spotSpread is on;
    /// the walk's target becomes the anchor, and its range the fallback when the ring is full.
    /// </summary>
    public BotStep Spread(SpotKind kind)
    {
        SpotKind = kind;
        Anchor = Target;
        return this;
    }

    public static BotStep Work(string description, int durationMs, Action<PlayerMobile> onTick, Action<PlayerMobile> onFinish) =>
        new() { Kind = StepKind.Work, Description = description, DurationMs = durationMs, OnTick = onTick, Action = onFinish };

    public static BotStep Do(string description, Action<PlayerMobile> action) =>
        new() { Kind = StepKind.Do, Description = description, Action = action };

    public static BotStep Wait(string description, int durationMs) =>
        new() { Kind = StepKind.Wait, Description = description, DurationMs = durationMs };
}
