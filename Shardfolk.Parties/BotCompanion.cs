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
//      hostile monsters near the master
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
using Server.Spells.First;
using Server.Spells.Fourth;
using Server.Spells.Second;
using Server.Spells.Sixth;
using Server.Spells.Third;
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

public sealed class BotCompanion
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
    private bool _healMasterRequested;
    private bool _regrouping;          // "come": ignore fights until back at the master's side
    private long _regroupUntil;

    // Spell waiting for its target cursor (see TickSpell).
    private Mobile _spellTarget;

    // Movement
    private PathFollower _path;
    private IPoint3D _pathGoal;
    private Point3D _lastLocation;
    private long _lastProgressAt;
    private long _lastMoveAt;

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
        c._lastProgressAt = Core.TickCount;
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

        brain.Profile.Remember($"Joined {master.Name}'s party to go adventuring.");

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
                _brain.Profile.Remember($"Adventured with {Master.Name} for a while.");
            }

            logger.Information("Shardfolk: {Name} is no longer a companion", bot.Name);
        }

        Master = null;
        _orderedTarget = null;
        _spellTarget = null;
        _warned.Clear();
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

            _dead = false;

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
            if (TickSpell(bot))
            {
                return;
            }

            if (_regrouping && (bot.InRange(master.Location, 2) || Core.TickCount - _regroupUntil >= 0))
            {
                _regrouping = false;
            }

            var target = _regrouping ? null : ChooseTarget(bot, master, party);

            // Healing can happen mid-fight (bandages don't need free hands in this era).
            if (TryHeal(bot, master, party, target != null))
            {
                return;
            }

            if (target != null)
            {
                Fight(bot, target);
            }
            else
            {
                StopFighting(bot);
                Regroup(bot, master);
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
            _spellTarget = null;
            StopFighting(bot);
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
            CompanionDanger.Rate(bot, current) != DangerLevel.Hopeless &&
            (IsThreat(bot, current, party) || Stance == CompanionStance.Aggressive && IsHostileMonster(bot, current)))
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
            if (!IsValidFoe(bot, m, party, anchor, PartyConfig.Leash) || !bot.InLOS(m) ||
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
                     m.InRange(anchor, PartyConfig.AggroRange) && IsHostileMonster(bot, m))
            {
                bestHostile = m;
                bestHostileDist = dist;
            }
        }

        return WarnIfDangerous(bot, bestThreat ?? bestHostile);
    }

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
        if (m == null || m.Deleted || !m.Alive || m.Map != bot.Map || m.Hidden || m.Blessed ||
            !m.InRange(anchor, leash) || IsFriend(bot, m, party) || !bot.CanBeHarmful(m, false))
        {
            return false;
        }

        // Never start a fight that flags the bot (innocents, guards, allies, invulnerables).
        return Notoriety.Compute(bot, m) is Notoriety.CanBeAttacked or Notoriety.Criminal or Notoriety.Enemy or Notoriety.Murderer;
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

    /// <summary>A wild monster that attacks on sight. Animals (attack only when attacked),
    /// tames, summons, vendors and "good" creatures (FightMode.Evil) are left alone.</summary>
    private static bool IsHostileMonster(PlayerMobile bot, Mobile m) =>
        m is BaseCreature bc and not BaseVendor &&
        !bc.Controlled && !bc.Summoned && !bc.IsInvulnerable &&
        bc.FightMode is FightMode.Closest or FightMode.Strongest or FightMode.Weakest;

    // =================================================================================
    //  Fighting
    // =================================================================================

    private void Fight(PlayerMobile bot, Mobile target)
    {
        if (bot.Combatant != target)
        {
            bot.Warmode = true;
            bot.Combatant = target; // The engine's combat timer now swings the weapon.

            if (bot.Combatant == target && Core.TickCount - _nextBattleCryAt >= 0 && Utility.Random(100) < 20)
            {
                _nextBattleCryAt = Core.TickCount + 30000;
                bot.Say(BattleCries[Utility.Random(BattleCries.Length)]);
            }
        }

        if (TryCastOffensive(bot, target))
        {
            return;
        }

        // A mage out of mana wades in with fists rather than standing idle.
        var ranged = bot.Weapon is BaseRanged ||
                     IsPureMage(bot) && bot.Mana >= bot.ManaMax * PartyConfig.ManaReservePercent / 100;
        var range = ranged ? PartyConfig.RangedDistance : 1;

        if (ranged && bot.InRange(target, range) && bot.InLOS(target))
        {
            // Archers must stand still to shoot; mages just need line of sight.
            bot.Direction = bot.GetDirectionTo(target);
            return;
        }

        MoveToward(bot, target, range);
    }

    private static void StopFighting(PlayerMobile bot)
    {
        if (bot.Combatant != null)
        {
            bot.Combatant = null;
        }

        if (bot.Warmode)
        {
            bot.Warmode = false;
        }
    }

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

    internal static bool IsPureMage(PlayerMobile bot) =>
        bot.Skills.Magery.Value >= PartyConfig.MinCombatSkill &&
        bot.Skills.Magery.Value > BestWeaponSkill(bot, out _);

    private static bool CanCast(PlayerMobile bot) =>
        bot.Skills.Magery.Value >= PartyConfig.MinCombatSkill;

    /// <summary>
    /// Handles a spell in progress. When the cast finishes the spell gives the bot a target
    /// cursor, which is answered here. Returns true while a spell is still in progress.
    /// </summary>
    private bool TickSpell(PlayerMobile bot)
    {
        if (bot.Spell is Spell { IsCasting: true })
        {
            return true;
        }

        if (bot.Target == null)
        {
            _spellTarget = null;
            return false;
        }

        var t = _spellTarget;
        _spellTarget = null;

        if (t is { Deleted: false } && t.Map == bot.Map && bot.InRange(t, 12) && bot.InLOS(t) && (t.Alive || t == bot))
        {
            bot.Target.Invoke(bot, t);
        }
        else
        {
            bot.Target.Cancel(bot, TargetCancelType.Canceled);
        }

        return true;
    }

    private bool Cast(PlayerMobile bot, Spell spell, Mobile target)
    {
        if (!spell.Cast())
        {
            return false;
        }

        _spellTarget = target;
        LastCastAt = Core.TickCount;
        return true;
    }

    private bool TryCastOffensive(PlayerMobile bot, Mobile target)
    {
        if (!CanCast(bot) || Core.TickCount - _nextOffensiveCastAt < 0 || !bot.InRange(target, 10) || !bot.InLOS(target))
        {
            return false;
        }

        // Keep mana for healing; melee/archer hybrids cast less often than pure mages.
        if (bot.Mana < bot.ManaMax * PartyConfig.ManaReservePercent / 100)
        {
            return false;
        }

        var magery = bot.Skills.Magery.Value;

        Spell spell = magery switch
        {
            >= 80 when bot.Mana >= 20 => new EnergyBoltSpell(bot),
            >= 65 when bot.Mana >= 11 => new LightningSpell(bot),
            >= 50 when bot.Mana >= 9  => new FireballSpell(bot),
            >= 30 when bot.Mana >= 6  => new HarmSpell(bot),
            _ when bot.Mana >= 4      => new MagicArrowSpell(bot),
            _                         => null
        };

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
        if (bot.Skills.Healing.Value >= 30 && BandageContext.GetContext(bot) == null && bot.Backpack?.FindItemByType<Bandage>() is { } bandage)
        {
            if (bot.InRange(patient, Bandage.Range))
            {
                if (BandageContext.BeginHeal(bot, patient) != null)
                {
                    bandage.Consume();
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

        if (patient.Poisoned)
        {
            return bot.Mana >= 6 && Cast(bot, new CureSpell(bot), patient);
        }

        if (bot.Skills.Magery.Value >= 60 && bot.Mana >= 11 && patient.HitsMax - patient.Hits >= 20)
        {
            return Cast(bot, new GreaterHealSpell(bot), patient);
        }

        return bot.Mana >= 4 && Cast(bot, new HealSpell(bot), patient);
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
        }

        // After a pause in moving (fighting, holding), the stuck clock starts afresh.
        if (Core.TickCount - _lastMoveAt > 1000)
        {
            _lastProgressAt = Core.TickCount;
        }

        _lastMoveAt = Core.TickCount;

        if (_path.Follow(range))
        {
            _lastProgressAt = Core.TickCount;
            return;
        }

        if (bot.Location != _lastLocation)
        {
            _lastLocation = bot.Location;
            _lastProgressAt = Core.TickCount;
            return;
        }

        // Wedged for a while while trying to reach the master: pop next to them.
        if (Core.TickCount - _lastProgressAt > PartyConfig.StuckSeconds * 1000L &&
            ReferenceEquals(goal, Master) && Master.Map == bot.Map &&
            BotPopulator.TryFindSpot(bot.Map, Master.X, Master.Y, Master.Z, 2, out var spot, bot))
        {
            _lastProgressAt = Core.TickCount;
            _path = null;
            bot.MoveToWorld(spot, bot.Map);
        }
    }

    /// <summary>Mobiles compare by identity; points by value (they arrive boxed, a new box each call).</summary>
    private static bool SameGoal(IPoint3D a, IPoint3D b) =>
        ReferenceEquals(a, b) || a is Point3D pa && b is Point3D pb && pa == pb;

    // =================================================================================
    //  Gear and supplies
    // =================================================================================

    internal static double BestWeaponSkill(PlayerMobile bot, out SkillName skill)
    {
        skill = SkillName.Wrestling;
        var best = bot.Skills.Wrestling.Value;

        foreach (var s in (ReadOnlySpan<SkillName>)[SkillName.Swords, SkillName.Macing, SkillName.Fencing, SkillName.Archery])
        {
            if (bot.Skills[s].Value > best)
            {
                best = bot.Skills[s].Value;
                skill = s;
            }
        }

        return best;
    }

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
        if (!PartyConfig.FreeSupplies || bot.Backpack is not { } pack)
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
        if (bot.Backpack is not { } pack)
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

        var what = _staying ? "holding position" : "following";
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
