// =====================================================================================
//  Shardfolk.Parties / CompanionGrowth.cs
//
//  Companions learn from fights. When a creature dies, every companion that damaged it in
//  the last two minutes gains in the skills it actually used (its weapon skill and Tactics
//  if it fought in melee or with a bow, Magery if it cast, Evaluating Intelligence if it
//  cast an attack spell, Healing if it bandaged, and half as much Meditation if it ran low
//  on mana) and has a chance at +1 to the main skill's primary stat.
//
//  How much depends on the danger ratio (CompanionDanger.Ratio, threat / power): nothing
//  below 0.25, then 0.5 skill points x ratio squared, at most 2.0 per skill per kill, all
//  scaled by shardfolk.parties.growthRate. Skill locks, 100 per skill, the 700 skill total,
//  stat locks, 100 per stat and the 225 stat total are respected. Tamed, summoned and
//  no-award creatures teach nothing, so a player cannot farm growth on their own pets.
// =====================================================================================

using System.Collections.Generic;
using ModernUO.CodeGeneratedEvents;
using Server.Collections;
using Server.Items;
using Server.Logging;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class CompanionGrowth
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(CompanionGrowth));

    private const double MinRatio = 0.25;      // Below this a kill is trivial and teaches nothing
    private const double PointsAtRatioOne = 0.5;
    private const double MaxPoints = 2.0;      // Per skill, per kill
    private const double StatChancePerRatio = 0.1;
    private const double MaxStatChance = 0.5;
    private const int UsedWindowMs = 120_000;  // Same as DamageEntry.ExpireDelay

    private const int SkillCapFixed = 1000;    // 100.0 per skill
    private const int SkillTotalFixed = 7000;  // 700.0 in all
    private const int StatMax = 100;
    private const int StatTotal = 225;

    [OnEvent(nameof(CreatureEvents.CreatureDeathEvent))]
    public static void OnCreatureDeath(BaseCreature bc)
    {
        // Not just Controlled: a pet is deleted by now and not Controlled any more.
        if (!PartyConfig.Enabled || PartyConfig.GrowthRate <= 0 ||
            !bc.IsWild || bc.Summoned || bc.NoKillAwards || bc.IsBonded)
        {
            return;
        }

        using var learners = PooledRefList<PlayerMobile>.Create();

        foreach (var de in bc.DamageEntries)
        {
            if (!de.HasExpired && de.DamageGiven > 0 && de.Damager is PlayerMobile { Alive: true } bot &&
                BotParties.GetCompanion(BotManager.GetBrain(bot)) != null)
            {
                learners.Add(bot);
            }
        }

        for (var i = 0; i < learners.Count; i++)
        {
            var bot = learners[i];
            Learn(BotParties.GetCompanion(BotManager.GetBrain(bot)), bot, bc);
        }
    }

    /// <summary>Applies what one kill teaches. Returns a description of the changes, or null.</summary>
    internal static string Learn(BotCompanion c, PlayerMobile bot, BaseCreature foe)
    {
        var ratio = CompanionDanger.Ratio(bot, foe);

        if (ratio < MinRatio)
        {
            return null;
        }

        var points = System.Math.Min(MaxPoints, PointsAtRatioOne * ratio * ratio) * PartyConfig.GrowthRate;
        var gain = (int)System.Math.Round(points * 10);

        var castRecently = Core.TickCount - c.LastCastAt < UsedWindowMs;
        var weapon = bot.Weapon as BaseWeapon;
        var fought = weapon != null && !(weapon is Fists && castRecently);

        var changes = new List<string>();

        if (gain > 0)
        {
            if (fought)
            {
                RaiseSkill(bot, weapon.Skill, gain, changes);
                RaiseSkill(bot, SkillName.Tactics, gain, changes);
            }

            if (castRecently)
            {
                RaiseSkill(bot, SkillName.Magery, gain, changes);
            }

            if (Core.TickCount - c.LastOffensiveCastAt < UsedWindowMs)
            {
                RaiseSkill(bot, SkillName.EvalInt, gain, changes);
            }

            if (Core.TickCount - c.LastBandageAt < UsedWindowMs)
            {
                RaiseSkill(bot, SkillName.Healing, gain, changes);
            }

            // Companions do not meditate actively; running low on mana is what trains it.
            if (Core.TickCount - c.LastLowManaAt < UsedWindowMs)
            {
                RaiseSkill(bot, SkillName.Meditation, System.Math.Max(1, gain / 2), changes);
            }
        }

        var statChance = System.Math.Min(MaxStatChance, StatChancePerRatio * ratio) * PartyConfig.GrowthRate;
        var mainSkill = fought ? weapon.Skill : castRecently ? SkillName.Magery : SkillName.Tactics;

        if (Utility.RandomDouble() < statChance)
        {
            RaiseStat(bot, bot.Skills[mainSkill].Info.PrimaryStat, changes);
        }

        if (ratio >= PartyConfig.DangerWarn && c.Master is { } master)
        {
            // Once per kind of foe and master: repeats would push everything else out of memory.
            var note = $"Helped {master.Name} bring down {foe.Name}.";

            if (!c.Profile.Memory.Contains(note))
            {
                c.Profile.Remember(note);
            }
        }

        if (changes.Count == 0)
        {
            return null;
        }

        // A gain may cross a level line: the bot then notes the better gear to buy.
        BotOutfits.Refresh(bot);

        var text = string.Join(", ", changes);
        logger.Information(
            "Shardfolk: {Bot} learned from {Creature} (danger {Ratio:F2}): {Changes}",
            bot.Name, foe.Name, ratio, text
        );
        return text;
    }

    private static void RaiseSkill(PlayerMobile bot, SkillName name, int gain, List<string> changes)
    {
        var skill = bot.Skills[name];

        if (skill.Lock != SkillLock.Up)
        {
            return;
        }

        var perSkill = System.Math.Min(skill.CapFixedPoint, SkillCapFixed) - skill.BaseFixedPoint;
        var total = System.Math.Min(bot.Skills.Cap, SkillTotalFixed) - bot.Skills.Total;
        var given = System.Math.Min(gain, System.Math.Min(perSkill, total));

        if (given <= 0)
        {
            return;
        }

        skill.BaseFixedPoint += given;
        changes.Add($"{name} +{given / 10.0:0.0}");
    }

    private static void RaiseStat(PlayerMobile bot, Stat stat, List<string> changes)
    {
        if (bot.RawStatTotal >= System.Math.Min(bot.StatCap, StatTotal))
        {
            return;
        }

        switch (stat)
        {
            case Stat.Str when bot.StrLock == StatLockType.Up && bot.RawStr < StatMax:
                {
                    bot.RawStr++;
                    changes.Add("Str +1");
                    break;
                }
            case Stat.Dex when bot.DexLock == StatLockType.Up && bot.RawDex < StatMax:
                {
                    bot.RawDex++;
                    changes.Add("Dex +1");
                    break;
                }
            case Stat.Int when bot.IntLock == StatLockType.Up && bot.RawInt < StatMax:
                {
                    bot.RawInt++;
                    changes.Add("Int +1");
                    break;
                }
        }
    }
}
