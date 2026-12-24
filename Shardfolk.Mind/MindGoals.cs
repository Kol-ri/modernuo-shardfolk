// =====================================================================================
//  Shardfolk.Mind / MindGoals.cs
//
//  What a bot works towards over days: one goal at a time, chosen by rules when it plans its
//  next job (IBotAddon.PlanGoal), never per tick and without a look at other bots.
//
//    Train    the next level of its trade: 55, 70, 85 or 100 in its main skill. Each bot has a
//             lasting limit (goalAims, rolled once from its serial) and stops there.
//    Armour   the pieces it wants for its level (BotOutfits buys them). Before player vendors
//             and lessons.
//    Dungeon  one trip to a dungeon harder than any it goes to by itself, and back alive. For
//             that trip only it dares hunt goalDungeonStretch times more than usual.
//
//  A goal other code has the bot on (a shop or a house it saves for) goes first: Mind's own
//  then stands still. A bot under an add-on's control keeps its goal and does nothing for it.
//
//  All waiting is counted in the bot's own running time (BotBrain.RunningMs), so a paused or
//  logged-out bot neither learns nor gives up. Kept with the bot's profile
//  (BotProfile.AddonData) as one short text; a trip under way is not kept.
//
//  Learning from work and lessons is in MindTraining.cs.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using Server.Mobiles;

namespace Server.Shardfolk;

/// <summary>One bot's goal, and what it remembers about its goals.</summary>
internal sealed class MindGoalState
{
    public BotBrain Brain;

    /// <summary>Train, Armour, Dungeon, or null for none.</summary>
    public BotGoalKind? Kind;

    /// <summary>The level a Train goal aims for (1-4).</summary>
    public int Target;

    public DateTime Since;

    /// <summary>The level it wants to reach in life (0-4), whatever it has now; 0 = content with what it has.</summary>
    public int Aim;

    /// <summary>What it has learned and not yet got, in tenths of a skill point: the main skill's and the second's.</summary>
    public readonly double[] Part = new double[2];

    /// <summary>The same for its stat, in points.</summary>
    public double StatPart;

    /// <summary>The target level the two counts below belong to.</summary>
    public int LessonLevel;

    /// <summary>Tenths learned from lessons towards that level, per skill.</summary>
    public readonly int[] Lessons = new int[2];

    /// <summary>The kind it gave up on, and for how much longer it leaves that alone.</summary>
    public BotGoalKind? Avoided;

    public long AvoidMs;

    /// <summary>No Dungeon goal for this much longer.</summary>
    public long DungeonRestMs;

    /// <summary>No lesson for this much longer.</summary>
    public long LessonWaitMs;

    /// <summary>Running time since the goal last came nearer.</summary>
    public long IdleMs;

    /// <summary>The nearest it has come (<see cref="MindGoals"/> Measure).</summary>
    public int Best;

    public Map DungeonMap;
    public Point3D Dungeon;

    // ---- Not kept ----------------------------------------------------------------------

    /// <summary>The bot's running clock when this was last brought up to date, and when it was last written.</summary>
    public long SeenMs;

    public long WrittenMs;

    /// <summary>The running clock at the end of its last dungeon round.</summary>
    public long? RoundMs;

    /// <summary>The plan (<see cref="BotBrain.PlanId"/>) that is its trip to <see cref="Dungeon"/>.</summary>
    public int? TripPlan;

    public int TripRounds;

    /// <summary>It did every round of the trip and only has to get home.</summary>
    public bool CameThrough;

    /// <summary>Staff took its goal away: it chooses none until they give it one, or a restart.</summary>
    public bool Held;

    /// <summary>With no goal: the running clock from when it thinks about one again.</summary>
    public long AskAt;
}

public static class MindGoals
{
    /// <summary>The add-on's name in <see cref="BotProfile.AddonData"/>.</summary>
    public const string StoreKey = "Shardfolk.Mind";

    public const int Grandmaster = 4;

    /// <summary>A bot of less Nerve than this never goes to a harder dungeon.</summary>
    public const int DungeonNerve = MindTone.Low;

    internal const long DayMs = 24 * 60 * 60 * 1000L;
    private const long AskEveryMs = 10 * 60 * 1000L;
    private const long WriteEveryMs = 10 * 60 * 1000L;

    // A bot this near its home is back from a trip.
    private const int HomeTiles = 30;

    private static readonly Dictionary<uint, MindGoalState> _states = new();

    /// <summary>Tests: runs for each line a bot says because it reached a goal.</summary>
    internal static Action<BotBrain, string> SaidForTests;

    /// <summary>"novice" to "grandmaster".</summary>
    public static string LevelName(int level) => level >= Grandmaster ? "grandmaster" : BotOutfitBuilder.LevelName(level);

    // ---- State -------------------------------------------------------------------------

    internal static MindGoalState StateOf(BotBrain brain)
    {
        if (_states.TryGetValue(brain.Profile.Serial, out var s) && s.Brain == brain)
        {
            return s;
        }

        s = Read(brain.Profile.GetAddonData(StoreKey), brain.Profile.Serial);
        s.Brain = brain;
        s.SeenMs = s.WrittenMs = s.AskAt = brain.RunningMs;
        _states[brain.Profile.Serial] = s;
        return s;
    }

    internal static void Write(MindGoalState s)
    {
        s.WrittenMs = s.SeenMs;
        s.Brain.Profile.SetAddonData(StoreKey, Text(s));
        BotManager.SaveProfiles();
    }

    internal static void OnBrainStopped(BotBrain brain)
    {
        if (_states.Remove(brain.Profile.Serial, out var s) && s.Brain == brain)
        {
            Write(s);
        }

        MindTraining.Forget(brain);
    }

    /// <summary>The state as text: "k=v;" pairs, those that are nothing left out.</summary>
    internal static string Text(MindGoalState s)
    {
        var inv = CultureInfo.InvariantCulture;
        var parts = new List<string>(12) { $"aim={s.Aim}" };

        if (s.Kind is { } kind)
        {
            parts.Add($"goal={kind}");
            parts.Add($"since={s.Since.ToString("yyyyMMdd", inv)}");

            if (kind == BotGoalKind.Train)
            {
                parts.Add($"to={s.Target}");
            }

            if (kind == BotGoalKind.Dungeon && s.DungeonMap != null)
            {
                parts.Add($"at={s.DungeonMap.Name}:{s.Dungeon.X}:{s.Dungeon.Y}:{s.Dungeon.Z}");
            }

            Add("best", s.Best);
            Add("idle", s.IdleMs / 1000);
        }

        AddPart("a", s.Part[0]);
        AddPart("b", s.Part[1]);
        AddPart("s", s.StatPart);

        if (s.Lessons[0] > 0 || s.Lessons[1] > 0)
        {
            parts.Add($"taught={s.LessonLevel}:{s.Lessons[0]}:{s.Lessons[1]}");
        }

        if (s.Avoided is { } avoided && s.AvoidMs > 0)
        {
            parts.Add($"not={avoided}:{s.AvoidMs / 1000}");
        }

        Add("rest", s.DungeonRestMs / 1000);
        Add("wait", s.LessonWaitMs / 1000);
        return string.Join(';', parts);

        void Add(string key, long value)
        {
            if (value > 0)
            {
                parts.Add($"{key}={value}");
            }
        }

        void AddPart(string key, double value)
        {
            if (value >= 0.001)
            {
                parts.Add($"{key}={value.ToString("0.###", inv)}");
            }
        }
    }

    /// <summary>
    /// The state in <paramref name="text"/>. What is missing or makes no sense counts as nothing: a bot from before
    /// goals, or with a text from another version, simply chooses anew.
    /// </summary>
    internal static MindGoalState Read(string text, uint serial)
    {
        // The first lesson comes at a time of its own, or all bots would go to school in the first hour.
        var s = new MindGoalState { Aim = AimOf(serial, MindConfig.GoalAims), LessonWaitMs = string.IsNullOrEmpty(text) ? Utility.Random(60) * 60_000L : 0 };

        foreach (var part in (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');

            if (eq <= 0)
            {
                continue;
            }

            var value = part[(eq + 1)..];
            var bits = value.Split(':');

            switch (part[..eq])
            {
                case "aim":
                    {
                        s.Aim = Number(value, s.Aim, Grandmaster);
                        break;
                    }
                case "goal":
                    {
                        s.Kind = KindOf(value);
                        break;
                    }
                case "since":
                    {
                        s.Since = DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : default;
                        break;
                    }
                case "to":
                    {
                        s.Target = Number(value, 0, Grandmaster);
                        break;
                    }
                case "at" when bits.Length == 4 && Map.TryParse(bits[0], null, out var map) && int.TryParse(bits[1], out var x) &&
                               int.TryParse(bits[2], out var y) && int.TryParse(bits[3], out var z):
                    {
                        s.DungeonMap = map;
                        s.Dungeon = new Point3D(x, y, z);
                        break;
                    }
                case "best":
                    {
                        s.Best = Number(value, 0, int.MaxValue);
                        break;
                    }
                case "idle":
                    {
                        s.IdleMs = Ms(value);
                        break;
                    }
                case "a":
                    {
                        s.Part[0] = Fraction(value);
                        break;
                    }
                case "b":
                    {
                        s.Part[1] = Fraction(value);
                        break;
                    }
                case "s":
                    {
                        s.StatPart = Fraction(value);
                        break;
                    }
                case "taught" when bits.Length == 3:
                    {
                        s.LessonLevel = Number(bits[0], 0, Grandmaster);
                        s.Lessons[0] = Number(bits[1], 0, 1000);
                        s.Lessons[1] = Number(bits[2], 0, 1000);
                        break;
                    }
                case "not" when bits.Length == 2:
                    {
                        s.Avoided = KindOf(bits[0]);
                        s.AvoidMs = Ms(bits[1]);
                        break;
                    }
                case "rest":
                    {
                        s.DungeonRestMs = Ms(value);
                        break;
                    }
                case "wait":
                    {
                        s.LessonWaitMs = Ms(value);
                        break;
                    }
            }
        }

        if (s.Kind == BotGoalKind.Train && s.Target < 1 || s.Kind == BotGoalKind.Dungeon && s.DungeonMap == null)
        {
            s.Kind = null;
        }

        return s;
    }

    private static int Number(string text, int fallback, int max) => int.TryParse(text, out var n) ? Math.Clamp(n, 0, max) : fallback;

    private static long Ms(string seconds) => Number(seconds, 0, (int)(DayMs / 1000)) * 1000L;

    // Under one tenth or one point by nature.
    private static double Fraction(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d is > 0 and < 1 ? d : 0;

    private static BotGoalKind? KindOf(string text) =>
        Enum.TryParse<BotGoalKind>(text, out var kind) && kind is BotGoalKind.Train or BotGoalKind.Armour or BotGoalKind.Dungeon ? kind : null;

    // ---- Limits ------------------------------------------------------------------------

    /// <summary>The level this bot wants to reach in life, from its serial: the same after every restart. 0 = content.</summary>
    internal static int AimOf(uint serial, (int Level, int Weight)[] aims)
    {
        var total = 0;

        foreach (var (_, weight) in aims)
        {
            total += weight;
        }

        // Mixed, or bots made one after the other would share an aim (serials count up). Knuth's constant, then the high bits.
        var roll = (int)((((ulong)serial * 2654435761UL + 0x9E37UL) & 0xFFFFFFFFUL) * (ulong)total >> 32);

        foreach (var (level, weight) in aims)
        {
            if (roll < weight)
            {
                return level;
            }

            roll -= weight;
        }

        return 0;
    }

    /// <summary>The level it stops training at: its aim, never below the level it has.</summary>
    internal static int LimitOf(MindGoalState s, int level) => Math.Max(s.Aim, level);

    // ---- Deciding ----------------------------------------------------------------------

    /// <summary>What the bot is on besides Mind's goals (a shop, a house), or null.</summary>
    internal static BotGoal? OtherGoal(BotBrain brain) => BotAddons.GoalOf(brain, typeof(BotMind));

    // Brings the counts up to the bot's running clock. With another goal its own stands still and does not go stale.
    private static void Advance(MindGoalState s, PlayerMobile bot, bool standsStill)
    {
        var now = s.Brain.RunningMs;
        var ran = Math.Max(0, now - s.SeenMs);
        s.SeenMs = now;

        s.DungeonRestMs = Math.Max(0, s.DungeonRestMs - ran);
        s.LessonWaitMs = Math.Max(0, s.LessonWaitMs - ran);
        s.AvoidMs = Math.Max(0, s.AvoidMs - ran);

        if (s.AvoidMs == 0)
        {
            s.Avoided = null;
        }

        if (s.Kind != null && !standsStill)
        {
            var measure = Measure(s, bot);

            if (measure > s.Best)
            {
                s.Best = measure;
                s.IdleMs = 0;
            }
            else
            {
                s.IdleMs += ran;
            }
        }

        if (now - s.WrittenMs >= WriteEveryMs)
        {
            Write(s);
        }
    }

    // How far a goal has come; only whether it rises matters.
    private static int Measure(MindGoalState s, PlayerMobile bot) =>
        s.Kind switch
        {
            BotGoalKind.Train when MindTraining.For(s.Brain, bot) is { } t => t.Sum(bot),
            BotGoalKind.Armour                                             => Math.Max(0, 100 - s.Brain.Profile.OutfitWanted.Count),
            _                                                              => 0
        };

    /// <summary>
    /// When the bot plans its next job: looks after its goal, chooses one if it has none, and plans a lesson if one
    /// is due. True if it planned something.
    /// </summary>
    public static bool Plan(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        if (!MindConfig.Goals)
        {
            return false;
        }

        var s = StateOf(brain);
        var other = OtherGoal(brain) != null;
        Advance(s, bot, other);

        if (other || s.Held)
        {
            return false;
        }

        if (s.Kind != null)
        {
            Review(s, bot);
        }

        if (s.Kind == null && brain.RunningMs - s.AskAt >= 0)
        {
            Choose(s, bot);
        }

        return s.Kind == BotGoalKind.Train && MindTraining.PlanLesson(s, bot, plan);
    }

    // Reached, given up, or still on?
    private static void Review(MindGoalState s, PlayerMobile bot)
    {
        if (CheckReached(s, bot))
        {
            return;
        }

        if (s.IdleMs >= DayMs)
        {
            Drop(s, "no progress in 24 hours of running");
            return;
        }

        // No shop in reach has what it still wants: the wish stays (BotOutfits asks again), the goal does not.
        if (s.Kind == BotGoalKind.Armour && s.Brain.OutfitNoShop)
        {
            End(s, "no shop in reach sells the armour it wants");
        }
    }

    /// <summary>True if the goal was reached: it is over, and the bot is glad of it.</summary>
    internal static bool CheckReached(MindGoalState s, PlayerMobile bot)
    {
        var brain = s.Brain;

        switch (s.Kind)
        {
            case BotGoalKind.Train when MindTraining.For(brain, bot) is { } t && t.Level(bot) >= s.Target:
                {
                    var skill = MindTraining.NameOf(bot, t.Main);
                    var level = LevelName(s.Target);
                    var news = s.Target >= Grandmaster ? $"became a grandmaster of {skill}" : null;
                    Reached(s, bot, $"Became a {level} of {skill}.", MindSay.GoalTrained, skill, level, news);
                    return true;
                }
            case BotGoalKind.Armour when brain.Profile.OutfitWanted.Count == 0:
                {
                    Reached(s, bot, "Bought the last piece of better gear.", MindSay.GoalGeared, null, null, null);
                    return true;
                }
            case BotGoalKind.Dungeon when s.CameThrough && bot.Alive && bot.Map?.Name == brain.Profile.HomeMap &&
                                          BotEconomy.Distance(bot.Location, brain.Home) <= HomeTiles:
                {
                    var place = DungeonName(s);
                    s.DungeonRestMs = DayMs;
                    Reached(s, bot, $"Went to {place}, harder than any dungeon before, and came back alive.", MindSay.GoalBraved, place, null, $"braved {place} and came back alive");
                    return true;
                }
            default:
                {
                    return false;
                }
        }
    }

    private static void Reached(MindGoalState s, PlayerMobile bot, string note, MindSay say, string arg, string arg2, string news)
    {
        var brain = s.Brain;
        BotStats.Add(BotStat.GoalReached);
        brain.Watch?.Add($"goal reached: {Describe(s, bot)}");
        brain.Profile.Remember(note);

        if (news != null)
        {
            BotNews.GoalReached(brain, bot.Map, bot.Location, news);
        }

        if (bot.Alive && BotBrain.TryNearestPlayerMobile(bot.Map, bot.Location, BotConfig.HearingRange, out _))
        {
            var line = MindRequests.Line(brain, say, arg, arg2);
            SaidForTests?.Invoke(brain, line);
            brain.SayTyped(line);
        }

        Clear(s);
    }

    private static void Drop(MindGoalState s, string why)
    {
        BotStats.Add(BotStat.GoalDropped);
        s.Avoided = s.Kind;
        s.AvoidMs = DayMs;
        End(s, why);
    }

    private static void End(MindGoalState s, string why)
    {
        s.Brain.Watch?.Add($"goal given up ({s.Kind}): {why}");
        Clear(s);
    }

    private static void Clear(MindGoalState s)
    {
        s.Kind = null;
        s.Target = 0;
        s.Best = 0;
        s.IdleMs = 0;
        s.TripPlan = null;
        s.CameThrough = false;
        s.DungeonMap = null;
        s.AskAt = s.Brain.RunningMs;
        Write(s);
    }

    /// <summary>Chooses a goal by the bot's job, level and Nerve; none if nothing suits it: it thinks again in ten minutes.</summary>
    internal static void Choose(MindGoalState s, PlayerMobile bot)
    {
        var brain = s.Brain;
        s.AskAt = brain.RunningMs + AskEveryMs;

        if (WhyNoArmour(s) == null && s.Avoided != BotGoalKind.Armour)
        {
            Set(s, bot, BotGoalKind.Armour);
            return;
        }

        // Half of a bot's Nerve is its chance to try a harder dungeon before it trains on.
        var nerve = BotTraits.Of(brain.Profile).Nerve;
        var train = s.Avoided != BotGoalKind.Train && WhyNoTraining(s, bot, false) == null;

        if (s.Avoided != BotGoalKind.Dungeon && (!train || Utility.Random(100) < nerve / 2) && WhyNoDungeon(s, bot, out var site) == null)
        {
            s.DungeonMap = bot.Map;
            s.Dungeon = site.Waypoint;
            Set(s, bot, BotGoalKind.Dungeon);
            return;
        }

        if (train)
        {
            s.Target = MindTraining.For(brain, bot)!.Value.Level(bot) + 1;
            Set(s, bot, BotGoalKind.Train);
        }
    }

    private static void Set(MindGoalState s, PlayerMobile bot, BotGoalKind kind)
    {
        s.Kind = kind;
        s.Since = Core.Now.Date;
        s.IdleMs = 0;
        s.TripPlan = null;
        s.CameThrough = false;
        s.Best = Measure(s, bot);
        s.Brain.Watch?.Add($"new goal: {Describe(s, bot)}");
        Write(s);
    }

    // Each returns why the bot cannot have such a goal now, or null if it can.

    private static string WhyNoArmour(MindGoalState s)
    {
        var p = s.Brain.Profile;

        return !IsHunter(p) ? "only adventurers and mages buy armour for their level" :
            !BotOutfits.Enabled || !BotConfig.OutfitUpgrades ? "outfit upgrades are off" :
            p.OutfitWanted.Count == 0 ? "it wants no pieces" :
            s.Brain.OutfitNoShop ? "no shop in reach sells the pieces it wants" : null;
    }

    private static string WhyNoTraining(MindGoalState s, PlayerMobile bot, bool pastLimit)
    {
        if (MindTraining.For(s.Brain, bot) is not { } t)
        {
            return "its job has no skill to train";
        }

        var level = t.Level(bot);

        return level >= Grandmaster ? "it is a grandmaster already" :
            !pastLimit && level >= LimitOf(s, level) ? $"it is content as a {LevelName(level)}" :
            !t.HasRoom(bot, level + 1) ? "its skill locks or caps leave no room for the next level" : null;
    }

    private static string WhyNoDungeon(MindGoalState s, PlayerMobile bot, out BotDungeons.Rating site)
    {
        site = null;
        var brain = s.Brain;

        if (!IsHunter(brain.Profile))
        {
            return "only adventurers and mages go to dungeons";
        }

        if (BotTraits.Of(brain.Profile).Nerve < DungeonNerve)
        {
            return $"its Nerve is below {DungeonNerve}";
        }

        if (s.DungeonRestMs > 0)
        {
            return $"it rests from such trips for {Hours(s.DungeonRestMs)} more of running";
        }

        site = BotDungeons.FindHarder(brain, bot, Stretched(brain, BotDungeons.HuntLimit(bot)));

        return site != null ? null :
            BotDungeons.AnyRatedInRange(brain, bot.Map) ? "no rated dungeon in range is harder than its usual ones and still within its reach" :
            $"there is no rated dungeon within {BotConfig.MaxWorkDistance} tiles of its home (maxWorkDistance)";
    }

    private static bool IsHunter(BotProfile p) => BotOutfitBuilder.RoleOf(p.Job) != OutfitRole.Clothes;

    // ---- The trip to a harder dungeon ----------------------------------------------------

    /// <summary>
    /// The danger it dares on such a trip, from its usual limit. Never above what it flees from: it would pick a
    /// creature and run from it at once.
    /// </summary>
    internal static double Stretched(BotBrain brain, double limit)
    {
        var stretched = limit * MindConfig.GoalDungeonStretch;

        if (BotConfig.FleeDanger > 0)
        {
            stretched = Math.Min(stretched, BotAddons.Tune(brain, BotKnob.FleeDanger, BotConfig.FleeDanger));
        }

        return Math.Max(limit, stretched);
    }

    /// <summary>Is the plan it is on now its trip to a harder dungeon? Any other plan, however this one ended, is not.</summary>
    internal static bool OnTrip(BotBrain brain) =>
        MindConfig.Goals && _states.TryGetValue(brain.Profile.Serial, out var s) && s.Brain == brain && s.Kind == BotGoalKind.Dungeon &&
        s.TripPlan == brain.PlanId;

    /// <summary>Where this trip goes, if it is for the goal; the bot is planning it now.</summary>
    public static Point3D? ChooseDungeon(BotBrain brain, PlayerMobile bot)
    {
        if (!MindConfig.Goals)
        {
            return null;
        }

        var s = StateOf(brain);

        // Been there, and not home yet: a usual dungeon until it is.
        if (s.Kind != BotGoalKind.Dungeon || s.Held || s.CameThrough || s.DungeonMap != bot.Map || OtherGoal(brain) != null)
        {
            return null;
        }

        var threat = BotDungeons.Get(s.DungeonMap, s.Dungeon).Threat;
        var ratio = threat / BotCombat.Power(bot, BotCombat.CastSkill);

        if (threat <= 0 || ratio >= Stretched(brain, BotDungeons.HuntLimit(bot)) || !BotDungeons.IsEntrance(s.DungeonMap, s.Dungeon) ||
            BotDanger.AvoidFor(brain, bot.Map)?.Invoke(s.Dungeon) == true)
        {
            End(s, "that dungeon is no longer one for it");
            return null;
        }

        // It could not get there a moment ago: its usual work until it may try again.
        if (brain.IsDungeonBlocked(bot.Map, s.Dungeon))
        {
            return null;
        }

        s.TripPlan = brain.PlanId;
        s.TripRounds = 0;
        brain.Watch?.Add($"off to a harder dungeon: {DungeonName(s)} ({ratio:F2})");
        return s.Dungeon;
    }

    /// <summary>A dungeon round is done: the bot learns from it, or comes nearer the end of its trip.</summary>
    public static void OnRound(BotBrain brain, PlayerMobile bot, bool watched)
    {
        if (!MindConfig.Goals)
        {
            return;
        }

        var s = StateOf(brain);
        var other = OtherGoal(brain) != null;
        Advance(s, bot, other);

        var last = s.RoundMs;
        s.RoundMs = s.SeenMs;

        if (s.Held || other)
        {
            return;
        }

        if (s.Kind == BotGoalKind.Dungeon)
        {
            if (s.TripPlan == brain.PlanId && ++s.TripRounds >= BotConfig.AdventurerCyclesPerTrip)
            {
                s.CameThrough = true;
            }

            return;
        }

        // Watched, it fought real creatures and learned from those; the next round counts from here.
        if (s.Kind == BotGoalKind.Train && !watched && last is { } from)
        {
            MindTraining.Practise(s, bot, s.SeenMs - from);
        }
    }

    /// <summary>A bot died (BotEvents.Died, before its plan is dropped): on its trip, that is the end of it for a day.</summary>
    internal static void OnDied(BotBrain brain, Mobile killer, string place)
    {
        if (!MindConfig.Goals || !_states.TryGetValue(brain.Profile.Serial, out var s) || s.Brain != brain ||
            s.Kind != BotGoalKind.Dungeon || !s.CameThrough && s.TripPlan != brain.PlanId)
        {
            return;
        }

        s.DungeonRestMs = DayMs;
        BotStats.Add(BotStat.GoalDropped);
        End(s, "it died on the way");
    }

    // ---- What it changes elsewhere -------------------------------------------------------

    internal const int TrainPercent = 35;

    /// <summary>The goal's part in a knob, after the personality's.</summary>
    internal static double Tune(BotBrain brain, BotKnob knob, double value)
    {
        if (!MindConfig.Goals)
        {
            return value;
        }

        return knob switch
        {
            BotKnob.HuntMaxDanger when OnTrip(brain) => Stretched(brain, value),
            BotKnob.CrafterTrainPercent when ActiveKind(brain) == BotGoalKind.Train => Math.Max(value, TrainPercent),
            _ => value
        };
    }

    /// <summary>The kind of goal Mind has it on now; null for none, and while another add-on's goes first.</summary>
    internal static BotGoalKind? ActiveKind(BotBrain brain) =>
        MindConfig.Goals && _states.TryGetValue(brain.Profile.Serial, out var s) && s.Brain == brain && s.Kind != null && OtherGoal(brain) == null ? s.Kind : null;

    internal static bool HoldsOffShopping(BotBrain brain) => ActiveKind(brain) == BotGoalKind.Armour && !brain.OutfitNoShop;

    // ---- Telling -------------------------------------------------------------------------

    /// <summary>Mind's own goal for this bot, whether or not another goes first.</summary>
    internal static BotGoal? GoalOf(BotBrain brain)
    {
        if (!MindConfig.Goals || brain.Body is not { Deleted: false } bot)
        {
            return null;
        }

        var s = StateOf(brain);

        return s.Kind switch
        {
            BotGoalKind.Train when MindTraining.For(brain, bot) is { } t =>
                new BotGoal(BotGoalKind.Train, $"to become a {LevelName(s.Target)} of {MindTraining.NameOf(bot, t.Main)}", Describe(s, bot)),
            BotGoalKind.Armour  => new BotGoal(BotGoalKind.Armour, "better gear", Describe(s, bot)),
            BotGoalKind.Dungeon => new BotGoal(BotGoalKind.Dungeon, $"to go to {DungeonName(s)} and come back alive", Describe(s, bot)),
            _                   => null
        };
    }

    /// <summary>What the bot says when asked about its goal.</summary>
    internal static string Answer(BotBrain brain)
    {
        if (OtherGoal(brain) is { } other)
        {
            return MindRequests.Line(brain, MindSay.GoalSaving, other.What);
        }

        var s = StateOf(brain);

        return s.Kind switch
        {
            BotGoalKind.Train when MindTraining.For(brain, brain.Body) is { } t =>
                MindRequests.Line(brain, MindSay.GoalTrain, MindTraining.NameOf(brain.Body, t.Main), LevelName(s.Target)),
            BotGoalKind.Armour  => MindRequests.Line(brain, MindSay.GoalArmour),
            BotGoalKind.Dungeon => MindRequests.Line(brain, MindSay.GoalDungeon, DungeonName(s)),
            _                   => MindRequests.Line(brain, MindSay.GoalNone)
        };
    }

    /// <summary>"Your goal: to become a veteran of swordsmanship." No progress in it: the LLM's cached prompt start must hold.</summary>
    internal static string PromptLine(BotBrain brain) =>
        MindConfig.Goals && (OtherGoal(brain) ?? GoalOf(brain)) is { } goal ? $"Your goal: {goal.What}." : null;

    private static string DungeonName(MindGoalState s) => BotWaypoints.LabelAt(s.DungeonMap, s.Dungeon, "a dungeon");

    private static string Hours(long ms) => ms >= 90 * 60_000L ? $"{ms / 3_600_000.0:0.0} h" : $"{Math.Max(1, ms / 60_000)} min";

    // "train Swordsmanship to veteran, 62.3 of 70"
    private static string Describe(MindGoalState s, PlayerMobile bot)
    {
        switch (s.Kind)
        {
            case BotGoalKind.Train when MindTraining.For(s.Brain, bot) is { } t:
                {
                    var second = t.Second is { } other ? $" ({bot.Skills[other].Name} {bot.Skills[other].Base:0.0})" : "";
                    return $"train {bot.Skills[t.Main].Name} to {LevelName(s.Target)}, {bot.Skills[t.Main].Base:0.0} of {MindTraining.Starts[s.Target] / 10}{second}";
                }
            case BotGoalKind.Armour:
                {
                    var wanted = s.Brain.Profile.OutfitWanted;
                    return wanted.Count == 0 ? "better gear, all bought" : $"better gear, still wants {string.Join(", ", wanted)}";
                }
            case BotGoalKind.Dungeon:
                {
                    var ratio = BotDungeons.Get(s.DungeonMap, s.Dungeon).Threat / BotCombat.Power(bot, BotCombat.CastSkill);
                    var how = s.CameThrough ? "came through, on its way home" : OnTrip(s.Brain) ? $"on its way, {s.TripRounds} of {BotConfig.AdventurerCyclesPerTrip} rounds done" : "not set out yet";
                    return $"go to {DungeonName(s)} (danger {ratio:F2}) and come back alive, {how}";
                }
            default:
                {
                    return "none";
                }
        }
    }

    /// <summary>For [BotWatch and [BotMind: "Goal: train Swordsmanship to veteran, 62.3 of 70, since 23 Dec; limit master".</summary>
    internal static string WatchLine(BotBrain brain)
    {
        if (brain.Body is not { Deleted: false } bot)
        {
            return "Goal: unknown (no body)";
        }

        var s = StateOf(brain);
        var own = s.Kind == null ? "none" : $"{Describe(s, bot)}, since {s.Since.ToString("d MMM", CultureInfo.InvariantCulture)}";
        var limit = MindTraining.For(brain, bot) is { } t ? $"; limit {LevelName(LimitOf(s, t.Level(bot)))}" : "";
        return OtherGoal(brain) is { } other ? $"Goal: {other.Progress}; its own waits: {own}{limit}" : $"Goal: {own}{limit}";
    }

    /// <summary>What the bot does about its goal next, for [BotMind &lt;name&gt; goal.</summary>
    internal static string NextLine(BotBrain brain)
    {
        if (brain.Body is not { Deleted: false } bot)
        {
            return "Next: nothing (no body)";
        }

        var s = StateOf(brain);

        if (brain.IsControlled)
        {
            return "Next: nothing while it is in a party";
        }

        if (OtherGoal(brain) != null)
        {
            return "Next: saves its gold; no lessons, and its own goal waits";
        }

        if (s.Held)
        {
            return "Next: nothing until staff give it a goal, or a restart";
        }

        switch (s.Kind)
        {
            case BotGoalKind.Train:
                {
                    var work = IsHunter(brain.Profile) ? "learns from each dungeon round no player watches" : "learns as it works";
                    return $"Next: {work}; {MindTraining.LessonLine(s, bot)}";
                }
            case BotGoalKind.Armour:
                {
                    return $"Next: buys the next piece when it can{(brain.OutfitWaitReason is { } why ? $" ({why})" : "")}; no player vendors or lessons until then";
                }
            case BotGoalKind.Dungeon:
                {
                    return s.CameThrough ? "Next: goes home, and has done it once it is there alive" :
                        OnTrip(brain) ? "Next: finishes its rounds there, then goes home" : "Next: goes there on its next dungeon trip";
                }
            default:
                {
                    var wait = Math.Max(0, s.AskAt - brain.RunningMs);
                    var avoided = s.Avoided is { } kind ? $"; no {kind} goal for {Hours(s.AvoidMs)}" : "";
                    var rest = s.DungeonRestMs > 0 ? $"; no harder dungeon for {Hours(s.DungeonRestMs)}" : "";
                    return $"Next: thinks about a goal at its first new plan in {Hours(wait)} or later{avoided}{rest}";
                }
        }
    }

    /// <summary>
    /// Staff: gives the bot this goal ("train", "armour", "dungeon"), or none until they give it one. Returns what
    /// happened, or why it cannot be.
    /// </summary>
    internal static string SetByStaff(BotBrain brain, string word)
    {
        if (brain.Body is not { Deleted: false } bot)
        {
            return "It has no body.";
        }

        var s = StateOf(brain);
        Advance(s, bot, true);

        if (word == "none")
        {
            Clear(s);
            s.Held = true;
            return "Goal taken away. It chooses none until you give it one, or a restart.";
        }

        BotGoalKind kind;
        string why;

        switch (word)
        {
            case "train":
                {
                    kind = BotGoalKind.Train;
                    why = WhyNoTraining(s, bot, true);
                    break;
                }
            case "armour" or "armor":
                {
                    kind = BotGoalKind.Armour;
                    why = WhyNoArmour(s);
                    break;
                }
            case "dungeon":
                {
                    // Its rest is for its own choices.
                    var rest = s.DungeonRestMs;
                    s.DungeonRestMs = 0;
                    kind = BotGoalKind.Dungeon;
                    why = WhyNoDungeon(s, bot, out var site);

                    if (why == null)
                    {
                        s.DungeonMap = bot.Map;
                        s.Dungeon = site.Waypoint;
                    }
                    else
                    {
                        s.DungeonRestMs = rest;
                    }

                    break;
                }
            default:
                {
                    return "Goals: train, armour, dungeon or none.";
                }
        }

        if (why != null)
        {
            return $"It can't: {why}.";
        }

        if (kind == BotGoalKind.Train)
        {
            var level = MindTraining.For(brain, bot)!.Value.Level(bot);
            s.Target = level + 1;

            // Staff may push a bot past what it would settle for.
            s.Aim = Math.Max(s.Aim, level + 1);
        }

        s.Held = false;
        s.Avoided = null;
        s.AvoidMs = 0;
        Set(s, bot, kind);
        return OtherGoal(brain) is { } other ? $"Goal set, but it waits: {other.Progress} goes first." : "Goal set.";
    }

    // ---- [BotStats ------------------------------------------------------------------------

    private static readonly string[] StatJobs = { "adventurer", "mage", "crafter", "miner" };

    internal static void AddStatsLines(List<string> lines)
    {
        var kinds = new int[Enum.GetValues<BotGoalKind>().Length];
        var none = 0;
        var levels = new int[StatJobs.Length, Grandmaster + 1];

        foreach (var profile in BotManager.AllBotProfiles)
        {
            if (World.FindMobile((Serial)profile.Serial) is not PlayerMobile { Deleted: false } bot || BotManager.GetBrain(bot) is not { } brain)
            {
                continue;
            }

            if ((OtherGoal(brain) ?? GoalOf(brain)) is { } goal)
            {
                kinds[(int)goal.Kind]++;
            }
            else
            {
                none++;
            }

            var job = Array.IndexOf(StatJobs, profile.Job?.ToLowerInvariant());

            if (job >= 0 && MindTraining.For(brain, bot) is { } t)
            {
                levels[job, t.Level(bot)]++;
            }
        }

        lines.Add(
            $"Mind: goals: train {kinds[(int)BotGoalKind.Train]}, armour {kinds[(int)BotGoalKind.Armour]}, dungeon {kinds[(int)BotGoalKind.Dungeon]}, shop {kinds[(int)BotGoalKind.Shop]}, house {kinds[(int)BotGoalKind.House]}, other {kinds[(int)BotGoalKind.Other]}, none {none}"
        );

        lines.Add(
            $"Mind: goals, last hour/since start: reached {BotStats.LastHour(BotStat.GoalReached)}/{BotStats.SinceStart(BotStat.GoalReached)}, dropped {BotStats.LastHour(BotStat.GoalDropped)}/{BotStats.SinceStart(BotStat.GoalDropped)}, lessons {BotStats.LastHour(BotStat.Lesson)}/{BotStats.SinceStart(BotStat.Lesson)} for {BotStats.LastHour(BotStat.GoldLessons)}/{BotStats.SinceStart(BotStat.GoldLessons)} gp"
        );

        for (var j = 0; j < StatJobs.Length; j++)
        {
            lines.Add(
                $"Mind: {StatJobs[j]} levels: novice {levels[j, 0]}, journeyman {levels[j, 1]}, veteran {levels[j, 2]}, master {levels[j, 3]}, grandmaster {levels[j, 4]}"
            );
        }
    }

    internal static void ClearForTests()
    {
        _states.Clear();
        SaidForTests = null;
        MindTraining.ClearForTests();
    }

    /// <summary>Tests: forgets what is only in memory, as a restart does.</summary>
    internal static void RestartForTests() => _states.Clear();
}
