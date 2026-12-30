// =====================================================================================
//  Shardfolk / BotGrowth.cs
//
//  Raising a bot's skills and stats outside the game's own skill gain: party companions that
//  learn from fights, bots that train for a goal. The limits a player has hold here too: skill
//  locks, 100 per skill, the 700 skill total, stat locks, 100 per stat and the 225 stat total,
//  or the body's own caps where those are lower. Nothing is ever lowered to make room.
//  After raising skills, call BotOutfits.Refresh: a gain may cross a level line.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class BotGrowth
{
    private const int SkillCapFixed = 1000;   // 100.0 per skill
    private const int SkillTotalFixed = 7000; // 700.0 in all
    private const int StatMax = 100;
    private const int StatTotal = 225;

    /// <summary>Tenths of a point left under the skill total.</summary>
    public static int TotalRoom(PlayerMobile bot) => Math.Max(0, Math.Min(bot.Skills.Cap, SkillTotalFixed) - bot.Skills.Total);

    /// <summary>Tenths of a point this skill can still rise, the total aside; 0 if its lock is not up.</summary>
    public static int SkillRoom(PlayerMobile bot, SkillName name)
    {
        var skill = bot.Skills[name];
        return skill.Lock != SkillLock.Up ? 0 : Math.Max(0, Math.Min(skill.CapFixedPoint, SkillCapFixed) - skill.BaseFixedPoint);
    }

    /// <summary>
    /// Raises a skill by up to <paramref name="tenths"/> tenths of a point. Returns how many it got, and adds what
    /// changed to <paramref name="changes"/>, if given.
    /// </summary>
    public static int RaiseSkill(PlayerMobile bot, SkillName name, int tenths, List<string> changes = null)
    {
        var given = Math.Min(tenths, Math.Min(SkillRoom(bot, name), TotalRoom(bot)));

        if (given <= 0)
        {
            return 0;
        }

        bot.Skills[name].BaseFixedPoint += given;
        changes?.Add($"{name} +{given / 10.0:0.0}");
        BotTitles.Refresh(BotManager.ProfileOf(bot.Serial.Value), bot);
        return given;
    }

    /// <summary>Raises a stat by one. False if its lock or a cap forbids it.</summary>
    public static bool RaiseStat(PlayerMobile bot, Stat stat, List<string> changes = null)
    {
        if (bot.RawStatTotal >= Math.Min(bot.StatCap, StatTotal))
        {
            return false;
        }

        switch (stat)
        {
            case Stat.Str when bot.StrLock == StatLockType.Up && bot.RawStr < StatMax:
                {
                    bot.RawStr++;
                    changes?.Add("Str +1");
                    return true;
                }
            case Stat.Dex when bot.DexLock == StatLockType.Up && bot.RawDex < StatMax:
                {
                    bot.RawDex++;
                    changes?.Add("Dex +1");
                    return true;
                }
            case Stat.Int when bot.IntLock == StatLockType.Up && bot.RawInt < StatMax:
                {
                    bot.RawInt++;
                    changes?.Add("Int +1");
                    return true;
                }
            default:
                {
                    return false;
                }
        }
    }
}
