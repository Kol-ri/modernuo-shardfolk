// =====================================================================================
//  Shardfolk.Parties / BotCompanion.cs
//
//  A bot that a real player has added to their party. While it is a companion the bot
//  stops its job (BotJobs) and this class drives it instead, on its own fast timer:
//
//    - follows its master (the player who invited it), or holds a spot when told to stay
//    - fights for real: it sets Combatant and the engine swings its weapon; mages cast
//      real spells (reagents and mana are spent), healers use real bandages
//    - picks its own fights: anything attacking the party, and (Aggressive stance)
//      hostile monsters near the master; gives up for a while on a foe it cannot get to
//    - walks for real: a stuck companion sidesteps and says so, never teleports beside its
//      master (only CatchUp, past catchUpRange, "recalls")
//    - buys its outfit upgrades while its master waits in town (CompanionShopping.cs)
//    - heals and cures itself and the rest of the party
//    - obeys spoken or party-chat commands from its master (see BotCompanionHooks.cs)
//
//  Joining: the player uses the normal party "Add" on the bot. The bot notices the
//  pending invitation in its think loop and accepts or declines (PartyConfig.*).
//  Leaving: "<name> leave", the master removing it, the party disbanding, or the master
//  logging out (logout removes them from the party).
//
//  Nothing here is saved: parties do not survive a restart, so neither do companions.
//
//  Anti-exploit: on joining, the bot moves its gold and other loose pack items to its
//  bank, and everything it is given for the job (weapon, shield, armor, spellbook,
//  supplies) is blessed and immovable. A companion that dies leaves nothing worth looting,
//  so inviting bots and letting them die is not a gold farm.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Engines.PartySystem;
using Server.Items;
using Server.Logging;
using Server.Mobiles;
using Server.Spells;
using Server.Targeting;

namespace Server.Shardfolk;

public enum CompanionStance
{
    /// <summary>Attacks hostile monsters near the master, and anything attacking the party.</summary>
    Aggressive,

    /// <summary>Only fights what attacks the party, or what it is told to attack.</summary>
    Defensive,

    /// <summary>Only fights what it is told to attack.</summary>
    Passive
}

public sealed partial class BotCompanion
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotCompanion));

    private static readonly string[] BattleCries =
    {
        "Have at thee!", "For Britannia!", "Over here, beast!", "I've got this one!", "Stand fast!"
    };

    private readonly BotBrain _brain;
    private TimerExecutionToken _timer;

    public Mobile Master { get; private set; }
    internal PlayerMobile Body => _brain.Body;
    internal BotProfile Profile => _brain.Profile;
    public CompanionStance Stance { get; private set; } = CompanionStance.Aggressive;

    private bool _staying;
    private Point3D _stayPoint;
    private Mobile _orderedTarget;

    // The foe of the last tick, to tell listeners when a fight with it ends (BotEvents.FightEnded).
    private Mobile _lastFoe;
    private bool _healMasterRequested;
    private bool _regrouping;          // "come": ignore fights until back at the master's side
    private long _regroupUntil;

    // Spell waiting for its target cursor.
    private readonly BotCaster _caster = new();

    // Movement. A stuck spell starts when the bot stops getting closer to its goal; it then
    // sidesteps every stuckSeconds, and says so once after three times that.
    private PathFollower _path;
    private IPoint3D _pathGoal;
    private Point3D _lastLocation;
    private Point3D _lastGoalLocation;
    private int _goalBest = int.MaxValue;
    private long _goalBestAt;
    private long _lastSidestepAt;
    private bool _stuckSaid;
    private long _lastMoveAt;

    // Chasing a foe: closest it got while out of attack range, and when it gives up if it gets
    // no closer (a deadline, like core BotFight's hunt reach). One path check per stall.
    private readonly CompanionUnreachable _unreachable = new();
    private Mobile _chaseFoe;
    private int _chaseBest = int.MaxValue;
    private long _chaseBy;
    private long _chaseCloserAt;
    private bool _chasePathChecked;

    // The A* search covers a 38-tile box; past this a failed path check says nothing.
    private const int ChasePathCheckRange = 32;
    private const int ChasePathCheckAfterMs = 1000;

    // Deadlines (tick counts; compared by subtraction only)
    private long _deadSince;
    private bool _dead;
    private long _nextSupplyAt;
    private long _nextOffensiveCastAt;
    private long _nextBattleCryAt;
    private long _farSince;
    private bool _far;

    private bool _replyViaParty;

    // When it last cast a spell (any, or an attack spell), applied a bandage, or ran low on
    // mana, so a kill only trains what it used.
    internal long LastCastAt { get; private set; }
    internal long LastOffensiveCastAt { get; private set; }
    internal long LastBandageAt { get; private set; }
    internal long LastLowManaAt { get; private set; }

    // Danger judgement: foes already warned about, and a hopeless order waiting to be repeated.
    private readonly HashSet<Serial> _warned = new();
    private Serial _confirmTarget;
    private long _confirmUntil;
    private const int ConfirmWindowMs = 20000;

    // Items moved to the bank on joining; moved back to the pack when the bot leaves.
    private readonly List<Item> _stashed = new();

    private BotCompanion(BotBrain brain, Mobile master)
    {
        _brain = brain;
        Master = master;
    }

    // =================================================================================
    //  Joining and leaving
    // =================================================================================

    /// <summary>
    /// Called from the core think loop (BotParties.OnThink). If the bot has a pending party
    /// invitation, waits a moment (so it doesn't answer instantly), then accepts or declines.
    /// Returns true while an invitation is being handled.
    /// </summary>
    internal static bool CheckInvite(BotBrain brain, PlayerMobile bot)
    {
        // A pending invitation is stored as the inviter in bot.Party (see Party.Invite).
        if (bot.Party is not Mobile inviter)
        {
            BotParties.ClearPendingInvite(brain);
            return false;
        }

        if (!BotParties.TryGetPendingInvite(brain, out var answerAt))
        {
            BotParties.SetPendingInvite(brain, Core.TickCount + Utility.RandomMinMax(1200, 3000));
            return true;
        }

        if (Core.TickCount - answerAt < 0)
        {
            return true;
        }

        BotParties.ClearPendingInvite(brain);

        var handler = PartyCommands.Handler;

        if (handler == null)
        {
            return false;
        }

        var refusal = WhyRefuse(brain, bot, inviter);

        if (refusal != null)
        {
            handler.OnDecline(bot, inviter);
            bot.Say(refusal);
            return true;
        }

        handler.OnAccept(bot, inviter);

        // OnAccept can still refuse (faction clash, party full); only start if we're in.
        if (Party.Get(bot)?.Contains(inviter) == true)
        {
            Begin(brain, bot, inviter);
        }

        return true;
    }

    /// <summary>
    /// "Join my party", asked in plain words: the player's own invitation, made for them, if the bot will
    /// take it. It says so by joining (<see cref="CheckInvite"/>); a no comes at once, with the reason.
    /// </summary>
    internal static BotRequestResult TryPartyUp(BotBrain brain, PlayerMobile player, BotRequest request)
    {
        var bot = brain.Body;
        var party = Party.Get(player);

        // The limits of the party menu's "Add" (Engines/Party/AddPartyTarget.cs) apply here too.
        var refusal =
            BotParties.GetCompanion(brain)?.Master == player ? "I'm with you already." :
            bot.Party is Mobile || Party.Get(bot) != null ? "I'm in a party already." :
            brain.BusyWith != null || brain.Request is { } other && other.Player != player ? "I can't, not just now." :
            party != null && party.Leader != player ? "Your party's leader has to ask me." :
            party != null && party.Members.Count + party.Candidates.Count >= Party.Capacity ? "Your party's full." :
            WhyRefuse(brain, bot, player);

        if (refusal != null)
        {
            if (!request.Probe)
            {
                BotRequests.Reply(brain, player, request.Text, refusal);
            }

            return BotRequestResult.Refused(refusal);
        }

        if (!request.Probe)
        {
            Party.Invite(player, bot);

            // A faction clash is refused by the party itself, which has told the player.
            if (bot.Party is not Mobile)
            {
                return BotRequestResult.Refused("the party would not take it");
            }

            BotManager.NoteAnswer(player, bot);
        }

        return BotRequestResult.Started;
    }

    private static string WhyRefuse(BotBrain brain, PlayerMobile bot, Mobile inviter)
    {
        if (!PartyConfig.Enabled)
        {
            return "Sorry, I travel alone.";
        }

        // Only real players can recruit; bots never invite each other.
        if (inviter.NetState == null || inviter.Deleted || BotManager.IsBot(inviter))
        {
            return "No thanks.";
        }

        if (!bot.InRange(inviter.Location, PartyConfig.InviteRange))
        {
            return "Come closer if you want to talk business.";
        }

        if (!IsFighter(bot))
        {
            return "Me? I'm no fighter. Find yourself an adventurer.";
        }

        if (CountCompanions(Party.Get(inviter)) >= PartyConfig.MaxPerPlayer)
        {
            return "You've already got enough sellswords following you.";
        }

        if (inviter is PlayerMobile { Murderer: true })
        {
            return "I don't run with murderers.";
        }

        // Joining would whisk it out of the trouble it made, and catch-up would carry it off.
        if (bot.Criminal || bot.Murderer || brain.MustStay)
        {
            return "Best not be seen with me right now.";
        }

        if (BotAddons.StandingOf(brain, inviter) < BotStanding.Grudge)
        {
            return "With you? After what you did? No.";
        }

        return null;
    }

    /// <summary>A bot can be a companion if it has at least one usable combat skill.</summary>
    private static bool IsFighter(PlayerMobile bot) =>
        BestWeaponSkill(bot, out _) >= PartyConfig.MinCombatSkill ||
        bot.Skills.Magery.Value >= PartyConfig.MinCombatSkill;

    private static int CountCompanions(Party party)
    {
        if (party == null)
        {
            return 0;
        }

        var n = 0;

        for (var i = 0; i < party.Members.Count; i++)
        {
            if (BotManager.IsBot(party.Members[i].Mobile))
            {
                n++;
            }
        }

        return n;
    }

    private static void Begin(BotBrain brain, PlayerMobile bot, Mobile master)
    {
        var c = new BotCompanion(brain, master);
        BotParties.SetCompanion(brain, c);
        brain.TakeControl($"adventuring in {master.Name}'s party");

        c._lastLocation = bot.Location;
        c._goalBestAt = Core.TickCount;
        c._lastSidestepAt = Core.TickCount;
        c._chaseBy = Core.TickCount;
        c._chaseCloserAt = Core.TickCount;
        c._nextShopCheckAt = Core.TickCount;
        c._lastMoveAt = Core.TickCount;
        c._deadSince = Core.TickCount;
        c._farSince = Core.TickCount;
        c._regroupUntil = Core.TickCount;
        c._nextSupplyAt = Core.TickCount;
        c._nextOffensiveCastAt = Core.TickCount;
        c._nextBattleCryAt = Core.TickCount;

        // "Long ago": an hour before joining, so nothing counts as used yet.
        c.LastCastAt = Core.TickCount - 3_600_000;
        c.LastOffensiveCastAt = c.LastCastAt;
        c.LastBandageAt = c.LastCastAt;
        c.LastLowManaAt = c.LastCastAt;
        c._confirmUntil = Core.TickCount;

        c.StashValuables(bot);
        Outfit(bot);
        c.TopUpSupplies(bot);

        // An add-on that keeps notes about players records the party itself (BotEvents.PartyChanged).
        if (!BotAddons.PlayerNotesTaken)
        {
            brain.Profile.Remember($"Joined {master.Name}'s party to go adventuring.");
        }

        BotEvents.RaisePartyChanged(brain, master, true);

        Timer.StartTimer(
            TimeSpan.FromMilliseconds(PartyConfig.ThinkMs),
            TimeSpan.FromMilliseconds(PartyConfig.ThinkMs),
            c.Tick,
            out c._timer
        );

        c._replyViaParty = true;
        c.Reply($"Lead the way, {master.Name}. Say '{FirstName(bot)} help' for orders.");

        logger.Information("Shardfolk: {Name} joined {Master}'s party as a companion", bot.Name, master.Name);
    }

    /// <summary>
    /// Stops being a companion and hands the bot back to its job. Leaves the party if it is
    /// still in one. <paramref name="farewell"/> is said in party chat first (null = silent).
    /// </summary>
    internal void End(string farewell)
    {
        _timer.Cancel();

        var bot = _brain.Body;

        if (bot != null && !bot.Deleted)
        {
            if (farewell != null)
            {
                Reply(farewell);
            }

            StopFighting(bot);
            bot.Target?.Cancel(bot, TargetCancelType.Canceled);

            var party = Party.Get(bot);

            if (party != null)
            {
                party.Remove(bot);
            }

            UnstashValuables(bot);

            if (Master != null)
            {
                if (!BotAddons.PlayerNotesTaken)
                {
                    _brain.Profile.Remember($"Adventured with {Master.Name} for a while.");
                }

                BotEvents.RaisePartyChanged(_brain, Master, false);
            }

            logger.Information("Shardfolk: {Name} is no longer a companion", bot.Name);
        }

        Master = null;
        _orderedTarget = null;
        _lastFoe = null;
        _chaseFoe = null;
        _shopVendor = null;
        _caster.Clear();
        _warned.Clear();
        _unreachable.Clear();
        _path = null;
        _pathGoal = null;

        if (BotParties.GetCompanion(_brain) == this)
        {
            BotParties.ClearCompanion(_brain, this);
            _brain.ReleaseControl();
        }
    }

    // =================================================================================
    //  The tick
    // =================================================================================

    private void Tick()
    {
        var bot = _brain.Body;

        if (bot == null || bot.Deleted)
        {
            End(null);
            return;
        }

        var master = Master;
        var party = Party.Get(bot);

        // Removed by the master, party disbanded, master logged out (logout leaves the party).
        if (master == null || master.Deleted || party == null || !party.Contains(master))
        {
            End(null);
            return;
        }

        try
        {
            if (!bot.Alive)
            {
                TickDead(bot, master);
                return;
            }

            // Back on its feet by someone else's hand: a player's resurrection (BotManager.OfferResurrection) or staff.
            if (_dead)
            {
                _dead = false;
                Reply("Thank you! I owe you one.");
            }

            if (bot.Mana < bot.ManaMax * PartyConfig.ManaReservePercent / 100)
            {
                LastLowManaAt = Core.TickCount;
            }

            if (CatchUp(bot, master))
            {
                return;
            }

            if (Core.TickCount - _nextSupplyAt >= 0)
            {
                _nextSupplyAt = Core.TickCount + PartyConfig.SupplySeconds * 1000L;
                TopUpSupplies(bot);
            }

            EnsureArmed(bot);

            // A spell is being cast or waiting for its target: nothing else this tick.
            if (_caster.Tick(bot))
            {
                return;
            }

            if (_regrouping && (bot.InRange(master.Location, 2) || Core.TickCount - _regroupUntil >= 0))
            {
                _regrouping = false;
            }

            var target = _regrouping ? null : ChooseTarget(bot, master, party);

            if (_lastFoe != null && _lastFoe != target)
            {
                BotEvents.RaiseFightEnded(_brain, _lastFoe, BotFightOutcome.Controlled, _lastFoe.Deleted || !_lastFoe.Alive);
            }

            _lastFoe = target;

            // Healing can happen mid-fight (bandages don't need free hands in this era).
            if (TryHeal(bot, master, party, target != null))
            {
                return;
            }

            if (target != null)
            {
                // A fight cancels a shopping trip, and the master must then wait out of combat again.
                CancelShopping(null);
                _idle.Reset();
                Fight(bot, target);
            }
            else
            {
                _chaseFoe = null;
                StopFighting(bot);

                if (!TickShopping(bot, master, party))
                {
                    Regroup(bot, master);
                }
            }
        }
        catch (Exception ex)
        {
            // Never let one bad tick kill the timer or spam the log every 200 ms.
            logger.Error(ex, "Shardfolk: companion {Name} failed", bot.Name);
            End("Something's wrong... I need to head back to town.");
        }
    }

    /// <summary>
    /// The master recalled, gated or ran far ahead. After a short delay the bot "catches up"
    /// (appears next to them), the way a player would recall after their friend.
    /// </summary>
    private bool CatchUp(PlayerMobile bot, Mobile master)
    {
        var far = master.Map != bot.Map || !bot.InRange(master.Location, PartyConfig.CatchUpRange);

        if (!far)
        {
            _far = false;
            return false;
        }

        if (!_far)
        {
            _far = true;
            _farSince = Core.TickCount;
            StopFighting(bot);
            return true;
        }

        if (Core.TickCount - _farSince < PartyConfig.CatchUpDelaySeconds * 1000L)
        {
            return true;
        }

        _far = false;

        if (master.Map == null || master.Map == Map.Internal)
        {
            return true; // Master is logging out or in limbo; the party check will end us.
        }

        if (BotPopulator.TryFindSpot(master.Map, master.X, master.Y, master.Z, 2, out var spot, bot))
        {
            _staying = false;
            _path = null;
            CancelShopping(null);
            bot.MoveToWorld(spot, master.Map);
            bot.PlaySound(0x1FC); // Recall
        }

        return true;
    }

    // ---- Death --------------------------------------------------------------------

    private void TickDead(PlayerMobile bot, Mobile master)
    {
        if (!_dead)
        {
            _dead = true;
            _deadSince = Core.TickCount;
            _orderedTarget = null;
            _chaseFoe = null;
            _caster.Clear();
            CancelShopping(null);
            StopFighting(bot);

            // The core's death handling, which tells this for other bots, does not run for a companion.
            BotNews.BotDied(_brain, bot);
            BotDeeds.NoteDeath(_brain, bot.LastKiller);
        }

        // Ghosts follow along so they can be revived where the party is.
        if (!CatchUp(bot, master))
        {
            MoveToward(bot, master, 2);
        }

        if (Core.TickCount - _deadSince < PartyConfig.ReviveSeconds * 1000L)
        {
            return;
        }

        if (bot.Map?.CanFit(bot.Location, 16, false, false) != true)
        {
            return; // Wait until the ghost stands somewhere a body fits.
        }

        BotManager.ResurrectAndDress(bot);
        bot.Hits = bot.HitsMax / 2;
        bot.Stam = bot.StamMax / 2;
        bot.Mana = bot.ManaMax / 2;
        _dead = false;
        Reply("Ugh... back on my feet. Let's not do that again.");
    }

    // =================================================================================
    //  Choosing what to fight
    // =================================================================================

    internal Mobile ChooseTarget(PlayerMobile bot, Mobile master, Party party)
    {
        var anchor = _staying ? _stayPoint : master.Location;

        // 1. A direct order wins, with a longer leash (a hopeless one was confirmed in OrderAttack).
        if (_orderedTarget != null)
        {
            if (IsValidFoe(bot, _orderedTarget, party, anchor, PartyConfig.OrderLeash))
            {
                return WarnIfDangerous(bot, _orderedTarget);
            }

            _orderedTarget = null;
        }

        if (Stance == CompanionStance.Passive)
        {
            return null;
        }

        // 2. Keep fighting the current foe while it is still sensible. A hopeless foe is never
        // chosen without an order, even one that is attacking the party.
        if (bot.Combatant is { } current && IsValidFoe(bot, current, party, anchor, PartyConfig.Leash) &&
            !GaveUpOn(bot, current) && CompanionDanger.Rate(bot, current) != DangerLevel.Hopeless &&
            (IsThreat(bot, current, party) || Stance == CompanionStance.Aggressive && BotCombat.IsHostileMonster(current)))
        {
            return WarnIfDangerous(bot, current);
        }

        // 3. Anything attacking the party; else (Aggressive) the nearest hostile monster.
        Mobile bestThreat = null;
        Mobile bestHostile = null;
        var bestThreatDist = int.MaxValue;
        var bestHostileDist = int.MaxValue;

        var map = bot.Map;

        if (map == null || map == Map.Internal)
        {
            return null;
        }

        foreach (var m in map.GetMobilesInRange<Mobile>(bot.Location, PartyConfig.ScanRange))
        {
            if (!IsValidFoe(bot, m, party, anchor, PartyConfig.Leash) || GaveUpOn(bot, m) || !bot.InLOS(m) ||
                CompanionDanger.Rate(bot, m) == DangerLevel.Hopeless)
            {
                continue;
            }

            var dist = (int)bot.GetDistanceToSqrt(m);

            if (IsThreat(bot, m, party))
            {
                if (dist < bestThreatDist)
                {
                    bestThreat = m;
                    bestThreatDist = dist;
                }
            }
            else if (Stance == CompanionStance.Aggressive && dist < bestHostileDist &&
                     m.InRange(anchor, PartyConfig.AggroRange) && BotCombat.IsHostileMonster(m))
            {
                bestHostile = m;
                bestHostileDist = dist;
            }
        }

        return WarnIfDangerous(bot, bestThreat ?? bestHostile);
    }

    /// <summary>
    /// Did it give up on <paramref name="m"/> for being out of reach? A foe hitting the bot from
    /// melee range is never out of reach.
    /// </summary>
    private bool GaveUpOn(PlayerMobile bot, Mobile m) =>
        _unreachable.Contains(m.Serial, Core.TickCount) && !(m.Combatant == bot && m.InRange(bot, 1));

    /// <summary>Warns the master once per creature that it is dangerous. Returns <paramref name="foe"/>.</summary>
    private Mobile WarnIfDangerous(PlayerMobile bot, Mobile foe)
    {
        if (foe != null && CompanionDanger.Rate(bot, foe) != DangerLevel.Fair && _warned.Add(foe.Serial))
        {
            Reply(CompanionDanger.DangerousLine());
        }

        return foe;
    }

    /// <summary>Alive, reachable, not a friend, and attacking it would not make the bot a criminal.</summary>
    private static bool IsValidFoe(PlayerMobile bot, Mobile m, Party party, Point3D anchor, int leash)
    {
        // Never start a fight that flags the bot (innocents, guards, allies, invulnerables), but for a bot that hunts people.
        return m != null && m.InRange(anchor, leash) && !IsFriend(bot, m, party) &&
               (BotCombat.CanAttackUnflagged(bot, m) || StruckParty(m, party) && BotCombat.CanHarm(bot, m));
    }

    /// <summary>
    /// A bot known for attacking people (<see cref="IBotAddon.Repute"/>) that struck a member first. It is not flagged
    /// when that member is a criminal or a murderer, but the companion defends them all the same.
    /// </summary>
    private static bool StruckParty(Mobile m, Party party)
    {
        if (BotAddons.ReputeOf(m) == null)
        {
            return false;
        }

        for (var i = 0; i < party.Members.Count; i++)
        {
            var aggressors = party.Members[i].Mobile.Aggressors;

            for (var j = 0; j < aggressors.Count; j++)
            {
                if (aggressors[j].Attacker == m)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsFriend(PlayerMobile bot, Mobile m, Party party)
    {
        if (m == bot || party.Contains(m))
        {
            return true;
        }

        return m is BaseCreature bc && bc.GetMaster() is { } owner && (owner == bot || party.Contains(owner));
    }

    /// <summary>Is it fighting us or one of our party?</summary>
    private static bool IsThreat(PlayerMobile bot, Mobile m, Party party)
    {
        var victim = m.Combatant;

        if (victim != null && (victim == bot || party.Contains(victim)))
        {
            return true;
        }

        // Also anything that has recently hit the bot.
        var aggressors = bot.Aggressors;

        for (var i = 0; i < aggressors.Count; i++)
        {
            if (aggressors[i].Attacker == m)
            {
                return true;
            }
        }

        return false;
    }

    // =================================================================================
    //  Fighting
    // =================================================================================

    private void Fight(PlayerMobile bot, Mobile target)
    {
        // A pure mage short of mana is no fighter: it keeps out of the fight and heals until its
        // mana is back (attack spells stop below the reserve), and only fists what is on it.
        if (IsPureMage(bot) && bot.Mana < bot.ManaMax * PartyConfig.ManaReservePercent / 100)
        {
            HangBack(bot, target);
            return;
        }

        if (BotCombat.Engage(bot, target) && Core.TickCount - _nextBattleCryAt >= 0 && Utility.Random(100) < 20)
        {
            _nextBattleCryAt = Core.TickCount + 30000;
            bot.Say(BattleCries[Utility.Random(BattleCries.Length)]);
        }

        if (TryCastOffensive(bot, target))
        {
            return;
        }

        // A mage (with mana, see above) holds still anywhere within spell range and casts from
        // there; out of it, it closes to rangedDistance, so a foe's next step does not put it
        // straight out of range again.
        var mage = IsPureMage(bot);
        var ranged = mage || bot.Weapon is BaseRanged;
        var standRange = mage ? Math.Max(PartyConfig.SpellRange, PartyConfig.RangedDistance) : ranged ? PartyConfig.RangedDistance : 1;
        var approachRange = ranged ? PartyConfig.RangedDistance : 1;

        // In attack range (with line of sight, for ranged): a fight, not a chase.
        if (bot.InRange(target, standRange) && (!ranged || bot.InLOS(target)))
        {
            _chaseFoe = target;
            _chaseBest = int.MaxValue;
            _chaseBy = Core.TickCount + PartyConfig.ChaseStuckSeconds * 1000L;

            if (ranged)
            {
                // Archers must stand still to shoot; mages just need line of sight.
                bot.Direction = bot.GetDirectionTo(target);
                return;
            }
        }
        else if (ChaseStalled(bot, target))
        {
            GiveUpOnFoe(bot, target);
            return;
        }

        MoveToward(bot, target, approachRange);
    }

    /// <summary>
    /// A pure mage out of mana: fists a foe hitting it from melee range (the chosen one first),
    /// else drops the fight and stays by its master (followDistance), never walking in to punch.
    /// </summary>
    private void HangBack(PlayerMobile bot, Mobile target)
    {
        _chaseFoe = null;

        var attacker = IsMeleeAttacker(bot, target) ? target : FindMeleeAttacker(bot);

        if (attacker != null)
        {
            BotCombat.Engage(bot, attacker);
            bot.Direction = bot.GetDirectionTo(attacker);
            return;
        }

        StopFighting(bot);
        Regroup(bot, Master);
    }

    private static bool IsMeleeAttacker(PlayerMobile bot, Mobile m) =>
        m is { Deleted: false, Alive: true } && m.Combatant == bot && m.Map == bot.Map && m.InRange(bot, 1) &&
        BotCombat.CanAttackUnflagged(bot, m);

    private static Mobile FindMeleeAttacker(PlayerMobile bot)
    {
        var aggressors = bot.Aggressors;

        for (var i = 0; i < aggressors.Count; i++)
        {
            if (IsMeleeAttacker(bot, aggressors[i].Attacker))
            {
                return aggressors[i].Attacker;
            }
        }

        return null;
    }

    /// <summary>
    /// Out of attack range of <paramref name="foe"/>: true once the bot has got no closer for
    /// chaseStuckSeconds, or a path check after a short stall finds no way to it.
    /// </summary>
    private bool ChaseStalled(PlayerMobile bot, Mobile foe)
    {
        var now = Core.TickCount;
        var dist = (int)bot.GetDistanceToSqrt(foe);

        if (foe != _chaseFoe || dist < _chaseBest)
        {
            _chaseFoe = foe;
            _chaseBest = dist;
            _chaseBy = now + PartyConfig.ChaseStuckSeconds * 1000L;
            _chaseCloserAt = now;
            _chasePathChecked = false;
            return false;
        }

        if (now - _chaseBy >= 0)
        {
            return true;
        }

        if (_chasePathChecked || now - _chaseCloserAt < ChasePathCheckAfterMs || !bot.InRange(foe, ChasePathCheckRange))
        {
            return false;
        }

        _chasePathChecked = true;
        return !new MovementPath(bot, foe.Location).Success;
    }

    /// <summary>Leaves an out-of-reach foe alone for unreachableSeconds; an ordered one is dropped out loud.</summary>
    private void GiveUpOnFoe(PlayerMobile bot, Mobile foe)
    {
        _unreachable.Add(foe.Serial, Core.TickCount, PartyConfig.UnreachableSeconds * 1000L);
        _chaseFoe = null;
        _path = null;

        if (foe == _orderedTarget)
        {
            _orderedTarget = null;
            Reply("I can't get to it from here!");
        }

        StopFighting(bot);
    }

    private static void StopFighting(PlayerMobile bot) => BotCombat.Disengage(bot);

    /// <summary>No fight: follow the master, or hold the stay spot.</summary>
    private void Regroup(PlayerMobile bot, Mobile master)
    {
        if (_staying && !_regrouping)
        {
            if (!bot.InRange(_stayPoint, 1))
            {
                MoveToward(bot, _stayPoint, 0);
            }

            return;
        }

        if (!bot.InRange(master.Location, PartyConfig.FollowDistance))
        {
            MoveToward(bot, master, PartyConfig.FollowDistance - 1);
        }
    }

    // =================================================================================
    //  Spells (real casts: mana, reagents, cast time and fizzles all apply)
    // =================================================================================

    internal static bool IsPureMage(PlayerMobile bot) => BotCombat.IsPureMage(bot, PartyConfig.MinCombatSkill);

    private static bool CanCast(PlayerMobile bot) =>
        bot.Skills.Magery.Value >= PartyConfig.MinCombatSkill;

    private bool Cast(PlayerMobile bot, Spell spell, Mobile target)
    {
        if (!_caster.Cast(spell, target))
        {
            return false;
        }

        LastCastAt = Core.TickCount;
        return true;
    }

    private bool TryCastOffensive(PlayerMobile bot, Mobile target)
    {
        if (!CanCast(bot) || Core.TickCount - _nextOffensiveCastAt < 0 || !bot.InRange(target, PartyConfig.SpellRange) || !bot.InLOS(target))
        {
            return false;
        }

        // Keep mana for healing; melee/archer hybrids cast less often than pure mages.
        if (bot.Mana < bot.ManaMax * PartyConfig.ManaReservePercent / 100)
        {
            return false;
        }

        var spell = BotCombat.ChooseAttackSpell(bot);

        if (spell == null || !Cast(bot, spell, target))
        {
            return false;
        }

        _nextOffensiveCastAt = Core.TickCount + (IsPureMage(bot) ? 1500 : 6000);
        LastOffensiveCastAt = Core.TickCount;
        return true;
    }

    // =================================================================================
    //  Healing
    // =================================================================================

    /// <summary>Heals or cures the neediest party member in reach. Returns true if it started something.</summary>
    private bool TryHeal(PlayerMobile bot, Mobile master, Party party, bool inCombat)
    {
        var patient = PickPatient(bot, master, party, inCombat ? PartyConfig.SpellRange : PartyConfig.HealSearchRange);

        if (patient == null)
        {
            _healMasterRequested = false;
            return false;
        }

        if (patient == master)
        {
            _healMasterRequested = false;
        }

        // Bandages: run in the background, so the bot keeps fighting meanwhile.
        if (bot.Skills.Healing.Value >= BotCombat.BandageSkill && BandageContext.GetContext(bot) == null && bot.Backpack?.FindItemByType<Bandage>() != null)
        {
            if (bot.InRange(patient, Bandage.Range))
            {
                if (BotCombat.TryBandage(bot, patient))
                {
                    LastBandageAt = Core.TickCount;
                }

                return false; // Bandaging doesn't stop the bot fighting or moving.
            }

            // Out of a fight, walk over to bandage a friend.
            if (!inCombat && !CanCast(bot))
            {
                MoveToward(bot, patient, 1);
                return true;
            }
        }

        if (!CanCast(bot) || !bot.InRange(patient, PartyConfig.SpellRange) || !bot.InLOS(patient))
        {
            return false;
        }

        var spell = BotCombat.ChooseHealSpell(bot, patient);
        return spell != null && Cast(bot, spell, patient);
    }

    private Mobile PickPatient(PlayerMobile bot, Mobile master, Party party, int range)
    {
        Mobile best = null;
        var bestPercent = int.MaxValue;

        for (var i = 0; i < party.Members.Count; i++)
        {
            var m = party.Members[i].Mobile;

            if (m == null || m.Deleted || !m.Alive || m.Map != bot.Map || !bot.InRange(m, range))
            {
                continue;
            }

            var percent = m.HitsMax > 0 ? m.Hits * 100 / m.HitsMax : 100;

            // Poison counts as badly hurt; "heal me" lowers the bar for the master.
            if (m.Poisoned)
            {
                percent = Math.Min(percent, 30);
            }
            else if (m == master && _healMasterRequested && m.Hits < m.HitsMax)
            {
                percent = 0;
            }

            var threshold = m == bot ? PartyConfig.SelfHealPercent : PartyConfig.HealPercent;

            if (percent <= threshold && percent < bestPercent)
            {
                best = m;
                bestPercent = percent;
            }
        }

        return best;
    }

    // =================================================================================
    //  Movement
    // =================================================================================

    private void MoveToward(PlayerMobile bot, IPoint3D goal, int range)
    {
        if (bot.Spell is Spell { IsCasting: true })
        {
            return;
        }

        if (_path == null || !SameGoal(_pathGoal, goal))
        {
            _path = new PathFollower(bot, goal)
            {
                // Companions run, like a player keeping up with friends.
                Mover = (d, _) => bot.Move(d | Direction.Running) ? MoveResult.Success : MoveResult.Blocked
            };
            _pathGoal = goal;
            StartStuckClock();
        }

        var now = Core.TickCount;

        // After a pause in moving (fighting, holding), the stuck clock starts afresh.
        if (now - _lastMoveAt > 1000)
        {
            StartStuckClock();
        }

        _lastMoveAt = now;

        var arrived = _path.Follow(range);
        var goalAt = _path.GetGoalLocation();
        var dist = BotEconomy.Distance(bot.Location, goalAt);
        var goalMoved = goalAt != _lastGoalLocation;
        var botMoved = bot.Location != _lastLocation;
        _lastGoalLocation = goalAt;
        _lastLocation = bot.Location;

        // Progress: there, closer than ever this spell, or keeping pace with a goal on the move
        // (a walking master keeps the distance the same, which is not being stuck).
        if (goalMoved)
        {
            _goalBest = dist;
        }

        if (arrived || dist < _goalBest || goalMoved && botMoved)
        {
            _goalBest = dist;
            _goalBestAt = now;
            _stuckSaid = false;
            return;
        }

        var stuckMs = PartyConfig.StuckSeconds * 1000L;

        if (now - _goalBestAt < stuckMs)
        {
            return;
        }

        // Wedged: a real step to one side and a fresh path, every stuckSeconds. Never a teleport:
        // the master always sees it (CatchUp past catchUpRange is the only jump).
        if (now - _lastSidestepAt >= stuckMs)
        {
            _lastSidestepAt = now;
            Sidestep(bot, bot.GetDirectionTo(goalAt));
            _path.ForceRepath();
        }

        if (!_stuckSaid && now - _goalBestAt >= stuckMs * 3)
        {
            _stuckSaid = true;
            Reply("I'm stuck, I can't get through here!");
        }
    }

    private void StartStuckClock()
    {
        _goalBest = int.MaxValue;
        _goalBestAt = Core.TickCount;
        _lastSidestepAt = Core.TickCount;
        _stuckSaid = false;
    }

    // Tried in this order: square to the goal direction, diagonally back, diagonally forward, straight back.
    private static readonly int[] SidestepTurns = { 2, -2, 3, -3, 1, -1, 4 };

    /// <summary>Takes one running step to a free tile beside the bot, away from the way it was blocked.</summary>
    private static void Sidestep(PlayerMobile bot, Direction toGoal)
    {
        var baseDir = (int)(toGoal & Direction.Mask);

        foreach (var turn in SidestepTurns)
        {
            var d = (Direction)((baseDir + turn + 8) & 7);

            if (bot.Move(d | Direction.Running))
            {
                return;
            }
        }
    }

    /// <summary>Mobiles compare by identity; points by value (they arrive boxed, a new box each call).</summary>
    private static bool SameGoal(IPoint3D a, IPoint3D b) =>
        ReferenceEquals(a, b) || a is Point3D pa && b is Point3D pb && pa == pb;

    // =================================================================================
    //  Gear and supplies
    // =================================================================================

    internal static double BestWeaponSkill(PlayerMobile bot, out SkillName skill) => BotCombat.BestWeaponSkill(bot, out skill);

    /// <summary>
    /// Gives the bot what its skills need, unless it already has it. Idempotent. With the core's
    /// outfits on, an adventurer or mage that has had its outfit pass wears its level's gear, so
    /// this only checks for an upgrade; any other bot gets a combat kit from the core builder on
    /// its empty layers (its job clothes stay). With outfits off, the kit replaces earlier kit
    /// pieces, with armour if PartyConfig.Armor. Everything given is blessed and cannot be
    /// moved, which also keeps spells from unequipping the weapon.
    /// </summary>
    private static void Outfit(PlayerMobile bot)
    {
        if (!PartyConfig.Outfit)
        {
            return;
        }

        // Dressed by level already (its one-time pass has run): its own gear, never a second kit.
        if (BotOutfits.Enabled && BotManager.GetBrain(bot)?.Profile is { } p &&
            p.OutfitVersion >= BotOutfits.CurrentVersion && BotOutfitBuilder.RoleOf(p.Job) != OutfitRole.Clothes)
        {
            BotOutfits.Refresh(bot);
        }
        else
        {
            BotOutfits.GiveKit(bot, IsPureMage(bot), PartyConfig.Armor, !BotOutfits.Enabled);
        }

        if (CanCast(bot) && !HasSpellbook(bot))
        {
            Give(bot, new Spellbook(ulong.MaxValue));
        }
    }

    private static bool HasSpellbook(PlayerMobile bot) =>
        bot.FindItemOnLayer(Layer.OneHanded) is Spellbook || bot.Backpack?.FindItemByType<Spellbook>() != null;

    private static void Give(PlayerMobile bot, Item item)
    {
        item.LootType = LootType.Blessed;

        if (bot.Backpack?.TryDropItem(bot, item, false) != true)
        {
            item.Delete();
        }
    }

    /// <summary>A weapon spells knocked into the pack goes back in hand.</summary>
    private static void EnsureArmed(PlayerMobile bot)
    {
        if (bot.Weapon is Fists && bot.Spell == null && bot.Backpack?.FindItemByType<BaseWeapon>() is { } weapon)
        {
            bot.EquipItem(weapon);
        }
    }

    /// <summary>Restocks bandages, reagents and arrows to a small working amount (PartyConfig.FreeSupplies).</summary>
    private void TopUpSupplies(PlayerMobile bot)
    {
        if (!PartyConfig.FreeSupplies || bot.Backpack is not { } pack || BotAddons.BuysOwnKit(bot))
        {
            return;
        }

        if (bot.Skills.Healing.Value >= 30)
        {
            TopUp(bot, pack, typeof(Bandage), PartyConfig.Bandages, n => new Bandage(n));
        }

        if (CanCast(bot))
        {
            var n = PartyConfig.Reagents;
            TopUp(bot, pack, typeof(BlackPearl), n, a => new BlackPearl(a));
            TopUp(bot, pack, typeof(Bloodmoss), n, a => new Bloodmoss(a));
            TopUp(bot, pack, typeof(Garlic), n, a => new Garlic(a));
            TopUp(bot, pack, typeof(Ginseng), n, a => new Ginseng(a));
            TopUp(bot, pack, typeof(MandrakeRoot), n, a => new MandrakeRoot(a));
            TopUp(bot, pack, typeof(Nightshade), n, a => new Nightshade(a));
            TopUp(bot, pack, typeof(SpidersSilk), n, a => new SpidersSilk(a));
            TopUp(bot, pack, typeof(SulfurousAsh), n, a => new SulfurousAsh(a));
        }

        if (bot.Weapon is BaseRanged ranged && ranged.AmmoType == typeof(Arrow))
        {
            TopUp(bot, pack, typeof(Arrow), PartyConfig.Arrows, a => new Arrow(a));
        }
        else if (bot.Weapon is BaseRanged xbow && xbow.AmmoType == typeof(Bolt))
        {
            TopUp(bot, pack, typeof(Bolt), PartyConfig.Arrows, a => new Bolt(a));
        }
    }

    private static void TopUp(PlayerMobile bot, Container pack, Type type, int wanted, Func<int, Item> create)
    {
        var have = pack.GetAmount(type);

        if (have < wanted)
        {
            Give(bot, create(wanted - have));
        }
    }

    // ---- Valuables ---------------------------------------------------------------------

    /// <summary>Moves gold and loose pack items to the bank so a dead companion isn't a loot piñata.</summary>
    private void StashValuables(PlayerMobile bot)
    {
        // One that buys its own kit has to carry what it has, also what it robbed somebody of.
        if (bot.Backpack is not { } pack || BotAddons.BuysOwnKit(bot))
        {
            return;
        }

        var bank = bot.BankBox;

        foreach (var item in pack.Items.ToArray())
        {
            if (item.LootType == LootType.Blessed || item.Insured || !item.Movable)
            {
                continue;
            }

            bank.DropItem(item);
            _stashed.Add(item);
        }
    }

    private void UnstashValuables(PlayerMobile bot)
    {
        var pack = bot.Backpack;

        foreach (var item in _stashed)
        {
            // Only items still sitting in the bank (the job code may have spent or moved them).
            if (!item.Deleted && pack != null && item.Parent == bot.FindBankNoCreate())
            {
                pack.DropItem(item);
            }
        }

        _stashed.Clear();
    }

    // =================================================================================
    //  Orders (parsed in BotCompanionHooks)
    // =================================================================================

    internal static string FirstName(Mobile bot)
    {
        var name = bot.Name ?? "";
        var space = name.IndexOf(' ');
        return space > 0 ? name[..space] : name;
    }

    /// <summary>Says something to the party (party chat) or out loud, matching how the order came in.</summary>
    internal void Reply(string text)
    {
        var bot = _brain.Body;

        if (bot == null || bot.Deleted)
        {
            return;
        }

        var party = Party.Get(bot);

        if (_replyViaParty && party != null)
        {
            party.SendPublicMessage(bot, text);
        }
        else
        {
            bot.Say(text);
        }
    }

    internal void Order(CompanionOrder order, bool viaParty)
    {
        var bot = _brain.Body;
        var master = Master;

        if (bot == null || bot.Deleted || master == null)
        {
            return;
        }

        _replyViaParty = viaParty;

        // An order cancels a shopping trip; the master must then stand still again for the next.
        // Asking for status or help is not an order.
        if (order is not (CompanionOrder.Status or CompanionOrder.Help))
        {
            CancelShopping(null);
            _idle.Reset();
        }

        switch (order)
        {
            case CompanionOrder.Follow:
                {
                    _staying = false;
                    _orderedTarget = null;
                    Reply(bot.Alive ? "Right behind you." : "Following... as best a ghost can.");
                    break;
                }
            case CompanionOrder.Stay:
                {
                    _staying = true;
                    _stayPoint = bot.Location;
                    _orderedTarget = null;
                    Reply("I'll hold here.");
                    break;
                }
            case CompanionOrder.Come:
                {
                    _staying = false;
                    _orderedTarget = null;
                    _regrouping = true;
                    _regroupUntil = Core.TickCount + 15000;
                    StopFighting(bot);
                    Reply("Coming!");
                    break;
                }
            case CompanionOrder.Aggressive:
                {
                    Stance = CompanionStance.Aggressive;
                    Reply("Gloves are off. I'll attack anything hostile.");
                    break;
                }
            case CompanionOrder.Defensive:
                {
                    Stance = CompanionStance.Defensive;
                    Reply("I'll only fight what comes at us.");
                    break;
                }
            case CompanionOrder.Passive:
                {
                    Stance = CompanionStance.Passive;
                    _orderedTarget = null;
                    StopFighting(bot);
                    Reply("Weapons down. I won't fight unless you say so.");
                    break;
                }
            case CompanionOrder.HealMe:
                {
                    if (bot.Skills.Healing.Value < 30 && !CanCast(bot))
                    {
                        Reply("I've no healing skill, sorry.");
                    }
                    else if (master.Hits >= master.HitsMax && !master.Poisoned)
                    {
                        Reply("You look fine to me.");
                    }
                    else
                    {
                        _healMasterRequested = true;
                        _staying = false;
                        Reply("Hold still.");
                    }

                    break;
                }
            case CompanionOrder.Status:
                {
                    Reply(StatusLine(bot));
                    break;
                }
            case CompanionOrder.Leave:
                {
                    End("Farewell, and good hunting.");
                    break;
                }
            case CompanionOrder.Help:
                {
                    var n = FirstName(bot);
                    Reply($"Orders: '{n} follow', 'stay', 'come', 'attack', 'heal me', 'aggressive', 'defensive', 'passive', 'status', 'leave'. 'all <order>' for everyone.");
                    break;
                }
        }
    }

    internal bool OrderAttack(Mobile target)
    {
        var bot = _brain.Body;
        var party = bot == null ? null : Party.Get(bot);

        if (bot == null || !bot.Alive || party == null)
        {
            return false;
        }

        var anchor = _staying ? _stayPoint : Master?.Location ?? bot.Location;

        if (!IsValidFoe(bot, target, party, anchor, PartyConfig.OrderLeash))
        {
            Reply(target != null && IsFriend(bot, target, party) ? "I'm not attacking a friend!" : "I can't attack that.");
            return false;
        }

        // An order cancels a shopping trip, and an ordered foe gets a fresh try even if the
        // companion gave up on it before.
        CancelShopping(null);
        _idle.Reset();
        _unreachable.Remove(target.Serial);
        _chaseFoe = null;

        // A hopeless fight needs the same order twice within the window.
        if (CompanionDanger.Rate(bot, target) == DangerLevel.Hopeless)
        {
            if (_confirmTarget != target.Serial || Core.TickCount - _confirmUntil >= 0)
            {
                _confirmTarget = target.Serial;
                _confirmUntil = Core.TickCount + ConfirmWindowMs;
                Reply(CompanionDanger.RefuseLine(target));
                return false;
            }

            _confirmTarget = Serial.Zero;
            _warned.Add(target.Serial);
            _orderedTarget = target;
            _staying = false;
            Reply(CompanionDanger.ConfirmedLine);
            return true;
        }

        _orderedTarget = target;
        _staying = false;
        Reply($"Attacking {target.Name}!");
        return true;
    }

    private string StatusLine(PlayerMobile bot)
    {
        if (!bot.Alive)
        {
            return "I'm dead. Give me a moment.";
        }

        var stance = Stance switch
        {
            CompanionStance.Aggressive => "aggressive",
            CompanionStance.Defensive  => "defensive",
            _                          => "passive"
        };

        var what = IsShopping ? $"off to {_shopVendor.Name} for a {_shopType}" : _staying ? "holding position" : "following";
        var bandages = bot.Backpack?.GetAmount(typeof(Bandage)) ?? 0;

        return $"HP {bot.Hits}/{bot.HitsMax}, mana {bot.Mana}/{bot.ManaMax}, {bandages} bandages. {what}, {stance}.";
    }
}

public enum CompanionOrder
{
    Follow,
    Stay,
    Come,
    Aggressive,
    Defensive,
    Passive,
    HealMe,
    Status,
    Leave,
    Help
}
