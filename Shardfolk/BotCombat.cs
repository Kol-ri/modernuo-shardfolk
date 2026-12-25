// =====================================================================================
//  Shardfolk / BotCombat.cs
//
//  Stateless combat helpers shared by the core (BotFight: self-defence, fleeing, watched
//  hunting) and add-ons (party companions). Everything goes through the game's own rules:
//  Combatant and the engine's swing timer, real Spell.Cast() (mana, reagents, cast time,
//  fizzles) and real BandageContext (bandage delay, skill checks).
//
//  BotCaster holds the one thing a cast needs between ticks: who the spell is for, so the
//  target cursor the spell opens when its cast time ends can be answered.
// =====================================================================================

using System;
using Server.Collections;
using Server.Items;
using Server.Mobiles;
using Server.Spells;
using Server.Spells.First;
using Server.Spells.Fourth;
using Server.Spells.Second;
using Server.Spells.Sixth;
using Server.Spells.Third;
using Server.Targeting;
using Server.Text;

namespace Server.Shardfolk;

public static class BotCombat
{
    /// <summary>The Healing a bot needs before it uses bandages.</summary>
    public const double BandageSkill = 30.0;

    /// <summary>The Magery a bot outside a party needs before it casts in a fight.</summary>
    public const double CastSkill = 30.0;

    /// <summary>A wild monster that attacks on sight. Animals (attack only when attacked),
    /// tames, summons, vendors and "good" creatures (FightMode.Evil) are left alone.</summary>
    public static bool IsHostileMonster(Mobile m) =>
        m is BaseCreature bc and not BaseVendor &&
        !bc.Controlled && !bc.Summoned && !bc.IsInvulnerable &&
        bc.FightMode is FightMode.Closest or FightMode.Strongest or FightMode.Weakest;

    /// <summary>
    /// Alive, here, attackable, and attacking it would not flag the bot (innocents, guards,
    /// allies and invulnerables are refused).
    /// </summary>
    public static bool CanAttackUnflagged(PlayerMobile bot, Mobile m) =>
        CanHarm(bot, m) &&
        Notoriety.Compute(bot, m) is Notoriety.CanBeAttacked or Notoriety.Criminal or Notoriety.Enemy or Notoriety.Murderer;

    /// <summary>Alive, on the bot's map, not hidden or blessed, and the rules let the bot harm it.
    /// For self-defence: hitting back at an aggressor is lawful whatever its notoriety.</summary>
    public static bool CanHarm(PlayerMobile bot, Mobile m) =>
        m is { Deleted: false, Alive: true, Hidden: false, Blessed: false } && m.Map == bot.Map && bot.CanBeHarmful(m, false);

    /// <summary>
    /// A creature a bot may hunt without taking a kill from a player: a wild creature with no
    /// damage from a real player (or a player's pet) and not fighting one. Never a player or a bot.
    /// </summary>
    public static bool IsFairTarget(Mobile m)
    {
        if (m is not BaseCreature bc || bc.Controlled || bc.Summoned || IsRealPlayer(bc.Combatant))
        {
            return false;
        }

        foreach (var de in bc.DamageEntries)
        {
            if (IsRealPlayer(de.Damager))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A player with a client, or a creature one of them controls.</summary>
    public static bool IsRealPlayer(Mobile m) =>
        m switch
        {
            null                                         => false,
            BaseCreature { ControlMaster: { } master }   => master.NetState != null && !BotManager.IsBot(master),
            BaseCreature { SummonMaster: { } summoner }  => summoner.NetState != null && !BotManager.IsBot(summoner),
            _                                            => m.Player && m.NetState != null && !BotManager.IsBot(m)
        };

    /// <summary>
    /// What a bot calls <paramref name="m"/>: "a player" for a player, a bot or a player's pet
    /// (never a real player's name), but a bot known for something by name ("the killer Bob Hale":
    /// <see cref="IBotAddon.Repute"/>); else the creature's kind from its type ("an orc", "a lich lord"): many
    /// creatures carry a random proper name ("Oguk") that says nothing about what they are.
    /// </summary>
    public static string Describe(Mobile m)
    {
        if (m == null)
        {
            return "something";
        }

        if (m is not BaseCreature || IsRealPlayer(m) || m is BaseCreature { Controlled: true })
        {
            return BotAddons.ReputeOf(m) is { } repute ? $"the {repute.Title} {m.Name}" : "a player";
        }

        var type = m.GetType().Name;
        using var sb = ValueStringBuilder.Create(type.Length + 8);

        for (var i = 0; i < type.Length; i++)
        {
            var c = type[i];

            if (char.IsUpper(c) && i > 0)
            {
                sb.Append(' ');
            }

            sb.Append(char.ToLowerInvariant(c));
        }

        var kind = sb.ToString();
        return "aeiou".Contains(kind[0]) ? $"an {kind}" : $"a {kind}";
    }

    /// <summary>The bot's best weapon skill (Wrestling, Swords, Macing, Fencing, Archery).</summary>
    public static double BestWeaponSkill(PlayerMobile bot, out SkillName skill)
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

    /// <summary>Magery at least <paramref name="minSkill"/> and above every weapon skill.</summary>
    public static bool IsPureMage(PlayerMobile bot, double minSkill) =>
        bot.Skills.Magery.Value >= minSkill && bot.Skills.Magery.Value > BestWeaponSkill(bot, out _);

    /// <summary>
    /// Fights back when attacked: adventurers and mages, and anyone holding a real weapon. A
    /// gathering tool in hand (pickaxe, hatchet) does not make a miner a fighter.
    /// </summary>
    public static bool IsFighter(PlayerMobile bot, BotProfile profile)
    {
        var job = profile?.Job;

        if (string.Equals(job, "adventurer", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(job, "mage", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return bot.Weapon is BaseWeapon w and not Fists && !IsGatheringTool(w);
    }

    /// <summary>A pickaxe or hatchet a gatherer holds for its work, not to fight with.</summary>
    public static bool IsGatheringTool(Item item) => item is IUsesRemaining or Hatchet;

    /// <summary>
    /// How dangerous <paramref name="foe"/> is for the bot, as threat / power. 0 for anything that
    /// is not a creature (players, bots). For a typical adventurer an orc rates ~0.6, an ogre ~1.0,
    /// a lich ~2.5 and a dragon ~4.0.
    ///   threat = HitsMax / 10 + 2 x average melee damage + Fame / 250 + spells + fire breath
    ///            (see <see cref="Threat"/>)
    ///   power  = HitsMax / 10 + (best combat skill + Tactics, or Evaluating Intelligence for a
    ///            pure mage) / 4
    /// <paramref name="pureMageSkill"/> is the Magery from which a mage counts as pure.
    /// </summary>
    public static double DangerRatio(PlayerMobile bot, Mobile foe, double pureMageSkill)
    {
        if (foe is not BaseCreature bc || bot == null)
        {
            return 0;
        }

        return Threat(bc) / Power(bot, pureMageSkill);
    }

    /// <summary>
    /// A creature's threat: HitsMax / 10 + 2 x average melee damage + Fame / 250 + <see cref="SpellThreat"/> +
    /// <see cref="BreathThreat"/>. Made of maximums and base skill, so it does not move during a fight.
    /// </summary>
    public static double Threat(BaseCreature bc) =>
        bc.HitsMax / 10.0 + (bc.DamageMin + bc.DamageMax) + bc.Fame / 250.0 + SpellThreat(bc) + BreathThreat(bc);

    /// <summary>
    /// Magery / 5, less in proportion when ManaMax is below 100. 0 unless its AI is a MageAI: the other monster AIs
    /// never cast an attack spell, whatever the creature's Magery. Asks the AI object, not the AI type, because a
    /// creature can force its own AI.
    /// </summary>
    private static double SpellThreat(BaseCreature bc) =>
        bc.AIObject is MageAI ? bc.Skills.Magery.Base / 5.0 * Math.Min(bc.ManaMax / 100.0, 1.0) : 0;

    // The most one breath does, and what a paragon's (whose hits are raised, not its breath) is divided by: as
    // FireBreath.BreathComputeDamage, which goes by current hits.
    private const double BreathDamageCap = 200;

    /// <summary>
    /// A quarter of what one breath at full health does: HitsMax x the ability's own scalar / 4. 0 without a fire
    /// breath (or one derived from it), and for a summoned creature, which never breathes.
    /// </summary>
    private static double BreathThreat(BaseCreature bc)
    {
        if (bc.Summoned || bc.GetAbility(MonsterAbilityType.FireBreath) is not FireBreath breath)
        {
            return 0;
        }

        var damage = bc.HitsMax * breath.BreathDamageScalar / (bc.IsParagon ? Paragon.HitsBuff : 1.0);
        return Math.Min(damage, BreathDamageCap) / 4.0;
    }

    /// <summary>A bot's power (at least 1): HitsMax / 10 + (combat skill + Tactics or Evaluating Intelligence) / 4.</summary>
    public static double Power(PlayerMobile bot, double pureMageSkill) =>
        Math.Max(bot.HitsMax / 10.0 + (CombatSkill(bot) + SupportSkill(bot, pureMageSkill)) / 4.0, 1.0);

    /// <summary>The bot's best weapon skill or Magery.</summary>
    public static double CombatSkill(PlayerMobile bot) => Math.Max(BestWeaponSkill(bot, out _), bot.Skills.Magery.Value);

    /// <summary>What multiplies the combat skill's damage: Tactics for a fighter, Evaluating
    /// Intelligence for a pure mage, so equally skilled mages and fighters rate alike.</summary>
    public static double SupportSkill(PlayerMobile bot, double pureMageSkill) =>
        IsPureMage(bot, pureMageSkill) ? bot.Skills.EvalInt.Value : bot.Skills.Tactics.Value;

    // ---- Combatant ------------------------------------------------------------------

    /// <summary>War mode on and <paramref name="target"/> as Combatant: the engine's combat
    /// timer swings the weapon. True if the Combatant changed to it now.</summary>
    public static bool Engage(PlayerMobile bot, Mobile target)
    {
        // An attacker is often already the Combatant (the engine sets it on a defender), but
        // without war mode the bot would not swing back.
        if (!bot.Warmode)
        {
            bot.Warmode = true;
        }

        if (bot.Combatant == target)
        {
            return false;
        }

        bot.Combatant = target;
        return bot.Combatant == target;
    }

    public static void Disengage(PlayerMobile bot)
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

    // ---- Spells and bandages --------------------------------------------------------

    // Attack spells, strongest first: the Magery a bot needs to cast each reliably, and its mana.
    // Index order matches the switch in ChooseAttackSpell.
    private static readonly int[] AttackSpellSkill = { 80, 65, 50, 30, 0 };
    private static readonly int[] AttackSpellMana = { 20, 11, 9, 6, 4 };

    // Weights for the strongest, second and third spell it can cast and afford (60/30/10).
    // With fewer choices the same weights are used for those there are.
    private static readonly int[] AttackSpellWeights = { 60, 30, 10 };

    /// <summary>
    /// An attack spell the bot's Magery and mana allow, or null: one of the (up to) three
    /// strongest, picked at random with 60/30/10 weights favouring the strongest, so a mage does
    /// not cast the same spell every time.
    /// </summary>
    public static Spell ChooseAttackSpell(PlayerMobile bot) =>
        ChooseAttackSpellIndex(bot.Skills.Magery.Value, bot.Mana, Utility.Random(100)) switch
        {
            0 => new EnergyBoltSpell(bot),
            1 => new LightningSpell(bot),
            2 => new FireballSpell(bot),
            3 => new HarmSpell(bot),
            4 => new MagicArrowSpell(bot),
            _ => null
        };

    /// <summary>
    /// The pick behind <see cref="ChooseAttackSpell"/>: 0 Energy Bolt, 1 Lightning, 2 Fireball,
    /// 3 Harm, 4 Magic Arrow, -1 none affordable. <paramref name="roll"/> is 0-99.
    /// </summary>
    internal static int ChooseAttackSpellIndex(double magery, int mana, int roll)
    {
        var first = -1;

        for (var i = 0; i < AttackSpellSkill.Length; i++)
        {
            if (magery >= AttackSpellSkill[i] && mana >= AttackSpellMana[i])
            {
                first = i;
                break;
            }
        }

        if (first < 0)
        {
            return -1;
        }

        // The strongest castable spell and the weaker ones after it (each needs less mana).
        var count = Math.Min(AttackSpellWeights.Length, AttackSpellSkill.Length - first);
        var total = 0;

        for (var i = 0; i < count; i++)
        {
            total += AttackSpellWeights[i];
        }

        var r = Math.Clamp(roll, 0, 99) * total / 100;

        for (var i = 0; i < count; i++)
        {
            r -= AttackSpellWeights[i];

            if (r < 0)
            {
                return first + i;
            }
        }

        return first + count - 1;
    }

    /// <summary>Cure for poison, Greater Heal for a big wound (Magery 60), else Heal; null if
    /// the mana is not there.</summary>
    public static Spell ChooseHealSpell(PlayerMobile bot, Mobile patient)
    {
        if (patient.Poisoned)
        {
            return bot.Mana >= 6 ? new CureSpell(bot) : null;
        }

        if (bot.Skills.Magery.Value >= 60 && bot.Mana >= 11 && patient.HitsMax - patient.Hits >= 20)
        {
            return new GreaterHealSpell(bot);
        }

        return bot.Mana >= 4 ? new HealSpell(bot) : null;
    }

    /// <summary>Has a bandage, is not bandaging already, and the patient is in reach.</summary>
    public static bool CanBandage(PlayerMobile bot, Mobile patient) =>
        BandageContext.GetContext(bot) == null && bot.Backpack?.FindItemByType<Bandage>() != null &&
        bot.InRange(patient, Bandage.Range);

    /// <summary>Starts a real bandage on <paramref name="patient"/> and uses one up. It runs in
    /// the background, so the bot keeps fighting or moving meanwhile.</summary>
    public static bool TryBandage(PlayerMobile bot, Mobile patient)
    {
        if (!CanBandage(bot, patient) || bot.Backpack.FindItemByType<Bandage>() is not { } bandage)
        {
            return false;
        }

        if (BandageContext.BeginHeal(bot, patient) == null)
        {
            return false;
        }

        bandage.Consume();
        return true;
    }

    /// <summary>The weapon a spell knocked into the pack goes back in hand.</summary>
    public static void EnsureArmed(PlayerMobile bot)
    {
        if (bot.Weapon is Fists && bot.Spell == null && bot.Backpack?.FindItemByType<BaseWeapon>(true, w => !IsGatheringTool(w)) is { } weapon)
        {
            bot.EquipItem(weapon);
        }
    }
}

/// <summary>
/// One bot's spell in progress: when the cast time ends the spell gives the bot a target
/// cursor, which <see cref="Tick"/> answers with the mobile it was cast for.
/// </summary>
public sealed class BotCaster
{
    private Mobile _target;

    /// <summary>Starts <paramref name="spell"/> for <paramref name="target"/>. False if it did not start.</summary>
    public bool Cast(Spell spell, Mobile target)
    {
        if (spell == null || !spell.Cast())
        {
            return false;
        }

        _target = target;
        return true;
    }

    /// <summary>
    /// Handles a spell in progress. Returns true while a spell is still being cast or its
    /// cursor was answered this tick (nothing else this tick).
    /// </summary>
    public bool Tick(PlayerMobile bot)
    {
        if (bot.Spell is Spell { IsCasting: true })
        {
            return true;
        }

        if (bot.Target == null)
        {
            _target = null;
            return false;
        }

        var t = _target;
        _target = null;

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

    public void Clear() => _target = null;
}
