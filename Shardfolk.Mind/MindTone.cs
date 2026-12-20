// =====================================================================================
//  Shardfolk.Mind / MindTone.cs
//
//  A bot's manner in words: canned lines in a warm, neutral or gruff voice picked by its
//  Warmth (neutral bots keep the core's own lines), emotes by its Talk and Warmth, and the
//  one line for the stable part of its LLM prompt ("Your manner: grumpy, curt, cautious.").
//  Decline lines are a polite (or blunt) no and never agree to anything: they replace a
//  reply that promised a deed the bot is not doing.
// =====================================================================================

using System.Collections.Generic;

namespace Server.Shardfolk;

public static class MindTone
{
    /// <summary>At or below this a trait is the low side (grumpy, quiet, generous, cautious).</summary>
    public const int Low = 35;

    /// <summary>At or above this a trait is the high side (friendly, talkative, greedy, bold).</summary>
    public const int High = 65;

    private static readonly string[] WarmGreetings = { "hail, friend!", "well met!", "hey there, good to see you", "greetings, traveller", "hiya!" };
    private static readonly string[] GruffGreetings = { "hm", "what", "yeah?", "mm. hail", "hrm" };

    private static readonly string[] WarmThanks = { "anytime, friend", "happy to help!", "no trouble at all", "glad i could help" };
    private static readonly string[] GruffThanks = { "yeah yeah", "dont mention it", "hmph", "whatever" };

    private static readonly string[] WarmFarewells = { "safe travels, friend!", "take care out there", "may the virtues guide you", "farewell, come back soon" };
    private static readonly string[] GruffFarewells = { "bye", "later", "off with you then", "mm" };

    private static readonly string[] WarmGeneral = { "lovely day for it", "busy {0}, but always time for a chat", "hope your day's going well", "nice to see a friendly face" };
    private static readonly string[] GruffGeneral = { "busy {0}", "hmph", "cant you see im busy {0}?", "what now", "not in the mood" };

    private static readonly string[] WarmDeclines = { "sorry, cant right now. another time?", "wish i could, but im busy {0}", "not today, sorry friend", "afraid i cant, sorry" };
    private static readonly string[] GruffDeclines = { "no.", "not a chance", "do it yourself", "busy. go away", "no time for that" };

    private static readonly string[] CheerfulEmotes = { "*waves*", "*hums a tune*", "*smiles*", "*whistles*" };
    private static readonly string[] GruffEmotes = { "*grunts*", "*scowls*", "*mutters*", "*sighs*" };
    private static readonly string[] QuietEmotes = { "*shrugs*", "*nods*", "*looks around*" };

    /// <summary>Every decline line Mind can say (tests check none of them agrees).</summary>
    public static IEnumerable<string> AllDeclines
    {
        get
        {
            foreach (var l in WarmDeclines)
            {
                yield return l;
            }

            foreach (var l in GruffDeclines)
            {
                yield return l;
            }
        }
    }

    /// <summary>Every general line Mind can say (tests check none of them agrees).</summary>
    public static IEnumerable<string> AllGeneral
    {
        get
        {
            foreach (var l in WarmGeneral)
            {
                yield return l;
            }

            foreach (var l in GruffGeneral)
            {
                yield return l;
            }
        }
    }

    /// <summary>The lines of this kind for these traits, or null where the core's own lines fit (a neutral bot).</summary>
    public static string[] LinesFor(BotTraits t, BotLineKind kind)
    {
        if (kind == BotLineKind.Emote)
        {
            return t.Warmth <= Low ? GruffEmotes :
                t.Talk <= Low ? QuietEmotes :
                t.Warmth >= High && t.Talk >= High ? CheerfulEmotes : null;
        }

        var warm = t.Warmth >= High;

        if (!warm && t.Warmth > Low)
        {
            return null;
        }

        return kind switch
        {
            BotLineKind.Greeting => warm ? WarmGreetings : GruffGreetings,
            BotLineKind.Thanks   => warm ? WarmThanks : GruffThanks,
            BotLineKind.Farewell => warm ? WarmFarewells : GruffFarewells,
            BotLineKind.General  => warm ? WarmGeneral : GruffGeneral,
            BotLineKind.Decline  => warm ? WarmDeclines : GruffDeclines,
            _                    => null
        };
    }

    /// <summary>One line of this kind for these traits, or null (the core then uses its own).</summary>
    public static string Line(BotTraits t, BotLineKind kind) => LinesFor(t, kind) is { } lines ? lines[Utility.Random(lines.Length)] : null;

    /// <summary>The words for these traits, e.g. "grumpy, curt, cautious"; empty for a bot that is middling in every way.</summary>
    public static List<string> Words(BotTraits t)
    {
        var words = new List<string>(4);

        if (t.Warmth <= Low)
        {
            words.Add("grumpy");
        }
        else if (t.Warmth >= High)
        {
            words.Add("friendly");
        }

        if (t.Talk <= Low)
        {
            words.Add("curt");
        }
        else if (t.Talk >= High)
        {
            words.Add("talkative");
        }

        if (t.Greed <= Low)
        {
            words.Add("generous");
        }
        else if (t.Greed >= High)
        {
            words.Add("tight-fisted");
        }

        if (t.Nerve <= Low)
        {
            words.Add("cautious");
        }
        else if (t.Nerve >= High)
        {
            words.Add("bold");
        }

        return words;
    }

    /// <summary>"Your manner: grumpy, curt, cautious." for the stable prompt part, or null if there is nothing to say.</summary>
    public static string PromptLine(BotTraits t)
    {
        var words = Words(t);
        return words.Count == 0 ? null : $"Your manner: {string.Join(", ", words)}.";
    }
}
