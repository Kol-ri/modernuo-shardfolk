// =====================================================================================
//  Shardfolk.PvP / PvpFight.cs
//
//  One killer's or hunter's fight with a person, a player or a bot, from noticing them to being
//  out of it again. It has its own timer, one tick and at most one step every 200 ms: a
//  player's running pace on foot, never faster. Nobody else has one, so this costs nothing for
//  the other bots. The core's think stands aside meanwhile (BotBrain.StartAddonFight).
//
//    Notice  it has picked a target, or was struck: nothing yet, for a reaction's time
//    Fight   weapon, spells, bandages and the chase, all by the game's own rules
//    Loot    a killer at the body of whom it killed (PvpLoot); whoever strikes it stops it
//    Retreat away from the foe: it is losing, the foe is where it cannot go, or the deed is done
//            and it does not stay to be found
//
//  Every tick asks PvpTargets.WhyNotFight. From the first tick until 5 minutes after the last
//  the bot stays in the world on foot (BotBrain.StayInWorld), so it cannot vanish with
//  somebody's belongings.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using Server.Items;
using Server.Logging;
using Server.Mobiles;
using Server.Spells;
using Server.Targeting;

namespace Server.Shardfolk;

public enum PvpMood
{
    Notice,
    Fight,
    Loot,
    Retreat
}

public sealed class PvpFight
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(PvpFight));

    internal const int StepMs = 200;
    internal const int StayMs = 5 * 60 * 1000;
    internal const string AtLine = "stopped at the guard line";

    private const int PureMageCastMs = 1500;
    private const int HybridCastMs = 6000;
    private const int SelfHealCastMs = 4000;
    private const int ManaReservePercent = 20;
    private const int RangedTiles = 6;
    private const int CastTiles = 10;

    // Farther than this a foe is out of the bot's sight.
    private const int LostTiles = 18;

    // Losing: this much less of its health left than the foe has, in percent of each.
    private const int BehindPercent = 45;

    // Shot at for this long without getting at them, it gives the spot up, for this long.
    private const int HelplessMs = 5_000;
    private const int AvoidMs = 15 * 60 * 1000;

    private const int RetreatMs = 45_000;
    private const int RetreatMinMs = 4_000;
    private const int StuckMs = 1_200;
    private const int DiveMs = 6_000;

    // A bot with a criminal flag does not go about its errands: the flag lasts two minutes.
    private const int CoolOffMs = 100_000;

    private static readonly string[] Taunts =
        ["Thy purse or thy life!", "Wrong road, friend.", "Nothing personal.", "Thou shouldst have stayed in town."];

    private static readonly string[] HunterTaunts =
        ["Thy crimes end here!", "I have been looking for thee.", "Justice, murderer!"];

    private static readonly List<PvpFight> _all = new();

    private readonly PvpState _state;
    private readonly BotBrain _brain;
    private readonly BotTraits _traits;
    private readonly BotCaster _caster = new();
    private readonly int _fleeHealthPercent;
    private readonly int _chaseMs;

    private TimerExecutionToken _timer;
    private bool _over;

    // Deadlines, all seeded in the constructor; the bools say which are set.
    private long _actAt;
    private long _nextStepAt;
    private long _nextCastAt;
    private long _nextHealCastAt;
    private long _closeAt;
    private bool _healing;
    private long _healAt;
    private bool _losing;
    private long _loseAt;
    private bool _chasing;
    private long _chaseAt;
    private Mobile _turnTo;
    private long _turnAt;
    private long _retreatAt;
    private long _lastMoveAt;
    private Point3D _lastAt;
    private int _lastHits;
    private long _hurtAt;

    private bool _engaged;
    private bool _mercyRolled;
    private bool _diveRolled;
    private bool _diving;
    private long _diveUntil;
    private bool _atLine;
    private bool _wonIt;

    private PvpLooting _looting;
    private long _reachBy;
    private bool _atBody;
    private bool _disturbed;

    private PathFollower _path;
    private IPoint3D _pathGoal;
    private IPoint3D _runTo;
    private int _runTries;

    public PlayerMobile Foe { get; private set; }

    public PvpMood Mood { get; private set; }

    /// <summary>The foe struck first. Such a fight does not count towards maxAttackersPerTarget.</summary>
    public bool Defending { get; private set; }

    public static IReadOnlyList<PvpFight> All => _all;

    private PlayerMobile Bot => _brain.Body;

    private PvpFight(PvpState state, BotBrain brain, PlayerMobile bot, PlayerMobile foe, bool defending)
    {
        var now = Core.TickCount;
        _state = state;
        _brain = brain;
        _traits = BotTraits.Of(state.Profile);
        Foe = foe;
        Defending = defending;
        _fleeHealthPercent = (int)Math.Clamp(Math.Round(BotAddons.Tune(brain, BotKnob.FleeHealthPercent, BotConfig.FleeHealthPercent)), 0, 100);
        _chaseMs = PvpReactions.ChaseFor(_traits);
        _actAt = now + PvpReactions.Delay(_traits);
        _nextStepAt = _nextCastAt = _nextHealCastAt = _closeAt = _healAt = _loseAt = _chaseAt = _turnAt = now;
        _retreatAt = _lastMoveAt = _hurtAt = _diveUntil = now;
        _lastAt = bot.Location;
        _lastHits = bot.Hits;
    }

    /// <summary>
    /// Starts a fight. The caller has asked <see cref="PvpTargets"/> (<paramref name="defending"/>: the foe struck
    /// first). Null if the bot cannot be taken from what it does.
    /// </summary>
    internal static PvpFight Start(PvpState state, BotBrain brain, PlayerMobile bot, PlayerMobile foe, bool defending)
    {
        if (state.Fight != null || !brain.StartAddonFight(defending ? $"fighting {BotCombat.Describe(foe)}" : "looking somebody over"))
        {
            return null;
        }

        var fight = new PvpFight(state, brain, bot, foe, defending);
        state.Fight = fight;
        _all.Add(fight);
        brain.StayInWorld(StayMs);
        brain.Watch?.Add(defending ? $"pvp: struck by {BotCombat.Describe(foe)}" : $"pvp: goes for {BotCombat.Describe(foe)}");
        PvpStats.Fights++;

        Timer.StartTimer(TimeSpan.FromMilliseconds(StepMs), TimeSpan.FromMilliseconds(StepMs), fight.Tick, out fight._timer);
        return fight;
    }

    /// <summary>How many bots have started on this one and are still at it.</summary>
    public static int AttackersOf(Mobile target)
    {
        var n = 0;

        foreach (var fight in _all)
        {
            if (fight.Foe == target && !fight.Defending && fight.Mood is PvpMood.Notice or PvpMood.Fight)
            {
                n++;
            }
        }

        return n;
    }

    /// <summary>True while this bot runs after <paramref name="victim"/>.</summary>
    public bool IsAfter(Mobile victim) => !_over && Foe == victim && Mood == PvpMood.Fight;

    internal static void EndAll(Map map, string why)
    {
        for (var i = _all.Count - 1; i >= 0; i--)
        {
            if (i < _all.Count && (_all[i].Bot?.Map == map || map.Name.InsensitiveEquals(_all[i]._state.Profile.HomeMap)))
            {
                _all[i].End(why);
            }
        }
    }

    // ---- The tick --------------------------------------------------------------------

    internal void Tick()
    {
        var start = Stopwatch.GetTimestamp();

        try
        {
            TickCore();
        }
        catch (Exception ex)
        {
            // One bad tick must not repeat five times a second.
            logger.Error(ex, "Shardfolk.PvP: {Name}'s fight failed", _state.Profile.Name);
            End("something went wrong");
        }
        finally
        {
            // Counted as think time, or [BotStats would not show what fights cost.
            BotManager.RecordThink(Stopwatch.GetTimestamp() - start, _brain, "pvp fight");
        }
    }

    private void TickCore()
    {
        if (_over)
        {
            _timer.Cancel();
            return;
        }

        var bot = Bot;

        if (bot is not { Deleted: false, Alive: true } || _brain.IsControlled || !_brain.InFight)
        {
            End(bot is { Deleted: false, Alive: false } ? "it died" : "it is gone or under control");
            return;
        }

        if (PvpTargets.WhyOff(bot) is { } off)
        {
            End(off);
            return;
        }

        var now = Core.TickCount;

        if (bot.Hits < _lastHits)
        {
            _hurtAt = now;
        }

        _lastHits = bot.Hits;

        if (Mood == PvpMood.Loot)
        {
            Loot(bot, now);
            return;
        }

        if (Foe is not { Deleted: false } || !Foe.Alive)
        {
            FoeFell(bot);
            return;
        }

        if (Mood != PvpMood.Retreat && PvpTargets.WhyNotFight(_state, bot, Foe) is { } why)
        {
            // Out of its reach but still at it: away from there. Else it is over.
            if (IsStruckBy(bot, Foe) && !BotManager.IsBot(Foe))
            {
                Retreat(bot, $"foe {why}");
            }
            else
            {
                End($"foe {why}");
            }

            return;
        }

        switch (Mood)
        {
            case PvpMood.Notice:
                {
                    Notice(bot, now);
                    break;
                }
            case PvpMood.Fight:
                {
                    Fight(bot, now);
                    break;
                }
            default:
                {
                    Run(bot, now);
                    break;
                }
        }
    }

    private static bool IsStruckBy(PlayerMobile bot, Mobile foe) => BotFight.CurrentAttacker(bot) == foe || foe.Combatant == bot;

    private void Notice(PlayerMobile bot, long now)
    {
        if (now - _actAt < 0)
        {
            return;
        }

        // Things may have changed while it made up its mind.
        if (!Defending && PvpTargets.WhyNotStart(_state, _brain, bot, Foe) is { } why)
        {
            End($"thought better of it: {why}");
            return;
        }

        if (!Defending && PvpReactions.Taunts(_traits))
        {
            var lines = _state.Role == PvpRole.Hunter ? HunterTaunts : Taunts;
            bot.Say(lines[Utility.Random(lines.Length)]);
            _nextCastAt = now + PvpReactions.Delay(_traits);
        }

        Mood = PvpMood.Fight;
        _closeAt = now;
        _brain.SetActivity($"fighting {BotCombat.Describe(Foe)}");
    }

    // ---- Fighting ----------------------------------------------------------------------

    private void Fight(PlayerMobile bot, long now)
    {
        var foe = Foe;

        if (CheckLosing(bot, foe, now))
        {
            return;
        }

        if (!_brain.Rooted && now - _hurtAt < 1000 && now - _closeAt >= HelplessMs && IsStruckBy(bot, foe))
        {
            _state.AvoidMap = bot.Map;
            _state.AvoidAt = foe.Location;
            _state.AvoidUntil = now + AvoidMs;
            Retreat(bot, "hit from where it cannot get to");
            return;
        }

        if (_caster.Tick(bot))
        {
            return;
        }

        if (SelfCare(bot, now))
        {
            return;
        }

        TurnTo(bot, now);
        foe = Foe;

        BotCombat.EnsureArmed(bot);

        // Sets the Combatant: ModernUO flags it now, as it does a player.
        if (BotCombat.Engage(bot, foe) && !_engaged)
        {
            _engaged = true;
            _brain.Watch?.Add($"pvp: attacks {BotCombat.Describe(foe)}");
            PvpScene.Of(_brain)?.Attacks(bot, foe, Defending);
        }

        if (TryCastAttack(bot, foe, now))
        {
            _closeAt = now;
            return;
        }

        var pureMage = BotCombat.IsPureMage(bot, BotCombat.CastSkill);
        var ranged = bot.Weapon is BaseRanged || pureMage && bot.Mana * 100 >= bot.ManaMax * ManaReservePercent;
        var range = ranged ? RangedTiles : 1;

        if (bot.InRange(foe, range) && (!ranged || bot.InLOS(foe)))
        {
            _closeAt = now;
            _chasing = false;
            _atLine = false;
            bot.Direction = bot.GetDirectionTo(foe);
            return;
        }

        Chase(bot, foe, range, now);
    }

    private void Chase(PlayerMobile bot, Mobile foe, int range, long now)
    {
        // Held in place by a test scene: it waits for the foe, and lets go of one that left.
        if (_brain.Rooted)
        {
            if (!bot.InRange(foe, LostTiles))
            {
                End("they got away");
            }

            return;
        }

        if (!_chasing)
        {
            _chasing = true;
            _chaseAt = now + PvpReactions.Delay(_traits);
        }

        if (now - _chaseAt < 0)
        {
            return;
        }

        var hurtFoe = foe.Hits * 100 <= foe.HitsMax * 35;

        if (hurtFoe && !_mercyRolled && !bot.InRange(foe, 3) && foe.Combatant != bot)
        {
            _mercyRolled = true;

            if (PvpReactions.LetsGo(_traits))
            {
                Leave(bot, "let them go");
                return;
            }
        }

        if (now - _closeAt >= _chaseMs || !bot.InRange(foe, LostTiles))
        {
            Leave(bot, "they got away");
            return;
        }

        if (_diving && now - _diveUntil >= 0)
        {
            Retreat(bot, "back out from the guards");
            return;
        }

        PvpScene.Of(_brain)?.Chases(bot, foe);
        Step(bot, foe, range, now);

        if (!_atLine)
        {
            return;
        }

        if (!_diveRolled)
        {
            _diveRolled = true;

            if (PvpGuards.MayDive(_state, _traits, foe))
            {
                _diving = true;
                _diveUntil = now + DiveMs;
                _atLine = false;
                _path = null;
                PvpStats.Dives++;
                _brain.Watch?.Add("pvp: follows past the guard line");
                PvpScene.Of(_brain)?.Note($"{bot.Name} follows past the guard line");
                return;
            }
        }

        Retreat(bot, AtLine);
    }

    private bool CheckLosing(PlayerMobile bot, Mobile foe, long now)
    {
        // It has nowhere to run: it fights on.
        if (_brain.Rooted)
        {
            return false;
        }

        var mine = bot.Hits * 100 / Math.Max(1, bot.HitsMax);
        var theirs = foe.Hits * 100 / Math.Max(1, foe.HitsMax);

        if (mine > _fleeHealthPercent && mine + BehindPercent > theirs)
        {
            _losing = false;
            return false;
        }

        if (!_losing)
        {
            _losing = true;
            _loseAt = now + PvpReactions.Delay(_traits);
            return false;
        }

        if (now - _loseAt < 0)
        {
            return false;
        }

        PvpStats.GaveUp++;
        Retreat(bot, $"losing, {mine}% against {theirs}%");
        return true;
    }

    /// <summary>Somebody else strikes it, and is the easier one: turns to them, after a moment.</summary>
    private void TurnTo(PlayerMobile bot, long now)
    {
        var other = BotFight.CurrentAttacker(bot) as PlayerMobile;

        if (other == null || other == Foe || PvpTargets.WhyNotFight(_state, bot, other) != null ||
            PvpTargets.Strength(other) >= PvpTargets.Strength(Foe))
        {
            _turnTo = null;
            return;
        }

        if (_turnTo != other)
        {
            _turnTo = other;
            _turnAt = now + PvpReactions.Delay(_traits);
            return;
        }

        if (now - _turnAt < 0)
        {
            return;
        }

        Foe = other;
        Defending = true;
        _turnTo = null;
        _path = null;
        _closeAt = now;
        _brain.Watch?.Add($"pvp: turns to {BotCombat.Describe(other)}");
        PvpScene.Of(_brain)?.TurnsTo(bot, other);
    }

    private bool TryCastAttack(PlayerMobile bot, Mobile foe, long now)
    {
        if (bot.Skills.Magery.Value < BotCombat.CastSkill || now - _nextCastAt < 0 || bot.Spell != null ||
            !bot.InRange(foe, CastTiles) || !bot.InLOS(foe) || bot.Mana * 100 < bot.ManaMax * ManaReservePercent)
        {
            return false;
        }

        if (!_caster.Cast(BotCombat.ChooseAttackSpell(bot), foe))
        {
            return false;
        }

        _nextCastAt = now + PvpReactions.Delay(_traits) + (BotCombat.IsPureMage(bot, BotCombat.CastSkill) ? PureMageCastMs : HybridCastMs);
        return true;
    }

    /// <summary>Bandages itself, or casts a cure or heal, a reaction's time after it needs it. True if a spell started.</summary>
    private bool SelfCare(PlayerMobile bot, long now)
    {
        if (bot.Hits * 100 >= bot.HitsMax * 80 && !bot.Poisoned)
        {
            _healing = false;
            return false;
        }

        if (!_healing)
        {
            _healing = true;
            _healAt = now + PvpReactions.Delay(_traits);
            return false;
        }

        if (now - _healAt < 0 || BandageContext.GetContext(bot) != null)
        {
            return false;
        }

        if (bot.Skills.Healing.Value >= BotCombat.BandageSkill && BotCombat.CanBandage(bot, bot))
        {
            if (BotCombat.TryBandage(bot, bot))
            {
                BotStats.Add(BotStat.Bandaged);
            }

            _healing = false;
            return false;
        }

        if (bot.Hits * 100 >= bot.HitsMax * 60 && !bot.Poisoned || bot.Skills.Magery.Value < BotCombat.CastSkill ||
            now - _nextHealCastAt < 0 || bot.Spell != null || !_caster.Cast(BotCombat.ChooseHealSpell(bot, bot), bot))
        {
            return false;
        }

        _healing = false;
        _nextHealCastAt = now + SelfHealCastMs;
        return true;
    }

    // ---- Getting away --------------------------------------------------------------------

    /// <summary>Breaks off a chase. One that broke the law goes out of sight first.</summary>
    private void Leave(PlayerMobile bot, string why)
    {
        if (bot.Criminal || bot.Murderer)
        {
            Retreat(bot, why);
        }
        else
        {
            End(why);
        }
    }

    private void Retreat(PlayerMobile bot, string why)
    {
        if (Mood == PvpMood.Retreat)
        {
            return;
        }

        if (_brain.Rooted)
        {
            End(why);
            return;
        }

        Mood = PvpMood.Retreat;
        _retreatAt = _lastMoveAt = Core.TickCount;
        _lastAt = bot.Location;
        _runTo = null;
        _path = null;
        _caster.Clear();
        BotCombat.Disengage(bot);

        if (bot.Target != null)
        {
            bot.Target.Cancel(bot, TargetCancelType.Canceled);
        }

        _brain.SetActivity("getting away");
        _brain.Watch?.Add($"pvp: gets away ({why})");
        PvpScene.Of(_brain)?.RunsAway(bot, why);
    }

    private void Run(PlayerMobile bot, long now)
    {
        var ran = now - _retreatAt;
        var foe = Foe;
        var foeNear = foe is { Deleted: false, Alive: true } && foe.Map == bot.Map && bot.InRange(foe, LostTiles);
        var seen = BotBrain.PlayerCharacterSees(bot.Map, bot.Location);

        if (ran >= RetreatMs || ran >= RetreatMinMs && (!seen || !foeNear && BotFight.CurrentAttacker(bot) == null))
        {
            End("got away");
            return;
        }

        // Out of sight of everybody two bots drop it at once.
        if (!seen && foeNear && BotManager.IsBot(foe))
        {
            End("nobody sees them");
            return;
        }

        if (_caster.Tick(bot) || SelfCare(bot, now))
        {
            return;
        }

        if (bot.Location != _lastAt)
        {
            _lastAt = bot.Location;
            _lastMoveAt = now;
        }
        else if (now - _lastMoveAt >= StuckMs)
        {
            _lastMoveAt = now;
            _runTo = null;
            _runTries++;
        }

        if (_runTo == null || bot.InRange(_runTo, 2))
        {
            var from = foe is { Deleted: false } && foe.Map == bot.Map ? foe.Location : bot.Location;

            if (PvpGuards.AwayFrom(bot, from, _runTries) is not { } goal)
            {
                return;
            }

            _runTo = goal;
        }

        Step(bot, _runTo, 1, now);
    }

    // ---- Steps -------------------------------------------------------------------------

    /// <summary>One running step, if one is due: on average never more than one in 200 ms, and never two in one tick.</summary>
    private void Step(PlayerMobile bot, IPoint3D goal, int range, long now)
    {
        if (now - _nextStepAt < 0 || bot.Spell is Spell { IsCasting: true })
        {
            return;
        }

        _nextStepAt = now - _nextStepAt >= StepMs ? now + StepMs : _nextStepAt + StepMs;

        if (_path == null || !ReferenceEquals(_pathGoal, goal))
        {
            // PathFollower tries a second way when the first is blocked: a turned-down step moved nothing.
            _path = new PathFollower(bot, goal) { Mover = (d, _) => TakeStep(bot, d) };
            _pathGoal = goal;
        }

        _path.Follow(range);
    }

    private MoveResult TakeStep(PlayerMobile bot, Direction d)
    {
        if (!_diving)
        {
            var x = bot.X;
            var y = bot.Y;
            Movement.Movement.Offset(d, ref x, ref y);

            if (PvpGuards.IsGuarded(bot.Map, new Point3D(x, y, bot.Z)) && !PvpGuards.IsGuarded(bot.Map, bot.Location))
            {
                _atLine = true;
                return MoveResult.Blocked;
            }
        }

        return _brain.StepOrOpenDoor(bot, d);
    }

    // ---- The end -------------------------------------------------------------------------

    private void FoeFell(PlayerMobile bot)
    {
        if (Mood == PvpMood.Retreat)
        {
            Run(bot, Core.TickCount);
            return;
        }

        _wonIt = Foe?.LastKiller == bot;
        _brain.Watch?.Add(_wonIt ? $"pvp: killed {BotCombat.Describe(Foe)}" : "pvp: the foe is dead or gone");

        if (_wonIt && BotFight.CurrentAttacker(bot) == null && PvpLoot.Begin(_state, bot, Foe) is { } looting &&
            (!_brain.Rooted || bot.InRange(looting.Corpse, PvpLooting.ReachTiles)))
        {
            var now = Core.TickCount;
            Tell();
            Mood = PvpMood.Loot;
            _looting = looting;
            _actAt = now + PvpReactions.Delay(_traits);
            _reachBy = _actAt + PvpLooting.ReachMs;
            _caster.Clear();
            BotCombat.Disengage(bot);
            _brain.SetActivity("going through somebody's belongings");
            return;
        }

        GoFromBody(bot, "won");
    }

    // It does not stay by the body.
    private void GoFromBody(PlayerMobile bot, string why)
    {
        if (bot.Criminal || bot.Murderer)
        {
            Tell();
            Retreat(bot, "the deed is done");
        }
        else
        {
            End(why);
        }
    }

    private void Loot(PlayerMobile bot, long now)
    {
        // Struck: it gets up after a reaction's time, and what it does next is as for anybody who is struck.
        if (BotFight.CurrentAttacker(bot) is { Alive: true })
        {
            if (!_disturbed)
            {
                _disturbed = true;
                _actAt = now + PvpReactions.Delay(_traits);
            }

            if (now - _actAt >= 0)
            {
                PvpScene.Of(_brain)?.Note($"{bot.Name} was struck and leaves the body");
                End("struck at the body");
            }

            return;
        }

        if (now - _actAt < 0)
        {
            return;
        }

        var corpse = _looting.Corpse;

        if (corpse.Deleted || corpse.Map != bot.Map || !_atBody && now - _reachBy >= 0)
        {
            GoFromBody(bot, "could not get to the body");
            return;
        }

        if (!bot.InRange(corpse, PvpLooting.ReachTiles))
        {
            Step(bot, corpse, PvpLooting.ReachTiles, now);
            return;
        }

        _atBody = true;

        if (_looting.Tick(bot, now))
        {
            _brain.Watch?.Add($"pvp: took {_looting.Gold} gold from the body");
            PvpScene.Of(_brain)?.LeavesBody(bot, corpse);
            GoFromBody(bot, "won");
        }
    }

    private bool _told;

    // Listeners take the end of a fight with a player for one the player started: only those are told.
    private void Tell()
    {
        if (_told || Foe == null)
        {
            return;
        }

        _told = true;

        if (Defending || BotManager.IsBot(Foe))
        {
            var outcome = Mood == PvpMood.Retreat ? BotFightOutcome.Fled : BotFightOutcome.Defended;
            BotEvents.RaiseFightEnded(_brain, Foe, outcome, _wonIt);
        }
    }

    /// <summary>The fight is over and the bot goes back to work, on foot for another five minutes.</summary>
    internal void End(string why)
    {
        if (_over)
        {
            return;
        }

        _over = true;
        _timer.Cancel();
        _all.Remove(this);
        _state.Fight = null;
        _state.NextSearchAt = Core.TickCount + 15_000;
        _caster.Clear();
        _path = null;

        var bot = Bot;
        _brain.Watch?.Add($"pvp: over ({why})");
        PvpScene.Of(_brain)?.Note($"over: {_state.Profile.Name} ({why})");

        if (bot is not { Deleted: false })
        {
            return;
        }

        if (bot.Alive)
        {
            Tell();
        }

        _brain.EndAddonFight();

        if (bot.Target != null && bot.Spell == null)
        {
            bot.Target.Cancel(bot, TargetCancelType.Canceled);
        }

        CallOff(bot, Foe);

        if (!bot.Alive || _brain.IsControlled)
        {
            return;
        }

        _brain.StayInWorld(StayMs);

        if (bot.Criminal)
        {
            _brain.PauseFor(TimeSpan.FromMilliseconds(CoolOffMs));
        }
    }

    /// <summary>Between two bots a fight that one breaks off is over for both, or the other would go on where nobody sees it.</summary>
    internal static void CallOff(PlayerMobile bot, Mobile foe)
    {
        if (foe is not { Deleted: false, Alive: true } || !bot.Alive || BotManager.GetBrain(foe) is not { } other || BotManager.GetBrain(bot) is not { } own)
        {
            return;
        }

        if (PvpRoles.Get(other)?.Fight is { } fight && fight.Foe == bot)
        {
            fight.End("called off");
        }

        if (other.IsControlled)
        {
            return;
        }

        other.DropFight(bot);
        own.DropFight(foe);
    }
}
