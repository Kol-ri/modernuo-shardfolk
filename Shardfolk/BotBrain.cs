// =====================================================================================
//  Shardfolk / BotBrain.cs
//
//  One BotBrain per bot. It owns:
//    - a queue of STEPS (see BotPlan.cs) that make up what the bot is doing
//    - a repeating timer that "thinks" every BotConfig.ThinkIntervalMs
//    - death handling (ghost for a while, then revived at a healer, then back for its corpse)
//    - the chat logic (hear speech -> ask the LLM -> say the reply)
//
//  The brain does NOT decide what to do - BotJobs.PlanNext() does that, whenever the step
//  queue runs dry. The brain just executes steps and handles walking.
//
//  Brains are NOT saved. They are rebuilt from bots.json each time the server starts;
//  only the PlayerMobile body is saved by ModernUO. A restart simply makes each bot plan
//  afresh.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using Server.Items;
using Server.Logging;
using Server.Mobiles;
using Server.PathAlgorithms;
using Server.Regions;

namespace Server.Shardfolk;

public sealed partial class BotBrain
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotBrain));

    // Canned lines, used when the LLM is off, backing off or its reply was dropped. Picked by
    // what the heard line is about (BotChat.Classify). {0} = what the bot is doing, {1} = its job.
    private static readonly string[] GeneralReplies =
    {
        "hail", "well met", "aye", "heh", "gm anyone about?", "need to restock soon", "lovely day"
    };

    private static readonly string[] GreetingReplies = { "hail", "well met", "hey there", "o/", "greetings", "hi" };

    private static readonly string[] ThanksReplies = { "np", "no problem", "anytime", "glad to help", "yw" };

    private static readonly string[] FarewellReplies = { "safe travels", "cya", "farewell", "take care", "later" };

    private static readonly string[] TradeReplies =
    {
        "not selling much today", "check the vendors by the bank", "got nothing to spare, sorry",
        "busy {0}, sorry", "just a {1}, try the shops"
    };

    private static readonly string[] QuestionReplies =
    {
        "not sure, sorry", "no idea tbh", "hmm, couldnt tell you", "ask at the bank maybe", "busy {0}, ask someone else?"
    };

    // Said instead of agreeing to what the bot will not do: an LLM reply dropped as an empty promise,
    // or a request (follow me, wait here, sell me ...) answered with canned lines. Never an agreement.
    private static readonly string[] DeclineReplies =
    {
        "cant right now, sorry", "not today", "busy {0}, sorry", "maybe another time", "got my own work to do",
        "afraid not, sorry"
    };

    /// <summary>The core's decline lines (tests check none of them agrees).</summary>
    internal static IReadOnlyList<string> CoreDeclineLines => DeclineReplies;

    public BotProfile Profile { get; }

    private readonly Serial _serial;
    private TimerExecutionToken _timer;

    // ---- Plan execution -----------------------------------------------------------
    private readonly Queue<BotStep> _plan = new();
    private BotStep _current;
    private long _stepStart;
    private long _nextWorkTick;

    // Combat (BotFight): the fight in progress, if any, and the hits at the last think.
    private BotFight _fight;
    private int _lastHits = -1;

    // Set while fleeing: the walk runs, as a player running for safety would.
    private bool _running;
    private long _travelDoneAt;            // Non-zero while "fast travelling" a long trip
    private Point3D _travelTo;             // Where the fast travel ends: the goal, or an approach spot
    private bool _travelApproach;          // _travelTo is out of sight of a watched goal; walk in from there
    private long _nextTravelSightCheck;    // While "on the road": when to next check whether a player sees the bot
    private bool _walkedSinceSeen;         // Fast travel was cancelled or never started: really walking for now

    // How often a bot standing in for a fast trip checks for players in sight (ms).
    private const int TravelSightCheckMs = 2000;

    // ---- Walking ------------------------------------------------------------------
    // A walk goes to its goal in legs of up to BotConfig.WalkLegTiles: ModernUO's pathfinder
    // only searches a 38-tile box, and without a path PathFollower walks in a straight line.
    private PathFollower _path;            // ModernUO's own NPC pathfinder, built for the current leg
    private Point3D _legTarget;            // Where _path leads: the goal, a leg point or a sidestep spot
    private bool _hasWalk;                 // A walk is under way (the fields below describe it)
    private Point3D _walkGoal;
    private Point3D _walkFrom;
    private Point3D _walkInFrom;           // Where real walking began: _walkFrom, or the approach spot
    private int _walkFarthest;             // The farthest the bot has been from _walkInFrom on this walk
    private long _walkStartedAt;
    private int _walkLegs;
    private bool _sidestepping;            // The current leg is the sidestep after a first give-up
    private BaseDoor _doorLeg;             // The current leg leads to this door: beside it to open it, or into its doorway
    private bool _legThroughDoor;         // That leg leads into the doorway or out of it: every tile counts
    private int _doorLegs;                // Door legs taken on this walk (MaxDoorLegs)
    private int _doorReplans;             // Legs chosen anew at a door on this walk (MaxDoorReplans)
    private int _goalGiveUps;              // Give-ups on this walk's goal: 1 = sidestepped, 2 = blocked
    private int _bestDist;                 // Closest the bot has been to the current leg...
    private int _ticksSinceBest;           // ...and walking thinks since; no progress for too long = give up
    private int _walkTicks;                // Thinks spent really walking this step; for the walk timeout
    private long _walkTimeoutMs;           // The walk timeout: walkTimeoutSeconds, or longer for a route
    private bool _noFastTravel;            // Walking in to a watched goal: really walk the rest of this step
    private bool _escapingSight;           // Watched and getting nowhere: legs lead away from the watchers instead
    private int _escapeLegs;               // Legs walked in the current escape
    private int _escapes;                  // Escapes started on this walk (MaxEscapesPerWalk)
    private PlayerMobile _escapeFrom;      // The nearest watcher when the current escape began
    private PlayerMobile _escapeGivenUp;   // An escape from this watcher was given up: none again while it sees the bot
    private int _legsSinceCheck;           // Legs since the last headway check...
    private int _headwayDist;              // ...and the bot's best distance to the goal at those checks
    private int[] _headwayRoute;           // ...and the route and its next node at the last check
    private int _headwayRouteNext;
    private bool _waitingForGoal;          // Unwatched bot waiting for players to leave its goal
    private long _goalWatchedSince;
    private long _nextFastTravelTry;
    private int _giveUps;                  // Consecutive failed walks (CountFailedWalk); detects a truly wedged bot
    private long _nextEmbedCheck;          // When to next check the bot isn't buried in terrain
    private long _nextTitleCheck;          // When to next check that its title fits its skill (BotTitles)
    private int _embeddedChecks;           // Consecutive checks that found it buried or sealed in
    private Point3D _lastEmbedCheckAt;     // Where the bot stood at the last of those checks
    private string _pendingRescue;         // Rescue reason, waiting until no player can see the move

    // Road graph route of the current walk (BotRoads). It only chooses where legs point.
    private int[] _route;                  // Graph nodes from the start node to the end node
    private RoadGraph _routeGraph;
    private int _routeNext;                // Index in _route of the node legs head for
    private bool _routeTried;              // This walk has searched (or needs no more searches)
    private int _routeGiveUps;             // Route legs given up on this walk: 1 = replanned, 2 = dropped
    private bool _legOnRoute;              // The current leg heads for a route node
    private string _routeWhy = "route";    // walkLog word for the next search: route or replan
    private bool _routeFailed;             // The last search found no route, from _routeFailedAt
    private Point3D _routeFailedAt;
    private int _routeRetries;             // Searches after a failed one: the bot had moved RouteRetryTiles since
    private bool _direct;                  // The pathfinder reaches the goal: its legs head straight for it, no route
    private bool _directTried;             // This walk has looked for a direct path

    // Goals this bot recently could not reach; its planners skip them until they expire.
    private readonly List<BlockedGoal> _blocked = new();

    // Mobile is the NPC the walk went to (Serial.Zero if none): it is blocked wherever it wanders.
    private readonly record struct BlockedGoal(Map Map, Point3D Point, Serial Mobile, long Until);

    // Waypoint goals are scattered by up to 2 tiles each time they are picked, so a blocked
    // goal also covers points this close to it.
    private const int BlockedGoalTiles = 3;

    // Directions tried for an approach spot, relative to the line from a watched goal to the bot (degrees).
    private static readonly int[] ApproachAngles = { 0, 20, -20, 40, -40, 60, -60 };

    // How far beyond ApproachTiles an approach spot search goes, in ApproachStepTiles steps.
    // Spots farther from the goal than the pathfinder's 38-tile area can't pass its check.
    private const int ApproachSearchTiles = 12;
    private const int ApproachStepTiles = 6;

    // Pathfinder runs allowed per approach-spot search (each is an A* over up to 38x38 tiles).
    private const int MaxApproachPathChecks = 8;

    // Door sides kept per approach-spot search: four doors (a double door and a street door).
    private const int MaxApproachDoorSides = 16;

    // Pathfinder runs to door sides allowed per approach-spot search, on top of MaxApproachPathChecks:
    // a shop has a few doors near it, and a spot is tried against each.
    private const int MaxApproachDoorPathChecks = 16;

    // An approach spot is this far from the goal: just outside the range at which a player counts as watching.
    private static int ApproachTiles => BotConfig.PlayerSightRange + 3;

    // Leg directions tried, in order, relative to the straight line to the goal (degrees).
    private static readonly int[] LegAngles = { 0, 30, -30, 60, -60, 90, -90, 120, -120, 150, -150, 180 };

    // Leg lengths tried when no WalkLegTiles leg in any direction can be reached.
    private static readonly int[] ShortLegTiles = { 10, 6 };

    // Escape-leg directions, relative to the line from the nearest watcher to the bot (degrees).
    private static readonly int[] EscapeAngles = { 0, 30, -30, 60, -60, 90, -90, 120, -120 };

    // A watched bot whose distance to a far goal has not improved over this many legs leaves sight instead.
    private const int HeadwayCheckLegs = 3;

    // An escape from sight still watched after MaxEscapeLegs legs, or after FollowedEscapeLegs with
    // the watcher it began from still the nearest (it followed), ends and the bot walks on to its
    // goal: a player following a bot never lets it out of sight, so an endless escape walks in circles.
    private const int MaxEscapeLegs = 3;
    private const int FollowedEscapeLegs = 2;
    private const int MaxEscapesPerWalk = 2;

    // Added to an escape spot's score (its distance to the goal) when a player still sees it, and
    // when it is near an earlier leg start: out of sight comes first, then not back the way it came.
    private const int EscapeInSightPenalty = 1_000_000;
    private const int EscapeBacktrackPenalty = 100_000;

    // Where this walk's legs started, so a leg that turned away is not undone by the next.
    private readonly List<Point3D> _legStarts = new();
    private const int MaxLegStarts = 16;
    private const int BacktrackTiles = 5;

    // Goals with nowhere to stand (a waypoint inside rock): warned about once each.
    private static readonly HashSet<Point3D> _badGoalsWarned = new();

    // Tick-count comparisons must use subtraction (see ModernUO tick-count rules): "now - deadline >= 0".
    private long _pauseUntil;
    private long _nextReplyAt;

    // Conversation hold: the player it stopped for, until when (after their last line), and
    // whether its own answer is still being thought up or typed (capped, in case a reply is lost).
    private Serial _holdFor = Serial.MinusOne;
    private long _holdStartedAt;
    private long _holdUntil;
    private bool _replyPending;
    private long _replyPendingCap;
    private const long ReplyPendingCapMs = 90_000;

    private long _nextShopAt;
    private long _deadSince;
    private long _resumeAt;

    // The memory note of the last death (BotDanger), kept until the bot is revived.
    private string _deathNote;

    /// <summary>The memory note it will keep once revived, while it is a ghost; else null.</summary>
    internal string PendingDeathNote => _deathNote;

    /// <summary>When the bot died (wall clock, as Item.Created), until it is seen alive again.</summary>
    private DateTime _diedAt;

    // Death robe (BotDeathRobe): when the outfit goes back on, and whether this brain has
    // looked for a store left from before a restart.
    private bool _dressBack;
    private long _dressBackAt;
    private bool _robeChecked;

    private bool _playersNear = true;
    private int _skipTicks;

    // The arrival check is moving the bot off a shared tile (StepNudge): steps it may still take.
    private bool _nudging;
    private int _nudgeLeft;

    /// <summary>Whether a player was within playerNearbyRange at the last check ([BotStats "watched").</summary>
    internal bool PlayersNear => _playersNear;

    // ---- Idle life ----------------------------------------------------------------
    // While a seen bot waits, it does one small thing (turn, glance, shuffle, bow, emote) every
    // IdleMinMs-IdleMaxMs. Its shuffles stay within idleWanderTiles of where the wait began.
    private bool _idleAnchored;            // _idleAnchor and _nextIdleAt are set for the current wait
    private Point3D _idleAnchor;
    private long _nextIdleAt;
    private long _nextIdleSightCheck;
    private bool _idleSeen;                // Cached PlayerSees, refreshed every IdleSightCheckMs
    private long _nextGreetCheck;

    // Players this bot greeted (or chose not to) recently; made on the first greeting.
    private (Serial Player, long Until)[] _greeted;

    // Answering or greeting during a Work step turns the bot; this puts it back once it has spoken.
    private BotStep _faceBackStep;
    private Direction _faceBackDir;

    private const int IdleMinMs = 6000;
    private const int IdleMaxMs = 20000;
    private const int IdleSightCheckMs = 2000;
    private const int GreetCheckMs = 2000;
    private const int MaxGreeted = 8;
    private const int GlanceTiles = 6;
    private const int IdleMaxStepZ = 5;

    private static readonly string[] IdleEmotes = { "*yawns*", "*stretches*", "*looks around*", "*hums*" };

    // ---- State shared with BotJobs ------------------------------------------------

    /// <summary>What the bot is doing right now, in plain English. Used in the LLM prompt.</summary>
    public string Activity { get; private set; } = "standing around";

    /// <summary>A crafter's state between plans (BotCrafting): unsold goods, material shortage. Null until used.</summary>
    public BotCrafterState Crafter;

    /// <summary>Tick count until which a mage should stop trying to buy reagents (no shop, or empty).</summary>
    public long ReagentShortageUntil = Core.TickCount;

    /// <summary>Tick count until which an adventurer should stop trying to buy bandages (no shop, or empty).</summary>
    public long BandageShortageUntil = Core.TickCount;

    /// <summary>Tick count until which the bot does not try to buy an outfit upgrade again (too poor, no shop).</summary>
    public long OutfitRetryAt = Core.TickCount;

    /// <summary>Why the last outfit upgrade try failed, for [BotOutfit name show; null after a trip is planned.</summary>
    internal string OutfitWaitReason;

    /// <summary>True if the last try found no shop in reach that sells any piece it wants: gold does not help then.</summary>
    internal bool OutfitNoShop;

    /// <summary>Tick count until which a full-pack bank trip is not tried again (the bank box was full).</summary>
    public long BankFullUntil = Core.TickCount;

    /// <summary>Set once a planner has logged a configuration warning, so logs don't flood.</summary>
    public bool WarnedOnce;

    /// <summary>Set while an add-on (e.g. a party companion) drives the bot instead of the job.
    /// The add-on runs its own timer, death included; the job think loop stands aside.</summary>
    public bool IsControlled { get; private set; }

    public Point3D Home => new(Profile.HomeX, Profile.HomeY, Profile.HomeZ);

    /// <summary>
    /// Changes whenever the plan does: a new one is made, or the present one is dropped (death, a fight it flees, a
    /// request, a party). Whatever is meant to last for one plan only keeps this number and is over once it differs.
    /// </summary>
    public int PlanId { get; private set; }

    // The bot's own running clock: the manager's, standing still while the bot is logged out or under control.
    private long _ranMs;
    private long _ranFrom;
    private bool _clockRuns;

    /// <summary>
    /// How long this bot has gone about its own business since its brain started, in ms. Not counted: while all bots
    /// are paused, while the daily rhythm has it logged out, and while an add-on controls it.
    /// </summary>
    public long RunningMs => _clockRuns ? _ranMs + BotManager.RunningMs - _ranFrom : _ranMs;

    private void UpdateClock()
    {
        var runs = Profile.Online && !IsControlled;

        if (runs == _clockRuns)
        {
            return;
        }

        if (runs)
        {
            _ranFrom = BotManager.RunningMs;
        }
        else
        {
            _ranMs = RunningMs;
        }

        _clockRuns = runs;
    }

    /// <summary>What its living costs stand at; null until they are first asked (<see cref="BotLivingCosts"/>).</summary>
    internal BotCostState Costs;

    public bool ShopDue => Core.TickCount - _nextShopAt >= 0;

    public void DelayShopping(TimeSpan time) => _nextShopAt = Core.TickCount + (long)time.TotalMilliseconds;

    public void PauseFor(TimeSpan time) => _pauseUntil = Core.TickCount + (long)time.TotalMilliseconds;

    /// <summary>Holds walking and planning for <paramref name="ms"/> (see BotConfig.ResumeSpreadSeconds).</summary>
    internal void ResumeAfter(int ms) => _resumeAt = Core.TickCount + ms;

    /// <summary>Set by [BotWatch while this bot is watched; null otherwise, so nothing is recorded.</summary>
    internal BotWatchLog Watch;

    /// <summary>True while the current step is time spent chatting (<see cref="BotStep.Social"/>).</summary>
    public bool IsChatting => _current is { Social: true };

    /// <summary>What the bot is doing, for the [BotStats activity samples.</summary>
    public BotActivity CurrentActivity
    {
        get
        {
            if (IsControlled)
            {
                return BotActivity.AddonControl;
            }

            if (!Profile.Online)
            {
                return BotActivity.Offline;
            }

            if (_deadSince != 0)
            {
                return BotActivity.Dead;
            }

            var now = Core.TickCount;

            if ((BotConfig.PauseWhenEmpty && BotManager.PlayersOnline == 0) || now - _pauseUntil < 0 || now - _resumeAt < 0)
            {
                return BotActivity.Paused;
            }

            if (_travelDoneAt != 0)
            {
                return BotActivity.FastTravel;
            }

            return _current?.Kind switch
            {
                StepKind.Walk                => BotActivity.Walking,
                StepKind.Work or StepKind.Do => BotActivity.Working,
                _                            => BotActivity.Waiting
            };
        }
    }

    public BotBrain(BotProfile profile)
    {
        Profile = profile;
        _serial = (Serial)profile.Serial;
        _nextGreetCheck = Core.TickCount;
        _nextStepAway = Core.TickCount;
        _resumeAt = Core.TickCount;
        _nextTitleCheck = Core.TickCount + profile.Serial % BotTitles.CheckMs; // Spread over the interval.
        UpdateClock();
    }

    /// <summary>The body. Null if it was deleted (e.g. by a GM).</summary>
    public PlayerMobile Body => World.FindMobile(_serial) as PlayerMobile;

    // ---- Lifecycle ----------------------------------------------------------------

    public void Start(int staggerMs)
    {
        CheckHome();

        // Stagger the first tick so 50 bots don't all think on the same server tick.
        Timer.StartTimer(
            TimeSpan.FromMilliseconds(staggerMs),
            TimeSpan.FromMilliseconds(BotConfig.ThinkIntervalMs),
            Think,
            out _timer
        );
    }

    public void Stop()
    {
        _timer.Cancel(); // Always cancel timers when an owner goes away.
        EndRequest(BotRequestEnd.Interrupted);

        foreach (var addon in BotAddons.All)
        {
            addon.OnBrainStopped(this);
        }

        _kills = null;
        _huntSkip = null;
        EndFight(Body);
        _addonFight = false;
        BotStats.OnBrainStopped(this);
        BotDeeds.Forget(Profile.Serial);
        BotSpots.Release(Profile.Serial);
        BotWaypoints.ReleaseBuildSite(Profile.Serial);
        IsControlled = false;
    }

    /// <summary>An add-on takes over the bot. <paramref name="activity"/> feeds the LLM prompt.</summary>
    public void TakeControl(string activity)
    {
        EndRequest(BotRequestEnd.Interrupted);
        EndFight(Body);
        EndAddonFight();
        AbortPlan();
        IsControlled = true;
        UpdateClock();
        Activity = activity;
    }

    /// <summary>Steps still to do: the current one and the queued ones ([BotOutfit show).</summary>
    internal int StepsLeft => _plan.Count + (_current != null ? 1 : 0);

    /// <summary>
    /// Staff ([BotOutfit name shopnow): drop the current plan and plan the next outfit upgrade
    /// trip now, by the normal rules. False (and the plan kept) if there is none to make.
    /// </summary>
    internal bool StartUpgradeTrip()
    {
        if (Body is not { Deleted: false, Alive: true } bot || IsControlled)
        {
            return false;
        }

        var trip = new Queue<BotStep>();

        if (!BotOutfits.PlanUpgrade(this, bot, trip, true))
        {
            return false;
        }

        AbortPlan();

        while (trip.Count > 0)
        {
            _plan.Enqueue(trip.Dequeue());
        }

        _pauseUntil = Core.TickCount;
        Activity = _plan.Peek().Description;
        Watch?.Add($"staff: shop now: {DescribePlan()}");
        return true;
    }

    /// <summary>
    /// An add-on's errand: walks to <paramref name="place"/> (within <paramref name="range"/>) by
    /// the bot's normal walking, then runs <paramref name="atArrival"/>; the job planner goes on
    /// afterwards. Only for an online, living bot with nothing planned, not fighting, not under
    /// control and not about to log out; false (nothing planned) otherwise. Game loop.
    /// </summary>
    public bool StartErrand(string description, Map map, Point3D place, int range, Action<PlayerMobile> atArrival)
    {
        if (atArrival == null || map == null || map == Map.Internal || IsControlled || _fight != null || LogoutPending || _request != null ||
            _current != null || _plan.Count > 0 || Body is not { Deleted: false, Alive: true } bot || bot.Map != map)
        {
            return false;
        }

        PlanId++;
        _plan.Enqueue(BotStep.WalkTo(description, map, place, range));
        _plan.Enqueue(BotStep.Do(description, atArrival));
        Activity = description;
        Watch?.Add($"errand: {description}");
        return true;
    }

    /// <summary>Back to the job: the planner starts fresh on the next think.</summary>
    public void ReleaseControl()
    {
        if (!IsControlled)
        {
            return;
        }

        IsControlled = false;
        UpdateClock();
        AbortPlan();
        _giveUps = 0;
        _pendingRescue = null; // The terrain check finds it again if it is still needed.
        Activity = "standing around";
    }

    // ---- Daily rhythm: logging out and in (BotRhythm) ------------------------------------

    /// <summary>Asked to log out by the daily rhythm; it does at the end of its current step.</summary>
    public bool LogoutPending { get; private set; }

    // The walk to a place to log out (house, inn, bank, hangout) is planned.
    private bool _logoutWalk;
    private string _logoutWhat;

    // Range a watched bot looks for its house, a bank or a hangout to log out at.
    private const int LogoutPlaceRange = 150;

    internal void RequestLogout()
    {
        if (Profile.Online && !LogoutPending)
        {
            LogoutPending = true;
            Watch?.Add("rhythm: asked to log out at the end of this step");
        }
    }

    /// <summary>Stays online after all. A walk to a logout place already under way finishes as a normal walk.</summary>
    internal void CancelLogout()
    {
        if (LogoutPending)
        {
            LogoutPending = false;
            Watch?.Add("rhythm: stays online");
        }
    }

    /// <summary>
    /// At a step boundary with a logout pending: never in a fight (or fleeing, hunting, looting),
    /// never under add-on control, never inside a dungeon in a player's sight. Unwatched, it
    /// leaves on the spot; watched, it walks to its house, an inn, a bank or a hangout first.
    /// True if it left now.
    /// </summary>
    private bool TryStartLogout(PlayerMobile bot)
    {
        // Its belongings first: a corpse left behind decays while it is offline.
        if (InFight || MustStay || IsControlled || CorpseTripPending || bot.Map == null || bot.Map == Map.Internal)
        {
            return false;
        }

        var watched = PlayerSees(bot.Map, bot.Location);

        if (!watched)
        {
            GoOffline(bot);
            return true;
        }

        if (BotDungeons.SiteInside(bot.Map, bot.Location) != null || !TryLogoutPlace(bot, out var place, out var range, out var what))
        {
            return false; // Plays on; tried again at the next step boundary.
        }

        AbortPlan();
        _plan.Enqueue(BotStep.WalkTo($"heading to {what} to log out", bot.Map, place, range));
        _plan.Enqueue(BotStep.Do("logging out", GoOffline));
        _logoutWalk = true;
        _logoutWhat = what;
        Watch?.Add($"rhythm: watched, walking to {what} at {place} to log out");
        logger.Information("Shardfolk: {Name} is seen by a player; walking to {What} at {Place} on {Map} to log out", Profile.Name, what, place, bot.Map);
        return false;
    }

    /// <summary>Where a watched bot goes to log out: its own house, else an inn, else the nearest banker, else the nearest Hangout.</summary>
    private bool TryLogoutPlace(PlayerMobile bot, out Point3D place, out int range, out string what)
    {
        var map = bot.Map;
        range = 1;

        if (Multis.BaseHouse.GetHouses(bot) is { Count: > 0 } houses &&
            houses[0].Sign is { Deleted: false } sign && sign.Map == map && BotEconomy.Distance(bot.Location, sign.Location) <= LogoutPlaceRange)
        {
            place = sign.Location;
            range = 2;
            what = "its house";
            return true;
        }

        if (BotRhythm.TryNearestInn(map, bot.Location, out var inn) && BotPopulator.TryFindSpot(map, inn.X, inn.Y, inn.Z, 3, out place, bot))
        {
            what = "the inn";
            return true;
        }

        if (BotEconomy.FindBanker(map, bot.Location, LogoutPlaceRange) is { } banker)
        {
            place = banker.Location;
            range = 2;
            what = "the bank";
            return true;
        }

        Waypoint best = null;
        var bestDist = int.MaxValue;

        foreach (var w in BotWaypoints.All)
        {
            if (w.Kind == "Hangout" && w.AppliesTo(map))
            {
                var d = BotEconomy.Distance(bot.Location, w.Location);

                if (d <= LogoutPlaceRange && d < bestDist)
                {
                    best = w;
                    bestDist = d;
                }
            }
        }

        place = best?.Location ?? default;
        range = 3;
        what = string.IsNullOrEmpty(best?.Label) ? "a hangout" : best.Label;
        return best != null;
    }

    /// <summary>Leaves the world like a logged-out player: the body waits on the internal map and this brain stops thinking.</summary>
    internal void GoOffline(PlayerMobile bot)
    {
        var map = bot.Map;

        if (map == null || map == Map.Internal)
        {
            return;
        }

        if (MustStay)
        {
            AbortPlan(); // Asked again at a later step boundary.
            return;
        }

        var at = bot.Location;
        var walkedTo = _logoutWalk ? _logoutWhat : null;
        AbortPlan();
        bot.Combatant = null;
        bot.Warmode = false;
        bot.LogoutLocation = at;
        bot.LogoutMap = map;
        bot.Internalize();

        Profile.Online = false;
        UpdateClock();
        Profile.LogoutX = at.X;
        Profile.LogoutY = at.Y;
        Profile.LogoutZ = at.Z;
        Profile.LogoutMap = map.Name;
        LogoutPending = false;
        Activity = "offline";
        _timer.Cancel();
        BotWaypoints.ReleaseBuildSite(Profile.Serial);

        BotStats.Add(BotStat.RhythmLogout);
        BotManager.SaveProfiles();
        Watch?.Add($"rhythm: logged out at {at} on {map}");

        // Only after a walk: an unseen bot leaves on the spot, and those are too many to log.
        if (walkedTo != null)
        {
            logger.Information("Shardfolk: {Name} reached {What} and logged out at {Location} on {Map}", Profile.Name, walkedTo, at, map);
        }
    }

    /// <summary>
    /// Comes back where it logged out, unless a player can see that spot (or stands on it):
    /// then it waits, and the rhythm tries again. A spot that no longer fits it (a house built
    /// there) gives the nearest free tile. True if it is back.
    /// </summary>
    internal bool TryLogin()
    {
        if (Profile.Online || Body is not { Deleted: false } bot)
        {
            return false;
        }

        var map = bot.LogoutMap ?? (Profile.LogoutMap != null ? BotPopulator.ParseMap(Profile.LogoutMap) : null);
        var at = bot.LogoutMap != null ? bot.LogoutLocation : new Point3D(Profile.LogoutX, Profile.LogoutY, Profile.LogoutZ);

        if (map == null || map == Map.Internal)
        {
            map = BotPopulator.ParseMap(Profile.HomeMap);
            at = Home;
        }

        if (PlayerSees(map, at))
        {
            return false;
        }

        if (!map.CanFit(at.X, at.Y, at.Z, 16, false, false) && BotPopulator.TryFindNearestSpot(map, at, 8, out var free, bot))
        {
            at = free;
        }

        bot.MoveToWorld(at, map);
        Profile.Online = true;
        UpdateClock();
        Activity = "standing around";
        Start(Utility.Random(Math.Max(1, BotConfig.ThinkIntervalMs)));

        if (BotConfig.ResumeSpreadSeconds > 0)
        {
            ResumeAfter(Utility.Random(BotConfig.ResumeSpreadSeconds * 1000));
        }

        BotStats.Add(BotStat.RhythmLogin);
        BotManager.SaveProfiles();
        Watch?.Add($"rhythm: logged in at {at} on {map}");
        return true;
    }

    /// <summary>Start-up for a bot saved offline: the body waits on the internal map, no think timer.</summary>
    internal void StartOffline(PlayerMobile bot)
    {
        if (bot.Map != null && bot.Map != Map.Internal)
        {
            bot.LogoutLocation = bot.Location;
            bot.LogoutMap = bot.Map;
            bot.Internalize();
        }

        Activity = "offline";
    }

    // ---- The think loop -----------------------------------------------------------

    private void Think()
    {
        var start = Stopwatch.GetTimestamp();
        var stepBefore = Activity;

        try
        {
            ThinkCore();
        }
        finally
        {
            BotManager.RecordThink(Stopwatch.GetTimestamp() - start, this, stepBefore);
        }
    }

    private void ThinkCore()
    {
        var bot = Body;

        if (bot == null || bot.Deleted)
        {
            Stop();
            BotManager.ForgetDeletedBot(this);
            return;
        }

        // Before the control check: a party companion's skills grow too.
        if (Core.TickCount - _nextTitleCheck >= 0)
        {
            _nextTitleCheck = Core.TickCount + BotTitles.CheckMs;
            BotTitles.Refresh(Profile, bot);
        }

        // Before the control check: a party companion revived in its robe dresses on time too.
        if (bot.Alive)
        {
            CheckDressBack(bot);
        }

        if (IsControlled)
        {
            return;
        }

        if (!bot.Alive)
        {
            HandleDeath(bot);
            return;
        }

        _deadSince = 0;

        // Alive again, by whatever means ([res, a healer, an ankh, a spell): ModernUO has no
        // event for it, so the first think after it is the hook.
        if (_diedAt != default)
        {
            var diedAt = _diedAt;
            _diedAt = default;
            BotManager.AfterResurrected(bot, Profile, diedAt);
            PlanCorpseReturn(bot);
        }

        // Before the idle/pause checks: whatever an add-on reacts to (a party invite, say)
        // comes from a player who is online and nearby.
        foreach (var addon in BotAddons.All)
        {
            if (addon.OnThink(this, bot))
            {
                return;
            }
        }

        // Nobody online: freeze. Saves CPU and keeps the economy from running unwatched.
        if (BotConfig.PauseWhenEmpty && BotManager.PlayersOnline == 0)
        {
            return;
        }

        if (TickFight(bot))
        {
            return;
        }

        // Resuming (start-up, or the first player logged in): wait this bot's turn, unless a
        // player can see it standing frozen.
        if (Core.TickCount - _resumeAt < 0)
        {
            if (!PlayerSees(bot.Map, bot.Location))
            {
                return;
            }

            _resumeAt = Core.TickCount;
        }

        // Every 30 s: is the bot standing somewhere it can't fit (inside a mountain or a
        // wall), or somewhere it fits but can't walk away from (a sealed nook) and hasn't left
        // since the last check? Two checks in a row = really stuck, so move it out.
        if (Core.TickCount - _nextEmbedCheck >= 0)
        {
            _nextEmbedCheck = Core.TickCount + 30000;

            var map = bot.Map;
            var buried = map != null && map != Map.Internal && !map.CanFit(bot.X, bot.Y, bot.Z, 16, false, false);
            var sealedIn = !buried && map != null && map != Map.Internal && bot.Location == _lastEmbedCheckAt &&
                           !BotPopulator.CanLeave(bot, map, bot.Location);

            _lastEmbedCheckAt = bot.Location;

            if (buried || sealedIn)
            {
                if (++_embeddedChecks >= 2)
                {
                    _embeddedChecks = 0;
                    Rescue(bot, buried ? "stuck inside terrain" : "sealed in, no way to walk out");
                }
            }
            else
            {
                _embeddedChecks = 0;
            }
        }

        // Save CPU: if no real player is anywhere near, think only 1 tick in N.
        if (BotConfig.IdleThinkMultiplier > 0 && ++_skipTicks >= BotConfig.IdleThinkMultiplier)
        {
            _skipTicks = 0;
            _playersNear = PlayersWithin(bot.Map, bot.Location, BotConfig.PlayerNearbyRange);
        }

        // A bot "on the road" still stands where it set off. Checked here, before the idle
        // skip, so a player who comes into sight never watches it stand frozen until the trip's
        // time is up.
        if (_travelDoneAt != 0 && Core.TickCount - _nextTravelSightCheck >= 0)
        {
            _nextTravelSightCheck = Core.TickCount + TravelSightCheckMs;

            if (PlayerSees(bot.Map, bot.Location))
            {
                CancelFastTravel(bot);
                _playersNear = true;
            }
        }

        if (!_playersNear && _skipTicks != 0 && !MustStay)
        {
            return;
        }

        // A rescue teleports, so it waits, with the bot staying where it is, until nobody can see it.
        if (_pendingRescue != null)
        {
            EndRequest(BotRequestEnd.Blocked);

            if (!PlayerSees(bot.Map, bot.Location))
            {
                Rescue(bot, _pendingRescue);
            }
            else
            {
                IdleLife(bot, true);
            }

            return;
        }

        if (TickRequest(bot) || TickHold(bot))
        {
            return;
        }

        if (Core.TickCount - _pauseUntil < 0)
        {
            return; // Taking a breather.
        }

        try
        {
            RunPlan(bot);

            if (FleesFast)
            {
                StartFleeSteps();
            }
        }
        catch (Exception ex)
        {
            // One bad step must never kill the timer or spam the console forever.
            logger.Error(ex, "Shardfolk: {Name} failed while '{Activity}'", Profile.Name, Activity);
            AbortPlan();
            PauseFor(TimeSpan.FromSeconds(15));
        }
    }

    private void RunPlan(PlayerMobile bot)
    {
        if (_current == null && LogoutPending && !_logoutWalk && TryStartLogout(bot))
        {
            return;
        }

        if (_current == null)
        {
            if (_plan.Count == 0)
            {
                // The plan that used the spot is over.
                BotSpots.Release(Profile.Serial);
                PlanId++;

                if (!TryCorpseTrip(bot))
                {
                    BotLivingCosts.PayIfDue(this, bot);
                    BotJobs.PlanNext(this, bot, _plan);
                }

                if (_plan.Count == 0)
                {
                    _plan.Enqueue(BotStep.Wait("standing around", Utility.RandomMinMax(5000, 15000)));
                }

                Watch?.Add($"plan: {DescribePlan()}");
            }

            _current = _plan.Dequeue();
            BotSpots.Refresh(Profile.Serial, bot.Map, bot.Location);
            _stepStart = Core.TickCount;
            _nextWorkTick = _stepStart;
            _travelDoneAt = 0;
            _idleAnchored = false;
            ResetWalk();
            Activity = _current.Description;
            Watch?.Add($"step: {_current.Kind} '{_current.Description}'");

            if (!BotForges.CanUseHere(bot, _current.Needs))
            {
                NoStation(bot, _current);
                return;
            }

            BotOutfits.HoldToolFor(bot, Profile, _current.Kind == StepKind.Work ? _current.Tool : null, _current.Kind == StepKind.Work ? _current.RealTool : null);
        }

        var step = _current;

        if (StepFinished(bot, step))
        {
            // A step that aborted the plan has already cleared _current.
            if (_current == step)
            {
                Watch?.Add($"done: '{step.Description}'");
                _current = null;
            }
        }
    }

    /// <summary>The queued plan as one line, for [BotWatch. Only called while watched.</summary>
    private string DescribePlan()
    {
        var parts = new List<string>(_plan.Count);

        foreach (var s in _plan)
        {
            parts.Add(s.Description);
        }

        return string.Join(" > ", parts);
    }

    /// <summary>
    /// After a Work step's result: a full pack ends the trip. The rest of the work is dropped
    /// and the job's sell or bank trip planned instead (BotJobs.PlanFullPack).
    /// </summary>
    private void CheckPackAfterWork(PlayerMobile bot)
    {
        if (!BotJobs.PackFull(bot))
        {
            return;
        }

        var moreWork = false;

        foreach (var s in _plan)
        {
            if (s.Kind == StepKind.Work)
            {
                moreWork = true;
                break;
            }
        }

        if (!moreWork)
        {
            return;
        }

        _plan.Clear();
        PlanId++;
        BotJobs.PlanFullPack(this, bot, _plan);
        Watch?.Add($"pack full: work dropped; plan: {DescribePlan()}");
    }

    /// <summary>Runs one tick of a step. Returns true when the step is complete.</summary>
    private bool StepFinished(PlayerMobile bot, BotStep step)
    {
        switch (step.Kind)
        {
            case StepKind.Walk:
                {
                    return StepWalk(bot, step);
                }
            case StepKind.Work:
                {
                    TryGreet(bot);

                    if (Core.TickCount - _nextWorkTick >= 0)
                    {
                        step.OnTick?.Invoke(bot);
                        _nextWorkTick = Core.TickCount + step.TickMs;
                    }

                    if (Core.TickCount - _stepStart >= step.DurationMs)
                    {
                        step.Action?.Invoke(bot);
                        CheckPackAfterWork(bot);
                        return true;
                    }

                    return false;
                }
            case StepKind.Do:
                {
                    step.Action?.Invoke(bot);
                    return true;
                }
            default: // Wait
                {
                    TryGreet(bot);
                    IdleLife(bot, false);
                    return Core.TickCount - _stepStart >= step.DurationMs;
                }
        }
    }

    /// <summary>
    /// Moves a stuck bot somewhere it can stand: its home if that is usable, else a town
    /// spawn point on its facet, else the nearest open ground. A home that no longer has
    /// anywhere to stand (e.g. Britannia coordinates on a replaced map) is replaced.
    /// Unless <paramref name="force"/> is set (staff commands), a bot a player can see is not
    /// moved: it stands still and the rescue runs once nobody is near.
    /// </summary>
    internal void Rescue(PlayerMobile bot, string reason, bool force = false)
    {
        var map = bot.Map;
        if (map == null || map == Map.Internal)
        {
            _pendingRescue = null;
            AbortPlan();
            return;
        }

        if (!force && (MustStay || PlayerSees(map, bot.Location)))
        {
            if (_pendingRescue == null)
            {
                BotStats.Add(BotStat.RescueDeferred);
                LogWalk(bot, $"rescue deferred ({reason})");
            }

            _pendingRescue = reason;
            AbortPlan();
            Activity = "standing around";
            return;
        }

        _pendingRescue = null;
        BotStats.Add(BotStat.RescueDone);
        LogWalk(bot, $"rescue done ({reason})");
        AbortPlan();

        var homeUsable = Profile.HomeMap.Equals(map.Name, StringComparison.OrdinalIgnoreCase) &&
                         BotPopulator.TryFindNearestSpot(map, Home, 3, out _, bot);

        Point3D spot;
        if ((homeUsable && BotPopulator.TryFindNearestSpot(map, Home, 3, out spot, bot)) ||
            BotPopulator.TryPickSpawnSpot(map, out spot, bot) ||
            BotPopulator.TryFindNearestSpot(map, bot.Location, 12, out spot, bot))
        {
            if (!homeUsable && BotPopulator.TryPickSpawnSpot(map, out var newHome, bot))
            {
                SetHome(map, newHome);
            }

            logger.Information("Shardfolk: {Name} was {Reason} at {Location}; moved to {Spot}", Profile.Name, reason, bot.Location, spot);
            bot.MoveToWorld(spot, map);
        }
        else
        {
            logger.Warning("Shardfolk: {Name} is {Reason} at {Location} and no free spot was found nearby or at a spawn point", Profile.Name, reason, bot.Location);
        }
    }

    /// <summary>
    /// A home the bot can't walk away from (a spot inside a wall, a sealed nook) is replaced
    /// by one at a spawn point. The body is not moved here: the terrain check in Think moves a
    /// bot stuck there, once nobody can see it.
    /// </summary>
    private void CheckHome()
    {
        var bot = Body;
        var map = bot?.Map;

        if (map == null || map == Map.Internal ||
            !Profile.HomeMap.Equals(map.Name, StringComparison.OrdinalIgnoreCase) ||
            BotPopulator.CanLeave(bot, map, Home) ||
            !BotPopulator.TryPickSpawnSpot(map, out var home, bot))
        {
            return;
        }

        logger.Information("Shardfolk: {Name}'s home {Home} has no way out; new home {NewHome}", Profile.Name, Home, home);
        SetHome(map, home);
    }

    /// <summary>Gives the bot a new home spot (used by Rescue and [BotResetFacet).</summary>
    internal void SetHome(Map map, Point3D home, bool save = true)
    {
        Profile.HomeMap = map.Name;
        Profile.HomeX = home.X;
        Profile.HomeY = home.Y;
        Profile.HomeZ = home.Z;

        if (save)
        {
            BotManager.SaveProfiles();
        }
    }

    /// <summary>Gives the bot a new home and moves it there, dropping whatever it was doing.</summary>
    internal void Relocate(Map map, Point3D spot)
    {
        AbortPlan();
        _giveUps = 0;
        _embeddedChecks = 0;
        _pendingRescue = null;
        SetHome(map, spot, false);
        Body?.MoveToWorld(spot, map);
    }

    private void BadGoal(Point3D target, Map map)
    {
        bool first;
        lock (_badGoalsWarned)
        {
            first = _badGoalsWarned.Add(target);
        }

        if (first)
        {
            logger.Warning(
                "Shardfolk: {Name} ({Activity}): nowhere to stand at {Target} on {Map} - a waypoint or home there is probably outdated. Check [BotListWaypoints or run [BotResetFacet {Facet}",
                Profile.Name, Activity, target, map?.Name, map?.Name
            );
        }
    }

    // Work sites already reported as missing their forge (or anvil); game thread only.
    private static readonly HashSet<(Map, Point3D)> _noStationWarned = new();

    /// <summary>
    /// A Work step that needs a forge (and anvil) started out of reach of one, as a player
    /// could not work there either. The site is blocked for this bot for walkBlockMinutes, so
    /// the planner picks another forge or, with none left, a bank trip or other work: the bot
    /// returns at most once per block, never every few seconds.
    /// </summary>
    private void NoStation(PlayerMobile bot, BotStep step)
    {
        BotStats.Add(BotStat.NoForgeInRange);
        var map = bot.Map;

        if (_noStationWarned.Add((map, step.Site)))
        {
            logger.Warning(
                "Shardfolk: {Name} ({Activity}): no {Needs} within {Range} tiles at {Location} on {Map} (waypoint {Site}). Check [BotCheckWaypoints",
                Profile.Name, step.Description, step.Needs == BotStation.ForgeAndAnvil ? "forge and anvil" : "forge",
                BotForges.UseRange, bot.Location, map?.Name, step.Site
            );
        }

        Watch?.Add($"no {(step.Needs == BotStation.ForgeAndAnvil ? "forge and anvil" : "forge")} in range at {bot.Location}: waypoint {step.Site} blocked");
        BlockGoal(map, step.Site);
        AbortPlan();
    }

    /// <summary>A crafter that took up a new trade: its next plan is in that trade, with no tool
    /// search back-off or shortage left over from the old one.</summary>
    internal void ChangedTrade()
    {
        Crafter = null;
        AbortPlan();
    }

    /// <summary>Throw away the rest of the plan so the job planner starts fresh next tick.</summary>
    private void AbortPlan()
    {
        RequestPlanDropped();
        PlanId++;

        if (_current != null)
        {
            Watch?.Add($"dropped: '{_current.Description}'{(_plan.Count > 0 ? $" and {_plan.Count} more steps" : "")}");
        }

        var onDropped = _current?.OnDropped;

        foreach (var step in _plan)
        {
            onDropped ??= step.OnDropped;
        }

        _corpseTripPlanned = false;

        if (Body is { } body)
        {
            onDropped?.Invoke(body);
        }

        _plan.Clear();
        _current = null;
        _travelDoneAt = 0;
        _idleAnchored = false;
        _logoutWalk = false;
        ResetWalk();
        BotSpots.Release(Profile.Serial);
    }

    // ---- Fights (BotFight) ----------------------------------------------------------

    /// <summary>True while the bot is fighting, fleeing or hunting.</summary>
    public bool InFight => _fight != null || _addonFight;

    // ---- A fight an add-on runs --------------------------------------------------------

    // The add-on's OnThink takes every think meanwhile, so the plan waits where it was.
    private bool _addonFight;
    private long _addonFightAt;

    /// <summary>
    /// An add-on fights with this bot itself, with its own timer and one step each 200 ms at most: any fight of
    /// the core's, a request and a trip "on the road" end, and the job waits. From then on the add-on must return
    /// true from <see cref="IBotAddon.OnThink"/> until <see cref="EndAddonFight"/>. False if the bot is dead, not
    /// in the world or under control. A death ends it too: the add-on finds the bot dead and stops. Game loop.
    /// </summary>
    public bool StartAddonFight(string activity)
    {
        if (_addonFight || IsControlled || !Profile.Online || Body is not { Deleted: false, Alive: true } bot || bot.Map == null || bot.Map == Map.Internal)
        {
            return false;
        }

        EndRequest(BotRequestEnd.Attacked);
        EndFight(bot);

        if (_travelDoneAt != 0)
        {
            CancelFastTravel(bot);
        }

        _addonFight = true;
        _addonFightAt = Core.TickCount;
        _playersNear = true;
        Activity = activity;
        return true;
    }

    /// <summary>The add-on's fight is over: weapons down, and the job goes on where it stopped.</summary>
    public void EndAddonFight()
    {
        if (!_addonFight)
        {
            return;
        }

        _addonFight = false;

        if (Body is not { Deleted: false } bot)
        {
            return;
        }

        BotCombat.Disengage(bot);

        // What it lost in that fight does not start one of the core's.
        _lastHits = bot.Hits;
        Activity = _current?.Description ?? "standing around";

        if (_current == null)
        {
            return;
        }

        var paused = Core.TickCount - _addonFightAt;
        _stepStart += paused;
        _nextWorkTick += paused;

        if (_current.Kind == StepKind.Walk)
        {
            ResetWalk();
        }
    }

    /// <summary>
    /// Ends the core's fight or flight from <paramref name="foe"/>, if that is what the bot is in, and both forget
    /// who struck whom: for an add-on that breaks off a fight between two bots.
    /// </summary>
    internal void DropFight(Mobile foe)
    {
        if (Body is not { Deleted: false } bot || foe == null)
        {
            return;
        }

        if (bot.Combatant == foe || BotFight.CurrentAttacker(bot) == foe)
        {
            EndFight(bot);
            BotCombat.Disengage(bot);
        }

        bot.RemoveAggressor(foe);
        bot.RemoveAggressed(foe);
        foe.RemoveAggressor(bot);
        foe.RemoveAggressed(bot);
    }

    // ---- Staying in the world ----------------------------------------------------------

    private bool _staying;
    private long _stayUntil;

    /// <summary>
    /// True while the bot must not vanish (<see cref="StayInWorld"/>): it walks every way for real, thinks every
    /// tick though nobody sees it, does not log out for the daily rhythm and is not moved by a rescue.
    /// </summary>
    public bool MustStay
    {
        get
        {
            if (_staying && Core.TickCount - _stayUntil >= 0)
            {
                _staying = false;
            }

            return _staying;
        }
    }

    /// <summary>For an add-on: the bot stays in the world, on foot, for this long from now (0 = no longer). Its death ends it.</summary>
    public void StayInWorld(int ms)
    {
        _staying = ms > 0;
        _stayUntil = Core.TickCount + Math.Max(0, ms);

        if (_staying && _travelDoneAt != 0 && Body is { Deleted: false } bot)
        {
            CancelFastTravel(bot);
        }
    }

    /// <summary>
    /// For an add-on: the bot takes no step while this is set; it can still turn, fight and cast. Only in memory,
    /// never on the body: ModernUO saves Mobile.CantWalk with the world.
    /// </summary>
    internal bool Rooted;

    // ---- Fleeing as fast as a player ---------------------------------------------------

    private const int FleeStepMs = 200;

    private TimerExecutionToken _fleeTimer;

    /// <summary>The bot runs from a foe that is as fast as a player (<see cref="IBotAddon.RunsFrom"/>): it steps between thinks too.</summary>
    internal bool FleesFast;

    private void StartFleeSteps()
    {
        // The think itself took one step.
        var more = BotConfig.ThinkIntervalMs / FleeStepMs - 1;

        _fleeTimer.Cancel();

        if (more > 0 && _fight?.Kind == BotFightKind.Flee)
        {
            Timer.StartTimer(TimeSpan.FromMilliseconds(FleeStepMs), TimeSpan.FromMilliseconds(FleeStepMs), more, FleeStep, out _fleeTimer);
        }
    }

    private void FleeStep()
    {
        // A leg to a door is left to the think: every tile of it counts.
        if (!FleesFast || _fight?.Kind != BotFightKind.Flee || _path == null || _doorLeg != null || _travelDoneAt != 0 ||
            _current is not { Flee: true } step || Body is not { Deleted: false, Alive: true } bot ||
            bot.Spell is Spells.Spell { IsCasting: true })
        {
            return;
        }

        var start = Stopwatch.GetTimestamp();
        _path.Follow(_legTarget == step.Target ? step.Range : 2);
        BotManager.RecordThink(Stopwatch.GetTimestamp() - start, this, Activity);
    }

    internal void SetActivity(string activity) => Activity = activity;

    /// <summary>
    /// Starts or runs a fight. A fight starts when something is attacking the bot or its hits
    /// dropped since the last think, so a bot nobody touches pays two compares. Returns true if
    /// the fight took this think (the plan waits, its step clock paused).
    /// </summary>
    private bool TickFight(PlayerMobile bot)
    {
        var hits = bot.Hits;
        var hurt = _lastHits >= 0 && hits < _lastHits;
        _lastHits = hits;

        // Hurt or attacked, whoever it is: the request is over before the bot fights or flees (also with selfDefence off).
        if (_request != null && (_fight != null || hurt || bot.Aggressors.Count > 0 && BotFight.CurrentAttacker(bot) != null))
        {
            EndRequest(BotRequestEnd.Attacked);
        }

        if (_fight == null)
        {
            var attacked = BotConfig.SelfDefence && (hurt || bot.Aggressors.Count > 0 && BotFight.CurrentAttacker(bot) != null);

            // Nobody attacking: a corpse it has looting rights to comes first (BotLoot), wherever it is.
            if (!attacked && (_kills == null || !TryLootKill(bot)))
            {
                return false;
            }

            if (_travelDoneAt != 0)
            {
                CancelFastTravel(bot);
            }

            _fight ??= BotFight.Defend(this, bot);
            _playersNear = true;
        }

        var tick = _fight.Tick(bot);

        if (tick == FightTick.Done)
        {
            EndFight(bot);
            return false;
        }

        return tick == FightTick.Busy;
    }

    /// <summary>
    /// A hunt of <paramref name="target"/> (BotJobs, a watched adventurer's dungeon work). The
    /// current Work step waits while it lasts. False if the bot is already fighting.
    /// </summary>
    internal bool StartHunt(PlayerMobile bot, Mobile target, Point3D anchor)
    {
        if (_fight != null || IsControlled)
        {
            return false;
        }

        _fight = BotFight.Hunt(this, bot, target, anchor);
        return true;
    }

    // The last creature a hunt gave up on (out of reach, past the leash), skipped for a while.
    private Mobile _huntSkip;
    private long _huntSkipUntil;
    private const int HuntSkipMs = 120_000;

    /// <summary>The bot's power against the dungeon it last chose ([BotWatch).</summary>
    internal string DungeonNote { get; set; }

    /// <summary>A small idle-life action now and then, for a watched bot with nothing to do in its work step.</summary>
    internal void IdleNow(PlayerMobile bot) => IdleLife(bot, false);

    internal void GiveUpOnHunt(Mobile m)
    {
        _huntSkip = m;
        _huntSkipUntil = Core.TickCount + HuntSkipMs;
    }

    internal bool GaveUpOnHunt(Mobile m) => m == _huntSkip && Core.TickCount - _huntSkipUntil < 0;

    // Corpses this bot has looting rights to (BotLoot), waiting to be looted. Few, and short-lived.
    private List<Corpse> _kills;
    private const int MaxKillsRemembered = 4;
    private const int KillLootRange = 12;

    /// <summary>A creature died and this bot has looting rights to its corpse (BotLoot).</summary>
    internal void AddKill(Corpse corpse)
    {
        _kills ??= new List<Corpse>();

        if (_kills.Contains(corpse))
        {
            return;
        }

        _kills.Add(corpse);
        Watch?.Add($"has looting rights to {corpse.Name ?? "a corpse"}");

        if (_kills.Count > MaxKillsRemembered)
        {
            _kills.RemoveAt(0);
        }
    }

    /// <summary>
    /// The newest corpse this bot may loot now, taken off the list; or null. Corpses
    /// that are gone, far, on another map, or that a real player has looting rights to are forgotten.
    /// </summary>
    internal Corpse TakeKill(PlayerMobile bot)
    {
        if (_kills == null)
        {
            return null;
        }

        Corpse found = null;

        for (var i = _kills.Count - 1; i >= 0 && found == null; i--)
        {
            var c = _kills[i];
            _kills.RemoveAt(i);

            if (!c.Deleted && c.Map == bot.Map && bot.InRange(c.GetWorldLocation(), KillLootRange) && !BotLoot.PlayerHasRights(c))
            {
                found = c;
            }
        }

        if (_kills.Count == 0)
        {
            _kills = null;
        }

        return found;
    }

    /// <summary>If the bot has a corpse to loot nearby, starts walking over to loot it. True if it started.</summary>
    internal bool TryLootKill(PlayerMobile bot)
    {
        if (_kills == null || _fight != null || IsControlled || !bot.Alive || TakeKill(bot) is not { } corpse)
        {
            return false;
        }

        _fight = BotFight.Loot(this, bot, corpse);
        return true;
    }

    /// <summary>The fight is over: weapons down, and the step it interrupted carries on.</summary>
    private void EndFight(PlayerMobile bot)
    {
        var fight = _fight;

        if (fight == null)
        {
            return;
        }

        _fight = null;
        _running = false;
        FleesFast = false;
        _fleeTimer.Cancel();
        fight.End(bot);

        if (fight.Kind == BotFightKind.Flee)
        {
            EndFlee();
        }

        if (_current == null)
        {
            return;
        }

        if (fight.Kind != BotFightKind.Flee)
        {
            // The step clock stood still during the fight: a Work or Wait step gets its time back.
            var paused = Core.TickCount - fight.StartedAt;
            _stepStart += paused;
            _nextWorkTick += paused;
            Activity = _current.Description;
        }

        if (_current.Kind == StepKind.Walk)
        {
            // The walk starts afresh from where the fight left the bot.
            ResetWalk();
        }
    }

    /// <summary>
    /// The flee is over: the run for safety stops where the bot stands (an unwatched bot "on the
    /// road" stays where it set off), and the plan goes on with the step after it: heading home if
    /// it was running somewhere else, else its next job.
    /// </summary>
    internal void EndFlee()
    {
        if (_current?.Flee == true)
        {
            _current = null;
            _travelDoneAt = 0;
            ResetWalk();
        }

        if (_plan.Count > 0 && _plan.Peek().Flee)
        {
            _plan.Dequeue();
        }

        Activity = _current?.Description ?? (_plan.TryPeek(out var next) ? next.Description : "standing around");
        Watch?.Add($"stopped running for safety; now '{Activity}'");
    }

    /// <summary>
    /// Fleeing (BotFight): drop the plan and run to <paramref name="goal"/>, then home. The walk is
    /// a normal one: real steps while a player sees the bot, its usual travel once nobody does.
    /// </summary>
    internal void PlanFlee(PlayerMobile bot, Map map, Point3D goal)
    {
        AbortPlan();
        _running = true;
        _pauseUntil = Core.TickCount;

        var run = BotStep.WalkTo("running for safety", map, goal, 3);
        run.Flee = true;
        _plan.Enqueue(run);

        var homeMap = Map.Parse(Profile.HomeMap);

        if (homeMap != null && (homeMap != map || goal != Home))
        {
            _plan.Enqueue(BotStep.WalkTo("heading home", homeMap, Home, 4).Spread(SpotKind.Home));
        }

        Activity = "running for safety";
    }

    // ---- Death --------------------------------------------------------------------

    private void HandleDeath(PlayerMobile bot)
    {
        if (_deadSince == 0)
        {
            BotStats.Add(BotStat.Death);
            Watch?.Add("died");
            EndRequest(BotRequestEnd.Interrupted);
            EndFight(bot);
            _addonFight = false;
            _staying = false;
            _deathNote = BotDanger.RecordDeath(this, bot);
            _kills = null;
            _deadSince = Math.Max(1, Core.TickCount);
            _diedAt = Core.Now;
            Activity = "dead";
            AbortPlan();
            return;
        }

        if (Core.TickCount - _deadSince < BotConfig.ReviveDelaySeconds * 1000L)
        {
            return; // Still a ghost.
        }

        BotEconomy.ReviveAtHealer(bot, Profile);
        BotStats.Add(BotStat.Revive);
        Watch?.Add($"revived at {bot.Location}");
        _deadSince = 0;
        _diedAt = default; // ResurrectAndDress has done what AfterResurrected would.
        _pendingRescue = null; // Reviving moved it to a healer.

        // The planner only resets this when it next plans, which waits for a player to log in.
        Activity = "standing around";
        Profile.Remember(_deathNote ?? "Was killed and had to be resurrected.");
        _deathNote = null;
        PauseFor(TimeSpan.FromSeconds(5));
        PlanCorpseReturn(bot);
    }

    /// <summary>Staff's test help: alive and dressed again at once, where it is, with no trip to its corpse.</summary>
    internal void ReviveNow(PlayerMobile bot)
    {
        if (bot.Alive)
        {
            return;
        }

        BotManager.ResurrectAndDress(bot);

        if (!bot.Alive)
        {
            return; // A region refused it: the ordinary revive goes on.
        }

        _deadSince = 0;
        _diedAt = default;
        _deathNote = null;
        _dressBack = false;
        CorpseTripDone();

        if (BotDeathRobe.WasRobed(bot.Serial) || BotDeathRobe.IsRobed(bot))
        {
            BotDeathRobe.Dress(bot, Profile);
        }
    }

    /// <summary>The outfit goes back on (BotDeathRobe.Dress) this many seconds from now, if the bot is still in its death robe.</summary>
    internal void DressBackIn(int seconds)
    {
        _dressBack = true;
        _dressBackAt = Core.TickCount + Math.Max(0, seconds) * 1000L;
    }

    private void CheckDressBack(PlayerMobile bot)
    {
        // The first think of this brain: a bot left robed by a restart dresses at once (the trip
        // it was on is not planned again).
        if (!_robeChecked)
        {
            _robeChecked = true;

            if (!_dressBack && BotDeathRobe.IsRobed(bot))
            {
                BotDeathRobe.Dress(bot, Profile);
                Watch?.Add("put its outfit back on (it was in its death robe at start-up)");
                return;
            }
        }

        if (!_dressBack)
        {
            // Robed by a revive that planned no trip (an add-on's): dressed soon.
            if (BotDeathRobe.WasRobed(bot.Serial))
            {
                DressBackIn(BotConfig.DeathRobeSeconds);
            }

            return;
        }

        if (Core.TickCount - _dressBackAt >= 0)
        {
            _dressBack = false;

            if (BotDeathRobe.WasRobed(bot.Serial) || BotDeathRobe.IsRobed(bot))
            {
                BotDeathRobe.Dress(bot, Profile);
                Watch?.Add("put its outfit back on");
            }
        }
    }

    /// <summary>Back on its feet: its belongings are on its corpse, and it goes back for them if it may (BotCorpse).</summary>
    private void PlanCorpseReturn(PlayerMobile bot)
    {
        _corpseTriesLeft = CorpseTripTries;
        var trip = TryCorpseTrip(bot);

        // In its death robe: dressed at the corpse, or soon when it is not going there, and at
        // the latest when the corpse would be gone anyway.
        if (BotDeathRobe.WasRobed(bot.Serial))
        {
            DressBackIn(trip ? BotDeathRobe.MaxRobeMinutes * 60 : BotConfig.DeathRobeSeconds);
        }
    }

    // A revived bot owes itself a trip back to its corpse until it has taken its belongings: a
    // logout waits for it, and a trip another plan dropped (a fight, a rescue, a walk that gave
    // up) is planned again, at most this many times in all. Not saved: a restart forgets it.
    private const int CorpseTripTries = 3;
    private int _corpseTriesLeft;

    // A trip is in the plan now (AbortPlan clears it, before the walk's OnDropped runs).
    private bool _corpseTripPlanned;

    /// <summary>True while the trip back to its corpse is still owed (planned, or to plan again).</summary>
    internal bool CorpseTripPending => _corpseTriesLeft > 0 || _corpseTripPlanned;

    /// <summary>The bot reached its corpse (BotCorpse.Recover): nothing more is owed.</summary>
    internal void CorpseTripDone()
    {
        _corpseTriesLeft = 0;
        _corpseTripPlanned = false;
    }

    /// <summary>Plans the trip if one is owed and nothing else is under way; one try used. Nothing more is owed if it may not go.</summary>
    private bool TryCorpseTrip(PlayerMobile bot)
    {
        if (_corpseTriesLeft <= 0 || _current != null)
        {
            return false;
        }

        _corpseTriesLeft--;

        if (!BotCorpse.TryPlan(this, bot, _plan))
        {
            _corpseTriesLeft = 0;
            return false;
        }

        _corpseTripPlanned = true;
        Activity = _plan.Peek().Description;
        return true;
    }

    // ---- Movement -----------------------------------------------------------------

    private enum WalkResult
    {
        Walking,
        Arrived,
        CloseEnough,
        GaveUp,
    }

    private bool StepWalk(PlayerMobile bot, BotStep step)
    {
        var map = step.Map ?? bot.Map;

        if (!_hasWalk && step.OnlyWithin > 0 &&
            (map != bot.Map || BotEconomy.Distance(bot.Location, step.Target) > step.OnlyWithin))
        {
            LogWalk(bot, "skipped (not where the step starts)");
            return true;
        }

        // Different facet: just move. (Planners don't normally do this.)
        if (map != bot.Map)
        {
            if (MustStay)
            {
                return false;
            }

            if (BotPopulator.TryFindNearestSpot(map, step.Target, Math.Max(2, step.Range), out var there, bot))
            {
                bot.MoveToWorld(there, map);
            }
            else
            {
                if (IsShopkeeper(step.TargetMobile))
                {
                    NoWayToShopkeeper(step.TargetMobile);
                }
                else
                {
                    BadGoal(step.Target, map);
                }

                AbortPlan();
            }

            return true;
        }

        if (_nudging)
        {
            return StepNudge(bot, step);
        }

        if (!_hasWalk)
        {
            if (!step.ExitChecked)
            {
                step.ExitChecked = true;

                if (ExitFirst(bot, step))
                {
                    return false;
                }
            }

            if (!step.SpotPicked)
            {
                // Any walk leaves the spot the bot held (a dungeon trip goes on through the gate).
                step.SpotPicked = true;
                BotSpots.Release(Profile.Serial);

                if (step.SpotKind != SpotKind.None)
                {
                    PickSpot(bot, step, map);
                }
            }

            BeginWalk(bot, step.Target);

            if (step.TargetMobile != null ? IsTargetBlocked(step.TargetMobile) :
                IsGoalBlocked(map, step.SpotKind != SpotKind.None ? step.Anchor : step.Target))
            {
                // A step that only runs where it starts (OnlyWithin: stepping off a dungeon's landing tile)
                // is a nicety: skipped, the plan goes on from here instead of being dropped and planned
                // again at once, to the same blocked goal.
                if (step.OnlyWithin > 0)
                {
                    LogWalk(bot, "skipped (goal recently unreachable)");
                    BotSpots.Release(Profile.Serial);
                    ResetWalk();
                    return true;
                }

                LogWalk(bot, "blocked (goal recently unreachable)");
                AbortPlan();
                PauseFor(TimeSpan.FromMilliseconds(Utility.RandomMinMax(3000, 5000)));
                return true;
            }
        }

        var dist = BotEconomy.Distance(bot.Location, step.Target);

        if (dist <= step.Range && NearGoalZ(bot, step.Target) && (!step.OnFoot || SeesGoal(bot, step.Target)))
        {
            return FinishWalk(bot, step, "arrived");
        }

        // Long trip with nobody watching: skip the walk. Wait about as long as walking would
        // take (so the bot isn't in two places at once), then appear next to the goal.
        // When no player is near, this bot only "thinks" 1 tick in N (see Think), so real
        // walking would be painfully slow - and invisible anyway. Treat even short trips as
        // fast travel then; the PlayerSees checks below still guarantee nobody sees it.
        var fastTravelOver = _playersNear ? BotConfig.FarTravelTiles : 6;

        // The bot vanishes from where it stands and appears somewhere else, so nobody may be
        // near either end. A watched bot really walks. An unwatched bot whose goal is watched
        // fast-travels to an approach spot out of everyone's sight and walks in from there;
        // only if there is no such spot does it stand still and try again later.
        if (!_noFastTravel && !MustStay && dist > fastTravelOver)
        {
            if (_travelDoneAt == 0 && !PlayerSees(bot.Map, bot.Location))
            {
                if (_waitingForGoal && Core.TickCount - _nextFastTravelTry < 0)
                {
                    return false;
                }

                if (PlayerSees(bot.Map, step.Target))
                {
                    // Already about as close as an approach spot would be: walk in from here.
                    if (dist - ApproachTiles <= fastTravelOver)
                    {
                        StartWalkingIn(bot, "goal watched, walking in");
                        return false;
                    }

                    if (!TryFindApproachSpot(bot, step.Target, out var approach))
                    {
                        return WaitForWatchedGoal(bot, step);
                    }

                    _travelTo = approach;
                    _travelApproach = true;
                    _waitingForGoal = false;
                    LogWalk(bot, $"goal watched, travelling to {approach} to walk in");
                }
                else
                {
                    _travelTo = step.Target;
                    _travelApproach = false;

                    if (_waitingForGoal)
                    {
                        _waitingForGoal = false;
                        LogWalk(bot, "goal clear, fast travelling");
                    }
                }

                // A bot that walked because it was seen is now out of sight: fast-travel the rest.
                if (_walkedSinceSeen || _walkLegs > 0)
                {
                    LogWalk(bot, "out of sight, fast travelling");
                }

                _walkedSinceSeen = false;
                _escapingSight = false;
                _path = null;

                // Across a dungeon gate: to the gate and on from the far side, not the straight line.
                var straightTiles = BotEconomy.Distance(bot.Location, _travelTo);
                var travelTiles = BotDungeons.TravelTiles(bot.Map, bot.Location, bot.Map, _travelTo);

                if (travelTiles != straightTiles)
                {
                    BotStats.Add(BotStat.GateTravel);
                }

                _travelDoneAt = Math.Max(1, Core.TickCount + (long)travelTiles * BotConfig.FarTravelMsPerTile);
                BotStats.Add(BotStat.FastTravel);
                _nextTravelSightCheck = Core.TickCount + TravelSightCheckMs;
            }

            if (_travelDoneAt != 0)
            {
                // Not counted against the walk timeout: a long trip waits longer than that.
                if (Core.TickCount - _travelDoneAt < 0)
                {
                    return false; // "Walking".
                }

                _travelDoneAt = 0;

                if (PlayerSees(bot.Map, bot.Location))
                {
                    CancelFastTravel(bot);
                }
                else
                {
                    // Players may have come near the end of the trip while the bot was "on the road".
                    if (PlayerSees(bot.Map, _travelTo))
                    {
                        if (!TryFindApproachSpot(bot, step.Target, out var approach))
                        {
                            return WaitForWatchedGoal(bot, step);
                        }

                        _travelTo = approach;
                        _travelApproach = true;
                    }

                    return EndFastTravel(bot, step);
                }
            }
        }

        _walkFarthest = Math.Max(_walkFarthest, BotEconomy.Distance(_walkInFrom, bot.Location));

        // Counted in thinks spent walking, not wall-clock time: an unwatched bot thinks only
        // 1 tick in N, and its walk must not time out before its stuck check can act.
        if (++_walkTicks > Math.Max(1, _walkTimeoutMs / Math.Max(1, BotConfig.ThinkIntervalMs)))
        {
            if (CloseEnough(bot, step.Target, step.Range))
            {
                return FinishWalk(bot, step, "arrived (close enough)");
            }

            BotStats.Add(BotStat.WalkGiveUp);
            var gotClear = GotClearOfStart(step.Target);
            LogWalk(bot, gotClear ? "gave up (timeout)" : "gave up (timeout, never got clear of its start)");
            RejectSpot(step);

            if (!gotClear)
            {
                // Shut in where it began: that says nothing about the way to the goal.
                CountFailedWalk(bot);
            }
            // A watched bot walks what it would otherwise fast-travel: too slow, not shut out.
            else if (KeepsOpenWhenWatched(step) && !WatchedAtEitherEnd(bot, step))
            {
                BlockGoal(bot.Map, step.Target, true);
            }

            AbortPlan(); // Took far too long: re-plan from scratch.
            return true;
        }

        switch (WalkToward(bot, step.Target, step.Range))
        {
            case WalkResult.Arrived:
                {
                    return FinishWalk(bot, step, "arrived");
                }
            case WalkResult.CloseEnough:
                {
                    return FinishWalk(bot, step, "arrived (close enough)");
                }
            case WalkResult.GaveUp:
                {
                    // Couldn't get there. Don't carry on with later steps (which assume we
                    // arrived) - throw the plan away and let the planner choose again.
                    RejectSpot(step);
                    AbortPlan();
                    PauseFor(TimeSpan.FromMilliseconds(Utility.RandomMinMax(3000, 5000)));
                    return true;
                }
            default:
                {
                    return false;
                }
        }
    }

    // ---- Spots (BotSpots) -----------------------------------------------------------

    // The arrival check moves a bot that shares its tile at most this many steps.
    private const int MaxNudgeSteps = 2;

    /// <summary>
    /// A walk that starts inside a dungeon reached by teleporter (BotDungeons.SiteInside) and
    /// goes anywhere outside it leaves the way a player would: to the exit teleporter, through
    /// it, and only then on to the goal. The way out goes in front of this walk, which then runs
    /// as planned from outside. Without that, an unwatched bot's fast travel would time the
    /// straight line from the dungeon's inside (thousands of tiles off) and leave it standing for
    /// many minutes. A bot in a dungeon with no known way in and out walks as it always did.
    /// True if the plan now starts with the way out.
    /// </summary>
    private bool ExitFirst(PlayerMobile bot, BotStep step)
    {
        var map = bot.Map;
        var goalMap = step.Map ?? map;

        if (BotDungeons.SiteInside(map, bot.Location) is not { } site)
        {
            if (goalMap == map && BotEconomy.Distance(bot.Location, step.Target) > BotDungeons.SpawnRange &&
                bot.Region.IsPartOf<DungeonRegion>())
            {
                BotStats.Add(BotStat.DungeonNoExit);
            }

            return false;
        }

        if (BotDungeons.IsInside(site, goalMap, step.Target))
        {
            return false;
        }

        var rest = new List<BotStep>(_plan.Count + 1) { step };
        rest.AddRange(_plan);
        _plan.Clear();

        // A bot that could not reach the exit teleporter lately leaves straight from where it stands.
        if (site.ExitGate != Point3D.Zero && !IsGoalBlocked(site.InsideMap, site.ExitGate))
        {
            _plan.Enqueue(BotStep.WalkTo("walking out of the dungeon", site.InsideMap, site.ExitGate, 1));
        }

        _plan.Enqueue(BotStep.Do("leaving the dungeon", b => BotDungeons.Leave(b, site)));

        foreach (var s in rest)
        {
            _plan.Enqueue(s);
        }

        _current = null;
        ResetWalk();
        BotStats.Add(BotStat.DungeonExitFirst);
        Watch?.Add($"inside {site.Label}: leaving by its gate before '{step.Description}'");
        return true;
    }

    /// <summary>
    /// The walk starts (the old spot is already given up): with spotSpread on, pick the bot's own tile
    /// around the step's anchor (an NPC's where it stands now) and walk to that exactly. A full
    /// hangout sends the bot to the next hangout or a stroll spot; a full dungeon ring, to any free
    /// tile within its reach. Otherwise, with no free tile, the walk is the one made before spots:
    /// to the anchor (a free tile near it for a mine, tree or hangout) within the step's range.
    /// </summary>
    private void PickSpot(PlayerMobile bot, BotStep step, Map map)
    {
        if (!BotConfig.SpotSpread)
        {
            return;
        }

        if (step.TargetMobile is { Deleted: false } npc && npc.Map == map)
        {
            step.Anchor = npc.Location;
            step.Target = npc.Location;
        }

        if (BotSpots.TryPick(map, step.Anchor, step.SpotKind, Profile.Serial, bot, null, out var spot, out var face))
        {
            UseSpot(step, spot, face);
            return;
        }

        BotStats.Add(BotStat.SpotRingFull);

        if (step.SpotKind == SpotKind.Hangout)
        {
            if (TryOtherHangout(bot, step, map))
            {
                return;
            }

            // Standing at the full hangout without a spot would undo its cap: the bot goes home instead.
            if (BotPopulator.TryFindNearestSpot(map, Home, 3, out var home, bot))
            {
                Watch?.Add($"hangout {step.Anchor} full, nowhere else free: home to {home}");
                BotSpots.NoteMiss(Profile.Serial, $"hangout {step.Anchor} full, went home");
                step.Target = home;
                return;
            }
        }

        // A dungeon's landing tile often stands in a corridor whose ring holds a handful of tiles,
        // and every bot through the gate starts on it: a free tile anywhere within the ring's
        // reach, walked onto exactly (within the step's range the bot would never leave the landing).
        if (step.SpotKind == SpotKind.Dungeon &&
            BotPopulator.TryFindSpot(map, step.Anchor.X, step.Anchor.Y, step.Anchor.Z, BotConfig.SpotDungeonRingTiles, out var free, bot))
        {
            step.Target = free;
            step.Range = 0;
        }
        else if (step.SpotKind is SpotKind.Mine or SpotKind.Tree or SpotKind.Dungeon or SpotKind.Hangout &&
            BotPopulator.TryFindSpot(map, step.Anchor.X, step.Anchor.Y, step.Anchor.Z, 2, out var near))
        {
            step.Target = near;
        }

        Watch?.Add($"no free spot around {step.Anchor} ({step.SpotKind}): to {step.Target}, range {step.Range}");
        BotSpots.NoteMiss(Profile.Serial, $"no free {step.SpotKind} tile around {step.Anchor}");
    }

    private void UseSpot(BotStep step, Point3D spot, Point3D face)
    {
        step.Target = spot;
        step.RangeBefore = step.Range;
        step.Range = 0;
        step.HasSpot = true;
        step.Face = face;
        BotStats.Add(BotStat.SpotPicked);
        Watch?.Add($"spot {spot} ({step.SpotKind}, {BotEconomy.Distance(spot, step.Anchor)} from {step.Anchor})");
    }

    // A filter that takes every tile: a fallback pick passes it so its misses do not count as the
    // waypoint's own (BotSpots counts misses only for picks made without a filter).
    private static readonly Predicate<Point3D> AnyTile = _ => true;

    /// <summary>
    /// The hangout's ring is full: the next Hangout waypoint in range with a free tile (the ones
    /// the planner would have chosen from, nearest first), else a stroll spot near home, as a
    /// player finding the square packed would wander on. False if neither has a free tile.
    /// </summary>
    private bool TryOtherHangout(PlayerMobile bot, BotStep step, Map map)
    {
        var full = step.Anchor;

        foreach (var other in BotWaypoints.Nearby("Hangout", map, Home, p => IsGoalBlocked(map, p), full))
        {
            if (BotSpots.TryPick(map, other, SpotKind.Hangout, Profile.Serial, bot, AnyTile, out var spot, out var face))
            {
                step.Anchor = other;
                UseSpot(step, spot, face);
                BotStats.Add(BotStat.SpotNextHangout);
                Watch?.Add($"hangout {full} full: the next one, {other}");
                return true;
            }
        }

        if (BotJobs.TryPickStrollSpot(this, bot, out var stroll, needFreeTile: true) &&
            BotSpots.TryPick(map, stroll, SpotKind.Stroll, Profile.Serial, bot, AnyTile, out var strollSpot, out var strollFace))
        {
            step.Anchor = stroll;
            step.SpotKind = SpotKind.Stroll;
            UseSpot(step, strollSpot, strollFace);
            BotStats.Add(BotStat.SpotStrollInstead);
            Watch?.Add($"hangout {full} full: strolling instead");
            return true;
        }

        return false;
    }

    /// <summary>
    /// The walk is over. A bot that shares its tile with another mobile first moves to a free
    /// spot at most MaxNudgeSteps away (once per walk); then it faces what it came for.
    /// Returns true when the step is over.
    /// </summary>
    private bool FinishWalk(PlayerMobile bot, BotStep step, string result)
    {
        if (step.HasSpot && !step.Nudged && BotSpots.MobileOn(bot.Map, bot.Location, bot) && TryStartNudge(bot, step))
        {
            return false;
        }

        Arrived(bot, result);
        FaceSpot(bot, step);
        return true;
    }

    private bool TryStartNudge(PlayerMobile bot, BotStep step)
    {
        step.Nudged = true;
        var from = bot.Location;

        if (!BotSpots.TryPick(
                bot.Map, step.Anchor, step.SpotKind, Profile.Serial, bot,
                t => (t.X != from.X || t.Y != from.Y) && BotEconomy.Distance(t, from) <= MaxNudgeSteps &&
                     Math.Abs(t.Z - from.Z) <= ArriveZ,
                out var spot, out var face
            ))
        {
            return false;
        }

        step.Target = spot;
        step.Face = face;
        _nudging = true;
        _nudgeLeft = MaxNudgeSteps;
        BotStats.Add(BotStat.SpotNudged);
        LogWalk(bot, $"tile shared, moving to {spot}");
        return true;
    }

    // One step a think toward the new spot, at most MaxNudgeSteps; then the walk is over.
    private bool StepNudge(PlayerMobile bot, BotStep step)
    {
        if (bot.Location != step.Target && _nudgeLeft-- > 0)
        {
            var d = bot.GetDirectionTo(step.Target) & Direction.Mask;

            if (Movement.Movement.CheckMovement(bot, bot.Map, bot.Location, d, out _))
            {
                // Move only steps when the bot already faces that way; otherwise it just turns.
                bot.Direction = d;

                if (bot.Move(d) && bot.Location != step.Target && _nudgeLeft > 0)
                {
                    return false;
                }
            }
        }

        _nudging = false;
        Arrived(bot, bot.Location == step.Target ? "arrived (moved to a free spot)" : "arrived (spot taken)");
        FaceSpot(bot, step);
        return true;
    }

    /// <summary>Turns the bot to what it came for: the NPC where it stands now, or the rock, tree or forge.</summary>
    private static void FaceSpot(PlayerMobile bot, BotStep step)
    {
        if (!step.HasSpot)
        {
            return;
        }

        var face = step.TargetMobile is { Deleted: false } npc && npc.Map == bot.Map ? npc.Location : step.Face;

        if (face.X != bot.X || face.Y != bot.Y)
        {
            bot.Direction = bot.GetDirectionTo(face) & Direction.Mask;
        }
    }

    // A walk to a spot failed: leave that tile out of the ring until it is rebuilt, so the next
    // pick (the same hash order) does not choose it again.
    private void RejectSpot(BotStep step)
    {
        if (step.HasSpot && (step.Map ?? Body?.Map) is { } map)
        {
            BotSpots.Reject(map, step.Anchor, step.SpotKind, step.Target);
        }
    }

    private void BeginWalk(PlayerMobile bot, Point3D goal)
    {
        ResetWalk();
        BotStats.Add(BotStat.WalkStarted);
        _hasWalk = true;
        _walkGoal = goal;
        _walkFrom = bot.Location;
        _walkInFrom = bot.Location;
        _walkFarthest = 0;
        _walkStartedAt = Core.TickCount;
        _headwayDist = BotEconomy.Distance(bot.Location, goal);
    }

    private void ResetWalk()
    {
        _hasWalk = false;
        _path = null;
        _walkLegs = 0;
        _walkTicks = 0;
        _walkTimeoutMs = BotConfig.WalkTimeoutSeconds * 1000L;
        _legStarts.Clear();
        _sidestepping = false;
        _doorLeg = null;
        _doorLegs = 0;
        _doorReplans = 0;
        _goalGiveUps = 0;
        _noFastTravel = _current?.OnFoot == true;
        _waitingForGoal = false;
        _travelApproach = false;
        _walkedSinceSeen = false;
        _escapingSight = false;
        _escapeLegs = 0;
        _escapes = 0;
        _escapeFrom = null;
        _escapeGivenUp = null;
        _legsSinceCheck = 0;
        _headwayRoute = null;
        _nudging = false;
        ClearRoute();
        _routeTried = false;
        _routeGiveUps = 0;
        _routeFailed = false;
        _routeRetries = 0;
        _direct = false;
        _directTried = false;
        ResetLastStretch();
    }

    private void ClearRoute()
    {
        _route = null;
        _routeGraph = null;
        _routeNext = 0;
        _legOnRoute = false;
        _routeWhy = "route";
    }

    /// <summary>
    /// Fast travel is over and nobody is near either end: put the bot at the goal, or at the
    /// approach spot, from where it really walks the rest. Returns true when the step is over.
    /// </summary>
    private bool EndFastTravel(PlayerMobile bot, BotStep step)
    {
        var map = bot.Map;

        if (_travelApproach)
        {
            // The spot was standable when it was picked; something may stand there now.
            if (!BotPopulator.TryFindNearestSpot(map, _travelTo, 3, out var near, bot) || PlayerSees(map, near))
            {
                return WaitForWatchedGoal(bot, step);
            }

            bot.MoveToWorld(near, map);
            StartWalkingIn(bot, "out of sight of the goal, walking in");
            return false;
        }

        if (step.HasSpot)
        {
            // Its own spot, or another free one around the anchor if a mobile stands there now.
            if (!BotSpots.IsFree(map, step.Target, Profile.Serial, bot) &&
                BotSpots.TryPick(map, step.Anchor, step.SpotKind, Profile.Serial, bot, null, out var other, out var otherFace))
            {
                step.Target = other;
                step.Face = otherFace;
            }

            if (BotSpots.IsFree(map, step.Target, Profile.Serial, bot))
            {
                bot.MoveToWorld(step.Target, map);
                Arrived(bot, "arrived (fast travel, own spot)");
                FaceSpot(bot, step);
                return true;
            }

            // Every tile of the ring is taken: placed as before spots, around the anchor.
            BotSpots.Release(Profile.Serial);
            step.HasSpot = false;
            step.Target = step.Anchor;
            step.Range = step.RangeBefore;
        }

        var result = "arrived (fast travel)";

        if (!BotPopulator.TryFindSpot(map, step.Target.X, step.Target.Y, step.Target.Z, Math.Max(1, step.Range), out var spot, bot) &&
            !BotPopulator.TryFindNearestSpot(map, step.Target, Math.Max(2, step.Range), out spot, bot))
        {
            // Other mobiles count as blockers, so a busy mine or bank can fill every tile in
            // range. Stand as far out as a walk would accept (CloseEnough) rather than fail.
            if (BotPopulator.TryFindNearestSpot(map, step.Target, step.Range + 3, out spot, bot))
            {
                result = "arrived (fast travel, goal crowded)";
            }
            else if (StandableIgnoringMobiles(map, step.Target, step.Range + 3))
            {
                // Crowded, not broken: avoid it for a while so the planner picks another one.
                BlockGoal(map, step.Target);
                LogWalk(bot, "blocked (goal crowded)");
                AbortPlan();
                PauseFor(TimeSpan.FromSeconds(10));
                return true;
            }
            else
            {
                // Nowhere to stand at the goal - e.g. a waypoint now inside a mountain.
                // Never teleport into it; drop the plan and let the planner pick again.
                if (IsShopkeeper(step.TargetMobile))
                {
                    // Blocked, or the planner would pick the same one again at once.
                    NoWayToShopkeeper(step.TargetMobile);
                    LogWalk(bot, "blocked (no way to the shopkeeper)");
                }
                else
                {
                    BadGoal(step.Target, map);

                    // Blocked for the same reason; the waypoint itself may be fine.
                    if (step.ToGate)
                    {
                        BlockGoal(map, step.Target, true);
                        LogWalk(bot, "blocked (no way to the dungeon gate)");
                    }
                }

                AbortPlan();
                PauseFor(TimeSpan.FromSeconds(10));
                return true;
            }
        }

        bot.MoveToWorld(spot, map);
        Arrived(bot, result);
        return true;
    }

    /// <summary>Whether any tile within <paramref name="radius"/> of the goal would fit a mobile if no mobile stood there.</summary>
    private static bool StandableIgnoringMobiles(Map map, Point3D goal, int radius)
    {
        for (var dx = -radius; dx <= radius; dx++)
        {
            for (var dy = -radius; dy <= radius; dy++)
            {
                var x = goal.X + dx;
                var y = goal.Y + dy;

                if (x < 0 || y < 0 || x >= map.Width || y >= map.Height)
                {
                    continue;
                }

                if (map.CanFit(x, y, goal.Z, 16, false, false))
                {
                    return true;
                }

                // Sloped ground: the tile's own height, if it is near the goal's.
                var landZ = map.GetAverageZ(x, y);

                if (Math.Abs(landZ - goal.Z) <= 15 && map.CanFit(x, y, landZ, 16, false, false))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// A player can see the bot standing in for a fast trip: it really walks from here, and
    /// fast-travels again once nobody sees it.
    /// </summary>
    private void CancelFastTravel(PlayerMobile bot)
    {
        _travelDoneAt = 0;
        _travelApproach = false;
        _walkedSinceSeen = true;
        _path = null;
        BotStats.Add(BotStat.FastTravelCancelled);
        LogWalk(bot, "fast-travel cancelled (bot watched)");
    }

    /// <summary>The rest of this step is really walked, whoever is watching.</summary>
    private void StartWalkingIn(PlayerMobile bot, string result)
    {
        _noFastTravel = true;
        _travelApproach = false;
        _waitingForGoal = false;
        _path = null;
        _walkInFrom = bot.Location;
        _walkFarthest = 0;

        // The bot was moved: a route from where it was no longer fits.
        ClearRoute();
        _routeTried = false;
        LogWalk(bot, result);
    }

    /// <summary>
    /// A standable spot nobody is near, about ApproachTiles from the watched <paramref name="goal"/>
    /// on the bot's side of it, so the bot can appear there unseen and walk in. Searches
    /// outward from the goal along the line to the bot, turned up to 60 degrees either way,
    /// never as far as the bot itself. The pathfinder must find a way from the spot to the
    /// goal, or for a goal behind closed doors to the outside of one of them: a spot outside a
    /// town wall, across water or on a cliff top is no use. That limits
    /// spots to its search area (BitmapAStarAlgorithm, 38 tiles), and the pathfinder runs at
    /// most MaxApproachPathChecks times per search.
    /// </summary>
    private static bool TryFindApproachSpot(PlayerMobile bot, Point3D goal, out Point3D spot)
    {
        var map = bot.Map;
        var from = bot.Location;
        var dist = BotEconomy.Distance(from, goal);

        if (map != null && map != Map.Internal && dist > 0)
        {
            // One tile along the line from the goal to the bot (in the Distance metric).
            var ux = (double)(from.X - goal.X) / dist;
            var uy = (double)(from.Y - goal.Y) / dist;
            var maxTiles = Math.Min(dist - 1, ApproachTiles + ApproachSearchTiles);
            var alg = BitmapAStarAlgorithm.Instance;
            var pathChecks = 0;
            var doorChecks = 0;

            // A goal behind closed doors (a shop) has no path from anywhere outside: a path to the
            // outside of a door near it will do, as the walk in opens doors (TryChooseDoorLeg).
            Span<Point3D> doorSides = stackalloc Point3D[MaxApproachDoorSides];
            var doorSideCount = DoorSidesNear(bot, goal, doorSides);

            for (var d = ApproachTiles; d <= maxTiles; d += ApproachStepTiles)
            {
                var z = goal.Z + (int)Math.Round((double)(from.Z - goal.Z) * d / dist);

                for (var i = 0; i < ApproachAngles.Length; i++)
                {
                    var a = ApproachAngles[i] * Math.PI / 180.0;
                    var cos = Math.Cos(a);
                    var sin = Math.Sin(a);
                    var x = goal.X + (int)Math.Round((ux * cos - uy * sin) * d);
                    var y = goal.Y + (int)Math.Round((ux * sin + uy * cos) * d);

                    if (!BotPopulator.TryFindSpot(map, x, y, z, 3, out spot, bot) || PlayerSees(map, spot) ||
                        !alg.CheckCondition(bot, map, spot, goal))
                    {
                        continue;
                    }

                    if (alg.Find(bot, map, spot, goal)?.Length > 0)
                    {
                        return true;
                    }

                    if (doorSideCount > 0 && PathToDoorSide(bot, spot, doorSides[..doorSideCount], ref doorChecks))
                    {
                        return true;
                    }

                    if (++pathChecks >= MaxApproachPathChecks)
                    {
                        spot = default;
                        return false;
                    }
                }
            }
        }

        spot = default;
        return false;
    }

    /// <summary>
    /// The outside tiles beside the closed doors within DoorSearchTiles of <paramref name="goal"/>
    /// that a bot may open, on the goal's floor; at most sides.Length. Outside = a bot can stand
    /// there and the goal has no path to it while the doors are closed (inside tiles have one).
    /// </summary>
    private static int DoorSidesNear(PlayerMobile bot, Point3D goal, Span<Point3D> sides)
    {
        var map = bot.Map;
        var alg = BitmapAStarAlgorithm.Instance;
        var count = 0;

        if (!BotConfig.OpenDoors || map == null || map == Map.Internal)
        {
            return 0;
        }

        foreach (var door in map.GetItemsInRange<BaseDoor>(goal, DoorSearchTiles))
        {
            if (door.Open || Math.Abs(door.Z - goal.Z) > ArriveZ || !BotDoors.MayOpen(bot, door))
            {
                continue;
            }

            for (var i = 0; i < DoorSides.Length && count < sides.Length; i++)
            {
                var x = door.X;
                var y = door.Y;
                Movement.Movement.Offset(DoorSides[i], ref x, ref y);

                // Outside a shop door the street is often a step or two below the doorway.
                if (!map.CanSpawnMobile(x, y, door.Z - ArriveZ, door.Z + 2, false, false, out var z))
                {
                    continue;
                }

                var side = new Point3D(x, y, z);

                if (!(alg.CheckCondition(bot, map, goal, side) && alg.Find(bot, map, goal, side)?.Length > 0))
                {
                    sides[count++] = side;
                }
            }
        }

        return count;
    }

    /// <summary>
    /// Whether the pathfinder finds a way from <paramref name="from"/> to one of the outside door
    /// <paramref name="sides"/>, nearest first; each run counts against <paramref name="doorChecks"/>
    /// (MaxApproachDoorPathChecks). A side next to one that already failed (the other half of a
    /// double door) is not tried again.
    /// </summary>
    private static bool PathToDoorSide(PlayerMobile bot, Point3D from, Span<Point3D> sides, ref int doorChecks)
    {
        sides.Sort((a, b) => BotEconomy.Distance(from, a).CompareTo(BotEconomy.Distance(from, b)));
        var alg = BitmapAStarAlgorithm.Instance;

        for (var i = 0; i < sides.Length && doorChecks < MaxApproachDoorPathChecks; i++)
        {
            var nextToFailed = false;

            for (var j = 0; j < i && !nextToFailed; j++)
            {
                nextToFailed = BotEconomy.Distance(sides[i], sides[j]) <= 1;
            }

            if (nextToFailed || !alg.CheckCondition(bot, bot.Map, from, sides[i]))
            {
                continue;
            }

            doorChecks++;

            if (alg.Find(bot, bot.Map, from, sides[i])?.Length > 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// An unwatched bot whose goal has players near it stands still and retries fast travel
    /// every 15 s. If the goal is still watched after BotConfig.WalkTimeoutSeconds, the goal is
    /// blocked for this bot and the plan dropped. Returns true when the step is over.
    /// </summary>
    private bool WaitForWatchedGoal(PlayerMobile bot, BotStep step)
    {
        if (!_waitingForGoal)
        {
            _waitingForGoal = true;
            _goalWatchedSince = Core.TickCount;
            _idleAnchored = false;
            LogWalk(bot, "waiting (goal watched)");
        }
        else if (Core.TickCount - _goalWatchedSince >= BotConfig.WalkTimeoutSeconds * 1000L)
        {
            // Players by a shop or a dungeon's gate say nothing about the way to it: it is not blocked.
            if (KeepsOpenWhenWatched(step))
            {
                LogWalk(bot, step.ToGate ? "dropped (dungeon gate watched too long)" : "dropped (shop watched too long)");
            }
            else
            {
                BlockGoal(bot.Map, step.Target);
                LogWalk(bot, "blocked (goal watched too long)");
            }

            AbortPlan();
            PauseFor(TimeSpan.FromMilliseconds(Utility.RandomMinMax(3000, 5000)));
            return true;
        }

        _nextFastTravelTry = Core.TickCount + 15000;
        IdleLife(bot, false);
        return false;
    }

    private void Arrived(PlayerMobile bot, string result)
    {
        BotStats.Add(BotStat.WalkFinished);
        _giveUps = 0;
        ShopkeeperReached(_current?.TargetMobile);
        LogWalk(bot, result);
        ResetWalk();
        BotRumours.OnArrived(this, bot, _current);
    }

    /// <summary>Why this bot is in no state to swap news with another (BotRumours), or null.</summary>
    internal string WhyNoSwap =>
        !Profile.Online ? "is offline" :
        Body is not { Deleted: false, Alive: true } ? "is dead" :
        IsControlled ? "is under an add-on's control" :
        InFight ? "is in a fight" :
        _current?.Flee == true ? "is fleeing" : null;

    internal bool CanSwapNews => WhyNoSwap == null;

    /// <summary>On its way somewhere, not standing or working.</summary>
    internal bool IsUnderWay => _current?.Kind == StepKind.Walk;

    /// <summary>Who killed it, noted at the moment of its death, and the real player others saw behind that, if any (BotRumours).</summary>
    internal (uint By, BotShownPlayer? Shown)? SlainBy;

    /// <summary>
    /// Takes one step toward <paramref name="goal"/>, one leg at a time. Each leg uses
    /// ModernUO's PathFollower - the same pathfinder NPCs use - so bots route around buildings
    /// and walls. A leg with no progress for BotConfig.WalkStuckSeconds is a give-up: the
    /// first makes the bot sidestep and try again, the second blocks the goal for this bot.
    /// After three failed walks in a row (see CountFailedWalk) the bot is rescued (once nobody can see it).
    /// </summary>
    private WalkResult WalkToward(PlayerMobile bot, Point3D goal, int range)
    {
        if (WalkLastStretch(bot, goal) is { } lastStretch)
        {
            return lastStretch;
        }

        if (_path == null)
        {
            if (!PrepareRoute(bot, goal))
            {
                return WalkResult.Walking; // No route search left this tick: try again next think.
            }

            SetLeg(bot, ChooseLeg(bot, goal));
        }

        var legIsGoal = !_sidestepping && _legTarget == goal;

        // Leg points only need to be reached roughly; the goal needs the step's own range, and a
        // door leg ends next to the door, within reach of it, or on the very tile when it leads through.
        if (_path.Follow(legIsGoal ? range : _doorLeg == null ? 2 : _legThroughDoor ? 0 : 1))
        {
            if (legIsGoal)
            {
                // At the goal's X/Y on another floor (or a roof) is not there: the stuck check decides.
                if (NearGoalZ(bot, goal))
                {
                    return WalkResult.Arrived;
                }
            }
            else
            {
                _sidestepping = false;

                if (_doorLeg != null)
                {
                    LogWalk(
                        bot,
                        _doorLeg.Open ? "door leg: the door is open already" :
                        BotDoors.TryOpen(bot, _doorLeg) ? "opened a door" : "door leg: could not open the door"
                    );
                    _doorLeg = null;
                }

                if (_escapingSight)
                {
                    CheckEscape(bot);
                }
                else if (NoHeadway(bot, goal) && CanEscapeSight(bot, goal))
                {
                    StartEscape(bot, "no headway while watched, leaving sight");
                }

                if (!PrepareRoute(bot, goal))
                {
                    _path = null; // The next think chooses the leg, once a route search is free.
                    return WalkResult.Walking;
                }

                SetLeg(bot, ChooseLeg(bot, goal));
                return WalkResult.Walking;
            }
        }

        var dist = BotEconomy.Distance(bot.Location, _legTarget);

        if (dist < _bestDist)
        {
            _bestDist = dist;
            _ticksSinceBest = 0;
            return WalkResult.Walking;
        }

        // Counted in thinks, like the walk timeout: a bot thinking 1 tick in N gets N times as long.
        var stuckTicks = Math.Max(1, BotConfig.WalkStuckSeconds * 1000 / Math.Max(1, BotConfig.ThinkIntervalMs));

        if (++_ticksSinceBest >= stuckTicks)
        {
            return GiveUp(bot, goal, range);
        }

        if (_ticksSinceBest == FootCheckTicks && LostWay(bot))
        {
            _path = null; // The next think chooses the leg anew.
            return WalkResult.Walking;
        }

        if (_ticksSinceBest % DoorCheckTicks == 0 && _doorReplans < MaxDoorReplans)
        {
            ReplanAtDoor(bot);
        }

        return WalkResult.Walking;
    }

    // Thinks with no headway before a bot looks for a door in its way, and between looks.
    private const int DoorCheckTicks = 2;
    private const int MaxDoorReplans = 6;

    /// <summary>
    /// A path planned through an open door has no way on once the door shuts, or someone stands in the
    /// doorway: the path follower then steps straight at the leg, into the wall beside the door, and
    /// bots queue there. A bot without headway next to such a door, and with no path to its leg, opens
    /// the door if it is shut and chooses its leg anew (<see cref="TryChooseDoorLeg"/>).
    /// </summary>
    private void ReplanAtDoor(PlayerMobile bot)
    {
        if (!BotConfig.OpenDoors || BotEconomy.Distance(bot.Location, _legTarget) <= 1)
        {
            return;
        }

        BaseDoor nearest = null;
        var nearestDist = int.MaxValue;

        foreach (var door in bot.Map.GetItemsInRange<BaseDoor>(bot.Location, 3))
        {
            var way = BotDoors.Doorway(door);
            var dist = BotEconomy.Distance(way, _legTarget);

            if (dist < nearestDist && way != bot.Location && BotEconomy.Distance(bot.Location, way) <= 2 &&
                Math.Abs(way.Z - bot.Z) <= ArriveZ && (door.Open ? BotDoors.IsCrowded(bot, door) : BotDoors.MayOpen(bot, door)))
            {
                nearest = door;
                nearestDist = dist;
            }
        }

        if (nearest == null || new MovementPath(bot, _legTarget).Success || !nearest.Open && !BotDoors.TryOpen(bot, nearest))
        {
            return;
        }

        LogWalk(bot, "shut or crowded door in the way, choosing the leg anew");
        _doorReplans++;
        _direct = false;
        _path = null;
    }

    // A bot this many Z units above or below a goal is on another floor or a roof, not at the goal.
    private const int ArriveZ = 10;

    private static bool NearGoalZ(PlayerMobile bot, Point3D goal) => Math.Abs(bot.Z - goal.Z) <= ArriveZ;

    /// <summary>
    /// A walk that stalls this near its goal has done its job: the step can go on from here.
    /// Only if the walk got the bot closer: one that started this near and never moved is stuck.
    /// </summary>
    private bool CloseEnough(PlayerMobile bot, Point3D goal, int range)
    {
        var dist = BotEconomy.Distance(bot.Location, goal);
        return dist <= range + 3 && dist < BotEconomy.Distance(_walkInFrom, goal) && NearGoalZ(bot, goal);
    }

    private WalkResult GiveUp(PlayerMobile bot, Point3D goal, int range)
    {
        _path = null;

        if (CloseEnough(bot, goal, range))
        {
            return WalkResult.CloseEnough;
        }

        // A direct path that stalls (a door shut on it, someone in the way) hands over to the
        // route and the leg rules, once.
        if (_direct)
        {
            _direct = false;
            _routeTried = false;
            LogWalk(bot, "direct path failed");
            return WalkResult.Walking;
        }

        BotStats.Add(BotStat.WalkGiveUp);

        // An escape leg that gets nowhere ends the escape: the bot heads for its goal again, and
        // the rules below deal with that walk if it gets stuck.
        if (_escapingSight)
        {
            StopEscape(bot, "escape leg stuck, walking on");
            return WalkResult.Walking;
        }

        // A watched bot stuck on the way to a far goal doesn't need the direct route, only a
        // way out of sight, from where it fast-travels.
        if (CanEscapeSight(bot, goal))
        {
            StartEscape(bot, "stuck while watched, leaving sight");
            SetLeg(bot, ChooseLeg(bot, goal));
            return WalkResult.Walking;
        }

        // A route leg failed: the edge costs more for every bot for a while. The first time the
        // bot replans from where it stands; the second, the route goes and the rules below
        // (sidestep, then block) take over.
        if (_legOnRoute && _route != null)
        {
            if (_routeNext > 0)
            {
                _routeGraph.Penalize(_route[_routeNext - 1], _route[_routeNext]);
            }

            ClearRoute();

            if (_routeGiveUps++ == 0)
            {
                _routeTried = false;
                _routeWhy = "replan";
                LogWalk(bot, "route leg failed, replanning");
                return WalkResult.Walking;
            }

            _routeTried = true;
            LogWalk(bot, "route dropped");
        }

        if (_goalGiveUps++ == 0 && TrySidestep(bot, out var side))
        {
            // It may be in a dead end: it may go back the way it came, once. New leg starts still count,
            // so in a closed room it runs out of legs and looks for a door (ChooseLeg).
            _legStarts.Clear();
            _sidestepping = true;
            _legOnRoute = false;
            SetLeg(bot, side);
            BotStats.Add(BotStat.Sidestep);
            LogWalk(bot, "sidestep");
            return WalkResult.Walking;
        }

        // Shut in where it began: a gate it never set out for may be open to it.
        BlockGoal(bot.Map, goal, _current?.ToGate != true || GotClearOfStart(goal));
        LogWalk(bot, "blocked");

        CountFailedWalk(bot);
        return WalkResult.GaveUp;
    }

    /// <summary>
    /// Counts a walk that was blocked, or that timed out without getting clear of its start. Three
    /// in a row, with no arrival between them, and the bot is rescued.
    /// </summary>
    private void CountFailedWalk(PlayerMobile bot)
    {
        if (++_giveUps >= 3)
        {
            _giveUps = 0;
            Rescue(bot, "wedged after three failed walks");
        }
    }

    /// <summary>
    /// True if this walk took the bot as far from its start as a spot must let it walk away
    /// (LeaveDistanceTiles), or as far as <paramref name="goal"/> was, if that is nearer.
    /// </summary>
    private bool GotClearOfStart(Point3D goal) =>
        _walkFarthest >= Math.Clamp(BotEconomy.Distance(_walkInFrom, goal), 1, BotPopulator.LeaveDistanceTiles);

    private void SetLeg(PlayerMobile bot, Point3D leg)
    {
        Watch?.Add(
            $"leg {_walkLegs + 1}: {bot.Location} -> {leg}{(_legOnRoute ? " (road)" : "")}{(_sidestepping ? " (sidestep)" : "")}{(_escapingSight ? " (leaving sight)" : "")}"
        );
        _legTarget = leg;
        _path = new PathFollower(bot, leg) { Mover = (d, _) => StepOrOpenDoor(bot, d) };
        _bestDist = BotEconomy.Distance(bot.Location, leg);
        _ticksSinceBest = 0;
        _walkLegs++;
    }

    /// <summary>
    /// One walking step. A step blocked by a closed door the bot may open (BotDoors.MayOpen)
    /// opens it, as a player would, and steps through: ModernUO's pathfinder plans through
    /// doors only for creatures that can open them, so bots open them as they meet them.
    /// </summary>
    internal MoveResult StepOrOpenDoor(PlayerMobile bot, Direction d)
    {
        if (Rooted || _request != null && !RequestAllowsStep(bot, d))
        {
            return MoveResult.Blocked;
        }

        if (_running || _addonFight)
        {
            d |= Direction.Running;
        }

        if (bot.Move(d))
        {
            return MoveResult.Success;
        }

        if (!BotConfig.OpenDoors)
        {
            return MoveResult.Blocked;
        }

        var x = bot.X;
        var y = bot.Y;
        Movement.Movement.Offset(d, ref x, ref y);

        if (BotDoors.ClosedDoorAt(bot.Map, x, y, bot.Z) is not { } door || !BotDoors.TryOpen(bot, door))
        {
            return MoveResult.Blocked;
        }

        LogWalk(bot, "opened a door");
        return bot.Move(d) ? MoveResult.Success : MoveResult.Blocked;
    }

    // Door legs: how far to look for a door, and how many doors get a pathfinder check. A double door is one.
    private const int DoorSearchTiles = 12;
    private const int MaxDoorPathChecks = 4;

    // Door legs one walk may take: enough for an outer and an inner door and a wrong guess.
    private const int MaxDoorLegs = 4;

    // The four tiles beside a door, where a bot stands to open it.
    private static readonly Direction[] DoorSides = { Direction.North, Direction.East, Direction.South, Direction.West };

    /// <summary>
    /// The tile beside a doorway, nearest the goal, that a bot standing in the doorway can step out to.
    /// By the movement rules, which let it pass others: the step outside is often taken.
    /// </summary>
    private static bool TryLeaveDoorway(PlayerMobile bot, Point3D goal, out Point3D side)
    {
        var way = bot.Location;
        side = default;
        var best = int.MaxValue;

        foreach (var d in DoorSides)
        {
            var x = way.X;
            var y = way.Y;
            Movement.Movement.Offset(d, ref x, ref y);
            var dist = BotEconomy.Distance(new Point3D(x, y, way.Z), goal);

            if (dist < best && Movement.Movement.CheckMovement(bot, bot.Map, way, d, out var z))
            {
                side = new Point3D(x, y, z);
                best = dist;
            }
        }

        return best != int.MaxValue;
    }

    /// <summary>
    /// No leg has a path: perhaps a closed door is in the way (the pathfinder treats it as a
    /// wall). Picks the closed door within DoorSearchTiles (of the bot, or of either end for a
    /// goal within twice that) that the bot may open and can walk
    /// up to, on the way to <paramref name="goal"/> (least bot-to-door plus door-to-goal, so
    /// the shop's own door beats a nearer one behind the bot), and the first tile beside it the
    /// bot can get to; at most MaxDoorPathChecks doors are checked, the two halves of a double door
    /// as one, with at most three pathfinder runs each (two for a door in a wall). The door is opened
    /// when the leg is reached.
    /// </summary>
    private bool TryChooseDoorLeg(PlayerMobile bot, Point3D goal, out Point3D leg, out BaseDoor door)
    {
        leg = default;
        door = null;

        var map = bot.Map;

        if (!BotConfig.OpenDoors || map == null || map == Map.Internal)
        {
            return false;
        }

        var from = bot.Location;
        Span<Point3D> tried = stackalloc Point3D[MaxDoorPathChecks];
        Span<Point3D> sides = stackalloc Point3D[2 * DoorSides.Length];

        // A goal near enough: search the doors around both ends, as a shop's outer door can be
        // just out of reach of the bot (an upstairs shop behind a street door and its own).
        var span = BotEconomy.Distance(from, goal);
        var nearGoal = span <= 2 * DoorSearchTiles;
        var center = nearGoal ? new Point3D((from.X + goal.X) / 2, (from.Y + goal.Y) / 2, from.Z) : from;
        var searchTiles = nearGoal ? DoorSearchTiles + (span + 1) / 2 : DoorSearchTiles;

        for (var check = 0; check < MaxDoorPathChecks; check++)
        {
            BaseDoor nearest = null;
            var nearestDist = int.MaxValue;

            foreach (var d in map.GetItemsInRange<BaseDoor>(center, searchTiles))
            {
                var way = BotDoors.Doorway(d);
                var dist = BotEconomy.Distance(from, way) + BotEconomy.Distance(way, goal);

                if (dist < nearestDist && Math.Abs(way.Z - from.Z) <= ArriveZ && !PartOfAny(tried[..check], way) &&
                    (d.Open ? BotDoors.IsCrowded(bot, d) : BotDoors.MayOpen(bot, d) && !StandsOpen(bot, OtherHalf(d))))
                {
                    nearest = d;
                    nearestDist = dist;
                }
            }

            if (nearest == null)
            {
                return false;
            }

            tried[check] = BotDoors.Doorway(nearest);

            // Open, with someone in the way: a wall to the pathfinder, though a bot may walk past them.
            // The way is into the doorway (the pathfinder ignores who stands on the goal), then out of
            // it on the goal's side: a slanting step would end at the frame. Another door would be a
            // detour.
            if (nearest.Open)
            {
                leg = BotDoors.Doorway(nearest);
                door = nearest;
                _legThroughDoor = from.X != leg.X || from.Y != leg.Y
                    ? BotEconomy.Distance(from, leg) <= 1 || new MovementPath(bot, leg).Success
                    : TryLeaveDoorway(bot, goal, out leg);

                if (_legThroughDoor)
                {
                    return true;
                }

                continue;
            }

            // The sides of the door a bot can stand on, nearest the bot first; on a tie the one
            // farther from the goal, which is the outside of a shop. The first it can get to wins.
            var half = OtherHalf(nearest);
            var other = half is { Open: false } && BotDoors.MayOpen(bot, half) ? half : null;
            var count = AddDoorSides(map, nearest, sides, 0);

            if (other != null)
            {
                count = AddDoorSides(map, other, sides, count);
            }

            if (count == 0)
            {
                Watch?.Add($"door at {nearest.Location}: nowhere to stand beside it");
                continue;
            }

            sides[..count].Sort((a, b) =>
                {
                    var c = BotEconomy.Distance(from, a).CompareTo(BotEconomy.Distance(from, b));
                    return c != 0 ? c : BotEconomy.Distance(b, goal).CompareTo(BotEconomy.Distance(a, goal));
                }
            );

            var failed = 0;

            for (var i = 0; i < count; i++)
            {
                var side = sides[i];

                // Next to a side with no path to it (sides[..failed]): there is none to this one either.
                if (NextToAny(sides[..failed], side))
                {
                    continue;
                }

                // MovementPath finds no path to a tile next to the start (nothing to plan): a step does.
                if ((BotEconomy.Distance(from, side) <= 1 && Math.Abs(side.Z - from.Z) <= ArriveZ) ||
                    new MovementPath(bot, side).Success)
                {
                    leg = side;
                    door = other != null && Beside(other.Location, side) ? other : nearest;
                    return true;
                }

                sides[failed++] = side;
            }

            Watch?.Add($"door at {nearest.Location}: no path to any of its {count} sides");
        }

        return false;
    }

    // One step north, east, south or west of each other.
    private static bool Beside(Point3D a, Point3D b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) == 1;

    // Is this doorway one of these, or the other half of one?
    private static bool PartOfAny(ReadOnlySpan<Point3D> doorways, Point3D way)
    {
        foreach (var d in doorways)
        {
            if (Math.Abs(d.Z - way.Z) <= ArriveZ && (d.X == way.X && d.Y == way.Y || Beside(d, way)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool NextToAny(ReadOnlySpan<Point3D> tiles, Point3D p)
    {
        foreach (var t in tiles)
        {
            if (BotEconomy.Distance(t, p) <= 1)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The other half of a double door, open or shut; null for a single one.</summary>
    private static BaseDoor OtherHalf(BaseDoor door)
    {
        var way = BotDoors.Doorway(door);

        // An open door has swung to a tile beside its doorway.
        foreach (var d in door.Map.GetItemsInRange<BaseDoor>(way, 2))
        {
            var next = BotDoors.Doorway(d);

            if (Beside(next, way) && Math.Abs(next.Z - way.Z) <= ArriveZ)
            {
                return d;
            }
        }

        return null;
    }

    // The way through is free already: opening the other half as well leads nowhere new.
    private static bool StandsOpen(PlayerMobile bot, BaseDoor half) => half is { Open: true } && !BotDoors.IsCrowded(bot, half);

    // Adds the tiles beside the door a bot can stand on; returns how many there are now.
    private static int AddDoorSides(Map map, BaseDoor door, Span<Point3D> sides, int count)
    {
        foreach (var d in DoorSides)
        {
            var x = door.X;
            var y = door.Y;
            Movement.Movement.Offset(d, ref x, ref y);

            // Outside a shop door the street is often a step or two below the doorway.
            if (map.CanSpawnMobile(x, y, door.Z - ArriveZ, door.Z + 2, false, false, out var z))
            {
                sides[count++] = new Point3D(x, y, z);
            }
        }

        return count;
    }

    /// <summary>
    /// The next point to walk to. Within BotConfig.WalkLegTiles that is the goal itself.
    /// Farther, it is the first standable spot the pathfinder can reach: WalkLegTiles along the
    /// line to the goal, then turned 30, 60 ... 180 degrees either side, then the same at the
    /// shorter ShortLegTiles lengths. Spots near where earlier legs of this walk started are
    /// skipped, so a bot that turned away doesn't walk straight back. If nothing passes, the
    /// straight leg (and the stuck check) it is. Escape legs come first; on a road graph route
    /// the route's next node stands in for the goal.
    /// </summary>
    private Point3D ChooseLeg(PlayerMobile bot, Point3D goal)
    {
        _doorLeg = null;
        _legThroughDoor = false;
        _legOnRoute = false;

        if (_escapingSight && TryChooseEscapeLeg(bot, goal, out var away))
        {
            AddLegStart(bot.Location);
            return away;
        }

        // The pathfinder found a way to the goal: the leg is the goal, and the path follower walks that way.
        if (_direct)
        {
            return goal;
        }

        // On a route, legs head for its next node instead of the goal, by the same rules.
        if (_route != null)
        {
            _legOnRoute = true;

            if (TryPassRouteObstacle(bot, out var round))
            {
                return round;
            }

            goal = _routeGraph.Point(_route[_routeNext]);
        }

        var from = bot.Location;
        var legTiles = BotConfig.WalkLegTiles;
        var dist = BotEconomy.Distance(from, goal);

        if (legTiles <= 0 || dist <= legTiles)
        {
            // The pathfinder plans around closed doors as if they were walls, so a shop or house
            // behind one has no path: walk to the door and open it, then on to the goal.
            if (dist > 1 && _doorLegs < MaxDoorLegs && !new MovementPath(bot, goal).Success &&
                TryChooseDoorLeg(bot, goal, out var nearDoorLeg, out var nearDoor))
            {
                _doorLeg = nearDoor;
                _doorLegs++;
                LogWalk(bot, $"no path to the goal, walking to the door at {nearDoor.Location}");
                return nearDoorLeg;
            }

            return goal;
        }

        var map = bot.Map;

        // One tile along the line to the goal (in the same tile metric as Distance).
        var ux = (double)(goal.X - from.X) / dist;
        var uy = (double)(goal.Y - from.Y) / dist;
        var uz = (double)(goal.Z - from.Z) / dist;

        // The fallback: the straight leg, snapped to a standable spot if it has one.
        var straight = new Point3D(
            from.X + (int)Math.Round(ux * legTiles),
            from.Y + (int)Math.Round(uy * legTiles),
            from.Z + (int)Math.Round(uz * legTiles)
        );

        var found = false;
        var result = straight;

        for (var l = 0; l <= ShortLegTiles.Length && !found; l++)
        {
            var length = l == 0 ? legTiles : ShortLegTiles[l - 1];

            if (l > 0 && length >= legTiles)
            {
                continue;
            }

            var dx = ux * length;
            var dy = uy * length;
            var z = from.Z + (int)Math.Round(uz * length);

            for (var i = 0; i < LegAngles.Length; i++)
            {
                var a = LegAngles[i] * Math.PI / 180.0;
                var cos = Math.Cos(a);
                var sin = Math.Sin(a);
                var x = from.X + (int)Math.Round(dx * cos - dy * sin);
                var y = from.Y + (int)Math.Round(dx * sin + dy * cos);

                if (!BotPopulator.TryFindSpot(map, x, y, z, 3, out var leg))
                {
                    continue;
                }

                if (l == 0 && i == 0)
                {
                    straight = leg;
                    result = leg;
                }

                // A leg counts as reached within 2 tiles, so a nearer one would not move the bot.
                if (BotEconomy.Distance(from, leg) < 3 || NearEarlierLegStart(leg))
                {
                    continue;
                }

                if (new MovementPath(bot, leg).Success)
                {
                    result = leg;
                    found = true;
                    break;
                }
            }
        }

        if (!found)
        {
            if (_doorLegs < MaxDoorLegs && TryChooseDoorLeg(bot, goal, out var doorLeg, out var door))
            {
                result = doorLeg;
                _doorLeg = door;
                _doorLegs++;
                LogWalk(bot, $"no reachable leg, walking to the door at {door.Location}");
            }
            else
            {
                LogWalk(bot, "no reachable leg, walking straight");
            }
        }

        AddLegStart(from);
        return result;
    }

    private void AddLegStart(Point3D from)
    {
        if (_legStarts.Count >= MaxLegStarts)
        {
            _legStarts.RemoveAt(0);
        }

        _legStarts.Add(from);
    }

    // Walk timeout of a walk with a route: max(walkTimeoutSeconds, walked + RouteSlackMs + steps x RouteMsPerStep).
    private const int RouteSlackMs = 30000;
    private const int RouteMsPerStep = 600;

    // Goals this near are checked with the pathfinder before a route is planned (its search
    // area is 38 tiles across, BitmapAStarAlgorithm).
    private const int DirectPathTiles = 36;

    // A walk whose route search failed searches again after moving this far, at most MaxRouteRetries times.
    private const int RouteRetryTiles = 8;
    private const int MaxRouteRetries = 2;

    /// <summary>
    /// Before a leg is chosen: moves along the current route, or plans one. A walk plans once,
    /// when its goal is more than WalkLegTiles away and the facet has a road graph, and again
    /// after a failed route leg or when the bot is more than two legs off its route. False when
    /// a search is needed but this tick's roadSearchesPerTick are used up.
    /// </summary>
    private bool PrepareRoute(PlayerMobile bot, Point3D goal)
    {
        var legTiles = BotConfig.WalkLegTiles;
        var dist = BotEconomy.Distance(bot.Location, goal);

        if (_route != null)
        {
            AdvanceRoute(bot, goal, legTiles, dist);
        }

        // A goal the pathfinder reaches needs no route: the graph's way round can be many times
        // longer than the streets between. Checked once a walk, when the goal first comes in reach.
        if (!_directTried && !_escapingSight && legTiles > 0 && dist > legTiles && dist <= DirectPathTiles)
        {
            _directTried = true;

            if (new MovementPath(bot, goal).Success)
            {
                ClearRoute();
                _routeTried = true;
                _direct = true;
                LogWalk(bot, "direct path");
                return true;
            }
        }

        // A search from inside a building (doors shut: no road node in reach) can find no route
        // that a search from the street finds: search again once the bot has moved off.
        if (_route == null && _routeFailed && _routeRetries < MaxRouteRetries && !_direct &&
            BotEconomy.Distance(bot.Location, _routeFailedAt) >= RouteRetryTiles)
        {
            _routeFailed = false;
            _routeRetries++;
            _routeTried = false;
            _routeWhy = "retry";
        }

        if (_route != null || _routeTried || _escapingSight || legTiles <= 0 || dist <= legTiles ||
            BotRoads.For(bot.Map) is not { } graph)
        {
            return true;
        }

        if (!BotRoads.TryTakeSearch())
        {
            return false;
        }

        _routeTried = true;
        var why = _routeWhy;
        _routeWhy = "route";
        var plan = BotRoads.Plan(bot, bot.Map, bot.Location, goal);

        switch (plan.Outcome)
        {
            case RouteOutcome.Found:
                {
                    BotStats.Add(BotStat.RoutePlanned);
                    _route = plan.Nodes;
                    _routeGraph = graph;
                    _routeNext = 0;

                    // A route is longer than the straight line, so its walk may take longer: the
                    // time walked so far, plus 30 s, plus RouteMsPerStep for each of its steps.
                    var walkedMs = (long)_walkTicks * BotConfig.ThinkIntervalMs;
                    _walkTimeoutMs = Math.Max(_walkTimeoutMs, walkedMs + RouteSlackMs + (long)plan.Steps * RouteMsPerStep);

                    LogWalk(
                        bot,
                        $"{why}: {plan.Nodes.Length} nodes, {plan.Steps} steps (cost {plan.Cost / 10}), {plan.Expanded} expanded, timeout {_walkTimeoutMs / 1000} s"
                    );
                    AdvanceRoute(bot, goal, legTiles, dist);
                    break;
                }
            case RouteOutcome.DifferentPieces:
                {
                    BotStats.Add(BotStat.RouteFailed);
                    _routeFailed = true;
                    _routeFailedAt = bot.Location;
                    LogWalk(bot, "no route (different pieces)");
                    break;
                }
            default:
                {
                    BotStats.Add(BotStat.RouteFailed);
                    _routeFailed = true;
                    _routeFailedAt = bot.Location;
                    LogWalk(bot, $"no route ({plan.Outcome}, {plan.Expanded} expanded)");
                    break;
                }
        }

        return true;
    }

    /// <summary>
    /// Passes the route nodes the bot has reached, and the next one too when the node after it
    /// is within a leg and the pathfinder reaches it. Ends the route near its end or the goal;
    /// a bot more than two legs from every remaining node replans.
    /// </summary>
    private void AdvanceRoute(PlayerMobile bot, Point3D goal, int legTiles, int goalDist)
    {
        var from = bot.Location;

        if (goalDist <= legTiles)
        {
            ClearRoute();
            return;
        }

        var g = _routeGraph;

        while (_routeNext < _route.Length && BotEconomy.Distance(from, g.Point(_route[_routeNext])) <= 2)
        {
            _routeNext++;
        }

        if (_routeNext >= _route.Length)
        {
            ClearRoute(); // Past the end node: the goal's own legs take over.
            return;
        }

        var nearest = int.MaxValue;

        for (var i = Math.Max(0, _routeNext - 1); i < _route.Length; i++)
        {
            nearest = Math.Min(nearest, BotEconomy.Distance(from, g.Point(_route[i])));
        }

        if (nearest > 2 * legTiles)
        {
            ClearRoute();
            _routeTried = false;
            _routeWhy = "replan";
            LogWalk(bot, "off route, replanning");
            return;
        }

        if (_routeNext + 1 < _route.Length)
        {
            var after = g.Point(_route[_routeNext + 1]);

            if (BotEconomy.Distance(from, after) <= legTiles && new MovementPath(bot, after).Success)
            {
                _routeNext++;
            }
        }
    }

    /// <summary>
    /// Every HeadwayCheckLegs legs: true if the bot is no closer to <paramref name="goal"/> than
    /// at the last check (or the walk's start).
    /// </summary>
    private bool NoHeadway(PlayerMobile bot, Point3D goal)
    {
        if (++_legsSinceCheck < HeadwayCheckLegs)
        {
            return false;
        }

        _legsSinceCheck = 0;
        var dist = BotEconomy.Distance(bot.Location, goal);
        var stalled = dist >= _headwayDist;
        _headwayDist = Math.Min(_headwayDist, dist);

        // A road route goes round lakes and walls, often away from the goal for a while: reaching
        // its next nodes is headway too, and a new (replanned) route gets the benefit of the doubt.
        var routeHeadway = _route != null && (_route != _headwayRoute || _routeNext > _headwayRouteNext);
        _headwayRoute = _route;
        _headwayRouteNext = _routeNext;
        return stalled && !routeHeadway;
    }

    /// <summary>
    /// Can this walk give up on the direct route and just leave sight? Only for a bot a player
    /// sees, on a step that may fast-travel, to a goal far enough to be fast-travelled to.
    /// </summary>
    private bool CanEscapeSight(PlayerMobile bot, Point3D goal) =>
        !_noFastTravel && _escapes < MaxEscapesPerWalk &&
        BotEconomy.Distance(bot.Location, goal) > BotConfig.FarTravelTiles &&
        PlayerSees(bot.Map, bot.Location) &&
        (_escapeGivenUp == null || !InRangeOnline(_escapeGivenUp, bot.Map, bot.Location, BotConfig.PlayerSightRange));

    private void StartEscape(PlayerMobile bot, string result)
    {
        _escapingSight = true;
        _escapeLegs = 0;
        _escapes++;
        TryNearestWatcher(bot.Map, bot.Location, out _escapeFrom);
        LogWalk(bot, result);
    }

    /// <summary>
    /// At the end of each escape leg: a bot still seen after MaxEscapeLegs legs, after
    /// FollowedEscapeLegs with the watcher it fled from still the nearest, or within
    /// farTravelTiles of its goal, stops leaving sight. One nobody sees any more fast-travels at
    /// its next think (StepWalk).
    /// </summary>
    private void CheckEscape(PlayerMobile bot)
    {
        _escapeLegs++;

        if (!TryNearestWatcher(bot.Map, bot.Location, out var watcher))
        {
            return;
        }

        // Escape legs lean toward the goal: this near, a watched bot would not fast-travel anyway.
        if (BotEconomy.Distance(bot.Location, _walkGoal) <= BotConfig.FarTravelTiles)
        {
            StopEscape(bot, "near the goal while leaving sight, walking on");
        }
        else if (_escapeLegs >= FollowedEscapeLegs && watcher == _escapeFrom)
        {
            StopEscape(bot, "followed while leaving sight, walking on");
        }
        else if (_escapeLegs >= MaxEscapeLegs)
        {
            StopEscape(bot, $"still watched after {_escapeLegs} legs leaving sight, walking on");
        }
    }

    /// <summary>
    /// Ends an escape from sight: legs head for the goal again (direct path or road route, as on
    /// any watched walk), and the nearest watcher can't start another escape on this walk while
    /// it sees the bot. Once nobody sees it, it fast-travels as usual.
    /// </summary>
    private void StopEscape(PlayerMobile bot, string result)
    {
        _escapingSight = false;
        _escapeLegs = 0;
        _escapeGivenUp = TryNearestWatcher(bot.Map, bot.Location, out var watcher) ? watcher : _escapeFrom;
        _escapeFrom = null;
        _path = null;

        // The escape took the bot off its way: headway counts from here, earlier leg starts no
        // longer mark the way back, and a direct path or a route is looked for again.
        _legsSinceCheck = 0;
        _headwayDist = BotEconomy.Distance(bot.Location, _walkGoal);
        _headwayRoute = null;
        _legStarts.Clear();
        _directTried = false;

        if (_route == null)
        {
            _routeTried = false;
            _routeFailed = false;
        }

        LogWalk(bot, result);
    }

    /// <summary>
    /// A leg that takes the bot farther from the nearest player who can see it: a reachable
    /// standable spot WalkLegTiles away, turned up to 120 degrees either side of straight away
    /// from that player, then the same at the ShortLegTiles lengths. Of those, spots out of every
    /// player's sight come first, then spots not near where this walk's legs started (not back
    /// the way it came), then the ones nearest <paramref name="goal"/>. Earlier leg starts are
    /// only a preference, so a bot can still back out of a dead end.
    /// </summary>
    private bool TryChooseEscapeLeg(PlayerMobile bot, Point3D goal, out Point3D leg)
    {
        var map = bot.Map;
        var from = bot.Location;

        if (TryNearestPlayer(map, from, BotConfig.PlayerSightRange, out var watcher))
        {
            double ax = from.X - watcher.X;
            double ay = from.Y - watcher.Y;
            var len = Math.Sqrt(ax * ax + ay * ay);

            // Standing on the watcher's tile: any direction is away.
            if (len < 0.5)
            {
                ax = 1;
                ay = 0;
                len = 1;
            }

            ax /= len;
            ay /= len;

            var watcherDist = BotEconomy.Distance(from, watcher);
            Span<Point3D> spots = stackalloc Point3D[EscapeAngles.Length];
            Span<int> scores = stackalloc int[EscapeAngles.Length];

            for (var l = 0; l <= ShortLegTiles.Length; l++)
            {
                var length = l == 0 ? Math.Max(BotConfig.WalkLegTiles, ShortLegTiles[0]) : ShortLegTiles[l - 1];
                var count = 0;

                for (var i = 0; i < EscapeAngles.Length; i++)
                {
                    var a = EscapeAngles[i] * Math.PI / 180.0;
                    var cos = Math.Cos(a);
                    var sin = Math.Sin(a);
                    var x = from.X + (int)Math.Round((ax * cos - ay * sin) * length);
                    var y = from.Y + (int)Math.Round((ax * sin + ay * cos) * length);

                    if (BotPopulator.TryFindSpot(map, x, y, from.Z, 3, out var spot) &&
                        BotEconomy.Distance(from, spot) >= 3 &&
                        BotEconomy.Distance(spot, watcher) > watcherDist)
                    {
                        spots[count] = spot;
                        scores[count] = BotEconomy.Distance(spot, goal) +
                                        (NearEarlierLegStart(spot) ? EscapeBacktrackPenalty : 0) +
                                        (PlayerSees(map, spot) ? EscapeInSightPenalty : 0);
                        count++;
                    }
                }

                // Best score first: the pathfinder checks spots in that order until one is reachable.
                while (count > 0)
                {
                    var best = 0;

                    for (var i = 1; i < count; i++)
                    {
                        if (scores[i] < scores[best])
                        {
                            best = i;
                        }
                    }

                    var candidate = spots[best];
                    count--;
                    spots[best] = spots[count];
                    scores[best] = scores[count];

                    if (new MovementPath(bot, candidate).Success)
                    {
                        leg = candidate;
                        return true;
                    }
                }
            }
        }

        leg = default;
        return false;
    }

    private bool NearEarlierLegStart(Point3D p)
    {
        for (var i = 0; i < _legStarts.Count; i++)
        {
            if (BotEconomy.Distance(_legStarts[i], p) <= BacktrackTiles)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A standable spot 3-6 tiles to the left or right of the current heading.</summary>
    private bool TrySidestep(PlayerMobile bot, out Point3D spot)
    {
        var from = bot.Location;
        double hx = _legTarget.X - from.X;
        double hy = _legTarget.Y - from.Y;
        var len = Math.Sqrt(hx * hx + hy * hy);

        if (len < 0.5)
        {
            spot = default;
            return false;
        }

        var side = Utility.RandomBool() ? 1 : -1;

        for (var i = 0; i < 2; i++, side = -side)
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var tiles = Utility.RandomMinMax(3, 6);
                var x = from.X + (int)Math.Round(-hy / len * tiles * side);
                var y = from.Y + (int)Math.Round(hx / len * tiles * side);

                // At least 3 tiles away: a leg counts as reached within 2, so anything nearer
                // would "arrive" without the bot moving.
                if (BotPopulator.TryFindSpot(bot.Map, x, y, from.Z, 1, out spot) &&
                    BotEconomy.Distance(from, spot) >= 3)
                {
                    return true;
                }
            }
        }

        spot = default;
        return false;
    }

    // ---- Blocked goals ------------------------------------------------------------

    /// <summary>
    /// True if this bot recently gave up on a goal at or near <paramref name="p"/>. Planners
    /// use it to pick another waypoint or spot. Expired entries are dropped here.
    /// </summary>
    public bool IsGoalBlocked(Map map, Point3D p) => IsBlocked(map, p, Serial.Zero);

    /// <summary>
    /// True if this bot recently gave up on a walk to <paramref name="m"/> (an NPC), wherever
    /// it has wandered since, or on a goal near where it stands now.
    /// </summary>
    public bool IsTargetBlocked(Mobile m) => IsBlocked(m.Map, m.Location, m.Serial);

    private bool IsBlocked(Map map, Point3D p, Serial mobile)
    {
        var now = Core.TickCount;
        var blocked = false;

        for (var i = _blocked.Count - 1; i >= 0; i--)
        {
            var b = _blocked[i];

            if (now - b.Until >= 0)
            {
                _blocked.RemoveAt(i);
            }
            else if ((mobile != Serial.Zero && b.Mobile == mobile) ||
                     (b.Map == map && BotEconomy.Distance(b.Point, p) <= BlockedGoalTiles))
            {
                blocked = true;
            }
        }

        return blocked;
    }

    // Seen where it stands or where it is going: it walks, waits and hurries as the players' presence
    // dictates, not as the way does.
    private static bool WatchedAtEitherEnd(PlayerMobile bot, BotStep step) =>
        PlayerSees(bot.Map, bot.Location) || PlayerSees(bot.Map, step.Target);

    /// <summary>
    /// Blocks <paramref name="goal"/>, and the mobile the current step walks to, if any. A shopkeeper is
    /// blocked alone, not what stands around it, and a dungeon's gate with its dungeon;
    /// <paramref name="unreachable"/>: see BlockShopkeeper.
    /// </summary>
    private void BlockGoal(Map map, Point3D goal, bool unreachable = false)
    {
        BotStats.Add(BotStat.GoalBlocked);

        if (_current?.TargetMobile is { } npc && IsShopkeeper(npc))
        {
            BlockShopkeeper(npc, unreachable && !WatchedAtEitherEnd(Body, _current));
            return;
        }

        if (_current?.ToGate == true)
        {
            BlockGate(map, goal, unreachable && !WatchedAtEitherEnd(Body, _current));
            return;
        }

        _blocked.Add(
            new BlockedGoal(
                map,
                goal,
                _current?.TargetMobile?.Serial ?? Serial.Zero,
                Core.TickCount + BotConfig.WalkBlockMinutes * 60000L
            )
        );
    }

    private void LogWalk(PlayerMobile bot, string result)
    {
        Watch?.Add($"walk: {result}");

        if (!BotConfig.WalkLog)
        {
            return;
        }

        if (_hasWalk)
        {
            logger.Information(
                "Shardfolk walk: {Name} {Result} ({Activity}): {From} -> {Goal}, {Legs} legs, {Seconds:F1}s, now at {Location}",
                Profile.Name, result, Activity, _walkFrom, _walkGoal, _walkLegs, (Core.TickCount - _walkStartedAt) / 1000.0, bot.Location
            );
        }
        else
        {
            logger.Information("Shardfolk walk: {Name} {Result} at {Location}", Profile.Name, result, bot.Location);
        }
    }

    // ---- Queries (never iterate World.Mobiles) --------------------------------------
    // Player checks go through BotManager.OnlinePlayers, not a range scan: there are few
    // players and many bots, so a short list beats walking map sectors full of bots.

    /// <summary>Could a real player see this spot (one within BotConfig.PlayerSightRange)?</summary>
    internal static bool PlayerSees(Map map, Point3D location) => PlayersWithin(map, location, BotConfig.PlayerSightRange);

    /// <summary>
    /// Is <paramref name="m"/> a real player (one with a client) on <paramref name="map"/>
    /// within <paramref name="range"/> tiles of <paramref name="location"/>? The same square
    /// that map.GetMobilesInRange covers.
    /// </summary>
    private static bool InRangeOnline(PlayerMobile m, Map map, Point3D location, int range) =>
        m.NetState != null && !m.Deleted && m.Map == map && BotEconomy.Distance(location, m.Location) <= Math.Max(0, range);

    /// <summary>Where the nearest real player within <paramref name="range"/> tiles of this spot stands.</summary>
    private static bool TryNearestPlayer(Map map, Point3D location, int range, out Point3D player)
    {
        var found = TryNearestPlayerMobile(map, location, range, out var m);
        player = found ? m.Location : default;
        return found;
    }

    /// <summary>The nearest real player who sees this spot (within playerSightRange).</summary>
    private static bool TryNearestWatcher(Map map, Point3D location, out PlayerMobile player) =>
        TryNearestPlayerMobile(map, location, BotConfig.PlayerSightRange, out player);

    /// <summary>The nearest real player within <paramref name="range"/> tiles of this spot.</summary>
    internal static bool TryNearestPlayerMobile(Map map, Point3D location, int range, out PlayerMobile player)
    {
        player = null;

        if (map == null || map == Map.Internal)
        {
            return false;
        }

        var best = int.MaxValue;

        foreach (var m in BotManager.OnlinePlayers)
        {
            if (!InRangeOnline(m, map, location, range))
            {
                continue;
            }

            var d = BotEconomy.Distance(location, m.Location);

            if (d < best)
            {
                best = d;
                player = m;
            }
        }

        return player != null;
    }

    /// <summary>Is a real player (one with a client) within <paramref name="range"/> tiles of this spot?</summary>
    /// <summary>
    /// Is a player character (not staff) within sight of this spot? Watched hunting starts only
    /// for one: staff checking on a bot do not set it fighting.
    /// </summary>
    internal static bool PlayerCharacterSees(Map map, Point3D location)
    {
        if (map == null || map == Map.Internal)
        {
            return false;
        }

        foreach (var m in BotManager.OnlinePlayers)
        {
            if (m.AccessLevel == AccessLevel.Player && InRangeOnline(m, map, location, BotConfig.PlayerSightRange))
            {
                return true;
            }
        }

        return false;
    }

    private static bool PlayersWithin(Map map, Point3D location, int range)
    {
        if (map == null || map == Map.Internal)
        {
            return false;
        }

        foreach (var m in BotManager.OnlinePlayers)
        {
            if (InRangeOnline(m, map, location, range))
            {
                return true;
            }
        }

        return false;
    }

    // ---- Idle life ----------------------------------------------------------------

    /// <summary>
    /// A waiting bot (standing around, a deferred rescue, a watched goal) that a player can see
    /// does one small thing every IdleMinMs-IdleMaxMs: turn, glance at a player, shuffle a tile,
    /// bow or salute, or rarely a text emote. <paramref name="inPlace"/> = never shuffle (a
    /// rescue is waiting to move the bot). Costs one bool check for a bot no player is near.
    /// </summary>
    private void IdleLife(PlayerMobile bot, bool inPlace)
    {
        if (!BotConfig.IdleLife || !_playersNear)
        {
            return;
        }

        var now = Core.TickCount;

        if (!_idleAnchored)
        {
            _idleAnchored = true;
            _idleAnchor = bot.Location;
            _nextIdleAt = now + Utility.RandomMinMax(IdleMinMs, IdleMaxMs);
            _nextIdleSightCheck = now;
        }

        if (now - _nextIdleAt < 0)
        {
            return;
        }

        if (now - _nextIdleSightCheck >= 0)
        {
            _nextIdleSightCheck = now + IdleSightCheckMs;
            _idleSeen = PlayerSees(bot.Map, bot.Location);
        }

        if (!_idleSeen)
        {
            return;
        }

        _nextIdleAt = now + Utility.RandomMinMax(IdleMinMs, IdleMaxMs);

        // Percent at Chattiness 100, so 10000 = 100% x 100.
        if (BotConfig.IdleEmotePercent > 0 && Utility.Random(10000) < BotConfig.IdleEmotePercent * Profile.Chattiness)
        {
            bot.Emote(BotAddons.CannedLine(this, BotLineKind.Emote) ?? IdleEmotes[Utility.Random(IdleEmotes.Length)]);
            return;
        }

        var roll = Utility.Random(100);

        if (roll < 35 && TryNearestPlayer(bot.Map, bot.Location, GlanceTiles, out var player))
        {
            bot.Direction = bot.GetDirectionTo(player);

            // Bow (32) or salute (33): what ModernUO plays when a player bows or salutes (Misc/Animations.cs).
            if (roll < 10 && !bot.Mounted && bot.Body.IsHuman)
            {
                bot.Animate(Utility.RandomBool() ? 32 : 33, 5, 1, true, false, 0);
            }

            return;
        }

        // A bot in a hangout group talks with its group: it mostly faces a mate, and never
        // shuffles out of the group (its tile was picked to join one or keep the gap to others).
        if (BotConfig.SpotSpread && BotSpots.TryGetHeld(Profile.Serial, out var held) && held.Kind == SpotKind.Hangout)
        {
            if (roll < 85 && BotSpots.GroupMate(bot.Map, bot.Location, bot) is { } mate)
            {
                bot.Direction = bot.GetDirectionTo(mate);
                return;
            }

            inPlace = true;
        }

        if (roll < 60 && !inPlace && TryShuffle(bot))
        {
            return;
        }

        bot.Direction = (Direction)(((int)(bot.Direction & Direction.Mask) + 1 + Utility.Random(7)) & 7);
    }

    /// <summary>
    /// Steps one tile in a random direction that stays within idleWanderTiles of the wait's start
    /// and changes Z by at most IdleMaxStepZ. With spotSpread on, only onto a tile no mobile
    /// stands on and no other bot has claimed, and for a bot holding a spot only within its
    /// ring; the claim moves with it.
    /// </summary>
    private bool TryShuffle(PlayerMobile bot)
    {
        var map = bot.Map;

        if (map == null || map == Map.Internal || BotConfig.IdleWanderTiles <= 0)
        {
            return false;
        }

        var spread = BotConfig.SpotSpread;
        var serial = Profile.Serial;
        var holds = spread && BotSpots.TryGetHeld(serial, out var held) && held.Map == map ? held : default;
        var first = Utility.Random(8);

        for (var i = 0; i < 8; i++)
        {
            var d = (Direction)((first + i) & 7);
            var x = bot.X;
            var y = bot.Y;
            Movement.Movement.Offset(d, ref x, ref y);

            if (Math.Max(Math.Abs(x - _idleAnchor.X), Math.Abs(y - _idleAnchor.Y)) > BotConfig.IdleWanderTiles ||
                !Movement.Movement.CheckMovement(bot, map, bot.Location, d, out var z) ||
                Math.Abs(z - bot.Z) > IdleMaxStepZ)
            {
                continue;
            }

            var to = new Point3D(x, y, z);

            if (spread && (!BotSpots.IsFree(map, to, serial, bot) ||
                           holds.Map != null && !BotSpots.InRing(map, holds.Anchor, holds.Kind, to)))
            {
                continue;
            }

            // Move only steps when the bot already faces that way; otherwise it just turns.
            bot.Direction = d;

            if (bot.Move(d))
            {
                if (holds.Map != null)
                {
                    BotSpots.Claim(serial, map, bot.Location, holds.Anchor, holds.Kind);
                }

                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A standing or working bot greets the first player within greetRange it hasn't greeted
    /// within greetRepeatMinutes, if no bot greeted that player within greetCooldownSeconds and
    /// its Chattiness roll passes. An add-on may have it keep silent, or step away from the player instead
    /// (<see cref="IBotAddon.Welcome"/>). Checks every GreetCheckMs; one bool check for a bot no player is near.
    /// </summary>
    private void TryGreet(PlayerMobile bot)
    {
        if (!BotConfig.IdleLife || !_playersNear)
        {
            return;
        }

        var now = Core.TickCount;

        if (now - _nextGreetCheck < 0 || now - _nextReplyAt < 0)
        {
            return;
        }

        _nextGreetCheck = now + GreetCheckMs;

        var map = bot.Map;

        if (map == null || map == Map.Internal)
        {
            return;
        }

        foreach (var m in BotManager.OnlinePlayers)
        {
            if (!InRangeOnline(m, map, bot.Location, BotConfig.GreetRange) || !m.Alive || m.Hidden || IsAvoiding(m))
            {
                continue;
            }

            // Greeted before or not, it steps away from a player it fears; the rest is for a new face.
            var greeted = WasGreeted(m.Serial, now);

            if (greeted && now - _nextStepAway < 0)
            {
                continue;
            }

            var welcome = BotAddons.Welcome(this, m);

            if (greeted && welcome != BotWelcome.StepAway || !bot.CanSee(m) || !bot.InLOS(m))
            {
                continue;
            }

            if (welcome == BotWelcome.StepAway && TryStepAway(m, now))
            {
                return;
            }

            if (greeted)
            {
                continue;
            }

            if (welcome != BotWelcome.Greet)
            {
                MarkGreeted(m.Serial, now);
                continue;
            }

            if (!BotManager.TryClaimGreeting(m))
            {
                continue;
            }

            // Marked either way, so a failed roll isn't retried every GreetCheckMs.
            MarkGreeted(m.Serial, now);

            if (RollGreeting())
            {
                Greet(bot, m);
            }

            return;
        }
    }

    // A bot steps away from someone at most this often, and leaves them alone for as long.
    private const int StepAwayGapMs = 30 * 60 * 1000;

    // Looking for a way off is a path search: not again at every greet check when there is none.
    private const int StepAwayRetryMs = 60 * 1000;

    private long _nextStepAway;

    /// <summary>
    /// Walks off from <paramref name="player"/>, once in StepAwayGapMs. Never from a fight, a trade or an
    /// add-on's control (<see cref="BusyWith"/>), nor from what it is doing for, or saying to, another player.
    /// </summary>
    internal bool TryStepAway(PlayerMobile player, long now)
    {
        if (now - _nextStepAway < 0 || BusyWith != null || _request != null || IsHolding)
        {
            return false;
        }

        var left = StartMoveOn(player, StepAwayGapMs, "steps away from");
        _nextStepAway = now + (left ? StepAwayGapMs : StepAwayRetryMs);
        return left;
    }

    private void Greet(PlayerMobile bot, PlayerMobile player)
    {
        BotStats.Add(BotStat.Greeting);
        Watch?.Add($"greets {player.Name}");
        var line = AddonGreeting(player);

        if (line == null)
        {
            var greeting = BotAddons.CannedLine(this, BotLineKind.Greeting) ?? GreetingReplies[Utility.Random(GreetingReplies.Length)];
            var name = player.Name ?? "";
            var space = name.IndexOf(' ');
            line = Utility.Random(100) < 40 && name.Length > 0
                ? $"{greeting} {(space > 0 ? name[..space] : name)}"
                : greeting;
        }

        FaceToward(bot, player);
        BotManager.NoteAnswer(player, bot);

        // Same typing delay as a reply. The reply cooldown only covers the typing, so the bot is
        // free to answer whatever the player says back.
        var delayMs = Math.Min(line.Length * BotConfig.TypingMsPerChar, 6000);
        _nextReplyAt = Core.TickCount + delayMs;

        Timer.StartTimer(TimeSpan.FromMilliseconds(delayMs), () =>
        {
            if (!bot.Deleted && bot.Alive)
            {
                bot.Say(line);
                RestoreWorkFacing(bot);
            }
        });
    }

    private bool WasGreeted(Serial player, long now)
    {
        if (_greeted == null)
        {
            return false;
        }

        for (var i = 0; i < _greeted.Length; i++)
        {
            if (_greeted[i].Player == player && now - _greeted[i].Until < 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Records a greeting, reusing an expired slot, else the one that expires soonest.</summary>
    private void MarkGreeted(Serial player, long now)
    {
        _greeted ??= new (Serial, long)[MaxGreeted];

        var slot = 0;

        for (var i = 0; i < _greeted.Length; i++)
        {
            if (_greeted[i].Player == player || now - _greeted[i].Until >= 0)
            {
                slot = i;
                break;
            }

            if (_greeted[i].Until - _greeted[slot].Until < 0)
            {
                slot = i;
            }
        }

        _greeted[slot] = (player, now + BotConfig.GreetRepeatMinutes * 60000L);
    }

    /// <summary>Turns the bot to <paramref name="target"/>; during a Work step, remembers the work direction for RestoreWorkFacing.</summary>
    private void FaceToward(PlayerMobile bot, Mobile target)
    {
        if (_current?.Kind == StepKind.Work && _faceBackStep != _current)
        {
            _faceBackStep = _current;
            _faceBackDir = bot.Direction & Direction.Mask;
        }

        bot.Direction = bot.GetDirectionTo(target);
    }

    /// <summary>After a reply or greeting: back to the work direction, if the same Work step is still running.</summary>
    private void RestoreWorkFacing(PlayerMobile bot)
    {
        if (_faceBackStep == null)
        {
            return;
        }

        if (_faceBackStep == _current)
        {
            bot.Direction = _faceBackDir;
        }

        _faceBackStep = null;
    }

    private string AddonGreeting(PlayerMobile player)
    {
        foreach (var addon in BotAddons.All)
        {
            if (addon.Greeting(this, player) is { Length: > 0 } line)
            {
                return line;
            }
        }

        return null;
    }

    /// <summary>
    /// True if the bot is online and alive and just waiting: not walking, working, fighting,
    /// fleeing, travelling, paused, under an add-on's control, or typing a reply.
    /// </summary>
    public bool IsIdle =>
        _fight == null && !IsControlled && _request == null && CurrentActivity == BotActivity.Waiting && Core.TickCount - _nextReplyAt >= 0 &&
        Body is { Deleted: false, Alive: true } body && body.Map != null && body.Map != Map.Internal;

    /// <summary>
    /// Says <paramref name="line"/> after the normal typing delay, facing
    /// <paramref name="face"/> if given, then back to its work facing; <paramref name="said"/>
    /// runs once it is said (not if the bot died or was deleted meanwhile, or <paramref name="stillWanted"/>
    /// says no when the typing is done). Unless <paramref name="holdReplies"/> is false, the bot answers
    /// no player while it types. Returns the delay in ms. Game loop.
    /// </summary>
    public int SayTyped(string line, Mobile face = null, Action said = null, Func<bool> stillWanted = null, bool holdReplies = true)
    {
        var bot = Body;

        if (bot == null || string.IsNullOrEmpty(line))
        {
            return 0;
        }

        if (face != null && !IsControlled)
        {
            FaceToward(bot, face);
        }

        var delayMs = Math.Min(line.Length * BotConfig.TypingMsPerChar, 6000);

        if (holdReplies && Core.TickCount + delayMs - _nextReplyAt > 0)
        {
            _nextReplyAt = Core.TickCount + delayMs;
        }

        Timer.StartTimer(TimeSpan.FromMilliseconds(delayMs), () =>
        {
            if (!bot.Deleted && bot.Alive && stillWanted?.Invoke() != false)
            {
                bot.Say(line);
                RestoreWorkFacing(bot);
                said?.Invoke();
            }
        });

        return delayMs;
    }

    // How far a bot looks for a waypoint marked dangerous to talk about.
    private const int FactsDangerRange = 300;

    /// <summary>What the bot knows right now, as plain strings (see <see cref="BotFacts"/>). Game loop.</summary>
    public BotFacts Facts()
    {
        var bot = Body;
        var map = bot?.Map;
        var sellsType = SellsType();
        var sells = sellsType == null ? null : sellsType == typeof(IronIngot) ? "iron ingots" : BotPrompt.Words(sellsType.Name);
        var wants = Profile.WantList.Count > 0 ? Profile.WantList[Utility.Random(Profile.WantList.Count)] : null;
        string priceItem = null;
        var price = 0;

        foreach (var type in new[] { sellsType, wants == null ? null : AssemblyHandler.FindTypeByName(wants) })
        {
            if (type != null && BotPrices.TryGetNpcPrice(type, out var p) && p > 0)
            {
                priceItem = type == typeof(IronIngot) ? "iron ingots" : BotPrompt.Words(type.Name);
                price = p;
                break;
            }
        }

        return new BotFacts(
            Profile.Name,
            BotCrafting.JobLabel(Profile),
            Activity,
            BotRhythm.TimeOfDay(BotRhythm.HourNow()),
            BotPlaces.NameOf(bot?.Region),
            bot == null ? null : NearestWaypointLabel(bot),
            sells,
            wants == null ? null : BotPrompt.Words(wants),
            priceItem,
            price,
            bot == null || map == null || map == Map.Internal ? null : BotDanger.NearestMarkedLabel(map, bot.Location, FactsDangerRange),
            BotPrompt.LatestDeath(Profile.Memory)
        )
        {
            News = bot == null ? null :
                !BotConfig.Rumours ? BotNews.Latest(map, bot.Location, notAbout: Profile.Serial)?.Text :
                BotRumours.Latest(this) is { } rumour ? BotRumours.TextFor(rumour) : null
        };
    }

    // ---- Chat ---------------------------------------------------------------------

    /// <summary>
    /// Could this bot answer <paramref name="speaker"/> now: alive, not the speaker, and off
    /// its reply cooldown. Game thread.
    /// </summary>
    public bool CanReply(Mobile speaker)
    {
        var bot = Body;
        return bot is { Deleted: false, Alive: true } && speaker != bot && Core.TickCount - _nextReplyAt >= 0;
    }

    /// <summary>True while it has stopped its errand to talk with a player (chatHoldSeconds).</summary>
    public bool IsHolding => _holdFor != Serial.MinusOne;

    /// <summary>The player it is holding for, or Serial.MinusOne.</summary>
    internal Serial HoldingFor => _holdFor;

    /// <summary>
    /// A conversation hold is allowed: on, a real player (not a bot), and the bot is not fighting,
    /// fleeing, under an add-on's control, on a request (which decides itself where the bot stands), or
    /// following that player as its companion.
    /// </summary>
    private bool CanHoldFor(PlayerMobile bot, Mobile speaker) =>
        BotConfig.ChatHoldSeconds > 0 && speaker is PlayerMobile && !BotManager.IsBot(speaker) && _fight == null && _request == null &&
        _current?.Flee != true && !IsControlled && bot.Combatant == null && !BotAddons.FollowsPlayer(this, speaker);

    /// <summary>
    /// Answering <paramref name="speaker"/>: stops for them. <paramref name="addressed"/> (named, or
    /// their conversation partner) holds until chatHoldSeconds after this line; any answer holds at
    /// least until its reply is said. Returns true if it is holding for this speaker.
    /// </summary>
    private bool TryStartHold(PlayerMobile bot, Mobile speaker, bool addressed)
    {
        if (bot == null || !CanHoldFor(bot, speaker))
        {
            return false;
        }

        var now = Core.TickCount;

        // Stopped for someone else: keep that hold, only wait to say this answer.
        if (IsHolding && _holdFor != speaker.Serial && !addressed)
        {
            _replyPending = true;
            _replyPendingCap = now + ReplyPendingCapMs;
            return false;
        }

        if (_holdFor != speaker.Serial)
        {
            if (!IsHolding)
            {
                _holdStartedAt = now;
            }

            _holdFor = speaker.Serial;
            _holdUntil = now;
            Watch?.Add($"holding for {speaker.Name}");
        }

        if (addressed)
        {
            _holdUntil = now + BotConfig.ChatHoldSeconds * 1000L;
        }

        _replyPending = true;
        _replyPendingCap = now + ReplyPendingCapMs;
        return true;
    }

    /// <summary>
    /// One think of a conversation hold: true while it holds (it stands, facing the player);
    /// false once the hold is over (quiet for chatHoldSeconds with its reply said, the player out
    /// of hearing range or gone, or a fight, flee or control took over), and the plan resumes.
    /// </summary>
    internal bool TickHold(PlayerMobile bot)
    {
        if (!IsHolding)
        {
            return false;
        }

        var now = Core.TickCount;
        var speaker = World.FindMobile(_holdFor);
        var pending = _replyPending && now - _replyPendingCap < 0;

        var over = speaker is not { Deleted: false } || !CanHoldFor(bot, speaker) ? "can't hold" :
            speaker.Map != bot.Map || !bot.InRange(speaker.Location, BotConfig.HearingRange) ? "out of hearing" :
            !pending && now - _holdUntil >= 0 ? "quiet" : null;

        if (over != null)
        {
            EndHold(bot, over);
            return false;
        }

        var facing = bot.GetDirectionTo(speaker);

        if ((bot.Direction & Direction.Mask) != facing)
        {
            bot.Direction = facing;
        }

        return true;
    }

    /// <summary>Tests only: its reply has been said (the typing timer does not run in tests).</summary>
    internal void ReplySaidForTests() => _replyPending = false;

    /// <summary>Tests only: chatHoldSeconds have passed since the player's last line.</summary>
    internal void ExpireHoldForTests() => _holdUntil = Core.TickCount - 1;

    private void EndHold(PlayerMobile bot, string why)
    {
        _holdFor = Serial.MinusOne;
        _replyPending = false;

        // The errand picks up where it stopped: a step's time does not run while held, and a walk
        // starts afresh from here (its timeouts and path were for where it stood before).
        var held = Core.TickCount - _holdStartedAt;
        _stepStart += held;
        _nextWorkTick += held;

        if (_current?.Kind == StepKind.Walk)
        {
            ResetWalk();
        }

        RestoreWorkFacing(bot);
        Watch?.Add($"hold over ({why})");
    }

    /// <summary>One roll against this bot's Chattiness: true = it feels like talking.</summary>
    public bool RollChattiness() => Utility.Random(100) < Profile.Chattiness;

    /// <summary>One roll to greet a player who came close: its Chattiness, tuned by add-ons (BotKnob.GreetChance).</summary>
    private bool RollGreeting() => Utility.Random(100) < BotAddons.Tune(this, BotKnob.GreetChance, Profile.Chattiness);

    /// <summary>
    /// Heard <paramref name="text"/> on its own (the party add-on's path; BotManager.OnSpeech
    /// picks one bot per spoken line instead): answers if named, otherwise if its Chattiness
    /// roll passes. Game thread.
    /// </summary>
    public void OnHeard(Mobile speaker, string text)
    {
        if (CanReply(speaker) && (BotChat.IsNamed(text, Profile.Name) || RollChattiness()))
        {
            Answer(speaker, text);
        }
    }

    /// <summary>
    /// Answers <paramref name="text"/> from <paramref name="speaker"/>: starts the reply
    /// cooldown and asks the LLM (a canned line if there is no usable reply). The caller has
    /// checked CanReply. Game thread.
    /// </summary>
    public void Answer(Mobile speaker, string text)
    {
        var bot = Body;

        // Before NoteAnswer, which makes every answering bot the player's partner.
        var addressed = BotChat.IsNamed(text, Profile.Name) || BotManager.IsTalkingWith(speaker, bot);

        _nextReplyAt = Core.TickCount + BotConfig.ReplyCooldownSeconds * 1000L;
        BotManager.NoteAnswer(speaker, bot);
        BotStats.Add(BotStat.ChatAnswered);
        Watch?.Add($"heard {speaker.Name}: {text}");

        var holding = TryStartHold(bot, speaker, addressed);

        // Party companions keep facing where their add-on points them.
        if (!IsControlled && (holding || _current?.Kind != StepKind.Walk))
        {
            FaceToward(bot, speaker);
        }

        var user = $"{speaker.Name} says: {text}";
        var botSerial = bot.Serial;
        var speakerSerial = speaker.Serial;

        // "Where is Minoc bank?": an instant answer from what the bot knows, no LLM.
        if (BotWhere.TryAnswer(speaker, text, out var where))
        {
            BotStats.Add(BotStat.WhereAnswered);
            Say(bot, speakerSerial, user, where, false);
            return;
        }

        // Capture plain strings NOW, on the game thread. The LLM call must not read game state.
        var system = BuildSystemPrompt(bot, speaker);
        var history = BotChatHistory.Get(botSerial.Value, speakerSerial.Value, Core.TickCount);

        var promises = PromisesTo(speaker);

        BotLlm.RequestReply(
            system,
            history,
            user,
            bot.Name,
            speaker.Name,
            promises,
            reply => DeliverReply(botSerial, speakerSerial, text, reply, BotLlm.LastOutcome == BotLlm.PromiseOutcome)
        );
    }

    /// <summary>
    /// Asks the LLM to say <paramref name="meaning"/> to <paramref name="listener"/> in this bot's
    /// own voice (its usual system prompt, add-ons' prompt text included), after
    /// <paramref name="situation"/> (e.g. "Ann says: wts 50 boards"). <paramref name="onReply"/>
    /// runs on the game thread with (line, outcome, raw): the line through the usual reply filter,
    /// or null with the outcome saying why ("llm off", "backing off", "busy", "timeout", "failed",
    /// "filtered", "cancelled", "echo" = it only repeated the situation); outcome "ok" with a line.
    /// raw is the LLM's text before the filter. Checking that the line still means
    /// <paramref name="meaning"/> is the caller's job. Game thread.
    /// </summary>
    public void RequestPhrasing(Mobile listener, string situation, string meaning, Action<string, string, string> onReply)
    {
        if (!BotConfig.LlmEnabled)
        {
            onReply(null, "llm off", null);
            return;
        }

        if (BotLlm.BackoffSecondsLeft > 0)
        {
            onReply(null, "backing off", null);
            return;
        }

        if (Body is not { Deleted: false } bot || listener == null || string.IsNullOrWhiteSpace(meaning))
        {
            onReply(null, "failed", null);
            return;
        }

        var system = BuildSystemPrompt(bot, listener);
        var user = PhrasingPrompt(bot.Name, listener.Name, situation, meaning);

        // The caller phrases an action it has decided on (a Market offer): no promise check.
        BotLlm.RequestReply(
            system,
            Array.Empty<BotChatHistory.Exchange>(),
            user,
            bot.Name,
            listener.Name,
            PromiseCheck.Off,
            reply =>
            {
                var outcome = BotLlm.LastOutcome ?? "failed";
                var raw = BotLlm.LastRaw;

                if (reply != null && BotChat.SameLine(reply, situation))
                {
                    onReply(null, "echo", raw);
                }
                else
                {
                    onReply(reply, reply != null ? "ok" : outcome == "ok" ? "filtered" : outcome, raw);
                }
            }
        );
    }

    /// <summary>
    /// The user message of a phrasing request. Small models otherwise answer about the task
    /// ("Let me play Lacey's role:") instead of speaking, so it names who speaks to whom and
    /// asks for the spoken words only.
    /// </summary>
    internal static string PhrasingPrompt(string botName, string listenerName, string situation, string meaning) =>
        $"{situation}\nYou are {botName}, speaking to {listenerName}. Say this to them in one short line, in your own " +
        $"words and your own manner (not word for word), keeping every number exactly as written: \"{meaning}\"\n" +
        $"Answer with only the words {botName} says aloud: no narration, no actions, no notes about roles or " +
        "responses, nothing before or after the line.";

    /// <summary>A canned line that fits what <paramref name="heard"/> is about.</summary>
    private string CannedReply(string heard)
    {
        // A request the bot does not act on ("follow me", "sell me ore") gets a polite no: a general
        // line such as "aye" would sound like a yes.
        if (BotChat.IsRequest(heard))
        {
            return DeclineLine();
        }

        var topic = BotChat.Classify(heard);

        BotLineKind? kind = topic switch
        {
            ChatTopic.Greeting => BotLineKind.Greeting,
            ChatTopic.Thanks   => BotLineKind.Thanks,
            ChatTopic.Farewell => BotLineKind.Farewell,
            ChatTopic.General  => BotLineKind.General,
            _                  => null
        };

        if (kind is { } k && BotAddons.CannedLine(this, k) is { } addonLine)
        {
            return FillCanned(addonLine);
        }

        var lines = topic switch
        {
            ChatTopic.Greeting => GreetingReplies,
            ChatTopic.Thanks   => ThanksReplies,
            ChatTopic.Farewell => FarewellReplies,
            ChatTopic.Trade    => TradeReplies,
            ChatTopic.Question => QuestionReplies,
            _                  => GeneralReplies
        };

        return FillCanned(lines[Utility.Random(lines.Length)]);
    }

    /// <summary>A neutral line or a polite no (an add-on's, in the bot's manner, else the core's). Never an agreement.</summary>
    internal string DeclineLine() =>
        FillCanned(BotAddons.CannedLine(this, BotLineKind.Decline) ?? DeclineReplies[Utility.Random(DeclineReplies.Length)]);

    // {0} = what the bot is doing, {1} = its trade. A line with a stray brace is said as it is.
    private string FillCanned(string line)
    {
        if (!line.Contains('{'))
        {
            return line;
        }

        try
        {
            return string.Format(line, Activity, BotCrafting.JobLabel(Profile));
        }
        catch (FormatException)
        {
            return line;
        }
    }

    // What the bot may say it does for this player: only what it is doing (a request, a companion and its master).
    private PromiseCheck PromisesTo(Mobile speaker) =>
        _request is { } request && request.Player == speaker
            ? request.Kind == BotRequestKind.Guide ? PromiseCheck.AllowLead : PromiseCheck.AllowFollow
            : BotAddons.FollowsPlayer(this, speaker) ? PromiseCheck.AllowFollow : PromiseCheck.All;

    /// <summary>Back on the game thread. Re-check everything: the world has moved on.</summary>
    private void DeliverReply(Serial botSerial, Serial speakerSerial, string heard, string reply, bool droppedPromise)
    {
        var bot = World.FindMobile(botSerial) as PlayerMobile;

        if (bot == null || bot.Deleted || !bot.Alive)
        {
            return;
        }

        // A model that echoes the player sounds like a parrot.
        if (BotChat.SameLine(reply, heard))
        {
            logger.Debug("LLM reply rejected (echoes the player): {Text}", reply);
            BotStats.Add(BotStat.LlmFiltered);
            reply = null;
        }

        var speaker = World.FindMobile(speakerSerial);

        // The walk it was asked about may have ended while the model was thinking.
        if (reply != null && BotLlm.IsPromise(reply, PromisesTo(speaker)))
        {
            BotStats.Add(BotStat.LlmFiltered);
            Watch?.Add($"reply dropped (an empty promise): {reply}");
            reply = null;
            droppedPromise = true;
        }

        if (reply != null && BotAddons.RejectReply(this, speaker, reply) is { } why)
        {
            logger.Debug("LLM reply rejected ({Why}): {Text}", why, reply);
            BotStats.Add(BotStat.LlmFiltered);
            Watch?.Add($"reply dropped ({why}): {reply}");
            reply = null;
            droppedPromise = true;
        }

        // LLM failed, timed out or its reply was dropped -> a canned line so the bot isn't silent.
        var canned = reply == null;

        if (canned)
        {
            BotStats.Add(BotStat.CannedReply);
            reply = droppedPromise ? DeclineLine() : CannedReply(heard);
        }

        Say(bot, speakerSerial, speaker != null ? $"{speaker.Name} says: {heard}" : heard, reply, canned);
    }

    /// <summary>
    /// Says <paramref name="reply"/> after a typing delay, keeps the exchange in the chat history
    /// (so a follow-up question makes sense) and a short memory note.
    /// </summary>
    private void Say(PlayerMobile bot, Serial speakerSerial, string heard, string reply, bool canned)
    {
        Watch?.Add($"says{(canned ? " (canned)" : "")}: {reply}");
        BotChatHistory.Add(bot.Serial.Value, speakerSerial.Value, heard, reply, Core.TickCount);

        // Fake typing time so the answer isn't instant.
        var delay = TimeSpan.FromMilliseconds(Math.Min(reply.Length * BotConfig.TypingMsPerChar, 6000));

        Timer.StartTimer(delay, () =>
        {
            _replyPending = false;

            if (!bot.Deleted && bot.Alive)
            {
                bot.Say(reply);

                if (!IsHolding)
                {
                    RestoreWorkFacing(bot);
                }
            }
        });

        var speaker = World.FindMobile(speakerSerial);

        if (speaker != null)
        {
            foreach (var addon in BotAddons.All)
            {
                addon.OnAnswered(this, speaker, heard, reply);
            }
        }

        // Short memory note so later conversations can refer back to this one, unless an
        // add-on keeps its own notes about players.
        if (speaker != null && !BotAddons.PlayerNotesTaken)
        {
            Profile.Remember($"Talked with {speaker.Name}.");
        }
    }

    // How far a bot looks for a named waypoint to say it is near (the prompt's context line).
    private const int PromptWaypointRange = 60;

    /// <summary>
    /// The system prompt (BotPrompt): the world note and rules, its persona and trade, then one
    /// context line (time of day on the rhythm clock, place and nearest named waypoint, what it
    /// is doing, one thing it sells and one it wants, its latest death) and its memory notes.
    /// Game thread: everything is captured as plain strings here.
    /// </summary>
    private string BuildSystemPrompt(PlayerMobile bot, Mobile speaker)
    {
        List<string> extra = null;

        foreach (var addon in BotAddons.All)
        {
            if (addon.PromptExtra(this, speaker) is { Length: > 0 } text)
            {
                (extra ??= new List<string>()).Add(text);
            }
        }

        var parts = new BotPrompt.Parts
        {
            WorldNote = BotConfig.LlmWorldNote,
            Name = Profile.Name,
            Persona = Profile.Persona,
            Job = BotCrafting.JobLabel(Profile),
            TimeOfDay = BotRhythm.TimeOfDay(BotRhythm.HourNow()),
            Place = BotPlaces.NameOf(bot.Region),
            NearWaypoint = NearestWaypointLabel(bot),
            Activity = Activity,
            Sells = SellsSomething(),
            Wants = Profile.WantList.Count > 0 ? BotPrompt.Words(Profile.WantList[Utility.Random(Profile.WantList.Count)]) : null,
            Lately = BotPrompt.LatestDeath(Profile.Memory),
            Memory = Profile.Memory,
            Stable = BotAddons.PromptStable(this) ?? (IReadOnlyList<string>)Array.Empty<string>(),
            Extra = extra ?? (IReadOnlyList<string>)Array.Empty<string>()
        };

        return BotPrompt.Build(parts);
    }

    private static string NearestWaypointLabel(PlayerMobile bot)
    {
        string best = null;
        var bestDist = PromptWaypointRange + 1;

        foreach (var w in BotWaypoints.All)
        {
            if (string.IsNullOrWhiteSpace(w.Label) || !w.AppliesTo(bot.Map))
            {
                continue;
            }

            var d = BotEconomy.Distance(bot.Location, w.Location);

            if (d < bestDist)
            {
                best = w.Label.Trim();
                bestDist = d;
            }
        }

        return best;
    }

    /// <summary>One thing this bot makes to sell (a crafter's goods, a miner's ingots), or null.</summary>
    private string SellsSomething() => SellsType() is { } type ? type == typeof(IronIngot) ? "iron ingots" : BotPrompt.Words(type.Name) : null;

    /// <summary>The type of one thing this bot makes to sell, or null.</summary>
    private Type SellsType()
    {
        if (BotCrafting.IsCrafter(Profile))
        {
            var catalogue = BotCrafting.Catalogue(BotCrafting.SpecOf(Profile));
            return catalogue.Length > 0 ? catalogue[Utility.Random(catalogue.Length)].Type : null;
        }

        return Profile.Job?.Equals("miner", StringComparison.OrdinalIgnoreCase) == true ? typeof(IronIngot) : null;
    }
}
