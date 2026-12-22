// =====================================================================================
//  Shardfolk / BotBrainRequests.cs
//
//  What a bot is doing for a player who asked: waiting for them, following them, leading them
//  somewhere, or walking off. One request at a time. An add-on (Shardfolk.Mind) decides whether
//  the bot will, starts it with one of the Start methods and is told how it ended.
//
//    Wait     the job pauses with its step clock stopped; renewed while the player is near
//    Follow   the plan is dropped; a short timer walks the bot after the player
//    Guide    the plan is dropped for a normal walk (StepWalk) that never fast-travels and
//             stands still whenever the player lags behind
//    Move on  the plan is dropped for a short walk away; the player is avoided for a while
//
//  An attack, death, an add-on's control or a dropped plan ends it. Every step of a request is
//  checked against the guards (BotPlaces.MayWalk), so no request leads a bot out of them except
//  to a dungeon's entrance or a shop just outside. A bot with no request pays one null check a
//  think. Nothing here is saved.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Items;
using Server.Mobiles;

namespace Server.Shardfolk;

/// <summary>A request a bot is carrying out.</summary>
public sealed class BotActiveRequest
{
    public BotRequestKind Kind { get; init; }
    public PlayerMobile Player { get; init; }

    /// <summary>Guide: where to.</summary>
    public BotPlace? Place { get; init; }

    /// <summary>Tick count at which it runs out (a wait: unless renewed).</summary>
    public long Until { get; internal set; }

    // Wait: a renewal lasts this long, and none goes past HardUntil.
    internal int RenewMs;
    internal long HardUntil;

    internal Action<BotBrain, BotActiveRequest, BotRequestEnd> OnEnd;
    internal long StartedAt;

    /// <summary>Guide: standing still until the player catches up.</summary>
    internal bool Lagging;

    // Follow: where the bot was at the last headway, and when.
    internal PathFollower Path;
    internal Point3D LastAt;
    internal long LastMoveAt;

    public int SecondsLeft => (int)Math.Max(0, (Until - Core.TickCount) / 1000);
}

public sealed partial class BotBrain
{
    /// <summary>A player this far away has been left behind: the request ends.</summary>
    public const int RequestLeashTiles = 30;

    // A guide stops when the player is farther than the first, and goes on within the second.
    private const int GuideWaitTiles = 10;
    private const int GuideGoOnTiles = 5;

    // Following: the bot closes to this many tiles, and runs when farther than the second.
    private const int FollowTiles = 2;
    private const int FollowRunTiles = 4;
    private const int FollowTickMs = 200;

    // A follower that gets nowhere for this long gives up.
    private const int FollowStuckMs = 15_000;

    // A bot sent away walks this far, and stays there a moment before its next plan.
    private const int MoveOnMinTiles = 10;
    private const int MoveOnMaxTiles = 20;

    private const int MaxAvoided = 8;

    private const int EndPauseMs = 6000;

    private BotActiveRequest _request;
    private TimerExecutionToken _followTimer;
    private List<(Serial Player, long Until)> _avoided;

    /// <summary>What the bot is doing for a player right now, or null.</summary>
    public BotActiveRequest Request => _request;

    /// <summary>
    /// Why the bot cannot take up anything for a player now (fighting, under an add-on's control,
    /// dead, about to log out, on its way to its corpse, being rescued), or null.
    /// </summary>
    public string BusyWith
    {
        get
        {
            if (Body is not { Deleted: false, Alive: true } bot || bot.Map == null || bot.Map == Map.Internal)
            {
                return "not here";
            }

            return _fight != null || _current?.Flee == true || bot.Combatant != null ? "in a fight" :
                IsControlled ? $"busy ({Activity})" :
                LogoutPending || !Profile.Online ? "logging out" :
                CorpseTripPending ? "fetching its belongings" :
                _pendingRescue != null ? "stuck" : null;
        }
    }

    /// <summary>
    /// Stands here for the player for <paramref name="ms"/>, counted again from whenever they are near,
    /// but no longer than <paramref name="capMs"/> in all. Its job goes on afterwards where it stopped.
    /// </summary>
    public bool StartWait(PlayerMobile player, int ms, int capMs, Action<BotBrain, BotActiveRequest, BotRequestEnd> onEnd)
    {
        if (!ReadyFor(player, out var bot))
        {
            return false;
        }

        var now = Core.TickCount;

        if (_travelDoneAt != 0)
        {
            CancelFastTravel(bot);
        }

        TakeOver(bot);
        _idleAnchored = false;
        Begin(new BotActiveRequest
        {
            Kind = BotRequestKind.Wait, Player = player, Until = now + ms, RenewMs = ms, HardUntil = now + Math.Max(ms, capMs), OnEnd = onEnd, StartedAt = now
        });
        Activity = $"waiting for {player.Name}";
        return true;
    }

    /// <summary>Follows the player for <paramref name="ms"/>, inside guarded regions only.</summary>
    public bool StartFollow(PlayerMobile player, int ms, Action<BotBrain, BotActiveRequest, BotRequestEnd> onEnd)
    {
        if (!ReadyFor(player, out var bot) || !BotPlaces.MayWalk(bot.Map, bot.Location, null))
        {
            return false;
        }

        var now = Core.TickCount;
        TakeOver(bot);
        AbortPlan();
        Begin(new BotActiveRequest
        {
            Kind = BotRequestKind.Follow, Player = player, Until = now + ms, OnEnd = onEnd, StartedAt = now, LastAt = bot.Location, LastMoveAt = now
        });
        Activity = $"following {player.Name}";
        Timer.StartTimer(TimeSpan.FromMilliseconds(FollowTickMs), TimeSpan.FromMilliseconds(FollowTickMs), FollowTick, out _followTimer);
        return true;
    }

    /// <summary>
    /// Leads the player to <paramref name="place"/> within <paramref name="ms"/>. The caller has checked the
    /// way (<see cref="BotPlaces.CheckWay"/>); each step is still checked against the guards.
    /// </summary>
    public bool StartGuide(PlayerMobile player, BotPlace place, int ms, Action<BotBrain, BotActiveRequest, BotRequestEnd> onEnd)
    {
        if (!ReadyFor(player, out var bot) || place.Map != bot.Map || !BotPlaces.MayWalk(bot.Map, bot.Location, place.Kind))
        {
            return false;
        }

        var now = Core.TickCount;
        TakeOver(bot);
        AbortPlan();

        var what = $"showing {player.Name} the way to {place.Name}";
        var walk = BotStep.WalkTo(what, place.Map, place.Location, place.Range);
        walk.OnFoot = true;
        _plan.Enqueue(walk);
        _plan.Enqueue(BotStep.Do(what, _ => EndRequest(BotRequestEnd.Arrived)));
        _pauseUntil = now;

        Begin(new BotActiveRequest { Kind = BotRequestKind.Guide, Player = player, Place = place, Until = now + ms, OnEnd = onEnd, StartedAt = now });
        Activity = what;
        return true;
    }

    /// <summary>
    /// Walks off 10-20 tiles away from the player and leaves them alone for <paramref name="avoidMs"/>: no
    /// greeting, no offers, and an answer only when named. False (nothing changed) if there is no way to
    /// walk off; a bot inside the guards stays inside. <paramref name="why"/> words it for [BotWatch.
    /// </summary>
    public bool StartMoveOn(PlayerMobile player, int avoidMs, string why = "sent away by")
    {
        if (!ReadyFor(player, out var bot) || !TryFindMoveOnSpot(bot, player, out var spot))
        {
            return false;
        }

        TakeOver(bot);
        AbortPlan();

        var walk = BotStep.WalkTo("moving on", bot.Map, spot, 1);
        walk.OnFoot = true;
        _plan.Enqueue(walk);
        _plan.Enqueue(BotStep.Wait("keeping to itself", Utility.RandomMinMax(20_000, 40_000)));
        _pauseUntil = Core.TickCount;
        Activity = "moving on";
        Avoid(player.Serial, avoidMs);
        BotManager.EndTalk(player, bot);
        Watch?.Add($"{why} {player.Name}: moving on to {spot}");
        return true;
    }

    private bool ReadyFor(PlayerMobile player, out PlayerMobile bot)
    {
        bot = Body;
        return player is { Deleted: false } && BusyWith == null && player.Map == bot.Map;
    }

    // Before a new request touches the plan: ends the conversation hold (usually for the same player)
    // and whatever the bot was doing on request.
    private void TakeOver(PlayerMobile bot)
    {
        if (IsHolding)
        {
            EndHold(bot, "a request");
        }

        EndRequest(BotRequestEnd.Released);
    }

    private void Begin(BotActiveRequest request)
    {
        _request = request;
        _playersNear = true;
        _avoided?.RemoveAll(a => a.Player == request.Player.Serial);
        Watch?.Add($"request: {request.Kind} for {request.Player.Name}, {request.SecondsLeft} s");
    }

    /// <summary>Ends the request, if any: its plan goes (a wait keeps the job's), and the add-on that started it is told.</summary>
    public void EndRequest(BotRequestEnd end)
    {
        if (_request is not { } request)
        {
            return;
        }

        _request = null;
        _followTimer.Cancel();
        _running = false;
        BotStats.AddRequestEnd(request.Kind, end);
        Watch?.Add($"request over: {request.Kind} ({end})");

        if (request.Kind == BotRequestKind.Wait)
        {
            // The job's step did not run meanwhile; a walk starts afresh from here.
            var held = Core.TickCount - request.StartedAt;
            _stepStart += held;
            _nextWorkTick += held;
            Activity = _current?.Description ?? "standing around";

            if (_current?.Kind == StepKind.Walk)
            {
                ResetWalk();
            }
        }
        else
        {
            AbortPlan();
            Activity = "standing around";

            // Stands a moment to say how it ended, instead of walking off mid-sentence.
            if (end is not (BotRequestEnd.Attacked or BotRequestEnd.Interrupted or BotRequestEnd.Released))
            {
                PauseFor(TimeSpan.FromMilliseconds(EndPauseMs));
            }
        }

        request.OnEnd?.Invoke(this, request, end);
    }

    // The plan is being dropped by something else (a walk that gave up, staff, a rescue, a trade).
    private void RequestPlanDropped() =>
        EndRequest(_request?.Kind == BotRequestKind.Guide ? BotRequestEnd.Blocked : BotRequestEnd.Interrupted);

    /// <summary>
    /// One think of a request; true if the plan must not run this think. A guide's own walk is the plan,
    /// so it runs while the player keeps up.
    /// </summary>
    internal bool TickRequest(PlayerMobile bot)
    {
        if (_request is not { } request)
        {
            return false;
        }

        var now = Core.TickCount;
        var player = request.Player;
        var dist = BotEconomy.Distance(bot.Location, player.Location);

        if (player.Deleted || !player.Alive || player.NetState == null || player.Map != bot.Map)
        {
            // A wait outlasts a visit to another facet or a short disconnect.
            if (request.Kind != BotRequestKind.Wait || player.Deleted)
            {
                EndRequest(BotRequestEnd.PlayerGone);
                return false;
            }

            dist = int.MaxValue;
        }

        if (request.Kind == BotRequestKind.Wait)
        {
            if (dist <= BotConfig.HearingRange)
            {
                request.Until = now + request.RenewMs;

                if (request.Until - request.HardUntil > 0)
                {
                    request.Until = request.HardUntil;
                }
            }

            if (now - request.Until >= 0)
            {
                EndRequest(BotRequestEnd.TimeUp);
                return false;
            }

            IdleLife(bot, true);
            return true;
        }

        if (dist >= RequestLeashTiles)
        {
            EndRequest(BotRequestEnd.LeftBehind);
            return true;
        }

        if (now - request.Until >= 0)
        {
            EndRequest(BotRequestEnd.TimeUp);
            return true;
        }

        if (!BotPlaces.MayWalk(bot.Map, bot.Location, request.Place?.Kind))
        {
            EndRequest(BotRequestEnd.Unguarded);
            return true;
        }

        if (request.Kind == BotRequestKind.Follow)
        {
            // The player went on past the guards; the bot stands at the edge.
            if (dist > FollowTiles && !BotPlaces.IsGuarded(player.Map, player.Location) && now - request.LastMoveAt > 2000)
            {
                EndRequest(BotRequestEnd.Unguarded);
            }

            return true;
        }

        var lagged = request.Lagging;
        request.Lagging = dist > (lagged ? GuideGoOnTiles : GuideWaitTiles);

        if (request.Lagging)
        {
            bot.Direction = bot.GetDirectionTo(player);
        }
        else if (lagged && _current?.Kind == StepKind.Walk)
        {
            // The walk's own time limit is not for standing still: it starts afresh from here.
            ResetWalk();
        }

        return request.Lagging;
    }

    // Between thinks, so a bot keeps up with a player: a step, or a running one, after them.
    private void FollowTick()
    {
        if (_request is not { Kind: BotRequestKind.Follow } request || Body is not { Deleted: false, Alive: true } bot || _fight != null)
        {
            _followTimer.Cancel();
            return;
        }

        var player = request.Player;

        // The think ends a request whose player is gone or too far.
        if (player.Deleted || player.Map != bot.Map)
        {
            return;
        }

        FollowStep(bot, request, player);
    }

    /// <summary>One step after the player, if they are not close already. Ends the request when nothing moves the bot for a while.</summary>
    internal void FollowStep(PlayerMobile bot, BotActiveRequest request, PlayerMobile player)
    {
        var now = Core.TickCount;
        var dist = BotEconomy.Distance(bot.Location, player.Location);

        if (dist <= FollowTiles)
        {
            request.LastMoveAt = now;
            return;
        }

        _running = dist > FollowRunTiles;
        request.Path ??= new PathFollower(bot, player) { Mover = (d, _) => StepOrOpenDoor(bot, d) };
        request.Path.Follow(FollowTiles);

        if (bot.Location != request.LastAt)
        {
            request.LastAt = bot.Location;
            request.LastMoveAt = now;
        }
        else if (now - request.LastMoveAt >= FollowStuckMs)
        {
            EndRequest(BotRequestEnd.Blocked);
        }
    }

    /// <summary>
    /// May the bot take this step while on a request? Never out of the guards (as far as its request
    /// allows), into a dungeon, or onto a teleporter.
    /// </summary>
    private bool RequestAllowsStep(PlayerMobile bot, Direction d)
    {
        var x = bot.X;
        var y = bot.Y;
        Movement.Movement.Offset(d, ref x, ref y);
        var to = new Point3D(x, y, bot.Z);

        if (!BotPlaces.MayWalk(bot.Map, to, _request.Place?.Kind))
        {
            return false;
        }

        foreach (var _ in bot.Map.GetItemsAt<Teleporter>(to))
        {
            return false;
        }

        return true;
    }

    private static bool TryFindMoveOnSpot(PlayerMobile bot, PlayerMobile player, out Point3D spot)
    {
        var map = bot.Map;
        var guarded = BotPlaces.IsGuarded(map, bot.Location);
        var away = bot.Location == player.Location ? Utility.RandomDouble() * 2 * Math.PI : Math.Atan2(bot.Y - player.Y, bot.X - player.X);

        // Straight away first, then more and more to the sides; far first.
        for (var tiles = MoveOnMaxTiles; tiles >= MoveOnMinTiles; tiles -= 5)
        {
            for (var i = 0; i < 7; i++)
            {
                var angle = away + (i % 2 == 0 ? 1 : -1) * ((i + 1) / 2) * Math.PI / 6;
                var x = bot.X + (int)Math.Round(Math.Cos(angle) * tiles);
                var y = bot.Y + (int)Math.Round(Math.Sin(angle) * tiles);

                if (BotPopulator.TryFindNearestSpot(map, new Point3D(x, y, bot.Z), 2, out spot, bot) &&
                    BotEconomy.Distance(spot, player.Location) >= MoveOnMinTiles &&
                    (!guarded || BotPlaces.IsGuarded(map, spot)) && new MovementPath(bot, spot).Success)
                {
                    return true;
                }
            }
        }

        spot = default;
        return false;
    }

    // ---- Players it leaves alone ------------------------------------------------------

    private void Avoid(Serial player, int ms)
    {
        _avoided ??= new List<(Serial, long)>();
        _avoided.RemoveAll(a => a.Player == player || Core.TickCount - a.Until >= 0);

        if (_avoided.Count >= MaxAvoided)
        {
            _avoided.RemoveAt(0);
        }

        _avoided.Add((player, Core.TickCount + ms));
    }

    /// <summary>True while the bot leaves this player alone: they sent it away.</summary>
    public bool IsAvoiding(Mobile player)
    {
        if (_avoided == null || player == null)
        {
            return false;
        }

        foreach (var (serial, until) in _avoided)
        {
            if (serial == player.Serial && Core.TickCount - until < 0)
            {
                return true;
            }
        }

        return false;
    }
}
