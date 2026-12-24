// =====================================================================================
//  Shardfolk / BotKnowledge.cs
//
//  What bots know about the world when a player asks, for add-ons to put into words: which
//  dungeon suits this player, how bad a place is, who sells a thing and what it goes for, what
//  time it is and when it is busy. All of it is read from this server's own waypoints, regions,
//  spawners, vendors and settings; what is missing is "not known", never made up.
//
//  Ask() reads a spoken line by rules and picks the one bot that should answer. Every add-on
//  that cares uses it, so one that leaves a line to another (Market to Mind) knows that it is a
//  question and that a bot is there to answer. It never decides that a line is an order, a wts
//  or a wtb: add-ons with those go first (IBotAddon.Order).
//
//  Searching the vendors is the one costly thing here: found (or not) is kept ten minutes per
//  item and area, and a remembered vendor is looked at again before it is named. Game loop only.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using Server.Mobiles;

namespace Server.Shardfolk;

public enum BotQuestionKind
{
    /// <summary>"Which dungeon suits me?"</summary>
    DungeonForMe,

    /// <summary>"Is ... dangerous?"</summary>
    Danger,

    /// <summary>"Who sells boards?", "where can I buy boards?"</summary>
    WhoSells,

    /// <summary>"How much is a katana?"</summary>
    Price,

    /// <summary>"Any news?"</summary>
    News,

    /// <summary>"Anyone died lately?"</summary>
    Deaths,

    /// <summary>"What time is it?"</summary>
    Time,

    /// <summary>"When is it busy?"</summary>
    Busy,

    /// <summary>"What's your goal?", "what are you saving for?": only while an add-on answers it (<see cref="IBotAddon.AnswersGoals"/>).</summary>
    Goal
}

/// <param name="Text">The line as said.</param>
/// <param name="Item">WhoSells and Price: the item type named, or null (see <paramref name="Name"/>).</param>
/// <param name="Name">
/// Danger: the place as the player named it. WhoSells: a kind of goods known by its shop ("potions"). Price: a thing no NPC shop sells.
/// </param>
public sealed record BotQuestion(BotQuestionKind Kind, string Text, Type Item = null, string Name = null)
{
    /// <summary>Danger: the place itself, set by <see cref="BotKnowledge.Ask"/>. Null = the bot knows no such place.</summary>
    public BotPlace? Place { get; init; }

    /// <summary>Danger: the words can only mean a place ("is it safe in ..."), known or not.</summary>
    public bool SurelyPlace { get; init; }
}

/// <summary>A dungeon on a facet for one player: threat against their power, and whether folk died there lately.</summary>
/// <param name="Ratio">Danger for the player; 1 is an even match. 0 when not rated.</param>
public readonly record struct BotDungeonView(BotPlace Place, bool Rated, double Ratio, bool Marked);

public static class BotKnowledge
{
    /// <summary>How long a vendor search is remembered.</summary>
    public const int VendorCacheMs = 10 * 60 * 1000;

    /// <summary>How many of them.</summary>
    public const int VendorCacheMax = 128;

    // Askers within the same square of this size share a search.
    private const int VendorCell = 32;

    // "Take me there" means the last place a bot named for this long.
    private const int PlaceMs = 90 * 1000;
    private const int PlaceMax = 128;

    // ---- The line ---------------------------------------------------------------------

    // A line with none of these is no question: checked before anything is allocated.
    private static readonly string[] Triggers =
    {
        "who", "who's", "whos", "where", "which", "what", "what's", "whats", "how", "how's", "any", "anyone", "anybody", "anything", "is", "when", "when's", "whens",
        "price", "news", "time", "recommend", "suggest", "dungeon", "goal", "goals", "plans"
    };

    private static readonly string[] GoalStarts =
    {
        "what's your goal", "whats your goal", "what is your goal", "what're your goals", "what are your goals", "what's your aim", "whats your aim", "what is your aim",
        "what are you aiming for", "what are you aiming at", "what are you working towards", "what are you working toward", "what are you saving for", "what're you saving for",
        "what are you saving up for", "what are you saving your gold for", "are you saving for anything", "are you saving for something", "are you saving up for anything",
        "what are you training", "what're you training", "what are you training for", "what do you train", "what skill are you training", "what are you practising",
        "what are you practicing", "are you training anything", "any plans", "do you have any plans", "do you have plans", "have you any plans", "have you got any plans",
        "got any plans", "what are your plans", "any goals", "do you have a goal", "do you have any goals", "have you got a goal", "have you a goal", "got a goal"
    };

    // All that may follow: "any plans to sell those boards" and "any plans for my sword" are other matters.
    // "right" is what BotIntent.Strip leaves of "right now".
    private static readonly string[] GoalRests =
    {
        "", "now", "right", "right now", "today", "for today", "these days", "lately", "at the moment", "nowadays", "currently", "then", "friend", "in life", "for the future",
        "yourself", "exactly"
    };

    private static readonly string[] AskOpeners =
    {
        "do you know", "you know", "does anyone know", "does anybody know", "anyone know", "anybody know", "any idea", "tell me", "can you tell me",
        "i wonder", "excuse me", "say", "hey", "so", "and", "by the way", "btw", "anyway"
    };

    private static readonly string[] SellerStarts =
    {
        "who sells", "who is selling", "who's selling", "whos selling", "who sell", "does anyone sell", "does anybody sell", "do any of you sell", "anyone sell", "anybody sell",
        "anyone selling", "anybody selling", "is anyone selling", "is anybody selling", "if anyone sells", "if anybody sells", "where can i buy", "where could i buy",
        "where do i buy", "where would i buy", "where i can buy", "where can you buy", "where do you buy", "where to buy", "where can we buy", "where can i purchase",
        "where can i get", "where could i get", "where do i get", "where i can get", "which shop sells", "what shop sells", "which vendor sells", "what vendor sells"
    };

    private static readonly string[] PriceStarts =
    {
        "how much is", "how much are", "how much for", "how much's", "what's the price of", "whats the price of", "what is the price of", "what's the price for",
        "what is the price for", "whats the price for", "price of", "price for", "what's the going rate for", "whats the going rate for", "what is the going rate for",
        "how expensive is", "how expensive are", "what would you pay for", "what do you pay for", "what do you want for", "what would you want for", "what would you take for"
    };

    // These need a word about money after them: "how much does a katana cost".
    private static readonly string[] CostStarts =
    {
        "how much does", "how much do", "how much would", "how much will", "how much should", "how much can", "what does", "what do", "what would", "what will"
    };

    private static readonly string[] CostWords = { "cost", "go for", "goes for", "sell for", "sells for", "sell", "pay", "want for", "charge", "fetch" };

    private static readonly string[] DungeonWholes =
    {
        "where should i hunt", "where can i hunt", "where could i hunt", "where should i go hunting", "where can i go hunting", "where's good to hunt", "where is good to hunt",
        "where's a good place to hunt", "where is a good place to hunt", "where do i hunt", "where is it good to hunt"
    };

    private static readonly string[] DungeonStarts =
    {
        "which dungeon", "which dungeons", "what dungeon", "what dungeons", "what's a good dungeon", "whats a good dungeon", "what is a good dungeon", "what's the best dungeon",
        "whats the best dungeon", "what is the best dungeon", "any good dungeon", "any good dungeons", "is there a dungeon", "is there a good dungeon", "are there any dungeons",
        "recommend a dungeon", "recommend me a dungeon", "suggest a dungeon", "a good dungeon", "of a good dungeon", "any dungeon", "any dungeons"
    };

    // After "which dungeon ...": what makes it a question about the asker.
    private static readonly string[] SuitWords = { "me", "i", "we", "us", "my", "safe", "good", "best", "easy", "easiest", "hunt", "beginner", "newcomer" };

    private static readonly string[] DangerWords =
    {
        "dangerous", "safe", "deadly", "risky", "a dangerous place", "a safe place", "very dangerous", "really dangerous", "too dangerous", "too dangerous for me", "dangerous for me",
        "safe for me"
    };

    private static readonly string[] HowDangerStarts = { "how dangerous is", "how safe is", "how risky is", "how deadly is", "how bad is", "how hard is", "how dangerous's" };

    private static readonly string[] ItDangerStarts =
    {
        "is it safe in", "is it safe at", "is it safe to go to", "is it safe to hunt in", "is it safe to hunt at", "is it dangerous in", "is it dangerous at", "is it dangerous to go to"
    };

    private static readonly string[] NewsStarts =
    {
        "any news", "anything new", "what's new", "whats new", "what is new", "what's the news", "whats the news", "what is the news", "what news", "what's the latest", "whats the latest",
        "got any news", "have you any news", "have you got any news", "have you heard any news", "heard any news", "hear any news", "heard anything new", "anything happen",
        "anything happened", "has anything happened", "did anything happen", "what happened", "what's happened", "whats happened", "what's been happening", "whats been happening"
    };

    private static readonly string[] DeathStarts =
    {
        "anyone died", "anybody died", "anyone die", "anybody die", "has anyone died", "has anybody died", "did anyone die", "did anybody die", "who died", "who's died", "whos died",
        "who has died", "any deaths", "anyone killed", "anybody killed", "anyone been killed", "has anyone been killed", "who got killed", "who was killed", "who's been killed"
    };

    private static readonly string[] BusyStarts =
    {
        "when is it busy", "when's it busy", "whens it busy", "when is it busiest", "when's it busiest", "whens it busiest", "when does it get busy", "when is it most busy",
        "what time is it busy", "what time is it busiest", "what time does it get busy", "when is everyone on", "when is everyone about", "when is everyone around",
        "when are people on", "when are people about", "when are people around", "when are most people on", "when are most people about", "when are most people around",
        "when is the busiest time", "when's the busiest time", "what's the busiest time", "whats the busiest time", "what is the busiest time"
    };

    private static readonly string[] TimeStarts =
    {
        "what time is it", "what time it is", "what's the time", "whats the time", "what is the time", "what the time is", "what hour is it", "what's the hour", "what is the hour",
        "how late is it", "do you have the time", "have you got the time", "you got the time", "got the time", "what time of day is it"
    };

    // All that may follow a news, death or time question: with anything else ("... of your life", "laughing") it is talk.
    private static readonly string[] SmallWords =
    {
        "lately", "recently", "today", "tonight", "now", "yet", "around", "round", "here", "there", "near", "nearby", "by", "in", "this", "the", "town", "area", "world", "place", "places",
        "about", "of", "day", "week", "hour", "while", "since", "yesterday", "just", "going", "on", "you", "from", "worth", "hearing", "telling", "to", "tell", "usually",
        "most", "at", "all", "out", "then", "please", "friend", "mate", "sir", "exactly", "for", "me", "us", "we", "i", "know", "should"
    };

    private static readonly string[] ItemEnds =
    {
        "around here", "round here", "near here", "about here", "here", "nearby", "close by", "in town", "in this town", "these days", "nowadays", "right now", "today", "now", "at the moment",
        "for sale", "to sell", "please", "from", "at", "worth", "cost", "each", "apiece", "anyway", "exactly", "in the shops", "at the shops", "in a shop", "going for", "go for", "goes for"
    };

    private static readonly string[] ItemStarts =
    {
        "some", "any", "a few", "a couple of", "a", "an", "the", "good", "decent", "cheap", "more", "new", "one", "of", "these", "those", "stack of", "pile of", "for"
    };

    /// <summary>
    /// The question in <paramref name="text"/>, or null. <paramref name="botName"/>: the bot it names, taken out
    /// first, or null. String work and the shops' item names only: whether a place exists is for <see cref="Ask"/>.
    /// </summary>
    public static BotQuestion Parse(string text, string botName)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > BotIntent.MaxLength || !BotChat.ContainsAnyWord(text, Triggers))
        {
            return null;
        }

        var t = BotIntent.Strip(text, botName);

        while (CutStart(ref t, AskOpeners))
        {
        }

        if (AfterAny(t, GoalStarts, out var rest))
        {
            // Strip takes a closing "for me" for politeness; "any plans for me?" asks for something else.
            return Array.IndexOf(GoalRests, rest) >= 0 && !text.Contains("for me", StringComparison.OrdinalIgnoreCase) ? new BotQuestion(BotQuestionKind.Goal, text) : null;
        }

        if (AfterAny(t, BusyStarts, out rest))
        {
            return OnlySmall(rest) ? new BotQuestion(BotQuestionKind.Busy, text) : null;
        }

        if (AfterAny(t, TimeStarts, out rest))
        {
            return OnlySmall(rest) ? new BotQuestion(BotQuestionKind.Time, text) : null;
        }

        if (AfterAny(t, DeathStarts, out rest))
        {
            return OnlySmall(rest) && !AboutSomeone(rest) ? new BotQuestion(BotQuestionKind.Deaths, text) : null;
        }

        if (AfterAny(t, NewsStarts, out rest))
        {
            return OnlySmall(rest) && !AboutSomeone(rest) ? new BotQuestion(BotQuestionKind.News, text) : null;
        }

        if (AfterAny(t, SellerStarts, out rest))
        {
            return Seller(text, rest);
        }

        if (AfterAny(t, PriceStarts, out rest) || AfterAny(t, CostStarts, out rest) && BotChat.ContainsAnyWord(rest, CostWords))
        {
            return ItemIn(rest) is { } item ? new BotQuestion(BotQuestionKind.Price, text, item) :
                OneThing(rest) is { } thing ? new BotQuestion(BotQuestionKind.Price, text, Name: thing) : null;
        }

        if (AfterAny(t, DungeonWholes, out rest))
        {
            return OnlySmall(rest) ? new BotQuestion(BotQuestionKind.DungeonForMe, text) : null;
        }

        if (AfterAny(t, DungeonStarts, out rest))
        {
            return rest.Length == 0 || BotChat.ContainsAnyWord(rest, SuitWords) || OnlySmall(rest) ? new BotQuestion(BotQuestionKind.DungeonForMe, text) : null;
        }

        return PlaceOfDanger(t, out var surely) is { Length: > 0 } place ? new BotQuestion(BotQuestionKind.Danger, text, Name: place) { SurelyPlace = surely } : null;
    }

    // Measures, not things: "how much for a stack" is about goods already spoken of.
    private static readonly string[] Measures =
    {
        "lot", "unit", "piece", "stack", "hundred", "dozen", "thousand", "bit", "few", "load", "bundle", "batch", "pile", "pack", "set", "pair", "deal", "trade", "bag", "box", "full"
    };

    // "a runebook": one or two words after "a" or "an", else null.
    private static string OneThing(string rest)
    {
        CutEnd(ref rest, ItemEnds);
        var words = rest.Split(' ');

        return words.Length is 2 or 3 && words[0] is "a" or "an" && Array.IndexOf(Measures, words[1]) < 0 && Array.IndexOf(SmallWords, words[1]) < 0
            ? string.Join(' ', words, 1, words.Length - 1)
            : null;
    }

    private static BotQuestion Seller(string text, string rest)
    {
        if (ItemIn(rest) is { } item)
        {
            return new BotQuestion(BotQuestionKind.WhoSells, text, item);
        }

        var goods = Trim(rest);
        return BotPlaces.IsGoodsWord(goods) ? new BotQuestion(BotQuestionKind.WhoSells, text, Name: goods) : null;
    }

    // "is the old mine dangerous", "how dangerous is ...", "is it safe in ...".
    private static string PlaceOfDanger(string t, out bool surely)
    {
        surely = AfterAny(t, ItDangerStarts, out var place);

        if (surely || AfterAny(t, HowDangerStarts, out place))
        {
            CutEnd(ref place, ForMe);
            return BotPlaces.CleanName(place);
        }

        if (!t.StartsWith("is ", StringComparison.Ordinal))
        {
            return null;
        }

        t = t[3..];
        return CutEnd(ref t, DangerWords) ? BotPlaces.CleanName(t) : null;
    }

    private static readonly string[] ForMe = { "for me", "for us", "for someone like me", "these days", "really", "right now" };

    private static bool OnlySmall(string rest)
    {
        if (rest.Length == 0)
        {
            return true;
        }

        foreach (var word in rest.Split(' '))
        {
            if (Array.IndexOf(SmallWords, word) < 0)
            {
                return false;
            }
        }

        return true;
    }

    private static readonly string[] Persons = { "you", "me", "us", "we", "i" };
    private static readonly string[] Pointers = { "to", "from", "about", "of", "by" };

    // "what happened to you", "any news from me", and "what happened to" with the bot's name taken off the end: about
    // someone, so talk. "Any news for me", "to tell us" and "you know of" are about the world.
    private static bool AboutSomeone(string rest)
    {
        if (rest.Length == 0)
        {
            return false;
        }

        var words = rest.Split(' ');

        for (var i = 0; i < words.Length; i++)
        {
            if (Array.IndexOf(Persons, words[i]) < 0)
            {
                continue;
            }

            var before = i > 0 ? words[i - 1] : "";
            var after = i + 1 < words.Length ? words[i + 1] : "";

            if (!(before == "tell" || before == "for" && words[i] != "you" || after is "know" or "should"))
            {
                return true;
            }
        }

        return Array.IndexOf(Pointers, words[^1]) >= 0 && (words.Length < 2 || words[^2] is not ("know" or "hearing" or "telling"));
    }

    // The longest phrase the line starts with, as whole words, and what follows it.
    private static bool AfterAny(string t, string[] phrases, out string rest)
    {
        var best = 0;

        foreach (var phrase in phrases)
        {
            if (phrase.Length > best && t.StartsWith(phrase, StringComparison.Ordinal) && (t.Length == phrase.Length || t[phrase.Length] == ' '))
            {
                best = phrase.Length;
            }
        }

        rest = best > 0 ? t[best..].Trim() : "";
        return best > 0;
    }

    private static bool CutStart(ref string t, string[] phrases)
    {
        foreach (var phrase in phrases)
        {
            if (t.Length > phrase.Length && t[phrase.Length] == ' ' && t.StartsWith(phrase, StringComparison.Ordinal))
            {
                t = t[(phrase.Length + 1)..];
                return true;
            }
        }

        return false;
    }

    private static bool CutEnd(ref string t, string[] phrases)
    {
        var best = 0;

        foreach (var phrase in phrases)
        {
            if (phrase.Length > best && t.Length > phrase.Length && t[^(phrase.Length + 1)] == ' ' && t.EndsWith(phrase, StringComparison.Ordinal))
            {
                best = phrase.Length;
            }
        }

        if (best > 0)
        {
            t = t[..^(best + 1)];
        }

        return best > 0;
    }

    private static string Trim(string rest)
    {
        while (CutEnd(ref rest, ItemEnds) || CutStart(ref rest, ItemStarts))
        {
        }

        // "50 boards": what one costs is asked.
        var space = rest.IndexOf(' ');
        return space > 0 && int.TryParse(rest.AsSpan(0, space), out _) ? rest[(space + 1)..] : rest;
    }

    private static Type ItemIn(string rest)
    {
        var name = Trim(rest);
        return name.Length == 0 ? null : FindItem(name) ?? FindItemIn(name);
    }

    // ---- Item names ---------------------------------------------------------------------

    private static Dictionary<string, Type> _names;

    // Everything an NPC shop sells, by the words of its type name without spaces. Two types with the same words: neither is guessed.
    private static Dictionary<string, Type> Names
    {
        get
        {
            if (_names != null)
            {
                return _names;
            }

            var names = new Dictionary<string, Type>();

            foreach (var type in BotPrices.NpcSoldTypes)
            {
                var key = type.Name.ToLowerInvariant();

                if (!names.TryAdd(key, type) && names[key] != type)
                {
                    names[key] = null;
                }
            }

            return _names = names;
        }
    }

    /// <summary>The type of something NPC shops sell called <paramref name="name"/> ("iron ingots", "katana"), or null.</summary>
    public static Type FindItem(string name)
    {
        var key = (name ?? "").Replace(" ", "").Replace("'", "").ToLowerInvariant();

        if (key.Length == 0)
        {
            return null;
        }

        var names = Names;

        if (names.TryGetValue(key, out var type) && type != null ||
            key.EndsWith("ies", StringComparison.Ordinal) && names.TryGetValue($"{key.AsSpan(0, key.Length - 3)}y", out type) && type != null ||
            key.EndsWith("es", StringComparison.Ordinal) && names.TryGetValue(key[..^2], out type) && type != null ||
            key.EndsWith('s') && names.TryGetValue(key[..^1], out type))
        {
            return type;
        }

        return null;
    }

    private static Type FindItemIn(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        for (var n = Math.Min(3, words.Length); n >= 1; n--)
        {
            for (var i = 0; i + n <= words.Length; i++)
            {
                if (FindItem(string.Join(' ', words, i, n)) is { } type)
                {
                    return type;
                }
            }
        }

        return null;
    }

    /// <summary>"iron ingots": how bots speak of many of a type.</summary>
    public static string Many(Type type)
    {
        var name = BotPrompt.Words(type.Name);

        return name.EndsWith('s') ? name :
            name.EndsWith('y') && !name.EndsWith("ey", StringComparison.Ordinal) ? $"{name.AsSpan(0, name.Length - 1)}ies" : $"{name}s";
    }

    // ---- Who answers ----------------------------------------------------------------------

    /// <summary>
    /// If this line is a question about the world and a bot is there to answer it: the question, and that one bot
    /// (the one it names, else the one the player is talking with, else the nearest that is free). Null while no
    /// add-on answers questions (<see cref="IBotAddon.AnswersQuestions"/>). Asked again for the same line, the same answer.
    /// </summary>
    public static BotQuestion Ask(Mobile speaker, string text, out BotBrain listener)
    {
        listener = null;

        if (!BotAddons.QuestionsTaken || speaker is not PlayerMobile { Deleted: false, Alive: true, NetState: not null } player || BotManager.IsBot(player) ||
            string.IsNullOrWhiteSpace(text) || text.Length > BotIntent.MaxLength || !BotChat.ContainsAnyWord(text, Triggers))
        {
            return null;
        }

        var brain = BotManager.PickListener(player, text, b => CanAnswer(b, player), ignoreReplyCooldown: true);

        if (brain?.Body is not { } bot || Parse(text, BotChat.IsNamed(text, bot.Name) ? bot.Name : null) is not { } question)
        {
            return null;
        }

        if (question.Kind == BotQuestionKind.Goal && !BotAddons.GoalsAnswered)
        {
            return null;
        }

        if (question.Kind == BotQuestionKind.Danger)
        {
            if (BotPlaces.TryFind(brain, bot, question.Name, out var place, true))
            {
                question = question with { Place = place };
            }
            else if (!question.SurelyPlace)
            {
                // "Is fishing dangerous?" is talk.
                return null;
            }
        }

        listener = brain;
        return question;
    }

    // Free to speak: not in a fight, dying or under an add-on's control, save for control on this very player's
    // behalf: their companion, or a bot that stands still over an offer to them.
    private static bool CanAnswer(BotBrain brain, PlayerMobile player) =>
        brain.BusyWith == null || !brain.InFight && brain.Body is { Alive: true, Combatant: null } &&
        (BotAddons.FollowsPlayer(brain, player) || BotAddons.WaitsOnPlayer(brain, player));

    // ---- The place last named ---------------------------------------------------------------

    private static readonly Dictionary<Serial, (BotPlace Place, long Until)> _named = new();

    /// <summary>A bot just told this player about a place: "take me there" means it for a short while.</summary>
    public static void NotePlace(Mobile player, BotPlace place)
    {
        if (_named.Count >= PlaceMax)
        {
            _named.Clear();
        }

        _named[player.Serial] = (place, Core.TickCount + PlaceMs);
    }

    public static bool TryGetNotedPlace(Mobile player, out BotPlace place)
    {
        place = default;

        if (player == null || !_named.TryGetValue(player.Serial, out var entry))
        {
            return false;
        }

        if (Core.TickCount - entry.Until >= 0)
        {
            _named.Remove(player.Serial);
            return false;
        }

        place = entry.Place;
        return true;
    }

    /// <summary>The player logged out, or a bot asked them about another place.</summary>
    public static void ForgetPlace(Mobile player)
    {
        if (player != null)
        {
            _named.Remove(player.Serial);
        }
    }

    /// <summary>Where a piece of news happened, for "take me there": the shop, the waypoint, or just the spot.</summary>
    public static BotPlace PlaceOf(BotBrain brain, BotNewsItem item)
    {
        if (item.Kind == BotNewsKind.ShopOpened && brain?.Body is { } bot && World.FindMobile((Serial)item.Subject) is { Name: { Length: > 0 } owner } &&
            BotAddons.FindPlace(brain, $"{owner.ToLowerInvariant()}'s shop") is { } shop && shop.Map == bot.Map)
        {
            return shop;
        }

        foreach (var wp in BotWaypoints.All)
        {
            if (wp.Location == item.At && wp.AppliesTo(item.Map) && !string.IsNullOrWhiteSpace(wp.Label))
            {
                var dungeon = wp.Kind.Equals("Dungeon", StringComparison.OrdinalIgnoreCase);
                return new BotPlace(wp.Label.Trim(), item.Map, wp.Location, dungeon ? 4 : 5, dungeon ? BotPlaceKind.Dungeon : BotPlaceKind.Spot);
            }
        }

        return new BotPlace("where it happened", item.Map, item.At, 5, BotPlaceKind.Spot);
    }

    // ---- Dungeons ----------------------------------------------------------------------------

    /// <summary>
    /// Every dungeon with an entrance waypoint on <paramref name="map"/>, rated against <paramref name="player"/>'s own
    /// power. The rating is of the creatures near the way in, not of the depths.
    /// </summary>
    public static List<BotDungeonView> Dungeons(PlayerMobile player, Map map)
    {
        var result = new List<BotDungeonView>();

        if (player == null || map == null || map == Map.Internal)
        {
            return result;
        }

        foreach (var wp in BotWaypoints.All)
        {
            if (wp.Kind.Equals("Dungeon", StringComparison.OrdinalIgnoreCase) && wp.AppliesTo(map) && !string.IsNullOrWhiteSpace(wp.Label))
            {
                result.Add(ViewOf(player, new BotPlace(wp.Label.Trim(), map, wp.Location, 4, BotPlaceKind.Dungeon)));
            }
        }

        return result;
    }

    /// <summary>This dungeon entrance as the player would find it.</summary>
    public static BotDungeonView ViewOf(PlayerMobile player, BotPlace dungeon)
    {
        var rated = dungeon.Kind == BotPlaceKind.Dungeon && BotDungeons.IsRated(BotDungeons.Get(dungeon.Map, dungeon.Location));

        return new BotDungeonView(
            dungeon, rated, rated ? BotDungeons.RatioFor(player, dungeon.Map, dungeon.Location) : 0, BotDanger.IsMarked(dungeon.Map, dungeon.Location)
        );
    }

    /// <summary>
    /// The dungeon that suits the player: rated below shardfolk.huntMaxDanger for them, with no deaths lately; the
    /// nearest that is some challenge, else the nearest. Null if none does.
    /// </summary>
    public static BotDungeonView? DungeonFor(PlayerMobile player, List<BotDungeonView> dungeons)
    {
        BotDungeonView? best = null;
        var bestDist = 0;
        var bestTame = false;

        foreach (var d in dungeons)
        {
            if (!d.Rated || d.Marked || d.Ratio >= BotConfig.HuntMaxDanger)
            {
                continue;
            }

            var tame = d.Ratio < BotConfig.HuntMaxDanger * 0.4;
            var dist = BotEconomy.Distance(player.Location, d.Place.Location);

            if (best == null || tame == bestTame && dist < bestDist || bestTame && !tame)
            {
                best = d;
                bestDist = dist;
                bestTame = tame;
            }
        }

        return best;
    }

    /// <summary>Folk have died lately at or near this place (<see cref="BotDanger"/>).</summary>
    public static bool DiedLately(BotPlace place) =>
        BotDanger.IsMarked(place.Map, place.Location) || BotDanger.NearestMarkedLabel(place.Map, place.Location, 40) != null ||
        BotNews.MurderNear(place.Map, place.Location, 40);

    // ---- Who sells it --------------------------------------------------------------------------

    private readonly record struct VendorKey(Map Map, int X, int Y, Type Type);

    // Vendor Zero = looked and found none.
    private static readonly Dictionary<VendorKey, (Serial Vendor, long Until)> _vendors = new();

    // Searches since start-up, for [BotStats.
    private static long _searches;
    private static long _cacheHits;
    private static double _searchTotalMs;
    private static double _searchWorstMs;

    /// <summary>
    /// Where this player can buy <paramref name="type"/>: the nearest NPC vendor with it in stock that will serve
    /// them, or a bot's shop if that is nearer (<see cref="IBotAddon.FindSeller"/>). False if none is known.
    /// </summary>
    public static bool TryFindSeller(BotBrain brain, PlayerMobile player, Type type, out BotPlace place)
    {
        place = default;
        var found = false;

        if (FindVendor(player, type) is { } vendor)
        {
            place = new BotPlace(NameOf(vendor), vendor.Map, vendor.Location, 3, BotPlaceKind.Npc);
            found = true;
        }

        if (BotAddons.FindSeller(brain, type) is { } shop && BotPlaces.Way(shop, player.Location, null) != null &&
            (!found || BotEconomy.Distance(player.Location, shop.Location) < BotEconomy.Distance(player.Location, place.Location)))
        {
            place = shop;
            found = true;
        }

        return found;
    }

    private static string NameOf(BaseVendor vendor)
    {
        var name = vendor.Name?.Trim();
        var title = vendor.Title?.Trim();
        return string.IsNullOrEmpty(name) ? string.IsNullOrEmpty(title) ? "a shopkeeper" : title : string.IsNullOrEmpty(title) ? name : $"{name} {title}";
    }

    internal static BaseVendor FindVendor(PlayerMobile player, Type type)
    {
        var map = player?.Map;

        if (map == null || map == Map.Internal || type == null)
        {
            return null;
        }

        var now = Core.TickCount;
        var key = new VendorKey(map, player.X / VendorCell, player.Y / VendorCell, type);

        if (_vendors.TryGetValue(key, out var known) && now - known.Until < 0)
        {
            if (known.Vendor == Serial.Zero)
            {
                _cacheHits++;
                return null;
            }

            if (World.FindMobile(known.Vendor) is BaseVendor { Deleted: false } v && v.Map == map && Sells(v, player, type))
            {
                _cacheHits++;
                return v;
            }
        }

        var start = Stopwatch.GetTimestamp();

        // Most goods are sold in the next town: the wide search only when they are not.
        var vendor = Search(player, map, type, BotConfig.VendorSearchRange) ?? Search(player, map, type, BotConfig.MaxWorkDistance * 2);
        var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        _searches++;
        _searchTotalMs += ms;
        _searchWorstMs = Math.Max(_searchWorstMs, ms);

        if (_vendors.Count >= VendorCacheMax)
        {
            foreach (var (old, entry) in _vendors)
            {
                if (now - entry.Until >= 0)
                {
                    _vendors.Remove(old);
                }
            }

            if (_vendors.Count >= VendorCacheMax)
            {
                _vendors.Clear();
            }
        }

        _vendors[key] = (vendor?.Serial ?? Serial.Zero, now + VendorCacheMs);
        return vendor;
    }

    private static BaseVendor Search(PlayerMobile player, Map map, Type type, int range)
    {
        BaseVendor best = null;
        var bestDist = int.MaxValue;

        foreach (var v in map.GetMobilesInRange<BaseVendor>(player.Location, range))
        {
            var d = BotEconomy.Distance(player.Location, v.Location);

            if (d < bestDist && Sells(v, player, type) && BotPlaces.CanDirect(map, player.Location, v.Location))
            {
                best = v;
                bestDist = d;
            }
        }

        return best;
    }

    private static bool Sells(BaseVendor v, PlayerMobile player, Type type) =>
        !v.Deleted && v.IsActiveSeller && v.CheckVendorAccess(player) && BotEconomy.NpcPriceAt(v, type) > 0;

    internal static string SearchStatsLine() =>
        $"Vendor searches for players: {_searches} made ({_cacheHits} from memory), avg {(_searches > 0 ? _searchTotalMs / _searches : 0):F2} ms, slowest {_searchWorstMs:F2} ms";

    // ---- What it goes for ----------------------------------------------------------------------

    /// <summary>
    /// For one <paramref name="type"/>: what the cheapest NPC shop charges, the most one pays (0 = none buys it), and what it goes
    /// for between bots and players, if an add-on keeps such a price (<see cref="IBotAddon.GoingPrice"/>).
    /// </summary>
    public static bool TryGetPrices(Type type, out int charge, out int pay, out int? going)
    {
        pay = 0;
        going = null;

        if (type == null || !BotPrices.TryGetNpcPrice(type, out charge) || charge <= 0)
        {
            charge = 0;
            return false;
        }

        BotPrices.TryGetNpcBuyPrice(type, out pay);
        going = BotAddons.GoingPrice(type);
        return true;
    }

    // ---- The clock ------------------------------------------------------------------------------

    /// <summary>"evening": the time of day on the bots' clock.</summary>
    public static string TimeOfDay => BotRhythm.TimeOfDay(BotRhythm.HourNow());

    /// <summary>"about 9 in the evening" while the daily rhythm runs, else null: without it bots keep no hours.</summary>
    public static string Hour => BotConfig.DailyRhythm ? $"about {HourWords((int)Math.Round(BotRhythm.HourNow()) % 24)}" : null;

    /// <summary>"8 in the evening", when most are about; null with the daily rhythm off.</summary>
    public static string PeakHour => BotConfig.DailyRhythm ? HourWords(BotConfig.RhythmPeakHour) : null;

    internal static string HourWords(int hour)
    {
        if (hour is 0 or 12)
        {
            return hour == 0 ? "midnight" : "noon";
        }

        var part = BotRhythm.TimeOfDay(hour) switch
        {
            "early morning"          => "in the morning",
            "night" when hour < 5    => "in the morning",
            "night"                  => "at night",
            var other                => $"in the {other}"
        };

        return $"{(hour > 12 ? hour - 12 : hour)} {part}";
    }

    internal static void ClearForTests()
    {
        _vendors.Clear();
        _named.Clear();
    }

    internal static int RememberedSearches => _vendors.Count;
}
