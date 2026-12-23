// =====================================================================================
//  Shardfolk.Mind / MindCommands.cs
//
//  [BotMind <name>          a bot's traits and the values they give it (GameMaster)
//  [BotMind <name> reroll   rolls its traits again (saved with the next world save)
//  [BotMind <name> dungeons the nearest dungeons on its facet, how dangerous each is for it, and
//                           whether it would lead a player to the entrance
//  [BotMind <name> goal     what it works towards, how far it is, where it stops and what it does
//                           next; with train, armour, dungeon or none: sets it, or says why not
//  [BotMind find <kind> [range]  the 5 nearest running bots that are friendly, grumpy, bold,
//                                cautious, greedy or generous (for testing)
//  [BotMindTest fast|normal|reset  minutes of the remark and question limits count as seconds,
//                                  or as minutes again; or every limit forgotten (devCommands)
//  [BotMindTest ask         the nearest bot that would ask the targeted player asks now, or why none
//  [BotMindTest learn fast|normal  bots with a Train goal learn 100 times faster, or as usual
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Commands;
using Server.Mobiles;
using Server.Targeting;

namespace Server.Shardfolk;

public static class MindCommands
{
    private const string Usage =
        "Usage: [BotMind <bot name> [reroll|dungeons|goal [train|armour|dungeon|none]] or [BotMind find <friendly|grumpy|bold|cautious|greedy|generous> [range]";

    private const int FindDefaultRange = 100;
    private const int FindMaxRange = 100;
    private const int FindCount = 5;
    private const int DungeonCount = 5;

    // A sample hangout length for showing how Talk stretches it.
    private const int SampleHangoutSeconds = 60;

    internal static void Register()
    {
        CommandSystem.Register("BotMind", AccessLevel.GameMaster, BotMind_OnCommand);

        if (BotConfig.DevCommands)
        {
            CommandSystem.Register("BotMindTest", AccessLevel.GameMaster, BotMindTest_OnCommand);
        }
    }

    [Usage("BotMindTest <fast|normal|reset|ask|learn fast|learn normal>")]
    [Description("Dev: makes the limits on bots' remarks and questions to players count in seconds instead of minutes, or forgets them; ask: a bot near the targeted player asks now; learn fast: bots train 100 times faster.")]
    private static void BotMindTest_OnCommand(CommandEventArgs e)
    {
        var arg = e.ArgString.Trim().ToLowerInvariant();

        if (arg == "ask")
        {
            BotReply.Send(e.Mobile, "Target the player a bot should ask something (yourself, too).");
            e.Mobile.Target = new AskTarget();
            return;
        }

        BotReply.Send(e.Mobile, MindTest(arg));
    }

    private sealed class AskTarget : Target
    {
        public AskTarget() : base(-1, false, TargetFlags.None)
        {
        }

        protected override void OnTarget(Mobile from, object targeted)
        {
            if (targeted is not PlayerMobile player)
            {
                BotReply.Send(from, "That is not a player.");
                return;
            }

            foreach (var line in MindAsk.AskNow(player))
            {
                BotReply.Send(from, line);
            }
        }
    }

    internal static string MindTest(string arg)
    {
        switch (arg)
        {
            case "fast":
                {
                    MindNotice.MinuteMs = 1000;
                    MindNotice.Reset();
                    break;
                }
            case "normal":
                {
                    MindNotice.MinuteMs = 60_000;
                    MindNotice.Reset();
                    break;
                }
            case "reset":
                {
                    MindNotice.Reset();
                    break;
                }
            case "learn fast":
                {
                    MindTraining.Speed = MindTraining.FastSpeed;
                    return $"Bots with a Train goal learn {MindTraining.FastSpeed} times faster and take lesson after lesson with all the gold above their reserve, until \"learn normal\" or a restart. What they learn, they keep.";
                }
            case "learn normal":
                {
                    MindTraining.Speed = 1;
                    return "Bots learn at the normal pace again.";
                }
            default:
                {
                    return "Usage: [BotMindTest fast|normal|reset|ask|learn fast|learn normal. But for ask, staff are never remarked on or asked: test with a normal player character.";
                }
        }

        var unit = MindNotice.MinuteMs == 1000 ? "seconds" : "minutes";

        return $"Limits forgotten. A remark at most every {MindConfig.NoticeMinutes} {unit}, a question every {MindConfig.AskMinutes}, idle after {MindConfig.IdleNoticeMinutes}. " +
               "The next look at each player (within 5 s) only remembers what they wear.";
    }

    private static void BotMind_OnCommand(CommandEventArgs e)
    {
        var m = e.Mobile;
        var arg = e.ArgString.Trim();

        if (arg.Length == 0)
        {
            BotReply.Send(m, Usage);
            return;
        }

        if (TryFind(m, arg))
        {
            return;
        }

        if (arg.EndsWith(" dungeons", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var line in Dungeons(arg[..^" dungeons".Length].Trim()))
            {
                BotReply.Send(m, line);
            }

            return;
        }

        if (TryGoal(arg, out var told))
        {
            foreach (var line in told)
            {
                BotReply.Send(m, line);
            }

            return;
        }

        var reroll = false;

        if (arg.EndsWith(" reroll", StringComparison.OrdinalIgnoreCase))
        {
            reroll = true;
            arg = arg[..^" reroll".Length].Trim();
        }

        var profile = FindProfile(arg);

        if (profile == null)
        {
            BotReply.Send(m, $"No bot named '{arg}'.");
            return;
        }

        if (!MindConfig.Personality)
        {
            BotReply.Send(m, "Personality is off (shardfolk.mind.personality): every bot acts neutral.");
        }

        if (reroll)
        {
            // A fresh seed, not the serial: a re-roll should come out different.
            MindTraits.Apply(profile, MindTraits.Roll(profile.Persona, (ulong)Utility.RandomMinMax(1, int.MaxValue), profile.Chattiness));
            BotManager.SaveProfiles();
            BotReply.Send(m, $"Rolled new traits for {profile.Name} (saved with the next world save).");
        }

        foreach (var line in Report(profile))
        {
            BotReply.Send(m, line);
        }
    }

    /// <summary>"&lt;name&gt; goal" shows a bot's goal, "&lt;name&gt; goal train|armour|dungeon|none" sets it. False if the line is neither.</summary>
    internal static bool TryGoal(string arg, out List<string> lines)
    {
        lines = null;
        var at = arg.LastIndexOf(" goal", StringComparison.OrdinalIgnoreCase);

        if (at <= 0 || at + 5 < arg.Length && arg[at + 5] != ' ')
        {
            return false;
        }

        var name = arg[..at].Trim();
        var word = arg[(at + 5)..].Trim().ToLowerInvariant();

        if (!MindConfig.Goals)
        {
            lines = ["Goals are off (shardfolk.mind.goals)."];
            return true;
        }

        if (BotManager.FindBrainByName(name) is not { } brain)
        {
            lines = [$"No running bot named '{name}'."];
            return true;
        }

        lines = [];
        name = brain.Profile.Name;

        if (word.Length > 0)
        {
            lines.Add($"{name}: {MindGoals.SetByStaff(brain, word)}");
        }

        lines.Add($"{name}: {MindGoals.WatchLine(brain)}");
        lines.Add($"{name}: {MindGoals.NextLine(brain)}");
        return true;
    }

    /// <summary>
    /// [BotMind &lt;name&gt; dungeons: the nearest dungeon entrances on the bot's facet, how each rates for it
    /// and whether it would lead a player there from where it stands (its mood aside).
    /// </summary>
    internal static List<string> Dungeons(string name)
    {
        if (BotManager.FindBrainByName(name) is not { Body: { Deleted: false } bot } brain || bot.Map == null || bot.Map == Map.Internal)
        {
            return [$"No running bot named '{name}'."];
        }

        var near = new List<(int Tiles, Waypoint Entrance)>();

        foreach (var wp in BotWaypoints.All)
        {
            if (wp.Kind.Equals("Dungeon", StringComparison.OrdinalIgnoreCase) && wp.AppliesTo(bot.Map))
            {
                near.Add((BotEconomy.Distance(bot.Location, wp.Location), wp));
            }
        }

        near.Sort((a, b) => a.Tiles.CompareTo(b.Tiles));

        var who = brain.Profile.Name;
        var limit = BotDungeons.HuntLimit(bot);
        var lines = new List<string> { near.Count == 0 ? $"{who}: no dungeon entrance known on {bot.Map.Name}." : $"{who}: leads to dungeons with a danger below {limit:F2}:" };

        for (var i = 0; i < near.Count && i < DungeonCount; i++)
        {
            var (tiles, wp) = near[i];
            var label = string.IsNullOrWhiteSpace(wp.Label) ? "Dungeon" : wp.Label.Trim();
            var place = new BotPlace(label, bot.Map, wp.Location, 4, BotPlaceKind.Dungeon);
            var danger = BotDungeons.IsRated(BotDungeons.Get(bot.Map, wp.Location)) ? $"danger {BotDungeons.RatioFor(bot, bot.Map, wp.Location):F2}" : "not rated";

            var verdict = MindRequests.DungeonDanger(bot, place) ??
                          BotPlaces.CheckWay(bot, place, out _, out _) switch
                          {
                              BotWay.TooFar    => "too far to walk from here",
                              BotWay.NoRoad    => "no road there from here",
                              BotWay.Unguarded => "it is inside a dungeon itself",
                              _                => null
                          };

            lines.Add($"{who}: {label}, {tiles} tiles off: {danger}, {(verdict == null ? "would lead you there" : $"would not lead you there ({verdict})")}");
        }

        return lines;
    }

    /// <summary>
    /// What [BotMind &lt;name&gt; shows, every line starting with the bot's name so it cannot be taken
    /// for another speaker's line in the journal.
    /// </summary>
    internal static List<string> Report(BotProfile profile)
    {
        var lines = new List<string>
        {
            $"{profile.Name}: {TraitsLine(profile)}",
            $"{profile.Name}: Persona: {profile.Persona}"
        };

        if (MindConfig.Personality)
        {
            AddTuned(lines, profile);
        }

        return lines;
    }

    /// <summary>"Mind: Warmth 62, Greed 40, Nerve 55, Talk 35 (friendly, curt)".</summary>
    internal static string TraitsLine(BotProfile profile)
    {
        var t = BotTraits.Stored(profile);
        var words = MindTone.Words(t);
        var manner = words.Count > 0 ? $" ({string.Join(", ", words)})" : " (middling)";
        var rolled = profile.TraitsRolled ? "" : ", not rolled yet";
        return $"Mind: Warmth {t.Warmth}, Greed {t.Greed}, Nerve {t.Nerve}, Talk {t.Talk}{manner}{rolled}";
    }

    private static void AddTuned(List<string> lines, BotProfile profile)
    {
        var brain = BotManager.GetBrain(World.FindMobile((Serial)profile.Serial));
        var name = profile.Name;

        lines.Add(
            $"{name}: Flees at {Tuned(brain, profile, BotKnob.FleeHealthPercent, BotConfig.FleeHealthPercent):F0}% hits (setting {BotConfig.FleeHealthPercent}), from foes rated {Tuned(brain, profile, BotKnob.FleeDanger, BotConfig.FleeDanger):F2}+ ({BotConfig.FleeDanger:F2}), hunts below {Tuned(brain, profile, BotKnob.HuntMaxDanger, BotConfig.HuntMaxDanger):F2} ({BotConfig.HuntMaxDanger:F2})"
        );

        var spend = BotConfig.VendorSpendPerHour > 0
            ? $"{Tuned(brain, profile, BotKnob.VendorSpendPerHour, BotConfig.VendorSpendPerHour):F0}/h ({BotConfig.VendorSpendPerHour})"
            : "no limit";

        lines.Add(
            $"{name}: Greets {Tuned(brain, profile, BotKnob.GreetChance, profile.Chattiness):F0}% (Chattiness {profile.Chattiness}), hangout {Tuned(brain, profile, BotKnob.HangoutSeconds, SampleHangoutSeconds):F0}s per {SampleHangoutSeconds}s, vendor spend {spend}"
        );

        if (MindTone.PromptLine(BotTraits.Of(profile)) is { } prompt)
        {
            lines.Add($"{name}: Prompt: {prompt}");
        }
    }

    // Through every add-on for a running bot; Mind's own rule for a bot without a brain.
    private static double Tuned(BotBrain brain, BotProfile profile, BotKnob knob, double value) =>
        brain != null
            ? BotAddons.Tune(brain, knob, value)
            : MindTune.Apply(BotTraits.Of(profile), knob, value, MindConfig.TraitSpread, MindConfig.NerveFleeRange);

    private static BotProfile FindProfile(string name)
    {
        if (BotManager.FindBrainByName(name) is { } brain)
        {
            return brain.Profile;
        }

        foreach (var p in BotManager.AllBotProfiles)
        {
            if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return p;
            }
        }

        return null;
    }

    /// <summary>
    /// "find &lt;kind&gt; [range]": the nearest running bots with that trait, for testing. False if the
    /// line is not a find (a bot's name, so a bot called "Find Friendly" still works).
    /// </summary>
    private static bool TryFind(Mobile m, string arg)
    {
        var words = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (words.Length is < 2 or > 3 || !words[0].Equals("find", StringComparison.OrdinalIgnoreCase) ||
            !TryParseKind(words[1], out var kind))
        {
            return false;
        }

        var range = FindDefaultRange;

        if (words.Length == 3 && (!int.TryParse(words[2], out range) || range < 1))
        {
            BotReply.Send(m, Usage);
            return true;
        }

        range = Math.Min(range, FindMaxRange);

        if (m.Map == null || m.Map == Map.Internal)
        {
            return true;
        }

        var word = KindWords[(int)kind];
        var found = new List<(int Distance, BotBrain Brain, int Value)>();

        foreach (var bot in m.Map.GetMobilesInRange<PlayerMobile>(m.Location, range))
        {
            AddIfMatches(found, m, bot, kind);
        }

        var where = $"within {range} tiles";

        if (found.Count == 0)
        {
            // None close by: the nearest on the facet, from every running bot (a staff command, not a hot path).
            foreach (var profile in BotManager.AllBotProfiles)
            {
                if (World.FindMobile((Serial)profile.Serial) is PlayerMobile bot && bot.Map == m.Map)
                {
                    AddIfMatches(found, m, bot, kind);
                }
            }

            if (found.Count == 0)
            {
                BotReply.Send(m, $"No {word} bot on {m.Map.Name}.");
                return true;
            }

            BotReply.Send(m, $"No {word} bot within {range} tiles.");
            where = $"on {m.Map.Name}";
        }

        found.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        BotReply.Send(m, $"{Math.Min(found.Count, FindCount)} nearest {word} bots of {found.Count} {where}:");

        for (var i = 0; i < found.Count && i < FindCount; i++)
        {
            var (distance, brain, value) = found[i];
            var direction = distance == 0 ? "here" : BotWhere.Direction(m.Location, brain.Body.Location);
            BotReply.Send(m, $"{brain.Profile.Name}: {distance} tiles {direction}, {TraitNames[(int)kind / 2]} {value}");
        }

        return true;
    }

    private static void AddIfMatches(List<(int Distance, BotBrain Brain, int Value)> found, Mobile from, PlayerMobile bot, FindKind kind)
    {
        if (BotManager.GetBrain(bot) is not { } brain || !bot.Alive)
        {
            return;
        }

        var value = TraitOf(BotTraits.Stored(brain.Profile), kind);

        if (Matches(kind, value))
        {
            found.Add((BotEconomy.Distance(from.Location, bot.Location), brain, value));
        }
    }

    // In pairs per trait: the high side first, then the low side.
    private enum FindKind { Friendly, Grumpy, Bold, Cautious, Greedy, Generous }

    private static readonly string[] KindWords = { "friendly", "grumpy", "bold", "cautious", "greedy", "generous" };

    private static readonly string[] TraitNames = { "Warmth", "Nerve", "Greed" };

    private static bool TryParseKind(string word, out FindKind kind)
    {
        for (var i = 0; i < KindWords.Length; i++)
        {
            if (KindWords[i].Equals(word, StringComparison.OrdinalIgnoreCase))
            {
                kind = (FindKind)i;
                return true;
            }
        }

        kind = default;
        return false;
    }

    private static int TraitOf(BotTraits t, FindKind kind) =>
        kind switch
        {
            FindKind.Friendly or FindKind.Grumpy => t.Warmth,
            FindKind.Bold or FindKind.Cautious   => t.Nerve,
            _                                    => t.Greed
        };

    // The same thresholds as the tone lines and the [BotStats Mind line.
    private static bool Matches(FindKind kind, int value) =>
        (int)kind % 2 == 0 ? value >= MindTone.High : value <= MindTone.Low;
}
