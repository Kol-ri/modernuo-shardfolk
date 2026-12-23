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
//  scaled by shardfolk.parties.growthRate, within the locks and caps of BotGrowth. Tamed, summoned and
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
                BotGrowth.RaiseSkill(bot, weapon.Skill, gain, changes);
                BotGrowth.RaiseSkill(bot, SkillName.Tactics, gain, changes);
            }

            if (castRecently)
            {
                BotGrowth.RaiseSkill(bot, SkillName.Magery, gain, changes);
            }

            if (Core.TickCount - c.LastOffensiveCastAt < UsedWindowMs)
            {
                BotGrowth.RaiseSkill(bot, SkillName.EvalInt, gain, changes);
            }

            if (Core.TickCount - c.LastBandageAt < UsedWindowMs)
            {
                BotGrowth.RaiseSkill(bot, SkillName.Healing, gain, changes);
            }

            // Companions do not meditate actively; running low on mana is what trains it.
            if (Core.TickCount - c.LastLowManaAt < UsedWindowMs)
            {
                BotGrowth.RaiseSkill(bot, SkillName.Meditation, System.Math.Max(1, gain / 2), changes);
            }
        }

        var statChance = System.Math.Min(MaxStatChance, StatChancePerRatio * ratio) * PartyConfig.GrowthRate;
        var mainSkill = fought ? weapon.Skill : castRecently ? SkillName.Magery : SkillName.Tactics;

        if (Utility.RandomDouble() < statChance)
        {
            BotGrowth.RaiseStat(bot, bot.Skills[mainSkill].Info.PrimaryStat, changes);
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
}
