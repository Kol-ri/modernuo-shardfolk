// =====================================================================================
//  Shardfolk.Mind / MindConfig.cs
//
//  Settings for the Mind add-on, read once at start-up from modernuo.json under
//  "shardfolk.mind.*" (e.g. "shardfolk.mind.traitSpread": "100"). A missing key uses the
//  default here; keys are never written back. Shardfolk.Mind/README.md lists every key.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Logging;

namespace Server.Shardfolk;

public static class MindConfig
{
    private static int Int(string key, int defaultValue) => ServerConfiguration.GetSetting(ShardfolkSettings.Key("mind." + key), defaultValue);

    private static bool Bool(string key, bool defaultValue) => ServerConfiguration.GetSetting(ShardfolkSettings.Key("mind." + key), defaultValue);

    /// <summary>shardfolk.mind.enabled: off = the add-on does not register.</summary>
    public static readonly bool Enabled = Bool("enabled", true);

    /// <summary>shardfolk.mind.personality: bots have traits that shape their speech and choices. Off = every bot acts neutral.</summary>
    public static readonly bool Personality = Bool("personality", true);

    /// <summary>shardfolk.mind.traitSpread: how far traits move behaviour, in percent (0 = not at all, 100 = as designed, at most 200).</summary>
    public static readonly int TraitSpread = Math.Clamp(Int("traitSpread", 100), 0, 200);

    /// <summary>shardfolk.mind.nerveFleeRange: points of fleeHealthPercent the bravest or most cautious bot moves (0-50).</summary>
    public static readonly int NerveFleeRange = Math.Clamp(Int("nerveFleeRange", 15), 0, 50);

    /// <summary>shardfolk.mind.requests: bots do what players ask in plain words ("wait here", "take me to the bank").</summary>
    public static readonly bool Requests = Bool("requests", true);

    /// <summary>shardfolk.mind.waitMinutes: how long a bot asked to wait stays once the player has gone (1-10).</summary>
    public static readonly int WaitMinutes = Math.Clamp(Int("waitMinutes", 5), 1, 10);

    /// <summary>shardfolk.mind.followMinutes: how long a bot follows a player who is not its party leader (1-10).</summary>
    public static readonly int FollowMinutes = Math.Clamp(Int("followMinutes", 3), 1, 10);

    /// <summary>shardfolk.mind.requestsPerPlayer: how many bots may be waiting, following or guiding for one player at a time (1-10).</summary>
    public static readonly int RequestsPerPlayer = Math.Clamp(Int("requestsPerPlayer", 2), 1, 10);

    // The three switches below are not readonly so that tests can turn them.

    /// <summary>shardfolk.mind.questions: bots answer questions about the world ("which dungeon suits me?", "who sells boards?", "any news?").</summary>
    public static bool Questions = Bool("questions", true);

    /// <summary>shardfolk.mind.askPlayers: friendly, talkative bots now and then ask a player something.</summary>
    public static bool AskPlayers = Bool("askPlayers", true);

    /// <summary>shardfolk.mind.askMinutes: a player is asked at most once in this long, by any bot (1-240).</summary>
    public static readonly int AskMinutes = Math.Clamp(Int("askMinutes", 15), 1, 240);

    /// <summary>shardfolk.mind.notice: bots remark on what a player wears, slays, suffers and does.</summary>
    public static bool Notice = Bool("notice", true);

    /// <summary>shardfolk.mind.noticeMinutes: a player gets at most one remark in this long, from any bot (1-240).</summary>
    public static readonly int NoticeMinutes = Math.Clamp(Int("noticeMinutes", 5), 1, 240);

    /// <summary>shardfolk.mind.idleNoticeMinutes: how long a player stands still before a bot remarks on it (1-240).</summary>
    public static readonly int IdleNoticeMinutes = Math.Clamp(Int("idleNoticeMinutes", 10), 1, 240);

    // ---- Goals (not readonly: tests turn them) ---------------------------------------------

    /// <summary>shardfolk.mind.goals: bots work towards something over days: a level, armour, a harder dungeon.</summary>
    public static bool Goals = Bool("goals", true);

    /// <summary>shardfolk.mind.goalHoursPerLevel: hours of running a hunter learns for the first level step; the last takes twice that (1-1000).</summary>
    public static int GoalHoursPerLevel = Math.Clamp(Int("goalHoursPerLevel", 20), 1, 1000);

    /// <summary>shardfolk.mind.lessonGoldPerSkill: gold per point learned in a lesson, times the skill it has (0-1000; 0 = no lessons).</summary>
    public static int LessonGoldPerSkill = Math.Clamp(Int("lessonGoldPerSkill", 10), 0, 1000);

    /// <summary>shardfolk.mind.goalDungeonStretch: how many times its usual danger a bot dares on a trip to a harder dungeon (1-3).</summary>
    public static double GoalDungeonStretch = ReadStretch();

    /// <summary>shardfolk.mind.goalAims: how many percent of bots want to reach which level in life ("content:20, veteran:30").</summary>
    public static (int Level, int Weight)[] GoalAims = ParseAims(
        ServerConfiguration.GetSetting(ShardfolkSettings.Key("mind.goalAims"), DefaultAims),
        name => LogFactory.GetLogger(typeof(MindConfig)).Warning("Shardfolk.Mind: shardfolk.mind.goalAims has '{Entry}', which is not a level with a percentage; ignored", name)
    );

    internal const string DefaultAims = "content:20, veteran:30, master:30, grandmaster:20";

    private static double ReadStretch()
    {
        var value = ServerConfiguration.GetSetting(ShardfolkSettings.Key("mind.goalDungeonStretch"), 1.25);
        return double.IsFinite(value) ? Math.Clamp(value, 1.0, 3.0) : 1.25;
    }

    /// <summary>
    /// The levels (0 = content with what it has, 1 = journeyman to 4 = grandmaster) and their weights in
    /// <paramref name="text"/>; <paramref name="unknown"/> hears of each entry that is none. The default if nothing is left.
    /// </summary>
    internal static (int Level, int Weight)[] ParseAims(string text, Action<string> unknown = null)
    {
        var aims = new List<(int, int)>();

        foreach (var entry in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = entry.IndexOf(':');

            var level = colon < 0 ? -1 : entry[..colon].Trim().ToLowerInvariant() switch
            {
                "content"     => 0,
                "journeyman"  => 1,
                "veteran"     => 2,
                "master"      => 3,
                "grandmaster" => 4,
                _             => -1
            };

            if (level < 0 || !int.TryParse(entry[(colon + 1)..].Trim(), out var weight) || weight < 0)
            {
                unknown?.Invoke(entry);
            }
            else if (weight > 0)
            {
                aims.Add((level, Math.Min(weight, 1000)));
            }
        }

        return aims.Count > 0 ? aims.ToArray() : ParseAims(DefaultAims);
    }
}
