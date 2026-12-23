// =====================================================================================
//  Shardfolk.Mind / MindNotice.cs
//
//  Bots notice the players near them: something new or exceptional they wear, a strong
//  creature they slew, their death, an emote, or that they have stood still for a long time.
//  One idle bot close by may say something (its Talk is the chance), and a player hears at
//  most one remark in noticeMinutes, whichever bot makes it. A timer looks at the online
//  players every few seconds, never at the bots; kills, deaths and emotes come as events.
//
//  Never to staff or someone hidden, nor while the player talks with a bot, trades or fights:
//  then the moment is kept for a minute and tried again. The first look after login only
//  remembers. A friend hears the warm lines, one the bot has a grudge against cold ones or
//  nothing. After a death one bot that saw it says a kind word; from then on the player is a
//  ghost, and only bots that can see it speak to it (BotManager.AnswerSpeech). Kept in memory
//  only, and forgotten at logout.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using ModernUO.CodeGeneratedEvents;
using Server.Collections;
using Server.Items;
using Server.Mobiles;

namespace Server.Shardfolk;

public enum MindSight
{
    Gear,
    Kill,
    Death,
    Emote,
    Idle
}

public static class MindNotice
{
    private const int ScanSeconds = 5;

    /// <summary>A bot remarks on a player within this many tiles.</summary>
    public const int Range = 8;

    // A remark still makes sense this long after what it is about.
    private const int MomentMs = 60 * 1000;

    // A remark and a question to the same player are at least this far apart.
    internal const int ApartMs = 60 * 1000;

    // Worn items remembered for one player.
    private const int MaxKnown = 128;

    private const int EmoteDelayMs = 900;
    private const int FoeRange = 14;

    /// <summary>What is remembered of an online player.</summary>
    internal sealed class Seen
    {
        public long Since;
        public Map Map;
        public Point3D At;
        public long StillSince;
        public bool IdleDone;

        // Everything worn since login: the same thing put on again is nothing new.
        public readonly HashSet<Serial> Known = new();

        // Null = none yet.
        public long? RemarkAt;
        public long? AskAt;

        // The moment waiting for a bot to speak of it.
        public (MindSight Sight, string What, bool Fine, long Until, BotKill Kill)? Moment;

        // The last reason noted for [BotWatch, so that one repeated every few seconds is noted once.
        public string Why;
    }

    private static readonly Dictionary<Serial, Seen> _seen = new();
    private static Timer _timer;

    /// <summary>Milliseconds in a "minute" of the three settings; [BotMindTest fast makes it a second.</summary>
    internal static int MinuteMs = 60_000;

    /// <summary>True once started: the events below are heard by every shard that has the add-on's code, on or off.</summary>
    internal static bool Running;

    /// <summary>Tests: runs for each remark and question as it is handed over to be typed.</summary>
    internal static Action<BotBrain, PlayerMobile, string> SaidForTests;

    // Since start-up, for [BotStats.
    private static readonly long[] _remarks = new long[Enum.GetValues<MindSight>().Length];
    private static long _scans;
    private static double _scanTotalMs;
    private static double _scanWorstMs;

    internal static long Remarks(MindSight sight) => _remarks[(int)sight];

    public static void Start()
    {
        if (_timer != null || !MindConfig.Notice && !MindConfig.AskPlayers)
        {
            return;
        }

        Running = true;
        EventSink.Logout += Forget;
        _timer = Timer.DelayCall(TimeSpan.FromSeconds(ScanSeconds), TimeSpan.FromSeconds(ScanSeconds), Scan);
    }

    internal static void Forget(Mobile m) => _seen.Remove(m.Serial);

    /// <summary>Forgets every player's limits and what they wore: the next look is a first look.</summary>
    internal static void Reset() => _seen.Clear();

    internal static Seen Of(Mobile player) => _seen.TryGetValue(player.Serial, out var seen) ? seen : null;

    private static void Scan()
    {
        if (BotManager.PlayersOnline == 0)
        {
            return;
        }

        var start = Stopwatch.GetTimestamp();

        foreach (var player in BotManager.OnlinePlayers)
        {
            Look(player);
        }

        var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        _scans++;
        _scanTotalMs += ms;
        _scanWorstMs = Math.Max(_scanWorstMs, ms);
    }

    private static bool IsNoticeable(PlayerMobile player) =>
        player is { Deleted: false, NetState: not null, AccessLevel: AccessLevel.Player } && player.Map != null && player.Map != Map.Internal && !BotManager.IsBot(player);

    /// <summary>One look at one player. Game loop.</summary>
    internal static void Look(PlayerMobile player)
    {
        if (!IsNoticeable(player))
        {
            return;
        }

        var now = Core.TickCount;

        if (!_seen.TryGetValue(player.Serial, out var seen))
        {
            _seen[player.Serial] = seen = new Seen { Since = now, Map = player.Map, At = player.Location, StillSince = now };
            LookAtGear(player, seen, now, true);
            return;
        }

        if (seen.Map != player.Map || seen.At != player.Location)
        {
            seen.Map = player.Map;
            seen.At = player.Location;
            seen.StillSince = now;
            seen.IdleDone = false;
        }

        if (!player.Alive)
        {
            seen.Moment = null;
            return;
        }

        if (MindConfig.Notice)
        {
            LookAtGear(player, seen, now, false);

            if (seen.Moment is { } moment)
            {
                var outcome = now - moment.Until >= 0 ? Outcome.Silence : TryRemark(player, seen, moment.Sight, moment.What, moment.Fine, now);

                if (outcome != Outcome.NotNow)
                {
                    seen.Moment = null;
                }

                // A bot that speaks of a kill must know of it when asked for news, though no bot was near when it fell.
                if (outcome == Outcome.Said && moment.Kill != null)
                {
                    BotNews.AddKill(moment.Kill);
                }
            }
            else if (!seen.IdleDone && now - seen.StillSince >= (long)MindConfig.IdleNoticeMinutes * MinuteMs)
            {
                seen.IdleDone = TryRemark(player, seen, MindSight.Idle, null, false, now) != Outcome.NotNow;
            }
        }

        if (MindConfig.AskPlayers && seen.Moment == null)
        {
            MindAsk.Try(player, seen, now);
        }
    }

    // ---- What there is to see -----------------------------------------------------------

    private static void LookAtGear(PlayerMobile player, Seen seen, long now, bool first)
    {
        if (seen.Known.Count >= MaxKnown)
        {
            // Too much to remember: what is worn now is known, the rest forgotten.
            seen.Known.Clear();
            first = true;
        }

        Item best = null;
        var fine = false;

        foreach (var item in player.Items)
        {
            if (!IsGear(item) || !seen.Known.Add(item.Serial) || first)
            {
                continue;
            }

            var exceptional = IsExceptional(item);

            if (best == null || exceptional && !fine)
            {
                best = item;
                fine = exceptional;
            }
        }

        // A kill still waiting for its remark is not pushed aside by a change of clothes.
        if (best != null && seen.Moment is not { Sight: MindSight.Kill })
        {
            seen.Moment = (MindSight.Gear, BotPrompt.Words(best.GetType().Name), fine, now + MomentMs, null);
            seen.Why = null;
        }
    }

    internal static bool IsGear(Item item) => item is BaseWeapon or BaseArmor or BaseJewel || item is BaseClothing and not DeathRobe;

    private static bool IsExceptional(Item item) =>
        item switch
        {
            BaseWeapon w   => w.Quality == WeaponQuality.Exceptional,
            BaseArmor a    => a.Quality == ArmorQuality.Exceptional,
            BaseClothing c => c.Quality == ClothingQuality.Exceptional,
            _              => false
        };

    // Runs for every creature that dies anywhere: the strength check goes first and ends nearly all of them.
    [OnEvent(nameof(CreatureEvents.CreatureDeathEvent))]
    public static void OnCreatureDeath(BaseCreature bc)
    {
        if (!Running || !MindConfig.Notice || !BotNews.IsStrong(bc) || BotDeeds.PlayerBehind(bc.LastKiller, out _) is not { } player || Of(player) is not { } seen)
        {
            return;
        }

        // The fight is hardly over at this moment: the next looks find a bot to speak of it.
        seen.Moment = (MindSight.Kill, BotCombat.Describe(bc), false, Core.TickCount + MomentMs, BotNews.KillOf(bc));
        seen.Why = null;
    }

    [OnEvent(nameof(PlayerMobile.PlayerDeathEvent))]
    public static void OnPlayerDeath(PlayerMobile player)
    {
        if (!Running || !MindConfig.Notice || !IsNoticeable(player))
        {
            return;
        }

        var now = Core.TickCount;

        if (!_seen.TryGetValue(player.Serial, out var seen))
        {
            _seen[player.Serial] = seen = new Seen { Since = now, Map = player.Map, At = player.Location, StillSince = now };
        }

        seen.Moment = null;
        seen.Why = null;
        TryRemark(player, seen, MindSight.Death, null, false, now);
    }

    /// <summary>"*bows*", or said as an emote.</summary>
    public static bool IsEmote(string text, MessageType type)
    {
        if (type == MessageType.Emote)
        {
            return true;
        }

        var t = text.AsSpan().Trim();
        return t.Length > 2 && t[0] == '*' && t[^1] == '*';
    }

    /// <summary>A player's emote: a bot may answer it, or nobody does; it is never chat.</summary>
    public static void OnEmote(PlayerMobile player)
    {
        if (!Running || !IsNoticeable(player) || !player.Alive || Of(player) is not { } seen)
        {
            return;
        }

        seen.Why = null;
        TryRemark(player, seen, MindSight.Emote, null, false, Core.TickCount);
    }

    // ---- The remark ------------------------------------------------------------------------

    private enum Outcome
    {
        /// <summary>The player is busy, had a remark lately, or no bot is near: maybe in a moment.</summary>
        NotNow,

        /// <summary>The bots near did not feel like it: that was the chance.</summary>
        Silence,
        Said
    }

    /// <summary>Why nobody should speak to this player unasked now, or null.</summary>
    internal static string WhyBusy(PlayerMobile player, bool staffToo = false) =>
        !staffToo && player.AccessLevel > AccessLevel.Player ? "they are staff" :
        player.Hidden ? "they are hidden" :
        !player.Alive ? "they are dead" :
        IsFighting(player) ? "they are fighting" :
        player.HasTrade ? "they are trading" :
        BotManager.IsInTalk(player) ? "they are talking with a bot" : null;

    // The lists keep a foe for two minutes after the last blow; only a live one still near is a fight.
    private static bool IsFighting(PlayerMobile player)
    {
        if (player.Combatant != null)
        {
            return true;
        }

        foreach (var info in player.Aggressors)
        {
            if (info.Attacker is { Deleted: false, Alive: true } foe && foe.InRange(player.Location, FoeRange) && foe.Map == player.Map)
            {
                return true;
            }
        }

        foreach (var info in player.Aggressed)
        {
            if (info.Defender is { Deleted: false, Alive: true } foe && foe.InRange(player.Location, FoeRange) && foe.Map == player.Map)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Why this bot may not speak to this player unasked, or null: it must be idle and see them.</summary>
    internal static string WhyNot(BotBrain brain, PlayerMobile player, bool ghost) =>
        !brain.IsIdle ? "not idle" :
        brain.IsAvoiding(player) ? "it leaves this player alone" :
        !ghost && !brain.Body.CanSee(player) || !brain.Body.InLOS(player) ? "it cannot see them" : null;

    private static Outcome TryRemark(PlayerMobile player, Seen seen, MindSight sight, string what, bool fine, long now)
    {
        var death = sight == MindSight.Death;

        // At the moment of death the player is still in the fight that killed them.
        var why = death ? player.Hidden ? "they are hidden" : null : WhyBusy(player);

        if (why == null && seen.RemarkAt is { } last && now - last < (long)MindConfig.NoticeMinutes * MinuteMs)
        {
            why = "they had a remark lately";
        }

        if (why == null && seen.AskAt is { } asked && now - asked < Math.Min(ApartMs, MinuteMs))
        {
            why = "a bot just asked them something";
        }

        if (why != null)
        {
            Note(player, seen, $"no remark on {player.Name}'s {sight}: {why}");
            return Outcome.NotNow;
        }

        using var near = PooledRefQueue<Mobile>.Create();
        BotBrain speaker = null;
        var tried = 0;

        foreach (var m in player.Map.GetMobilesInRange<PlayerMobile>(player.Location, Range))
        {
            if (BotManager.IsBot(m))
            {
                near.Enqueue(m);
            }
        }

        while (near.Count > 0)
        {
            var brain = BotManager.GetBrain(near.Dequeue());

            if (brain == null)
            {
                continue;
            }

            if (WhyNot(brain, player, death) is { } not)
            {
                brain.Watch?.Add($"no remark on {player.Name}'s {sight}: {not}");
                continue;
            }

            // The range query goes from sector to sector, not nearest first: any of them may be the one.
            tried++;

            if (speaker != null)
            {
                brain.Watch?.Add($"no remark on {player.Name}'s {sight}: another bot spoke");
            }
            else if (!brain.RollChattiness())
            {
                brain.Watch?.Add($"no remark on {player.Name}'s {sight}: did not feel like it (Talk {brain.Profile.Chattiness})");
            }
            else if (MindRequests.HoldsGrudge(brain, player) && (death || Utility.RandomBool()))
            {
                brain.Watch?.Add($"no remark on {player.Name}'s {sight}: it holds a grudge");
            }
            else
            {
                speaker = brain;
            }
        }

        if (speaker == null)
        {
            return tried == 0 ? Outcome.NotNow : Outcome.Silence;
        }

        _remarks[(int)sight]++;
        seen.RemarkAt = now;

        var line = LineFor(
            speaker, player,
            sight switch
            {
                MindSight.Gear  => fine ? MindSay.SeesFineGear : MindSay.SeesGear,
                MindSight.Kill  => MindSay.SeesKill,
                MindSight.Death => MindSay.SeesDeath,
                MindSight.Idle  => MindSay.SeesIdle,
                _               => MindSay.EmoteBack
            },
            what
        );

        if (death && BotPlaces.TryFind(speaker, speaker.Body, "healer", out var healer) && BotPlaces.Directions(healer, player.Location, null) is { } way)
        {
            line = $"{line}. {way}";
        }

        speaker.Watch?.Add($"remarks on {player.Name}'s {sight}: {line}");
        Say(speaker, player, line, sight);
        return Outcome.Said;
    }

    /// <summary>A line in this bot's manner, warmer to a friend and gruff to one it holds a grudge against.</summary>
    internal static string LineFor(BotBrain brain, PlayerMobile player, MindSay say, string what)
    {
        var standing = BotAddons.StandingOf(brain, player);
        var traits = MindConfig.Personality ? BotTraits.Of(brain.Profile) : BotTraits.Neutral;

        traits = BotStanding.IsFriend(standing) ? traits with { Warmth = 100 } :
            BotStanding.IsGrudge(standing) ? traits with { Warmth = 0 } : traits;

        return MindTone.Request(traits, say, what);
    }

    /// <summary>
    /// The bot speaks to a player who did not speak to it. They are talking now: the player's next line goes to it,
    /// and an LLM reply knows what it said. Not with a ghost, whose lines it may not even hear.
    /// </summary>
    internal static void Say(BotBrain brain, PlayerMobile player, string line, MindSight? sight)
    {
        var bot = brain.Body;
        SaidForTests?.Invoke(brain, player, line);

        // No greeting on top of it.
        BotManager.HoldGreetings(player);

        if (sight == MindSight.Emote)
        {
            bot.Direction = bot.GetDirectionTo(player);

            Timer.StartTimer(
                TimeSpan.FromMilliseconds(EmoteDelayMs),
                () =>
                {
                    if (bot is { Deleted: false, Alive: true } && StillThere(bot, player))
                    {
                        bot.Emote(line);
                    }
                }
            );

            return;
        }

        if (player.Alive)
        {
            BotManager.NoteAnswer(player, bot);
            BotChatHistory.Add(bot.Serial.Value, player.Serial.Value, $"{player.Name} is standing nearby.", line, Core.TickCount);
        }

        BotManager.Say(brain, line, player, null, () => StillThere(bot, player));
    }

    private static bool StillThere(PlayerMobile bot, PlayerMobile player) =>
        player is { Deleted: false, Hidden: false, NetState: not null } && player.Map == bot.Map && bot.InRange(player.Location, BotConfig.HearingRange);

    // For a watched bot near the player, once per reason.
    private static void Note(PlayerMobile player, Seen seen, string why)
    {
        if (seen.Why == why)
        {
            return;
        }

        seen.Why = why;

        foreach (var m in player.Map.GetMobilesInRange<PlayerMobile>(player.Location, Range))
        {
            BotManager.GetBrain(m)?.Watch?.Add(why);
        }
    }

    internal static string StatsLine() =>
        $"Mind: remarks: gear {_remarks[0]}, kill {_remarks[1]}, death {_remarks[2]}, emote {_remarks[3]}, idle {_remarks[4]}; questions to players: {MindAsk.Asked}";

    internal static string CostLine() =>
        $"Mind: {_scans} looks at the players, avg {(_scans > 0 ? _scanTotalMs / _scans : 0):F3} ms, slowest {_scanWorstMs:F2} ms";

    internal static void ClearForTests()
    {
        _seen.Clear();
        Running = false;
        MinuteMs = 60_000;
        SaidForTests = null;
        MindAsk.Chance = MindAsk.DefaultChance;
    }
}
