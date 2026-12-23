// =====================================================================================
//  Shardfolk.Mind / MindTraining.cs
//
//  How a bot with a Train goal gets better (MindGoals.cs has the goal itself):
//
//    Work     an adventurer or mage learns from each dungeon round no player watches, by its own
//             running time since the round before (at most ten minutes of it): goalHoursPerLevel
//             hours for the first level step, rising to twice that for the last. Crafters and
//             miners learn as they work, by the game's own skill gain.
//    Lessons  now and then it walks to an NPC near home that knows its trade, pays
//             lessonGoldPerSkill x its skill per point, and gains up to a point in each skill it
//             is behind in. At most a tenth of the gold it can spare goes on one trip, and at most
//             half a level comes from lessons.
//
//  What is learned: a fighter's best weapon skill and Tactics together (its level is the lower
//  of the two); a mage's Magery, and Evaluating Intelligence with it; a crafter's main skill;
//  a miner's Mining. Hunters also get the Str or Int the next level's armour or spells take.
//  Locks and caps are BotGrowth's.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Mobiles;

namespace Server.Shardfolk;

/// <summary>What a job trains. With <paramref name="Both"/> the lower of the two skills is its level, else the main one is.</summary>
internal readonly record struct MindTrade(SkillName Main, SkillName? Second, bool Both, Stat? Stat, (int Min, int Max)[] StatBands)
{
    public int Count => Second == null ? 1 : 2;

    public SkillName this[int i] => i == 0 ? Main : Second!.Value;

    /// <summary>The skill its level goes by, in tenths of a point.</summary>
    public int Value(PlayerMobile bot)
    {
        var main = bot.Skills[Main].BaseFixedPoint;
        return Both ? Math.Min(main, bot.Skills[Second!.Value].BaseFixedPoint) : main;
    }

    /// <summary>0 (novice) to 4 (grandmaster).</summary>
    public int Level(PlayerMobile bot) => MindTraining.LevelOf(Value(bot));

    public int Sum(PlayerMobile bot) => bot.Skills[Main].BaseFixedPoint + (Second is { } s ? bot.Skills[s].BaseFixedPoint : 0);

    /// <summary>Tenths of a point skill <paramref name="i"/> lacks for this level.</summary>
    public int Gap(PlayerMobile bot, int i, int level) => Math.Max(0, MindTraining.Starts[level] - bot.Skills[this[i]].BaseFixedPoint);

    /// <summary>Do locks and caps let it reach this level at all? The stat does not matter: the level goes by skill.</summary>
    public bool HasRoom(PlayerMobile bot, int level)
    {
        var needed = 0;

        for (var i = 0; i < (Both ? 2 : 1); i++)
        {
            var gap = Gap(bot, i, level);

            if (gap > BotGrowth.SkillRoom(bot, this[i]))
            {
                return false;
            }

            needed += gap;
        }

        return needed <= BotGrowth.TotalRoom(bot);
    }
}

public static class MindTraining
{
    /// <summary>Where each level starts, in tenths of a skill point (BotOutfitBuilder.LevelOf, and 100 for a grandmaster).</summary>
    internal static readonly int[] Starts = { 0, 550, 700, 850, 1000 };

    // A level step in tenths; goalHoursPerLevel is the time for one.
    private const int StepTenths = 150;

    /// <summary>The most running time one round teaches for: a bot that shopped for an hour in between fought no hour.</summary>
    internal const long RoundMaxMs = 10 * 60 * 1000L;

    // One lesson trip.
    private const int LessonTenths = 10;
    private const int LessonMinTenths = 5;
    private const int LessonShare = 10;
    private const long LessonEveryMs = 60 * 60 * 1000L;
    private const long NoTeacherMs = 10 * 60 * 1000L;
    private const long TakenMs = 5 * 60 * 1000L;
    private const int LessonSeconds = 12;

    // Half a level.
    private const int LessonsPerLevel = StepTenths / 2;

    /// <summary>An NPC knows enough to teach from this much skill on; it need not know more than its pupil.</summary>
    internal const double TeacherSkill = 60.0;

    /// <summary>How much faster than normal bots learn: 1, or <see cref="FastSpeed"/> after [BotMindTest learn fast.</summary>
    internal static int Speed { get; set; } = 1;

    internal const int FastSpeed = 100;

    // Who a teacher is busy with: that bot, for as long as it is on that plan.
    private static readonly Dictionary<uint, (BotBrain Pupil, int Plan)> _taken = new();

    internal static int LevelOf(int tenths) => tenths >= Starts[MindGoals.Grandmaster] ? MindGoals.Grandmaster : BotOutfitBuilder.LevelOf(tenths / 10.0);

    /// <summary>"swordsmanship".</summary>
    internal static string NameOf(PlayerMobile bot, SkillName skill) => bot.Skills[skill].Name.ToLowerInvariant();

    /// <summary>What this bot trains, or null: its job has no levels, or it is a fighter without a weapon skill.</summary>
    internal static MindTrade? For(BotBrain brain, PlayerMobile bot)
    {
        if (bot == null)
        {
            return null;
        }

        switch (brain.Profile.Job?.ToLowerInvariant())
        {
            case "adventurer":
                {
                    return BotOutfitBuilder.BestWeaponSkill(s => bot.Skills[s].Base, out var weapon) > 0
                        ? new MindTrade(weapon, SkillName.Tactics, true, Stat.Str, BotLevels.AdventurerStr)
                        : null;
                }
            case "mage":
                {
                    return new MindTrade(SkillName.Magery, SkillName.EvalInt, false, Stat.Int, BotLevels.MageInt);
                }
            case "crafter":
                {
                    return new MindTrade(BotCrafting.SpecOf(brain.Profile).Main, null, false, null, null);
                }
            case "miner":
                {
                    return new MindTrade(SkillName.Mining, null, false, null, null);
                }
            default:
                {
                    return null;
                }
        }
    }

    // ---- Learning --------------------------------------------------------------------------

    /// <summary>Tenths of a point learned per hour of running at this level: the last step takes twice as long as the first.</summary>
    internal static double TenthsPerHour(int level) => StepTenths / (MindConfig.GoalHoursPerLevel * (1 + Math.Min(level, 3) / 3.0));

    /// <summary>The bot learns from <paramref name="ran"/> ms of its running time spent on dungeon work.</summary>
    internal static void Practise(MindGoalState s, PlayerMobile bot, long ran)
    {
        if (For(s.Brain, bot) is not { } trade || ran <= 0)
        {
            return;
        }

        var hours = Math.Min(ran, RoundMaxMs) * (double)Speed / 3_600_000;
        var before = trade.Value(bot);
        var raised = 0;

        for (var i = 0; i < trade.Count; i++)
        {
            var gap = Room(bot, trade, i, s.Target);

            if (gap == 0)
            {
                s.Part[i] = 0;
                continue;
            }

            var learned = s.Part[i] + TenthsPerHour(LevelOf(bot.Skills[trade[i]].BaseFixedPoint)) * hours;
            var whole = (int)Math.Min(learned, gap);
            s.Part[i] = whole == gap ? 0 : learned - whole;
            raised += BotGrowth.RaiseSkill(bot, trade[i], whole);
        }

        Settle(s, bot, trade, before, raised);
    }

    // Tenths skill i may still rise towards the level. A skill the level does not go by leaves the last points
    // under the skill total to the one it does.
    private static int Room(PlayerMobile bot, MindTrade trade, int i, int level)
    {
        var room = Math.Min(trade.Gap(bot, i, level), BotGrowth.SkillRoom(bot, trade[i]));
        var total = BotGrowth.TotalRoom(bot) - (i > 0 && !trade.Both ? trade.Gap(bot, 0, level) : 0);
        return Math.Max(0, Math.Min(room, total));
    }

    // After skills rose: the stat with them, then whether that was the level, what to wear at it, and what next.
    private static void Settle(MindGoalState s, PlayerMobile bot, MindTrade trade, int before, int raised)
    {
        if (raised > 0)
        {
            RaiseStat(s, bot, trade, before);
            BotOutfits.Refresh(bot);

            if (MindGoals.CheckReached(s, bot))
            {
                MindGoals.Choose(s, bot);
            }
        }

        MindGoals.Write(s);
    }

    // The stat rises in step with the level's skill, to where the next level's own range starts: a trained master
    // could never wear plate otherwise. What a cap or lock refuses is let go; the level does not wait for it.
    private static void RaiseStat(MindGoalState s, PlayerMobile bot, MindTrade trade, int before)
    {
        if (trade.Stat is not { } stat || s.Target >= trade.StatBands.Length)
        {
            return;
        }

        var left = Starts[s.Target] - before;
        var gained = trade.Value(bot) - before;
        var wanted = trade.StatBands[s.Target].Min - (stat == Stat.Str ? bot.RawStr : bot.RawInt);

        if (left <= 0 || gained <= 0 || wanted <= 0)
        {
            return;
        }

        // The small amount is for sums that come to a hair under a whole point.
        s.StatPart += (wanted - s.StatPart) * Math.Min(1.0, gained / (double)left) + 1e-9;

        while (s.StatPart >= 1)
        {
            s.StatPart -= 1;

            if (!BotGrowth.RaiseStat(bot, stat))
            {
                s.StatPart = 0;
            }
        }
    }

    // ---- Lessons ---------------------------------------------------------------------------

    /// <summary>What a lesson of <paramref name="tenths"/> costs at this skill: lessonGoldPerSkill x skill per point.</summary>
    internal static int Price(int skillTenths, int tenths) => (int)Math.Ceiling(MindConfig.LessonGoldPerSkill * (skillTenths / 10.0) * (tenths / 10.0));

    /// <summary>Gold it may spend on one trip: a tenth of what it has above what it keeps (all of that after "learn fast").</summary>
    internal static int Budget(PlayerMobile bot, BotProfile profile)
    {
        var spare = (long)BotEconomy.PackGold(bot) + Banker.GetBalance(bot) - BotEconomy.Keeps(bot, profile.GoldReserve);
        return (int)Math.Clamp(Speed > 1 ? spare : spare / LessonShare, 0, int.MaxValue);
    }

    // What it would learn on one trip, per skill, from someone who teaches those of `taught`: the skill furthest
    // behind first, for as much as the gold lasts. False if that is too little to walk for.
    private static bool Course(MindGoalState s, PlayerMobile bot, MindTrade trade, ReadOnlySpan<bool> taught, Span<int> tenths, out int price)
    {
        price = 0;
        tenths.Clear();

        if (s.LessonLevel != s.Target)
        {
            s.LessonLevel = s.Target;
            s.Lessons[0] = s.Lessons[1] = 0;
        }

        var budget = Budget(bot, s.Brain.Profile);
        var total = BotGrowth.TotalRoom(bot);
        var worth = false;
        var first = FurthestBehind(bot, trade, s.Target);

        for (var n = 0; n < trade.Count; n++)
        {
            var i = n == 0 ? first : 1 - first;

            if (!taught[i])
            {
                continue;
            }

            var skill = bot.Skills[trade[i]].BaseFixedPoint;
            var room = Math.Min(Room(bot, trade, i, s.Target), total);
            var most = Math.Min(Math.Min(LessonTenths, room), LessonsPerLevel - s.Lessons[i]);

            while (most > 0 && Price(skill, most) > budget - price)
            {
                most--;
            }

            if (most <= 0)
            {
                continue;
            }

            tenths[i] = most;
            total -= most;
            price += Price(skill, most);
            worth |= most >= LessonMinTenths || most == room;
        }

        return worth;
    }

    private static int FurthestBehind(PlayerMobile bot, MindTrade trade, int level) =>
        trade.Second != null && trade.Gap(bot, 1, level) > trade.Gap(bot, 0, level) ? 1 : 0;

    /// <summary>Plans a trip to a teacher if a lesson is due and the bot can pay for one.</summary>
    internal static bool PlanLesson(MindGoalState s, PlayerMobile bot, Queue<BotStep> plan)
    {
        var brain = s.Brain;

        if (WhyNoLesson(s, bot) != null || s.LessonWaitMs > 0 && Speed == 1 || For(brain, bot) is not { } trade)
        {
            return false;
        }

        Span<int> tenths = stackalloc int[2];

        if (!Course(s, bot, trade, [true, true], tenths, out _))
        {
            s.LessonWaitMs = NoTeacherMs;
            return false;
        }

        if (FindTeacher(brain, bot, trade, tenths, s.Target, out var taken) is not { } teacher)
        {
            s.LessonWaitMs = taken ? TakenMs : NoTeacherMs;
            brain.Watch?.Add(taken ? "no lesson: every teacher in reach has a pupil" : "no lesson: nobody in reach teaches its trade");
            return false;
        }

        s.LessonWaitMs = LessonEveryMs;
        _taken[teacher.Serial.Value] = (brain, brain.PlanId);
        plan.Enqueue(BotStep.WalkTo($"going to {teacher.Name} for a lesson", bot.Map, teacher, BotConfig.ShopRange).Spread(SpotKind.Npc));
        plan.Enqueue(BotStep.Wait($"listening to {teacher.Name}", LessonSeconds * 1000));
        plan.Enqueue(BotStep.Do($"learning from {teacher.Name}", b => Teach(brain, b, teacher)));
        MindGoals.Write(s);
        return true;
    }

    // Why it takes no lessons at all just now, or null. The hour between two is not asked here.
    private static string WhyNoLesson(MindGoalState s, PlayerMobile bot)
    {
        var brain = s.Brain;

        return MindConfig.LessonGoldPerSkill <= 0 ? "lessons are off" :
            s.Kind != BotGoalKind.Train ? "it does not train" :
            bot.Map?.Name != brain.Profile.HomeMap ? "it is not on its home facet" :
            brain.Profile.OutfitWanted.Count > 0 && !brain.OutfitNoShop && BotOutfits.Enabled && BotConfig.OutfitUpgrades ? "its gold is for the armour it wants" : null;
    }

    private static bool Teaches(BaseVendor v, SkillName skill, PlayerMobile bot) => v.Skills[skill].Base >= TeacherSkill && v.CheckTeach(skill, bot);

    // The NPC near home that teaches the skill it needs most, one that teaches both if there is; of those the nearest,
    // counting crowds. `taken`: there was one, busy with another bot.
    private static BaseVendor FindTeacher(BotBrain brain, PlayerMobile bot, MindTrade trade, ReadOnlySpan<int> tenths, int level, out bool taken)
    {
        taken = false;
        BaseVendor best = null;
        var bestTeaches = 0;
        var bestDistance = int.MaxValue;
        var from = BotDungeons.MeasureFrom(bot);
        var first = FurthestBehind(bot, trade, level);

        foreach (var v in bot.Map.GetMobilesInRange<BaseVendor>(brain.Home, BotConfig.VendorSearchRange))
        {
            if (v.Deleted || !v.Alive || !v.CheckVendorAccess(bot))
            {
                continue;
            }

            var teaches = 0;

            for (var i = 0; i < trade.Count; i++)
            {
                if (tenths[i] > 0 && Teaches(v, trade[i], bot))
                {
                    teaches += i == first ? 2 : 1;
                }
            }

            if (teaches == 0 || teaches < bestTeaches || brain.IsTargetBlocked(v))
            {
                continue;
            }

            if (IsTaken(v, brain))
            {
                taken = true;
                continue;
            }

            var distance = BotEconomy.CrowdedDistance(bot.Map, from, v.Location);

            if (teaches > bestTeaches || distance < bestDistance)
            {
                best = v;
                bestTeaches = teaches;
                bestDistance = distance;
            }
        }

        return best;
    }

    private static bool IsTaken(BaseVendor v, BotBrain by) =>
        _taken.TryGetValue(v.Serial.Value, out var t) && t.Pupil != by && t.Pupil.PlanId == t.Plan;

    /// <summary>
    /// The lesson, once the bot stands before its teacher. Worked out anew: its gold and skills may have changed on
    /// the way. It pays exactly the price of what it learns, or learns nothing.
    /// </summary>
    internal static void Teach(BotBrain brain, PlayerMobile bot, BaseVendor teacher)
    {
        if (!MindConfig.Goals || teacher is not { Deleted: false, Alive: true } || teacher.Map != bot.Map ||
            !bot.InRange(teacher.Location, BotConfig.ShopRange + 2))
        {
            return;
        }

        var s = MindGoals.StateOf(brain);

        if (WhyNoLesson(s, bot) is { } why || MindGoals.OtherGoal(brain) != null)
        {
            brain.Watch?.Add("no lesson after all: its goal changed on the way");
            return;
        }

        if (For(brain, bot) is not { } trade)
        {
            return;
        }

        Span<bool> taught = [Teaches(teacher, trade.Main, bot), trade.Second is { } second && Teaches(teacher, second, bot)];
        Span<int> tenths = stackalloc int[2];

        if (!Course(s, bot, trade, taught, tenths, out var price) || !BotEconomy.TryPay(bot, price))
        {
            brain.Watch?.Add("no lesson after all: it can't pay for one now");
            return;
        }

        BotStats.Add(BotStat.Lesson);
        BotStats.Add(BotStat.GoldLessons, price);

        var before = trade.Value(bot);
        var changes = new List<string>(2);
        var raised = 0;

        for (var i = 0; i < trade.Count; i++)
        {
            var given = BotGrowth.RaiseSkill(bot, trade[i], tenths[i], changes);
            s.Lessons[i] += given;
            raised += given;
        }

        brain.Watch?.Add($"lesson from {teacher.Name} for {price} gp: {string.Join(", ", changes)}");
        Settle(s, bot, trade, before, raised);
    }

    /// <summary>For staff: when the next lesson may be, or why there is none.</summary>
    internal static string LessonLine(MindGoalState s, PlayerMobile bot)
    {
        if (WhyNoLesson(s, bot) is { } why)
        {
            return $"no lessons: {why}";
        }

        if (For(s.Brain, bot) is not { } trade)
        {
            return "no lessons";
        }

        Span<int> tenths = stackalloc int[2];
        var wait = Math.Max(0, s.LessonWaitMs - (s.Brain.RunningMs - s.SeenMs));
        var when = wait == 0 || Speed > 1 ? "as soon as it plans anew" : $"in {Math.Max(1, wait / 60_000)} min of running at the earliest";

        if (Course(s, bot, trade, [true, true], tenths, out var price))
        {
            return $"a lesson for {price} gp {when}, if a teacher is in reach";
        }

        for (var i = 0; i < trade.Count; i++)
        {
            if (s.Lessons[i] < LessonsPerLevel && Room(bot, trade, i, s.Target) > 0)
            {
                return $"no lesson yet: it can spend {Budget(bot, s.Brain.Profile)} gp on one, too little";
            }
        }

        return "no more lessons for this level: half of it must come from work";
    }

    internal static void Forget(BotBrain brain)
    {
        foreach (var (teacher, (pupil, _)) in _taken)
        {
            if (pupil == brain)
            {
                _taken.Remove(teacher);
                return;
            }
        }
    }

    internal static void ClearForTests()
    {
        _taken.Clear();
        Speed = 1;
    }
}
