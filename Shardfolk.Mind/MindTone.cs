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

/// <summary>What a bot has to say about a request (<see cref="MindTone.Request"/>).</summary>
public enum MindSay
{
    // The deed has started.
    Waiting,
    Following,
    Guiding,
    MovingOn,

    // An answer, or how it went.
    Released,
    Doing,
    Arrived,
    TimeUp,
    Stuck,

    // No, and why.
    OnlyNearGuards,
    TooRisky,
    TooFar,
    NoRoad,
    UnknownPlace,
    WhereTo,
    AlreadyThere,
    OneAtATime,
    Busy,
    Taken,
    TooMany,
    Unwilling,
    NowhereToGo,

    /// <summary>To a player it holds a grudge against, whatever they ask.</summary>
    GetLost
}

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

    // ---- Requests (MindRequests) ------------------------------------------------------
    // {0} = the activity, place or player. A yes is said only once the deed has started; a no must
    // not read as a yes or a "later".

    private static readonly Dictionary<MindSay, (string[] Warm, string[] Neutral, string[] Gruff)> _requests = new()
    {
        [MindSay.Waiting] = (["of course, i'll be right here", "sure, friend. i'll wait here"], ["alright, i'll wait here", "i'll wait here a while"], ["fine. dont be long", "hmph. i'll stand here then"]),
        [MindSay.Following] = (["lead on, friend!", "gladly, right behind you"], ["alright, lead on", "right behind you"], ["fine. lead on", "hmph. go on then, i'm behind you"]),
        [MindSay.Guiding] = (["happy to! {0}, this way, stay close", "come along, friend, {0} is this way"], ["{0}, this way. keep up", "follow me, {0} is this way"], ["fine. {0}. keep up", "{0}. this way, and dont dawdle"]),
        [MindSay.MovingOn] = (["sorry to bother you. i'll be off", "my apologies, i'll leave you be"], ["as you wish, i'm off", "alright, leaving you be"], ["gladly", "fine by me", "hmph. good riddance"]),
        [MindSay.Released] = (["alright, take care friend!", "right you are. safe travels"], ["alright, back to it then", "right, i'll be on my way"], ["finally", "about time"]),
        [MindSay.Doing] = (["{0}, friend. and you?", "just {0}. lovely day for it"], ["{0}", "just {0}"], ["{0}. why?", "{0}. what's it to you"]),
        [MindSay.Arrived] = (["here we are, friend: {0}", "and here's {0}. good luck!"], ["here we are, {0}", "this is it, {0}"], ["{0}. there", "there. {0}. we're done"]),
        [MindSay.TimeUp] = (["sorry friend, i must get back to my own business now", "that's all the time i have, sorry"], ["i have to get on now", "that's all the time i have"], ["enough. i've things to do", "that's it, i'm done here"]),
        [MindSay.Stuck] = (["sorry, i cant find a way through"], ["i cant find a way through"], ["no way through. forget it"]),
        [MindSay.OnlyNearGuards] = (["sorry friend, i dont leave the guards behind"], ["i dont go where there are no guards"], ["out past the guards? no"]),
        [MindSay.TooRisky] = (["sorry friend, that's too dangerous for me"], ["too dangerous for me"], ["no. i'm not getting killed for you"]),
        [MindSay.TooFar] = (["sorry friend, that's too far for me to walk"], ["that's too far for me to walk"], ["no. too far"]),
        [MindSay.NoRoad] = (["sorry, i know no road there from here"], ["i know no road there from here"], ["no road there that i know"]),
        [MindSay.UnknownPlace] = (["sorry, i dont know the way to any such place", "sorry friend, never heard of it round here"], ["i dont know the way there", "never heard of it round here"], ["never heard of it", "no idea. ask someone else"]),
        [MindSay.WhereTo] = (["where to, friend? say \"take me to the bank\", or the like"], ["where to? say \"take me to the bank\", or the like"], ["where? say \"take me to the bank\" or something"]),
        [MindSay.AlreadyThere] = (["you're there already, friend: {0}, right here"], ["{0}? right here"], ["{0}? open your eyes, it's right here"]),
        [MindSay.OneAtATime] = (["one thing at a time, friend"], ["one thing at a time"], ["one thing at a time"]),
        [MindSay.Busy] = (["sorry friend, i cant just now"], ["i cant, not just now"], ["no. busy"]),
        [MindSay.Taken] = (["sorry, i promised {0} my time just now"], ["cant, i'm with {0} just now"], ["no. i'm with {0}"]),
        [MindSay.TooMany] = (["sorry friend, you've enough of us helping you already"], ["you've enough of us helping you already"], ["no. you've others running about for you already"]),
        [MindSay.Unwilling] = (["sorry, not today"], ["no, not today"], ["no. find someone else", "not a chance", "do i look like your servant? no"]),
        [MindSay.NowhereToGo] = (["sorry friend, there's nowhere for me to go"], ["there's nowhere for me to go"], ["go where? there's no room. you go"]),
        [MindSay.GetLost] = (["Get lost."], ["Get lost."], ["Get lost."])
    };

    /// <summary>
    /// What a bot of these traits says about a request: warm, neutral or gruff by its Warmth.
    /// <paramref name="arg"/> fills {0}.
    /// </summary>
    public static string Request(BotTraits t, MindSay say, string arg = null)
    {
        var lines = RequestLines(t, say);
        var line = lines[Utility.Random(lines.Length)];
        return arg == null ? line : line.Replace("{0}", arg);
    }

    internal static string[] RequestLines(BotTraits t, MindSay say)
    {
        var (warm, neutral, gruff) = _requests[say];
        return t.Warmth >= High ? warm : t.Warmth <= Low ? gruff : neutral;
    }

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
