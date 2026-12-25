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

    // Answers to questions about the world (MindQuestions).
    DungeonFits,
    DungeonNoneFits,
    DungeonsUnrated,
    DungeonsUnknown,
    DungeonUnrated,
    DungeonDeadly,
    DungeonHard,
    DungeonEven,
    DungeonEasy,
    DiedThere,
    NoDeathsThere,
    NoSuchPlace,
    SoldBy,
    NoneInTown,
    SoldNowhere,
    PriceShops,
    PriceShopsPay,
    PriceAmongFolk,
    PriceUnknown,
    News,
    NewsSeen,
    NewsTold,
    NoNews,
    NoDeaths,
    Time,
    Peak,
    PeakUnknown,

    // Remarks, unasked (MindNotice).
    SeesGear,
    SeesFineGear,
    SeesKill,
    SeesDeath,
    SeesIdle,
    EmoteBack,

    // Questions to a player (MindAsk): never an offer.
    AskPrice,
    AskDungeonUnrated,
    AskDungeonRisky,
    AskGear,

    // What it works towards (MindGoals): asked, then reached.
    GoalTrain,
    GoalArmour,
    GoalDungeon,
    GoalSaving,
    GoalNone,
    GoalTrained,
    GoalGeared,
    GoalBraved,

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

    // ---- Requests, questions and remarks -----------------------------------------------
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

        // {0} = the dungeon. The rating is of the creatures near the way in only: no line calls a dungeon safe.
        [MindSay.DungeonFits] = (["{0} should suit you, friend, near the way in at least", "i'd try {0} if i were you. deeper in, who knows"], ["{0} might suit you, near the way in", "try {0}. deeper in, who knows"], ["{0}, maybe. near the way in", "{0}. dont blame me if you go deep"]),
        [MindSay.DungeonNoneFits] = (["none i'd send you to, friend. they'd be the death of you"], ["none that suits you. they're all too dangerous"], ["none. you'd die in every one of them"]),
        [MindSay.DungeonsUnrated] = (["i cant tell you, friend. nobody knows how bad the dungeons here are"], ["nobody knows how bad the dungeons here are"], ["how should i know? nobody knows how bad they are"]),
        [MindSay.DungeonsUnknown] = (["sorry friend, i know of no dungeon in these lands"], ["i know of no dungeon in these lands"], ["dungeon? i know of none"]),
        [MindSay.DungeonUnrated] = (["nobody knows how bad {0} is, friend. be careful"], ["nobody knows how bad {0} is"], ["{0}? nobody knows how bad it is"]),
        [MindSay.DungeonDeadly] = (["please dont, friend. {0} would be the death of you"], ["{0} would be the death of you"], ["{0}? they'd scrape you off the floor"]),
        [MindSay.DungeonHard] = (["{0} is too dangerous for you just yet, friend"], ["{0} is too dangerous for you"], ["{0} is too much for you"]),
        [MindSay.DungeonEven] = (["{0} is a fair fight for you near the way in. deeper, who knows", "you could hold your own near the way in to {0}. take care, friend"], ["{0} is a fair fight for you near the way in. deeper, who knows"], ["{0}? you might live, near the way in"]),
        [MindSay.DungeonEasy] = (["what's near the way in to {0} should be no match for you. deeper, who knows"], ["what's near the way in to {0} should give you no trouble. deeper, who knows"], ["near the way in to {0}, even you should manage. deeper, who knows"]),
        [MindSay.DiedThere] = (["folk have died there lately, mind"], ["folk have died there lately"], ["folk have died there lately"]),
        [MindSay.NoDeathsThere] = (["i've heard of no deaths at {0} lately, but i cant promise you anything"], ["i've heard of no deaths at {0} lately. more than that i dont know"], ["{0}? nobody died there lately that i know of"]),
        [MindSay.NoSuchPlace] = (["sorry friend, i know no such place here"], ["i know no such place here"], ["never heard of it"]),

        // {0} = who or where, {1} = the goods.
        [MindSay.SoldBy] = (["{0} sells {1}, friend", "for {1}, try {0}"], ["{0} sells {1}", "for {1}, try {0}"], ["{0} sells {1}", "{1}? {0}"]),
        [MindSay.NoneInTown] = (["nobody in {0} that i know of, friend"], ["nobody in {0} that i know of"], ["nobody in {0}"]),
        [MindSay.SoldNowhere] = (["sorry friend, i know nobody who sells {1} in these parts"], ["i know nobody who sells {1} in these parts"], ["{1}? nobody i know of"]),

        // {0} = the goods, {1} = gold. What others ask and pay, never what this bot would.
        [MindSay.PriceShops] = (["the shops ask about {1} gold apiece for {0}, friend"], ["the shops ask about {1} gold apiece for {0}"], ["{0}? the shops ask {1} gold apiece"]),
        [MindSay.PriceShopsPay] = (["and pay about {1} for one"], ["and pay about {1} for one"], ["and pay {1}"]),
        [MindSay.PriceAmongFolk] = (["among ordinary folk it's nearer {1}"], ["among ordinary folk it's nearer {1}"], ["ordinary folk get about {1}"]),
        [MindSay.PriceUnknown] = (["sorry friend, i've no idea what {0} goes for"], ["i dont know what {0} goes for"], ["no idea what {0} goes for"]),

        [MindSay.News] = (["have you heard? {0}", "well now, {0}"], ["i heard {0}", "they say {0}"], ["{0}. that's all i know", "{0}. happy now?"]),
        [MindSay.NewsSeen] = (["i saw it myself, friend: {0}"], ["i saw it myself: {0}"], ["saw it myself: {0}. happy now?", "saw it myself: {0}"]),

        // {0} = the bot that told it, {1} = the news.
        [MindSay.NewsTold] = (["have you heard? {0} told me {1}", "{0} told me {1}, friend"], ["{0} told me {1}"], ["{0} told me {1}. ask {0}", "{0} told me {1}. that's all i know"]),
        [MindSay.NoNews] = (["nothing i've heard of, friend. quiet days"], ["nothing i've heard of"], ["no. nothing"]),
        [MindSay.NoDeaths] = (["nobody i've heard of, thank goodness"], ["nobody i've heard of lately"], ["nobody i know of"]),
        [MindSay.Time] = (["it's {0}, friend"], ["it's {0}"], ["{0}"]),
        [MindSay.Peak] = (["most folk are about at {0}, friend"], ["most folk are about at {0}"], ["around {0}. too many of them"]),
        [MindSay.PeakUnknown] = (["i couldnt say, friend. it's {0} now, that's all i know"], ["couldnt say. it's {0} now"], ["no idea. it's {0} now"]),

        // {0} = what they wear or slew.
        [MindSay.SeesGear] = (["new {0}? it suits you, friend!", "ooh, new {0}. very nice"], ["new {0}, is it?", "is that new {0}? not bad"], ["new {0}. hmph", "new {0}, eh? i've seen better"]),
        [MindSay.SeesFineGear] = (["that's fine work, that {0}. it suits you, friend!", "exceptional {0}! somebody knew their trade"], ["exceptional {0}. fine work", "that {0} is fine work"], ["exceptional {0}, eh. showing off", "fine {0}. dont lose it"]),
        [MindSay.SeesKill] = (["you brought down {0}! well fought, friend", "{0}, slain just like that. remarkable!"], ["you brought down {0}. well fought", "{0}, was it? not bad at all"], ["{0}, eh. took you long enough", "hmph. so you can kill {0}"]),
        [MindSay.SeesDeath] = (["oh no! i'm so sorry, friend"], ["that was hard luck. i'm sorry"], ["ouch. bad luck"]),
        [MindSay.SeesIdle] = (["you've been standing there a while, friend. all well?", "taking a rest? you've earned it, i'm sure"], ["you've been standing there a while", "waiting for somebody?"], ["are you going to stand there all day?", "are you a statue or what?"]),
        [MindSay.EmoteBack] = (["*smiles*", "*waves*", "*grins*"], ["*nods*", "*raises an eyebrow*"], ["*grunts*", "*rolls eyes*"]),

        // {0} = the goods, the dungeon, the gear. A grumpy bot never asks, but every line needs its three voices.
        [MindSay.AskPrice] = (["what do you make of the price of {0} these days?", "tell me, do you think {0} cost too much these days?"], ["what do you make of the price of {0} these days?"], ["{0} cost too much. dont you think?"]),
        [MindSay.AskDungeonUnrated] = (["have you ever been to {0}? nobody here seems to know how bad it is", "say, do you know what lives in {0}?"], ["have you ever been to {0}? nobody seems to know how bad it is"], ["been to {0}? nobody knows how bad it is"]),
        [MindSay.AskDungeonRisky] = (["{0} scares me half to death. have you ever been?", "i dont dare go near {0}. what's it like, do you know?"], ["{0} is too dangerous for me. have you been?"], ["{0} is no place for me. been there?"]),
        [MindSay.AskGear] = (["i was admiring your {0}. where did you come by it?", "that {0} of yours, is there a story to it?"], ["where did you come by that {0}?"], ["that {0}. where did you get it?"]),

        // {0} = the skill, the dungeon, what it saves for; {1} = the level. Facts and hopes, never an offer or a promise.
        [MindSay.GoalTrain] = (["i'm working on my {0}, friend. a {1} by and by, i hope", "{0}, friend! i'd love to be a {1} one day"], ["i train {0}. a {1} by and by", "{0}. i want to be a {1}"], ["{0}. a {1} by and by, not that it's your business", "{0}. i'll be a {1} yet"]),
        [MindSay.GoalArmour] = (["i'm putting gold by for better gear, friend"], ["i'm putting gold by for better gear"], ["better gear. it costs enough"]),
        [MindSay.GoalDungeon] = (["i mean to see {0} and come back alive, friend. wish me luck"], ["i mean to go to {0} and come back alive"], ["{0}. in, and out again alive"]),
        [MindSay.GoalSaving] = (["i'm saving for {0}, friend. little by little"], ["i'm saving for {0}"], ["{0}. it costs a fortune"]),
        [MindSay.GoalNone] = (["nothing special, friend. i'm content as i am"], ["nothing special. i'm content as i am"], ["nothing. i'm fine as i am"]),
        [MindSay.GoalTrained] = (["i'm a {1} of {0} now! i can hardly believe it"], ["a {1} of {0} at last"], ["{1} of {0}. about time"]),
        [MindSay.GoalGeared] = (["that's the last of my new gear. doesnt it look fine!"], ["that's the last of my new gear"], ["new gear, all of it. it cost enough"]),
        [MindSay.GoalBraved] = (["i went to {0} and came back alive! what a day!"], ["i went to {0} and came back alive"], ["{0}. been there, still alive"]),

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
    /// <paramref name="arg"/> fills {0}, <paramref name="arg2"/> {1}.
    /// </summary>
    public static string Request(BotTraits t, MindSay say, string arg = null, string arg2 = null)
    {
        var lines = RequestLines(t, say);
        var line = lines[Utility.Random(lines.Length)];
        line = arg == null ? line : line.Replace("{0}", arg);
        return arg2 == null ? line : line.Replace("{1}", arg2);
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
