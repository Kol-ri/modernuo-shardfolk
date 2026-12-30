// =====================================================================================
//  Shardfolk / BotTitles.cs
//
//  Skill titles: "Oda Fern the Expert Swordswoman" on the paperdoll and in the mouse-over text, so a
//  player can tell what a bot does and how well. ModernUO gives real characters such a title from
//  their highest skill, but only mobiles with the Player flag, which bots lack; and a fighter's
//  highest skill is often Tactics. So Shardfolk picks the skill by job and writes Mobile.Title,
//  which ModernUO shows to everyone and saves with the world.
//
//  Ours are recognised by their exact form, "the <level> <profession>" (IsOurs). Any other title
//  was given by staff and is never touched.
//
//  Kept right at start-up, at creation, in BotGrowth.RaiseSkill, and by a check in each brain every
//  CheckMs, which catches ModernUO's own skill gain, a new speciality and staff commands.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class BotTitles
{
    /// <summary>How often a brain checks its bot's title.</summary>
    public const int CheckMs = 30000;

    private const string Prefix = "the ";
    private const int LowestFixed = 300; // Below 30.0: no title.

    // ModernUO's level words (Misc/Titles.cs, where they are private), one per ten points from 30.
    private static readonly string[] Levels =
    {
        "Neophyte", "Novice", "Apprentice", "Journeyman", "Expert", "Adept", "Master", "Grandmaster", "Elder", "Legendary"
    };

    // Every title made so far, by skill, level and sex: a check that changes nothing builds no text.
    private static readonly Dictionary<(SkillName Skill, int Level, bool Female), string> _made = new();

    /// <summary>The skill a bot's title is about, or null if it has none (a fighter without a weapon skill).</summary>
    public static SkillName? SkillFor(BotProfile p, PlayerMobile bot)
    {
        switch (p?.Job?.ToLowerInvariant())
        {
            case "adventurer":
                {
                    return BotOutfitBuilder.BestWeaponSkill(s => bot.Skills[s].Base, out var weapon) > 0 ? weapon : null;
                }
            case "mage":
                {
                    return SkillName.Magery;
                }
            case "crafter":
                {
                    return BotCrafting.SpecOf(p).Main;
                }
            case "miner":
                {
                    return SkillName.Mining;
                }
            case "builder":
                {
                    return SkillName.Carpentry;
                }
            case "merchant":
                {
                    return SkillName.ItemID;
                }
            case "socialite":
                {
                    return SkillName.Musicianship;
                }
            default:
                {
                    return HighestSkill(bot);
                }
        }
    }

    private static SkillName HighestSkill(PlayerMobile bot)
    {
        var best = bot.Skills[0];

        for (var i = 1; i < bot.Skills.Length; i++)
        {
            if (bot.Skills[i].BaseFixedPoint > best.BaseFixedPoint)
            {
                best = bot.Skills[i];
            }
        }

        return best.SkillName;
    }

    /// <summary>The title this bot should have, or null below 30 in its skill.</summary>
    public static string TitleFor(BotProfile p, PlayerMobile bot)
    {
        if (SkillFor(p, bot) is not { } name)
        {
            return null;
        }

        var skill = bot.Skills[name];

        if (skill.BaseFixedPoint < LowestFixed || string.IsNullOrEmpty(skill.Info.Title))
        {
            return null;
        }

        var level = Math.Min((skill.BaseFixedPoint - LowestFixed) / 100, Levels.Length - 1);
        var key = (name, level, bot.Female);

        if (!_made.TryGetValue(key, out var title))
        {
            _made[key] = title = $"{Prefix}{Levels[level]} {Profession(skill.Info.Title, bot.Female)}";
        }

        return title;
    }

    /// <summary>"Swordsman" is "Swordswoman" for a female bot, as in ModernUO's own titles.</summary>
    private static string Profession(string title, bool female) =>
        female && title.EndsWith("man", StringComparison.Ordinal) ? $"{title.AsSpan(0, title.Length - 3)}woman" : title;

    /// <summary>True if <paramref name="title"/> is exactly "the", a level word and a skill's profession.</summary>
    public static bool IsOurs(string title)
    {
        if (title?.StartsWith(Prefix, StringComparison.Ordinal) != true)
        {
            return false;
        }

        var rest = title.AsSpan(Prefix.Length);
        var space = rest.IndexOf(' ');

        if (space < 0 || !IsLevel(rest[..space]))
        {
            return false;
        }

        var profession = rest[(space + 1)..];

        foreach (var info in SkillInfo.Table)
        {
            if (!string.IsNullOrEmpty(info?.Title) && IsProfession(profession, info.Title))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsLevel(ReadOnlySpan<char> word)
    {
        foreach (var level in Levels)
        {
            if (word.SequenceEqual(level))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsProfession(ReadOnlySpan<char> word, string title) =>
        word.SequenceEqual(title) ||
        title.EndsWith("man", StringComparison.Ordinal) && word.EndsWith("woman", StringComparison.Ordinal) &&
        word[..^5].SequenceEqual(title.AsSpan(0, title.Length - 3));

    /// <summary>
    /// Gives <paramref name="bot"/> the title its skill calls for, or takes ours off (skillTitles off, or the
    /// skill below 30). A title that is not ours stays. True if the title changed.
    /// </summary>
    public static bool Refresh(BotProfile p, PlayerMobile bot)
    {
        if (p == null || bot == null || bot.Deleted || BotManager.Uninstalled)
        {
            return false;
        }

        var wanted = BotConfig.SkillTitles ? TitleFor(p, bot) : null;
        var current = bot.Title;

        if (string.IsNullOrWhiteSpace(current))
        {
            if (wanted == null)
            {
                return false;
            }
        }
        else if (current == wanted || !IsOurs(current))
        {
            return false;
        }

        // Only on a change: the setter rebuilds the tooltip and sends it to everyone near.
        bot.Title = wanted;
        return true;
    }

    /// <summary>Start-up: every bot that has a body, dormant and logged-out ones too. Returns how many titles changed.</summary>
    internal static int RefreshAll(IReadOnlyList<BotProfile> profiles)
    {
        var changed = 0;

        foreach (var p in profiles)
        {
            if (Refresh(p, World.FindMobile((Serial)p.Serial) as PlayerMobile))
            {
                changed++;
            }
        }

        return changed;
    }

    /// <summary>Takes our title off a body that outlives the module; any other title stays.</summary>
    internal static void Clear(Mobile body)
    {
        if (IsOurs(body.Title))
        {
            body.Title = null;
        }
    }
}
