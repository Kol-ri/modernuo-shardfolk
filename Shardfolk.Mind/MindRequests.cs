// =====================================================================================
//  Shardfolk.Mind / MindRequests.cs
//
//  Words become deeds: a player asks a bot in plain words, by name or while talking with it,
//  and rules (the core's BotIntent, no LLM) read what is asked. Mind does five kinds itself -
//  wait here, follow me, take me to a place, go away, what are you doing - and passes the rest
//  to the add-ons that do them (Market: buy and sell; Parties: party up).
//
//  The bot says yes only once the deed has started, and says no with the reason. It may also
//  say no by nature: a grumpy bot to waiting, walking and parties, a cautious one to anything
//  outside the guards. That answer stands for ten minutes, so asking again is no use. A no for
//  distance or danger comes with real directions. Game loop only; nothing here is saved.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class MindRequests
{
    /// <summary>A waiting bot stays no longer than this in all, however long the player stands by.</summary>
    public const int WaitCapMs = 30 * 60 * 1000;

    /// <summary>A bot sent away leaves that player alone for this long.</summary>
    public const int AvoidMs = 30 * 60 * 1000;

    // A refusal by nature (or the lack of one) stands this long.
    private const int MoodMs = 10 * 60 * 1000;
    private const int MaxMoods = 512;

    // Planning a guide walk searches the road graph: once in this long for a player.
    private const int PlanGapMs = 1500;
    private const int MaxPlanned = 256;

    private readonly record struct MoodKey(Serial Bot, Serial Player, bool Danger);

    private static readonly Dictionary<MoodKey, (bool Refuses, long Until)> _moods = new();
    private static readonly Dictionary<Serial, long> _plannedAt = new();

    /// <summary>The percent roll of a refusal by nature; tests fix it.</summary>
    internal static Func<int> Roll = DefaultRoll;

    private static int DefaultRoll() => Utility.Random(100);

    internal static void ClearForTests()
    {
        _moods.Clear();
        _plannedAt.Clear();
        Roll = DefaultRoll;
    }

    /// <summary>Player speech, after orders and market lines. True if it was a request to a bot (done or refused).</summary>
    public static bool OnSpeech(Mobile speaker, string text)
    {
        if (!MindConfig.Requests || !BotIntent.MayAsk(text) || speaker is not PlayerMobile { Deleted: false, Alive: true, NetState: not null } player ||
            BotManager.IsBot(player))
        {
            return false;
        }

        var brain = Listener(player, text, out var name);

        if (brain == null)
        {
            return false;
        }

        if (brain.Request?.Player == player && BotIntent.IsRelease(text, name))
        {
            brain.EndRequest(BotRequestEnd.Released);
            BotRequests.Reply(brain, player, text, Line(brain, MindSay.Released));
            return true;
        }

        if (BotIntent.Parse(text, name) is not { } request)
        {
            return false;
        }

        if (request.Question)
        {
            return OnWhereQuestion(brain, player, request);
        }

        // "Take me there", right after a bot named a place.
        if (request.Kind == BotRequestKind.Guide && string.IsNullOrEmpty(request.Place) && BotKnowledge.TryGetNotedPlace(player, out var named))
        {
            request = request with { Target = named };
        }

        if (request.Kind == BotRequestKind.PartyUp && HoldsGrudge(brain, player))
        {
            BotStats.AddRequest(request.Kind, BotRequestOutcome.Refused);
            BotRequests.Reply(brain, player, text, Line(brain, MindSay.GetLost));
            return true;
        }

        // Parties does the joining; whether this bot cares to is its nature.
        if (request.Kind == BotRequestKind.PartyUp && brain.BusyWith == null && MoodRefuses(brain, player, false))
        {
            BotStats.AddRequest(request.Kind, BotRequestOutcome.Refused);
            BotRequests.Reply(brain, player, text, Line(brain, MindSay.Unwilling));
            return true;
        }

        BotRequests.Ask(brain, player, request);
        return true;
    }

    /// <summary>
    /// "Where's the bank?", "I'm looking for the bank": the bot leads the way, or, if it cannot or will not
    /// just now, says where it is. False if it knows no such place: the line is ordinary talk.
    /// </summary>
    private static bool OnWhereQuestion(BotBrain brain, PlayerMobile player, BotRequest request)
    {
        var bot = brain.Body;

        if (!BotPlaces.TryFind(brain, bot, request.Place, out var place, true) || place.Map != bot.Map || place.Kind == BotPlaceKind.DungeonInside)
        {
            return false;
        }

        if (HoldsGrudge(brain, player))
        {
            BotStats.AddRequest(request.Kind, BotRequestOutcome.Refused);
            BotRequests.Reply(brain, player, request.Text, Line(brain, MindSay.GetLost));
            return true;
        }

        if (brain.BusyWith == null && (brain.Request == null || brain.Request.Player == player) && player.Combatant != bot &&
            ActiveFor(player, brain) < MindConfig.RequestsPerPlayer && !MoodRefuses(brain, player, false))
        {
            BotRequests.Ask(brain, player, request with { Target = place });
            return true;
        }

        if (BotPlaces.Directions(place, bot.Location, null) is not { } directions)
        {
            return false;
        }

        BotStats.AddRequest(request.Kind, BotRequestOutcome.Refused);
        BotRequests.Reply(brain, player, request.Text, directions);
        return true;
    }

    /// <summary>
    /// The bot the line is for: the one it names, else the one already doing something for this player,
    /// else the one they are talking with. Never just the nearest. <paramref name="name"/> = the name used, or null.
    /// </summary>
    private static BotBrain Listener(PlayerMobile player, string text, out string name)
    {
        name = null;
        var picked = BotManager.PickListener(player, text, _ => true, ignoreReplyCooldown: true);

        if (picked?.Body is not { } body)
        {
            return null;
        }

        if (BotChat.IsNamed(text, body.Name))
        {
            name = body.Name;
            return picked;
        }

        foreach (var brain in BotManager.AllBrains)
        {
            if (brain.Request?.Player == player && brain.Body is { Alive: true } bot && bot.Map == player.Map &&
                bot.InRange(player.Location, BotConfig.HearingRange))
            {
                return brain;
            }
        }

        return BotManager.IsTalkingWith(player, body) ? picked : null;
    }

    public static BotRequestResult TryRequest(BotBrain brain, PlayerMobile player, BotRequest request)
    {
        if (request.Kind is not (BotRequestKind.Follow or BotRequestKind.Guide or BotRequestKind.Wait or BotRequestKind.GoAway or BotRequestKind.WhatAreYouDoing))
        {
            return BotRequestResult.NotHandled;
        }

        // Asked to go, it goes: that is what both want.
        if (request.Kind != BotRequestKind.GoAway && HoldsGrudge(brain, player))
        {
            return No(brain, player, request, "holds a grudge", Line(brain, MindSay.GetLost));
        }

        if (request.Kind == BotRequestKind.WhatAreYouDoing)
        {
            return Done(brain, player, request, Line(brain, MindSay.Doing, brain.Activity ?? "standing around"));
        }

        var bot = brain.Body;

        if (player.Combatant == bot || bot.Combatant == player)
        {
            return No(brain, player, request, "they are fighting", Line(brain, MindSay.Unwilling));
        }

        if (brain.BusyWith is { } busy)
        {
            return No(brain, player, request, busy, Line(brain, MindSay.Busy));
        }

        if (brain.Request is { } other && other.Player != player)
        {
            return No(brain, player, request, $"on a request for {other.Player.Name}", Line(brain, MindSay.Taken, other.Player.Name));
        }

        if (request.Kind == BotRequestKind.GoAway)
        {
            return request.Probe || brain.StartMoveOn(player, AvoidMs)
                ? Done(brain, player, request, Line(brain, MindSay.MovingOn))
                : No(brain, player, request, "nowhere to walk to", Line(brain, MindSay.NowhereToGo));
        }

        if (ActiveFor(player, brain) >= MindConfig.RequestsPerPlayer)
        {
            return No(brain, player, request, "too many requests from this player", Line(brain, MindSay.TooMany));
        }

        return request.Kind switch
        {
            BotRequestKind.Wait   => Wait(brain, bot, player, request),
            BotRequestKind.Follow => Follow(brain, bot, player, request),
            _                     => Guide(brain, bot, player, request)
        };
    }

    private static BotRequestResult Wait(BotBrain brain, PlayerMobile bot, PlayerMobile player, BotRequest request)
    {
        if (MoodRefuses(brain, player, false))
        {
            return No(brain, player, request, "by nature", Line(brain, MindSay.Unwilling));
        }

        if (!BotPlaces.IsGuarded(bot.Map, bot.Location) && MoodRefuses(brain, player, true))
        {
            return No(brain, player, request, "too cautious", Line(brain, MindSay.TooRisky));
        }

        return request.Probe || brain.StartWait(player, MindConfig.WaitMinutes * 60_000, WaitCapMs, OnEnd)
            ? Done(brain, player, request, Line(brain, MindSay.Waiting))
            : No(brain, player, request, "could not start", Line(brain, MindSay.Busy));
    }

    private static BotRequestResult Follow(BotBrain brain, PlayerMobile bot, PlayerMobile player, BotRequest request)
    {
        if (MoodRefuses(brain, player, false))
        {
            return No(brain, player, request, "by nature", Line(brain, MindSay.Unwilling));
        }

        if (!BotPlaces.IsGuarded(bot.Map, bot.Location) || !BotPlaces.IsGuarded(player.Map, player.Location))
        {
            return No(brain, player, request, "outside the guards", Line(brain, MindSay.OnlyNearGuards));
        }

        return request.Probe || brain.StartFollow(player, MindConfig.FollowMinutes * 60_000, OnEnd)
            ? Done(brain, player, request, Line(brain, MindSay.Following))
            : No(brain, player, request, "could not start", Line(brain, MindSay.Busy));
    }

    private static BotRequestResult Guide(BotBrain brain, PlayerMobile bot, PlayerMobile player, BotRequest request)
    {
        if (request.Target == null && string.IsNullOrEmpty(request.Place))
        {
            if (!request.Probe)
            {
                BotRequests.Reply(brain, player, request.Text, Line(brain, MindSay.WhereTo));
            }

            return BotRequestResult.Asked;
        }

        if (MoodRefuses(brain, player, false))
        {
            return No(brain, player, request, "by nature", Line(brain, MindSay.Unwilling));
        }

        BotPlace place;

        if (request.Target is { } target)
        {
            place = target;
        }
        else if (!BotPlaces.TryFind(brain, bot, request.Place, out place))
        {
            return No(brain, player, request, $"knows no \"{request.Place}\" here", Line(brain, MindSay.UnknownPlace));
        }

        if (place.Map != bot.Map || place.Kind == BotPlaceKind.DungeonInside)
        {
            return No(brain, player, request, $"no way to {place.Name}", Line(brain, MindSay.UnknownPlace));
        }

        if (BotEconomy.Distance(bot.Location, place.Location) <= place.Range)
        {
            return No(brain, player, request, "already there", Line(brain, MindSay.AlreadyThere, place.Name));
        }

        if (!MayPlan(player))
        {
            return No(brain, player, request, "asked again too soon", Line(brain, MindSay.OneAtATime));
        }

        var way = BotPlaces.CheckWay(bot, place, out var ms, out var route);
        var (why, say) = way switch
        {
            BotWay.Unguarded => ("the way leaves the guards", MindSay.OnlyNearGuards),
            BotWay.TooFar    => ("too far", MindSay.TooFar),
            BotWay.NoRoad    => ("no road there", MindSay.NoRoad),
            _                => (null, default)
        };

        if (why == null && place.Kind == BotPlaceKind.Dungeon)
        {
            why = DungeonDanger(bot, place);
            say = MindSay.TooRisky;
        }

        if (why == null && !BotPlaces.IsGuarded(place.Map, place.Location) && MoodRefuses(brain, player, true))
        {
            why = "too cautious";
            say = MindSay.TooRisky;
        }

        if (why != null)
        {
            return No(brain, player, request, why, WithDirections(Line(brain, say), place, bot, route));
        }

        return request.Probe || brain.StartGuide(player, place, ms, OnEnd)
            ? Done(brain, player, request, Line(brain, MindSay.Guiding, place.Name))
            : No(brain, player, request, "could not start", Line(brain, MindSay.Busy));
    }

    /// <summary>Why this bot will not lead anyone to this dungeon's entrance, or null: only one it would hunt in itself.</summary>
    internal static string DungeonDanger(PlayerMobile bot, BotPlace place)
    {
        var map = place.Map;

        if (!BotDungeons.IsRated(BotDungeons.Get(map, place.Location)))
        {
            return "nobody knows how dangerous it is";
        }

        return BotDungeons.RatioFor(bot, map, place.Location) >= BotDungeons.HuntLimit(bot) ? "too dangerous for it" :
            BotDanger.IsMarked(map, place.Location) ? "folk died there lately" : null;
    }

    private static string WithDirections(string line, BotPlace place, PlayerMobile bot, Point3D[] route) =>
        BotPlaces.Directions(place, bot.Location, route) is { } directions ? $"{line}. {directions}" : line;

    /// <summary>How many bots are waiting, following or guiding for this player, besides <paramref name="except"/>.</summary>
    private static int ActiveFor(PlayerMobile player, BotBrain except)
    {
        var n = 0;

        foreach (var brain in BotManager.AllBrains)
        {
            if (brain != except && brain.Request?.Player == player)
            {
                n++;
            }
        }

        return n;
    }

    private static bool MayPlan(PlayerMobile player)
    {
        var now = Core.TickCount;

        if (_plannedAt.TryGetValue(player.Serial, out var at) && now - at < PlanGapMs)
        {
            return false;
        }

        if (_plannedAt.Count >= MaxPlanned)
        {
            _plannedAt.Clear();
        }

        _plannedAt[player.Serial] = now;
        return true;
    }

    internal static bool HoldsGrudge(BotBrain brain, PlayerMobile player) => BotStanding.IsGrudge(BotAddons.StandingOf(brain, player));

    /// <summary>
    /// Does this bot refuse this player by nature: a grumpy one any favour, a cautious one
    /// (<paramref name="danger"/>) what is outside the guards? Rolled once, then the same for ten minutes.
    /// A friend is not refused a favour; the danger is no less for being asked by one.
    /// </summary>
    internal static bool MoodRefuses(BotBrain brain, PlayerMobile player, bool danger)
    {
        if (!MindConfig.Personality)
        {
            return false;
        }

        // Asked each time, not kept with the mood: a friendship can end within its ten minutes.
        if (!danger && BotStanding.IsFriend(BotAddons.StandingOf(brain, player)))
        {
            return false;
        }

        var traits = BotTraits.Of(brain.Profile);
        var chance = RefuseChance(danger ? traits.Nerve : traits.Warmth);

        if (chance <= 0)
        {
            return false;
        }

        var now = Core.TickCount;
        var key = new MoodKey((Serial)brain.Profile.Serial, player.Serial, danger);

        if (_moods.TryGetValue(key, out var mood) && now - mood.Until < 0)
        {
            return mood.Refuses;
        }

        if (_moods.Count >= MaxMoods)
        {
            foreach (var (old, m) in _moods)
            {
                if (now - m.Until >= 0)
                {
                    _moods.Remove(old);
                }
            }

            if (_moods.Count >= MaxMoods)
            {
                _moods.Clear();
            }
        }

        var refuses = Roll() < chance;
        _moods[key] = (refuses, now + MoodMs);
        return refuses;
    }

    /// <summary>The percent chance of a refusal: none above the low mark, then 25 up to 75 at trait 0, times traitSpread.</summary>
    internal static int RefuseChance(int trait) =>
        trait > MindTone.Low ? 0 : Math.Clamp((25 + (MindTone.Low - trait) * 50 / MindTone.Low) * MindConfig.TraitSpread / 100, 0, 100);

    // The deed has started (or, for a probe, would): only now does the bot say so.
    private static BotRequestResult Done(BotBrain brain, PlayerMobile player, BotRequest request, string line)
    {
        if (!request.Probe)
        {
            var active = brain.Request;
            BotRequests.Reply(brain, player, request.Text, line, () => active == null || brain.Request == active);
        }

        return BotRequestResult.Started;
    }

    private static BotRequestResult No(BotBrain brain, PlayerMobile player, BotRequest request, string why, string line)
    {
        if (!request.Probe)
        {
            BotRequests.Reply(brain, player, request.Text, line);
        }

        return BotRequestResult.Refused(why);
    }

    // The bot's word on how it ended, if the player is there to hear it.
    private static void OnEnd(BotBrain brain, BotActiveRequest request, BotRequestEnd end)
    {
        var player = request.Player;

        if (brain.Body is not { Deleted: false, Alive: true } bot || player.Deleted || player.Map != bot.Map ||
            !bot.InRange(player.Location, BotBrain.RequestLeashTiles))
        {
            return;
        }

        var line = end switch
        {
            BotRequestEnd.Arrived   => Line(brain, MindSay.Arrived, request.Place?.Name ?? "the place"),
            BotRequestEnd.Unguarded => Line(brain, MindSay.OnlyNearGuards),
            BotRequestEnd.Blocked   => Line(brain, MindSay.Stuck),
            BotRequestEnd.TimeUp    => Line(brain, MindSay.TimeUp),
            _                       => null
        };

        if (line == null)
        {
            return;
        }

        if (request.Place is { } place && end != BotRequestEnd.Arrived)
        {
            line = WithDirections(line, place, bot, null);
        }

        BotRequests.Reply(brain, player, null, line);
    }

    internal static string Line(BotBrain brain, MindSay say, string arg = null, string arg2 = null) =>
        MindTone.Request(MindConfig.Personality ? BotTraits.Of(brain.Profile) : BotTraits.Neutral, say, arg, arg2);
}
