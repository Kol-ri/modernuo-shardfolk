// =====================================================================================
//  Shardfolk / BotLevels.cs
//
//  Levels for new bots and the one-time re-roll of existing ones. A bot of a levelled job
//  rolls one of four levels (40% novice, 35% journeyman, 20% veteran, 5% master); the level
//  sets its main skill, and for adventurers and mages its main stat:
//
//    level        main skill   adventurer Str   mage Int
//    novice       35-54        50-65            55-70
//    journeyman   55-69        60-75            65-80
//    veteran      70-84        75-90            75-90
//    master       85-95        95-100           85-95
//
//  Adventurers: the main skill is a rolled weapon skill (Swords 40%, Macing 25%, Fencing 20%,
//  Archery 15%), and Tactics is rolled in the same band. Mages: Magery. Crafters: their speciality's
//  skill (BotCrafting: Blacksmith, Tailoring, Carpentry, Tinkering or Fletching), with its side
//  skills about 15 lower (never below 30). Miners: Mining, with
//  Lumberjacking about 15 lower. Builders: Carpentry. Socialites and merchants have no level.
//
//  A roll is a pure function of a seed, so the start-up preview of a re-roll shows exactly
//  what the re-roll will do. BotPopulator applies a roll to a body.
// =====================================================================================

using System;

namespace Server.Shardfolk;

/// <summary>One level roll: the values a bot's skills and main stat are set to.</summary>
public sealed class LevelRoll
{
    public int Level;
    public SkillName MainSkill;
    public double MainValue;

    /// <summary>Adventurers: Tactics, in the same band as the weapon skill.</summary>
    public double Tactics;

    /// <summary>Side skills, set about 15 below the main skill.</summary>
    public (SkillName Skill, double Value)[] Sides = Array.Empty<(SkillName, double)>();

    /// <summary>Adventurers' Str or mages' Int, or 0 when the job keeps its template stats.</summary>
    public int MainStat;
}

public static class BotLevels
{
    /// <summary>Chance of each level, in percent: novice, journeyman, veteran, master.</summary>
    public static readonly int[] Weights = { 40, 35, 20, 5 };

    public static readonly (int Min, int Max)[] SkillBands = { (35, 54), (55, 69), (70, 84), (85, 95) };
    public static readonly (int Min, int Max)[] AdventurerStr = { (50, 65), (60, 75), (75, 90), (95, 100) };
    public static readonly (int Min, int Max)[] MageInt = { (55, 70), (65, 80), (75, 90), (85, 95) };

    /// <summary>No skill starts above this.</summary>
    public const double MaxStartSkill = 95.0;

    private const int SideBelow = 15;
    private const double SideFloor = 30.0;

    private static readonly (SkillName Skill, int Weight)[] WeaponWeights =
    {
        (SkillName.Swords, 40), (SkillName.Macing, 25), (SkillName.Fencing, 20), (SkillName.Archery, 15)
    };

    /// <summary>The weapon skills an adventurer's roll chooses from.</summary>
    public static readonly SkillName[] WeaponSkills = { SkillName.Swords, SkillName.Macing, SkillName.Fencing, SkillName.Archery };

    /// <summary>True if bots of this job roll a level.</summary>
    public static bool Rolls(string job) => job?.ToLowerInvariant() is "adventurer" or "mage" or "crafter" or "miner" or "builder";

    /// <summary>The level roll for a bot of <paramref name="job"/>, or null if the job has none.</summary>
    public static LevelRoll Roll(string job, uint seed, CrafterSpeciality speciality = CrafterSpeciality.Blacksmith)
    {
        if (!Rolls(job))
        {
            return null;
        }

        var level = PickWeighted(Weights, R(seed, 1));
        var r = new LevelRoll { Level = level };

        switch (job.ToLowerInvariant())
        {
            case "adventurer":
                {
                    var w = PickWeighted(Array.ConvertAll(WeaponWeights, x => x.Weight), R(seed, 2));
                    r.MainSkill = WeaponWeights[w].Skill;
                    r.MainValue = InBand(SkillBands[level], R(seed, 3));
                    r.Tactics = InBand(SkillBands[level], R(seed, 4));
                    r.MainStat = (int)InBand(AdventurerStr[level], R(seed, 5));
                    break;
                }
            case "mage":
                {
                    r.MainSkill = SkillName.Magery;
                    r.MainValue = InBand(SkillBands[level], R(seed, 3));
                    r.MainStat = (int)InBand(MageInt[level], R(seed, 5));
                    break;
                }
            case "crafter":
                {
                    var spec = BotCrafting.Get(speciality);
                    r.MainSkill = spec.Main;
                    r.MainValue = InBand(SkillBands[level], R(seed, 3));
                    r.Sides = new (SkillName, double)[spec.Sides.Length];

                    for (var i = 0; i < spec.Sides.Length; i++)
                    {
                        r.Sides[i] = (spec.Sides[i], Side(r.MainValue, R(seed, 6 + i)));
                    }

                    break;
                }
            case "miner":
                {
                    r.MainSkill = SkillName.Mining;
                    r.MainValue = InBand(SkillBands[level], R(seed, 3));
                    r.Sides = new[] { (SkillName.Lumberjacking, Side(r.MainValue, R(seed, 6))) };
                    break;
                }
            default: // builder
                {
                    r.MainSkill = SkillName.Carpentry;
                    r.MainValue = InBand(SkillBands[level], R(seed, 3));
                    break;
                }
        }

        return r;
    }

    /// <summary>The seed of a bot's one-time re-roll: fixed per serial, so the preview matches it.</summary>
    public static uint RerollSeed(uint serial) => (uint)BotOutfitBuilder.Roll(BotOutfitBuilder.SeedOf(serial), 9001);

    private static ulong R(uint seed, int salt) => BotOutfitBuilder.Roll(seed, 1000 + salt);

    /// <summary>An index into <paramref name="weights"/>, each chosen in proportion to its weight.</summary>
    public static int PickWeighted(int[] weights, ulong roll)
    {
        var total = 0;

        foreach (var w in weights)
        {
            total += w;
        }

        var x = (int)(roll % (ulong)total);

        for (var i = 0; i < weights.Length; i++)
        {
            if (x < weights[i])
            {
                return i;
            }

            x -= weights[i];
        }

        return weights.Length - 1;
    }

    /// <summary>A whole-number value in the band, both ends included.</summary>
    private static double InBand((int Min, int Max) band, ulong roll) => band.Min + (int)(roll % (ulong)(band.Max - band.Min + 1));

    /// <summary>About 15 below the main skill (12-18), never below 30 or above the start cap.</summary>
    internal static double Side(double main, ulong roll) =>
        Math.Clamp(main - SideBelow + (int)(roll % 7) - 3, SideFloor, MaxStartSkill);
}
