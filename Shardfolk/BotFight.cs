// =====================================================================================
//  Shardfolk / BotFight.cs
//
//  One bot's fight, created when something attacks it (or its hits drop), or when a watched
//  adventurer starts a hunt, and dropped when it is over. A bot nobody attacks has none, so
//  this costs nothing for the thousands of bots nobody is near.
//
//    Defend  A fighter (adventurer, mage, or anyone holding a real weapon) fights back at
//            whoever is attacking it: a monster, or a player who hit first. Never starts a
//            fight with a player.
//    Flee    Non-fighters at once, fighters from an attacker rated at or above fleeDanger, and
//            everyone at or below fleeHealthPercent: the brain walks
//            (running) to safety, a guarded home or town; when that is far, toward the dungeon
//            entrance. Once nobody sees the bot, its normal walk travels the rest.
//    Hunt    A watched adventurer at a Dungeon waypoint fights a real creature nobody else
//            is fighting (BotCombat.IsFairTarget) within huntRange of the waypoint: it walks
//            out to it, gives it up past the leash or if it cannot reach it, and walks back.
//    Loot    A creature died and the bot has looting rights to it, by ModernUO's rule as if it
//            were a player (BotLoot): it walks over at once and takes the gold and gems, then
//            carries on. Never a corpse a real player has rights to.
//
//  In every kind it bandages itself (real bandages) and a caster heals itself; in a guarded
//  region it shouts "Guards!" and calls them once per fight when a criminal or monster attacks.
//  Everything uses the game's own combat: Combatant, Spell.Cast, BandageContext, CheckLoot.
// =====================================================================================

using System;
using Server.Items;
using Server.Mobiles;
using Server.Regions;
using Server.Spells;
using Server.Targeting;

namespace Server.Shardfolk;

public enum BotFightKind
{
    Defend,
    Flee,
    Hunt
}

/// <summary>What the brain does after a fight tick.</summary>
internal enum FightTick
{
    /// <summary>The fight took this think: the job waits.</summary>
    Busy,

    /// <summary>The fight goes on, but the brain runs its plan (fleeing walks it).</summary>
    Moving,

    /// <summary>The fight is over.</summary>
    Done
}

public sealed class BotFight
{
    // An aggressor counts as attacking now if it fought the bot within this long and is this near.
    private const int AttackMemoryMs = 15000;
    private const int AttackerRange = 16;

    // Casts: pure mages every 1.5 s, hybrids every 6 s (as party companions). Heals at most every 4 s.
    private const int PureMageCastMs = 1500;
    private const int HybridCastMs = 6000;
    private const int SelfHealCastMs = 4000;

    // Mana kept back for healing, in percent of max.
    private const int ManaReservePercent = 20;

    // Archers and casters keep this far from their foe.
    private const int RangedDistance = 6;

    // A safe spot farther than this is too far to run to: run for the dungeon entrance instead.
    private const int FleeFarTiles = 100;

    // A corpse to loot must be reached within this long.
    private const int LootTimeoutMs = 15000;

    // A hunted creature must be reached within this long, else the bot gives up on it.
    private const int HuntReachMs = 30000;

    // After a hunt the bot walks back to its waypoint, for at most this long.
    private const int ReturnTimeoutMs = 30000;

    private static readonly Type[] GemTypes =
    {
        typeof(Amber), typeof(Amethyst), typeof(Citrine), typeof(Diamond), typeof(Emerald),
        typeof(Ruby), typeof(Sapphire), typeof(StarSapphire), typeof(Tourmaline)
    };

    private readonly BotBrain _brain;
    private readonly BotCaster _caster = new();
    private readonly bool _fighter;

    private Mobile _foe;
    private bool _foeCounted;

    // A hunt's waypoint: the search centre, the leash, and where the bot walks back to.
    private Point3D _huntAnchor;
    private IPoint3D _anchorGoal;
    private bool _anchored;
    private long _reachBy;
    private bool _returning;
    private long _returnUntil;
    private long _lastAttackedAt;
    private bool _guardsCalled;
    private long _nextCastAt;
    private long _nextHealCastAt;

    // Flee thresholds for this fight, tuned once when it starts (IBotAddon.Tune), not every tick.
    private readonly int _fleeHealthPercent;
    private readonly double _fleeDanger;

    private Corpse _loot;
    private long _lootUntil;

    private PathFollower _path;
    private IPoint3D _pathGoal;

    public BotFightKind Kind { get; private set; }

    /// <summary>Tick count when the fight began, so the brain can pause its step clock.</summary>
    internal long StartedAt { get; }

    private BotFight(BotBrain brain, PlayerMobile bot, BotFightKind kind)
    {
        _brain = brain;
        Kind = kind;
        StartedAt = Core.TickCount;
        _lastAttackedAt = StartedAt;
        _nextCastAt = StartedAt;
        _nextHealCastAt = StartedAt;
        _fighter = BotCombat.IsFighter(bot, brain.Profile);
        _fleeHealthPercent = (int)Math.Clamp(Math.Round(BotAddons.Tune(brain, BotKnob.FleeHealthPercent, BotConfig.FleeHealthPercent)), 0, 100);

        // 0 means "never flee from a strong foe": no add-on turns that on.
        _fleeDanger = BotConfig.FleeDanger > 0 ? Math.Max(0.01, BotAddons.Tune(brain, BotKnob.FleeDanger, BotConfig.FleeDanger)) : 0;
    }

    /// <summary>Something hurt or attacked the bot: a fight to defend itself (or flee).</summary>
    internal static BotFight Defend(BotBrain brain, PlayerMobile bot) => new(brain, bot, BotFightKind.Defend);

    /// <summary>Walks to a corpse the bot has looting rights to and loots it (BotBrain.TryLootKill).</summary>
    internal static BotFight Loot(BotBrain brain, PlayerMobile bot, Corpse corpse)
    {
        var fight = new BotFight(brain, bot, BotFightKind.Hunt) { _huntAnchor = bot.Location };
        fight.StartLoot(corpse);
        return fight;
    }

    /// <summary>
    /// A hunt of <paramref name="target"/>, started by a watched adventurer's dungeon work at the
    /// waypoint <paramref name="anchor"/>: the bot walks out to it, and back afterwards.
    /// </summary>
    internal static BotFight Hunt(BotBrain brain, PlayerMobile bot, Mobile target, Point3D anchor)
    {
        BotStats.Add(BotStat.HuntStarted);
        brain.Watch?.Add($"hunting {BotCombat.Describe(target)} at {target.Location}, {BotEconomy.Distance(anchor, target.Location)} tiles from the waypoint");

        return new BotFight(brain, bot, BotFightKind.Hunt)
        {
            _foe = target,
            _huntAnchor = anchor,
            _anchorGoal = anchor,
            _anchored = true,
            _reachBy = Core.TickCount + HuntReachMs
        };
    }

    // ---- Who is attacking ----------------------------------------------------------

    /// <summary>The aggressor that most recently fought the bot and is still a lawful target
    /// near it, or null. O(aggressors), which is 0 for nearly every bot.</summary>
    internal static Mobile CurrentAttacker(PlayerMobile bot)
    {
        var aggressors = bot.Aggressors;

        if (aggressors.Count == 0)
        {
            return null;
        }

        Mobile best = null;
        var bestTime = DateTime.MinValue;
        var now = Core.Now;

        for (var i = 0; i < aggressors.Count; i++)
        {
            var info = aggressors[i];
            var m = info.Attacker;

            if (info.LastCombatTime <= bestTime || (now - info.LastCombatTime).TotalMilliseconds > AttackMemoryMs ||
                !BotCombat.CanHarm(bot, m) || !bot.InRange(m, AttackerRange))
            {
                continue;
            }

            best = m;
            bestTime = info.LastCombatTime;
        }

        return best;
    }

    /// <summary>
    /// The hostile creature nearest the bot within huntRange of <paramref name="anchor"/> (its
    /// Dungeon waypoint) that is fair game (no player has fought it), attackable without a flag,
    /// weaker than huntMaxDanger, and not one the bot gave up on lately; or null. The bot walks
    /// out to it, so it need not be in sight. Only called for a watched bot. <paramref name="scan"/>
    /// counts why the others were passed over.
    /// </summary>
    internal static Mobile FindHuntTarget(PlayerMobile bot, Point3D anchor, BotBrain brain, ref HuntScan scan)
    {
        var map = bot.Map;

        if (map == null || map == Map.Internal || !bot.Alive || BotConfig.HuntRange <= 0)
        {
            return null;
        }

        // Tuned once per scan (IBotAddon.Tune), not per creature.
        var maxDanger = BotAddons.Tune(brain, BotKnob.HuntMaxDanger, BotConfig.HuntMaxDanger);
        scan.MaxDanger = maxDanger;

        Mobile best = null;
        var bestDist = int.MaxValue;

        foreach (var bc in map.GetMobilesInRange<BaseCreature>(anchor, BotConfig.HuntRange))
        {
            if (!bc.Alive)
            {
                continue;
            }

            scan.Creatures++;

            if (!BotCombat.IsHostileMonster(bc))
            {
                scan.NotHostile++;
                continue;
            }

            if (!BotCombat.IsFairTarget(bc))
            {
                scan.PlayersFight++;
                continue;
            }

            if (!BotCombat.CanAttackUnflagged(bot, bc))
            {
                scan.Unlawful++;
                continue;
            }

            var ratio = BotCombat.DangerRatio(bot, bc, BotCombat.CastSkill);

            if (ratio >= maxDanger)
            {
                scan.TooDangerous++;

                if (scan.SafestTooDangerous == null || ratio < scan.SafestRatio)
                {
                    scan.SafestTooDangerous = bc;
                    scan.SafestRatio = ratio;
                }

                continue;
            }

            if (brain?.GaveUpOnHunt(bc) == true)
            {
                scan.GivenUp++;
                continue;
            }

            var d = BotEconomy.Distance(bot.Location, bc.Location);

            if (d < bestDist)
            {
                best = bc;
                bestDist = d;
            }
        }

        scan.Target ??= best;
        return best;
    }

    // ---- The tick ------------------------------------------------------------------

    internal FightTick Tick(PlayerMobile bot)
    {
        var now = Core.TickCount;
        var attacker = CurrentAttacker(bot);

        if (attacker != null)
        {
            _lastAttackedAt = now;
            CallGuardsOnce(bot, attacker);
        }

        var low = bot.Hits * 100 <= bot.HitsMax * _fleeHealthPercent;

        if (Kind != BotFightKind.Flee && attacker != null)
        {
            var danger = _fleeDanger > 0 ? BotCombat.DangerRatio(bot, attacker, BotCombat.CastSkill) : 0;

            if (low || !_fighter || danger >= _fleeDanger && _fleeDanger > 0)
            {
                if (!low && _fighter)
                {
                    BotStats.Add(BotStat.FledTooStrong);
                }

                StartFlee(bot, attacker, low ? "hurt" : !_fighter ? "not a fighter" : $"too strong, {danger:F2}");
                return FightTick.Moving;
            }
        }

        // A spell in progress, or its cursor answered: nothing else this think.
        if (_caster.Tick(bot))
        {
            return Kind == BotFightKind.Flee ? FightTick.Moving : FightTick.Busy;
        }

        SelfCare(bot, Kind == BotFightKind.Flee);

        if (_returning)
        {
            if (attacker == null)
            {
                return TickReturn(bot);
            }

            _returning = false;
            Kind = BotFightKind.Defend;
        }

        if (_loot != null && Kind != BotFightKind.Flee)
        {
            if (attacker == null)
            {
                return TickLoot(bot);
            }

            // Attacked while looting: the corpse waits, the fight comes first.
            _brain.AddKill(_loot);
            _loot = null;
            Kind = BotFightKind.Defend;
        }

        switch (Kind)
        {
            case BotFightKind.Flee:
                {
                    // A foe that is dead, deleted or on another facet cannot come back: over at
                    // once. One that is only out of range may still be chasing: fleeGiveUpSeconds.
                    var foeGone = _foe is not { Deleted: false, Alive: true } || _foe.Map != bot.Map;
                    _brain.FleesFast = !foeGone && BotAddons.RunsFrom(_brain, _foe);

                    if (attacker == null && (foeGone || now - _lastAttackedAt >= BotConfig.FleeGiveUpSeconds * 1000L))
                    {
                        _brain.Watch?.Add(foeGone ? "fled: attacker dead or gone" : "fled: attacker gone");
                        BotEvents.RaiseFightEnded(_brain, _foe, BotFightOutcome.Fled, false);
                        return FightTick.Done;
                    }

                    return FightTick.Moving;
                }
            case BotFightKind.Hunt when attacker != null && attacker != _foe:
                {
                    // Something else joined in: defend against it instead.
                    Kind = BotFightKind.Defend;
                    _foe = attacker;
                    _foeCounted = false;
                    return Defend(bot, attacker);
                }
            case BotFightKind.Hunt:
                {
                    return Hunt(bot);
                }
            default:
                {
                    // Keep on the foe while it is still fighting the bot, even between its swings.
                    var foe = attacker ?? (_foe is { } f && f.Combatant == bot && BotCombat.CanHarm(bot, f) && bot.InRange(f, AttackerRange) ? f : null);

                    if (foe == null)
                    {
                        return FoeGone(bot);
                    }

                    return Defend(bot, foe);
                }
        }
    }

    private FightTick Defend(PlayerMobile bot, Mobile foe)
    {
        if (_foe != foe)
        {
            _foe = foe;
            _foeCounted = false;
        }

        if (!_foeCounted)
        {
            _foeCounted = true;
            BotStats.Add(BotStat.FightBack);
            _brain.Watch?.Add($"fighting back at {BotCombat.Describe(foe)}");
            _brain.SetActivity($"fighting {BotCombat.Describe(foe)}");
        }

        Fight(bot, foe);
        return FightTick.Busy;
    }

    private FightTick Hunt(PlayerMobile bot)
    {
        var foe = _foe;

        if (foe == null || foe.Deleted || !foe.Alive)
        {
            return FoeGone(bot);
        }

        // A player joined in (or the creature turned on one): it is theirs now. Past the leash,
        // or not reached in time (no way through), it is given up for a while.
        if (!BotCombat.IsFairTarget(foe) || !BotCombat.CanAttackUnflagged(bot, foe))
        {
            _brain.Watch?.Add($"left {BotCombat.Describe(foe)} alone");
            return Finish(bot);
        }

        var unreached = Core.TickCount - _reachBy >= 0 && !bot.InRange(foe, RangedDistance);

        if (!foe.InRange(_huntAnchor, BotConfig.HuntRange + 4) || unreached)
        {
            _brain.GiveUpOnHunt(foe);
            _brain.Watch?.Add(unreached ? $"could not reach {BotCombat.Describe(foe)}" : $"{BotCombat.Describe(foe)} went past the leash");
            return Finish(bot);
        }

        if (bot.InRange(foe, RangedDistance))
        {
            // Within reach: from now on it is a fight, not a chase.
            _reachBy = Core.TickCount + HuntReachMs;
        }

        if (!_foeCounted)
        {
            _foeCounted = true;
            _brain.SetActivity($"hunting {BotCombat.Describe(foe)}");
        }

        Fight(bot, foe);
        return FightTick.Busy;
    }

    /// <summary>
    /// The foe is no longer fighting. If it died and the bot has looting rights to its corpse
    /// (BotLoot noted it at the death), the fight goes straight on to looting it.
    /// </summary>
    private FightTick FoeGone(PlayerMobile bot)
    {
        var foe = _foe;

        BotCombat.Disengage(bot);

        if (foe != null)
        {
            BotEvents.RaiseFightEnded(_brain, foe, Kind == BotFightKind.Hunt ? BotFightOutcome.Hunted : BotFightOutcome.Defended, foe.Deleted || !foe.Alive);
        }

        if (foe is BaseCreature && (foe.Deleted || !foe.Alive))
        {
            if (foe.LastKiller == bot)
            {
                _brain.Watch?.Add($"killed {BotCombat.Describe(foe)}");

                BotStats.Add(Kind == BotFightKind.Hunt ? BotStat.HuntKill : BotStat.DefendKill);
            }

            if (_brain.TakeKill(bot) is { } corpse)
            {
                StartLoot(corpse);
                return TickLoot(bot);
            }
        }

        return Finish(bot);
    }

    /// <summary>The fight is over: a hunt walks back to its waypoint first, anything else ends.</summary>
    private FightTick Finish(PlayerMobile bot)
    {
        _loot = null;
        _foe = null;

        if (!_anchored || bot.Map == null || bot.InRange(_huntAnchor, 3))
        {
            return FightTick.Done;
        }

        _returning = true;
        _returnUntil = Core.TickCount + ReturnTimeoutMs;
        _path = null;
        _pathGoal = null;
        BotCombat.Disengage(bot);
        _brain.SetActivity("walking back to the dungeon entrance");
        return TickReturn(bot);
    }

    private FightTick TickReturn(PlayerMobile bot)
    {
        if (bot.InRange(_huntAnchor, 2) || Core.TickCount - _returnUntil >= 0)
        {
            _returning = false;
            return FightTick.Done;
        }

        MoveToward(bot, _anchorGoal, 1);
        return FightTick.Busy;
    }

    private void StartLoot(Corpse corpse)
    {
        _loot = corpse;
        _lootUntil = Core.TickCount + LootTimeoutMs;
        _foe = null;
        _path = null;
        _pathGoal = null;
        _brain.Watch?.Add("going to loot a kill");
        _brain.SetActivity("looting a kill");
    }

    private FightTick TickLoot(PlayerMobile bot)
    {
        var corpse = _loot;

        if (corpse.Deleted || corpse.Map != bot.Map || Core.TickCount - _lootUntil >= 0 || BotLoot.PlayerHasRights(corpse))
        {
            _brain.Watch?.Add("gave up on a corpse");
            return Finish(bot);
        }

        if (!bot.InRange(corpse.GetWorldLocation(), 2))
        {
            MoveToward(bot, corpse, 1);
            return FightTick.Busy;
        }

        Loot(bot, corpse);
        return Finish(bot);
    }

    /// <summary>
    /// Takes the gold and gems. The bot has looting rights (BotLoot), but ModernUO's own check
    /// does not know it, so items are moved directly rather than lifted through Corpse.CheckLoot.
    /// </summary>
    private void Loot(PlayerMobile bot, Corpse corpse)
    {
        if (bot.Backpack is not { } pack)
        {
            return;
        }

        var items = corpse.Items;
        var gold = 0;
        var gems = 0;

        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (i >= items.Count)
            {
                continue;
            }

            var item = items[i];
            var isGold = item is Gold;

            if (!isGold && Array.IndexOf(GemTypes, item.GetType()) < 0 || !item.Movable)
            {
                continue;
            }

            var amount = item.Amount;

            if (pack.TryDropItem(bot, item, false))
            {
                if (isGold)
                {
                    gold += amount;
                }
                else
                {
                    gems += amount;
                }
            }
        }

        BotStats.Add(BotStat.LootCorpses);
        BotStats.Add(BotStat.LootGold, gold);
        BotStats.Add(BotStat.LootGems, gems);
        _brain.Watch?.Add($"looted {gold} gold, {gems} gems");
    }

    // ---- Fighting ------------------------------------------------------------------

    private void Fight(PlayerMobile bot, Mobile foe)
    {
        BotCombat.EnsureArmed(bot);
        BotCombat.Engage(bot, foe);

        if (TryCastAttack(bot, foe))
        {
            return;
        }

        var pureMage = BotCombat.IsPureMage(bot, BotCombat.CastSkill);
        var ranged = bot.Weapon is BaseRanged || pureMage && bot.Mana >= bot.ManaMax * ManaReservePercent / 100;
        var range = ranged ? RangedDistance : 1;

        if (ranged && bot.InRange(foe, range) && bot.InLOS(foe))
        {
            bot.Direction = bot.GetDirectionTo(foe);
            return;
        }

        MoveToward(bot, foe, range);
    }

    private bool TryCastAttack(PlayerMobile bot, Mobile foe)
    {
        if (bot.Skills.Magery.Value < BotCombat.CastSkill || Core.TickCount - _nextCastAt < 0 ||
            !bot.InRange(foe, 10) || !bot.InLOS(foe) || bot.Mana < bot.ManaMax * ManaReservePercent / 100)
        {
            return false;
        }

        if (!_caster.Cast(BotCombat.ChooseAttackSpell(bot), foe))
        {
            return false;
        }

        _nextCastAt = Core.TickCount + (BotCombat.IsPureMage(bot, BotCombat.CastSkill) ? PureMageCastMs : HybridCastMs);
        return true;
    }

    /// <summary>Bandages itself when hurt or poisoned; a caster without one heals or cures itself.</summary>
    private void SelfCare(PlayerMobile bot, bool fleeing)
    {
        var hurt = bot.Hits < bot.HitsMax * 80 / 100 || bot.Poisoned;

        if (!hurt)
        {
            return;
        }

        if (bot.Skills.Healing.Value >= BotCombat.BandageSkill && BotCombat.CanBandage(bot, bot))
        {
            if (BotCombat.TryBandage(bot, bot))
            {
                BotStats.Add(BotStat.Bandaged);
            }

            return;
        }

        // A bandage already running does the job.
        if (BandageContext.GetContext(bot) != null)
        {
            return;
        }

        var badly = bot.Hits < bot.HitsMax * 60 / 100 || bot.Poisoned;

        if (!badly || bot.Skills.Magery.Value < BotCombat.CastSkill || Core.TickCount - _nextHealCastAt < 0 ||
            bot.Spell != null || fleeing && bot.Hits * 100 > bot.HitsMax * _fleeHealthPercent)
        {
            return;
        }

        if (_caster.Cast(BotCombat.ChooseHealSpell(bot, bot), bot))
        {
            _nextHealCastAt = Core.TickCount + SelfHealCastMs;
        }
    }

    // ---- Guards --------------------------------------------------------------------

    /// <summary>In a guarded region, attacked by a criminal or a monster: "Guards!", once per fight.</summary>
    private void CallGuardsOnce(PlayerMobile bot, Mobile attacker)
    {
        if (_guardsCalled || bot.Map == null || bot.Map == Map.Internal)
        {
            return;
        }

        var criminal = attacker.Criminal || attacker.Murderer ||
                       attacker is BaseCreature { ControlMaster: { } master } && (master.Criminal || master.Murderer);
        var monster = attacker is BaseCreature { Controlled: false, Summoned: false };

        if (!criminal && !monster || GuardedAt(bot.Map, bot.Location) is not { } region)
        {
            return;
        }

        _guardsCalled = true;
        bot.Say("Guards!");

        // Speech from the server is not the client's guard keyword, so call them as it would.
        region.CallGuards(bot.Location);
        BotStats.Add(BotStat.GuardCall);
        _brain.Watch?.Add($"called guards on {BotCombat.Describe(attacker)}");
    }

    /// <summary>The guarded region at <paramref name="p"/> with guards on, or null.</summary>
    internal static GuardedRegion GuardedAt(Map map, Point3D p) =>
        map != null && Region.Find(p, map).GetRegion<GuardedRegion>() is { } g && !g.IsDisabled() ? g : null;

    // ---- Fleeing -------------------------------------------------------------------

    private void StartFlee(PlayerMobile bot, Mobile attacker, string why)
    {
        Kind = BotFightKind.Flee;
        _foe = attacker;
        _loot = null;
        _returning = false;
        _caster.Clear();
        BotCombat.Disengage(bot);

        if (bot.Target != null)
        {
            bot.Target.Cancel(bot, TargetCancelType.Canceled);
        }

        var map = bot.Map;
        var goal = BotAddons.FleeTo(_brain, bot) ?? SafeSpot(bot, map);

        BotStats.Add(BotStat.Fled);
        _brain.Watch?.Add($"fleeing from {BotCombat.Describe(attacker)} ({why}) to {goal}");
        _brain.PlanFlee(bot, map, goal);
        _brain.FleesFast = BotAddons.RunsFrom(_brain, attacker);
    }

    /// <summary>
    /// Where to run: home if it is guarded, else the nearest guarded town spawn point, else home.
    /// A spot that far away is a long real walk under attack: then the nearest Dungeon waypoint
    /// (it stands at the entrance) when there is one closer.
    /// </summary>
    private Point3D SafeSpot(PlayerMobile bot, Map map)
    {
        var home = _brain.Home;
        var homeHere = _brain.Profile.HomeMap.Equals(map.Name, StringComparison.OrdinalIgnoreCase);

        // Inside a dungeon reached by teleporter, town is no walk away: run for the way out.
        if (BotDungeons.SiteInside(map, bot.Location) is { } site)
        {
            return site.ExitGate != Point3D.Zero ? site.ExitGate : site.Inside;
        }

        Point3D goal;
        var found = false;

        if (homeHere && GuardedAt(map, home) != null)
        {
            goal = home;
            found = true;
        }
        else
        {
            goal = homeHere ? home : bot.Location;
            var best = int.MaxValue;

            foreach (var sp in BotPopulator.SpawnPoints)
            {
                if (!BotConfig.AppliesOn(sp.Map, map.Name))
                {
                    continue;
                }

                var p = new Point3D(sp.X, sp.Y, sp.Z);
                var d = BotEconomy.Distance(bot.Location, p);

                if (d < best && GuardedAt(map, p) != null)
                {
                    best = d;
                    goal = p;
                    found = true;
                }
            }
        }

        var dist = BotEconomy.Distance(bot.Location, goal);

        if ((!found || dist > FleeFarTiles) && NearestDungeon(map, bot.Location, Math.Min(dist, FleeFarTiles)) is { } exit)
        {
            return exit;
        }

        return goal;
    }

    private static Point3D? NearestDungeon(Map map, Point3D from, int within)
    {
        Point3D? best = null;
        var bestDist = within;

        foreach (var wp in BotWaypoints.All)
        {
            if (!wp.Kind.Equals("Dungeon", StringComparison.OrdinalIgnoreCase) || !wp.AppliesTo(map))
            {
                continue;
            }

            var d = BotEconomy.Distance(from, wp.Location);

            if (d < bestDist && d > 2)
            {
                best = wp.Location;
                bestDist = d;
            }
        }

        return best;
    }

    // ---- Movement ------------------------------------------------------------------

    private void MoveToward(PlayerMobile bot, IPoint3D goal, int range)
    {
        if (bot.Spell is Spell { IsCasting: true } || BotManager.GetBrain(bot)?.Rooted == true)
        {
            return;
        }

        if (_path == null || !ReferenceEquals(_pathGoal, goal))
        {
            _path = new PathFollower(bot, goal)
            {
                Mover = (d, _) => bot.Move(d | Direction.Running) ? MoveResult.Success : MoveResult.Blocked
            };
            _pathGoal = goal;
        }

        _path.Follow(range);
    }

    /// <summary>Ends the fight: weapons down, no spell cursor left open.</summary>
    internal void End(PlayerMobile bot)
    {
        _caster.Clear();
        _path = null;
        _pathGoal = null;
        _foe = null;
        _loot = null;

        if (bot is not { Deleted: false })
        {
            return;
        }

        BotCombat.Disengage(bot);

        if (bot.Target != null && bot.Spell == null)
        {
            bot.Target.Cancel(bot, TargetCancelType.Canceled);
        }
    }
}

/// <summary>
/// Why a watched bot's look for a hunt target found one or not (BotFight.FindHuntTarget): the
/// creatures within huntRange, and how many each rule passed over. Plain counts, no allocation.
/// </summary>
internal struct HuntScan
{
    public int Creatures;
    public int NotHostile;
    public int PlayersFight;
    public int Unlawful;
    public int TooDangerous;
    public int GivenUp;
    public Mobile SafestTooDangerous;
    public double SafestRatio;
    public Mobile Target;

    /// <summary>The bot's own hunt limit for this scan (huntMaxDanger, tuned).</summary>
    public double MaxDanger;

    /// <summary>"hunt: none of 5 creatures within 8 tiles: 2 not hostile, 3 too dangerous (best an orc, 1.20 vs 1.00)".</summary>
    public readonly string Describe(PlayerMobile bot)
    {
        if (Target != null)
        {
            return $"hunt: found {BotCombat.Describe(Target)} ({BotCombat.DangerRatio(bot, Target, BotCombat.CastSkill):F2}) among {Creatures} creatures within {BotConfig.HuntRange} tiles";
        }

        if (Creatures == 0)
        {
            return $"hunt: no creature within {BotConfig.HuntRange} tiles";
        }

        var dangerous = SafestTooDangerous == null
            ? ""
            : $" (the least of them {BotCombat.Describe(SafestTooDangerous)}, {SafestRatio:F2} vs its limit {MaxDanger:F2})";

        return $"hunt: none of {Creatures} creatures within {BotConfig.HuntRange} tiles: {NotHostile} not hostile, {PlayersFight} a player's fight, {Unlawful} not attackable unflagged, {TooDangerous} too dangerous{dangerous}, {GivenUp} given up on lately";
    }
}
