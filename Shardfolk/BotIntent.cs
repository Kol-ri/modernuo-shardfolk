// =====================================================================================
//  Shardfolk / BotIntent.cs
//
//  What a player asks of a bot, read by rules from one spoken line: "Bob, could you follow me
//  please?" is Follow, "take me to the bank" is Guide to "bank", "sell me 50 boards" is Buy
//  50 "boards". Whole words only, and the request must START the line once the bot's name and
//  polite words are taken off, so "I will wait here for Ann" or "don't follow me" are not
//  requests. Pure string work, no game state. In the core because Parties reads looser
//  companion orders with it, also in party chat, and add-ons cannot name each other.
// =====================================================================================

using System;
using System.Collections.Generic;

namespace Server.Shardfolk;

public static class BotIntent
{
    /// <summary>Longer lines are talk, not requests.</summary>
    public const int MaxLength = 120;

    // A line with none of these words is no request: checked before anything is allocated.
    private static readonly string[] Triggers =
    {
        "follow", "come", "walk", "accompany", "take", "show", "lead", "guide", "bring", "wait", "stay", "stand", "hold",
        "leave", "go", "shoo", "get", "buzz", "bother", "back", "sell", "buy", "party", "join", "hunt", "hunting", "group",
        "team", "doing", "up", "working", "stop", "wyd", "move", "mind", "nevermind", "nvm", "far enough", "the way",
        "find it", "fight", "adventure", "adventuring", "busy", "what is it you", "where", "wheres", "looking", "trying to find", "need to find",
        "which way", "how do i find", "how can i find", "directions to"
    };

    // Taken off the start of a line, again and again, before the request is read.
    private static readonly string[] Openers =
    {
        "hey", "hi", "hello", "hail", "ok", "okay", "so", "now", "well", "then", "alright", "please", "pls", "plz", "just",
        "can you", "could you", "would you", "will you", "can u", "could u", "would u", "will u", "do you want to",
        "do you wanna", "would you like to", "you want to", "you wanna", "want to", "wanna", "care to", "i want you to", "i need you to",
        "i'd like you to", "id like you to", "how about you", "why don't you", "why dont you", "let's", "lets", "let us", "kindly", "quickly"
    };

    private static readonly string[] Closers =
    {
        "please", "pls", "plz", "now", "thanks", "thank you", "thx", "ok", "okay", "will you", "would you", "can you", "could you",
        "friend", "mate", "then", "right now", "for me", "if you can", "if you could", "if you don't mind", "if you dont mind", "quickly"
    };

    private static readonly string[] FollowStarts =
    {
        "follow me", "come with me", "come along", "walk with me", "accompany me", "stay with me", "stay close to me", "follow us", "come with us"
    };

    // With a place after them.
    private static readonly string[] GuideStarts =
    {
        "take me to", "take us to", "show me the way to", "show us the way to", "show me to", "show me how to get to", "show me where to find",
        "lead me to", "lead us to", "lead the way to", "guide me to", "guide us to", "bring me to", "bring us to", "walk me to", "escort me to"
    };

    // The whole request, or with "there" after them: guide, but where to?
    private static readonly string[] GuideWhole =
    {
        "show me the way", "show us the way", "lead the way", "lead me", "guide me", "take me there", "lead me there", "guide me there", "show me the way there"
    };

    // Asking for a place without asking to be taken: a guide too, if the bot knows the place (BotRequest.Question).
    // A longer phrase goes before the one it starts with.
    private static readonly string[] AskStarts =
    {
        "i'm looking for", "im looking for", "i am looking for", "we're looking for", "we are looking for", "looking for", "i'm trying to find", "im trying to find",
        "i am trying to find", "i need to find", "i need to get to", "i want to get to", "i'm trying to get to", "im trying to get to",
        "where's", "wheres", "where is", "where can i find", "where do i find", "where could i find", "where might i find",
        "do you know where", "you know where", "tell me where", "show me where",
        "do you know the way to", "you know the way to", "tell me the way to", "what's the way to", "whats the way to", "what is the way to",
        "how do i get to", "how can i get to", "how do we get to", "how would i get to", "how to get to", "tell me how to get to", "do you know how to get to",
        "how do i find", "how can i find", "which way to", "which way is", "which way do i go to", "which way do i go for", "directions to", "show me", "show us"
    };

    // Added to such a line, before or after it, they ask to be taken: "I'm looking for the bank, can you take me?"
    private static readonly string[] TakeMe =
    {
        "take me there", "take me", "take us there", "take us", "lead me there", "lead me", "lead us there", "lead the way", "guide me there", "guide me",
        "show me the way there", "show me the way", "show us the way", "show me where it is", "show me where", "show me there", "show me", "walk me there", "bring me there"
    };

    private static readonly string[] TakeMeOpeners = { "can you", "could you", "would you", "will you", "can u", "could u", "please", "pls", "and", "so", "maybe" };

    // More small talk around such a line.
    private static readonly string[] AskClosers =
    {
        "do you know where it is", "do you know where that is", "do you know the way", "do you know it", "do you know", "can you help me", "can you help", "could you help me",
        "could you help", "any idea", "any ideas", "from here", "around here", "round here", "near here", "nearby", "here", "is", "at"
    };

    private static readonly string[] WaitStarts =
    {
        "wait here", "wait right here", "wait there", "wait for me", "wait for us", "stay here", "stay right here", "stay there", "stay put",
        "hold here", "hold there", "hold still", "stand here", "stand still", "wait until", "wait till"
    };

    private static readonly string[] WaitWhole =
    {
        "wait", "stay", "wait a moment", "wait a minute", "wait a bit", "wait a sec", "wait a second", "wait up", "don't move", "dont move",
        "don't go anywhere", "dont go anywhere"
    };

    private static readonly string[] GoAwayStarts =
    {
        "go away", "leave me alone", "leave us alone", "leave me be", "go bother", "stop bothering", "get lost", "get away from me",
        "get out of my way", "get out of my face"
    };

    private static readonly string[] GoAwayWhole = { "shoo", "buzz off", "back off", "go elsewhere", "stay away", "stay away from me", "go somewhere else" };

    private static readonly string[] ReleaseWhole =
    {
        "stop following me", "stop following", "don't follow me", "dont follow me", "stop waiting", "you can go", "you may go", "you can stop", "stop",
        "never mind", "nevermind", "nvm", "that's far enough", "thats far enough", "you can leave", "no need to wait", "don't wait", "dont wait",
        "don't wait for me", "dont wait for me", "i know the way", "i can find it myself", "stop here", "off you go"
    };

    private static readonly string[] PartyStarts =
    {
        "party up", "join my party", "join our party", "join the party", "party with me", "come hunt", "come hunting", "come and hunt", "hunt with me",
        "go hunting", "go hunt", "hunt together", "go on a hunt", "come adventuring", "go adventuring", "adventure with me", "group up", "team up",
        "fight with me", "come fight with me", "join me on a hunt", "join me hunting", "join me for a hunt"
    };

    private static readonly string[] PartyWhole = { "join me", "hunt", "party" };

    private static readonly string[] HuntWords = { "hunt", "hunting", "adventuring", "slay", "slaying" };

    private static readonly string[] DoingStarts =
    {
        "what are you doing", "what are u doing", "what r u doing", "what you doing", "what're you doing", "what are you up to", "what you up to", "whatcha doing",
        "whatcha up to", "what are you working on", "what are you busy with", "what is it you're doing", "what is it you do", "wyd"
    };

    // What may follow a DoingStarts phrase: anything else ("tomorrow", "with my sword") is another question.
    private static readonly string[] DoingRest =
    {
        "", "here", "there", "right now", "today", "at the moment", "over here", "over there", "out here", "in here", "exactly", "all the way out here",
        "these days", "currently"
    };

    private static readonly string[] BuyStarts =
    {
        "sell me", "sell us", "i want to buy", "i wanna buy", "i'd like to buy", "id like to buy", "i would like to buy", "i need to buy", "can i buy",
        "could i buy", "may i buy", "let me buy", "i'll buy", "ill buy", "i will buy"
    };

    private static readonly string[] SellStarts =
    {
        "buy", "can i sell you", "could i sell you", "may i sell you", "let me sell you", "i want to sell you", "i wanna sell you", "i'd like to sell you",
        "id like to sell you", "i would like to sell you", "i'll sell you", "ill sell you", "i can sell you", "take these off my hands"
    };

    private static readonly string[] ItemFillers = { "some", "any", "of", "my", "your", "the", "these", "those", "more", "a few", "a couple of", "a stack of", "a pile of", "all", "a bit of" };

    private static readonly string[] ItemClosers = { "from me", "from you", "off me", "off you", "to me", "to you", "of yours", "of mine", "today" };

    // Goods named by one of these are nothing a rule can read ("buy it", "buy me a drink", "i want to buy you a drink").
    private static readonly string[] NoItemStarts = { "it", "them", "that", "this", "me", "you", "us", "him", "her", "one", "something", "anything", "everything", "stuff" };

    private static readonly Dictionary<string, int> NumberWords = new()
    {
        ["a"] = 1, ["an"] = 1, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7, ["eight"] = 8,
        ["nine"] = 9, ["ten"] = 10, ["dozen"] = 12, ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40, ["fifty"] = 50, ["hundred"] = 100
    };

    /// <summary>True if the line may be a request or a release. No allocation: most lines end here.</summary>
    public static bool MayAsk(string text) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= MaxLength && BotChat.ContainsAnyWord(text, Triggers);

    /// <summary>
    /// The request in <paramref name="text"/>, or null. <paramref name="botName"/> is the bot's name if
    /// the line names it (<see cref="BotChat.IsNamed"/>), else null: it is taken out first.
    /// </summary>
    public static BotRequest Parse(string text, string botName)
    {
        if (!MayAsk(text))
        {
            return null;
        }

        var t = Strip(text, botName);

        if (t.Length == 0)
        {
            return null;
        }

        if (Starts(t, DoingStarts, out var rest))
        {
            return Array.IndexOf(DoingRest, rest) >= 0 ? new BotRequest(BotRequestKind.WhatAreYouDoing, text) : null;
        }

        if (Starts(t, GuideStarts, out rest))
        {
            return new BotRequest(BotRequestKind.Guide, text, BotPlaces.CleanName(rest));
        }

        if (Array.IndexOf(GuideWhole, t) >= 0)
        {
            return new BotRequest(BotRequestKind.Guide, text, "");
        }

        if (AskedPlace(text, t) is { } asked)
        {
            return asked;
        }

        if (Array.IndexOf(PartyWhole, t) >= 0 || Starts(t, PartyStarts, out _))
        {
            return new BotRequest(BotRequestKind.PartyUp, text);
        }

        if (Starts(t, FollowStarts, out rest))
        {
            return new BotRequest(BotChat.ContainsAnyWord(rest, HuntWords) ? BotRequestKind.PartyUp : BotRequestKind.Follow, text);
        }

        if (Array.IndexOf(GoAwayWhole, t) >= 0 || Starts(t, GoAwayStarts, out _))
        {
            return new BotRequest(BotRequestKind.GoAway, text);
        }

        if (Array.IndexOf(WaitWhole, t) >= 0 || Starts(t, WaitStarts, out _))
        {
            return new BotRequest(BotRequestKind.Wait, text);
        }

        if (Starts(t, BuyStarts, out rest))
        {
            return Goods(BotRequestKind.Buy, text, rest);
        }

        return Starts(t, SellStarts, out rest) ? Goods(BotRequestKind.Sell, text, rest) : null;
    }

    /// <summary>"stop following me", "you can go", "never mind": ends what the bot is doing for this player.</summary>
    public static bool IsRelease(string text, string botName) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= MaxLength && Array.IndexOf(ReleaseWhole, Strip(text, botName)) >= 0;

    /// <summary>A bare amount, the answer to "How many?": "50", "50 please", "a dozen", "make it 20". 0 = not one.</summary>
    public static int ParseAmount(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 40)
        {
            return 0;
        }

        var amount = 0;

        foreach (var word in Strip(text, null).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (TryNumber(word, out var n))
            {
                // "a dozen", "two hundred": the first only counts the second.
                if (amount != 0 && word is not ("dozen" or "hundred"))
                {
                    return 0;
                }

                amount = Times(amount, n);
            }
            else if (word is not ("make" or "it" or "about" or "just" or "maybe" or "i'll" or "take" or "have" or "of" or "them" or "only" or "say"))
            {
                return 0;
            }
        }

        return amount;
    }

    /// <summary>
    /// Lower case, straight apostrophes, punctuation as single spaces, the bot's name out (once) and the
    /// polite words off both ends.
    /// </summary>
    internal static string Strip(string text, string botName)
    {
        var t = Normalize(text);

        if (!string.IsNullOrWhiteSpace(botName))
        {
            var name = Normalize(botName);
            var space = name.IndexOf(' ');

            if (!TryCut(ref t, name) && space > 0)
            {
                TryCut(ref t, name[..space]);
            }
        }

        bool cut;

        do
        {
            cut = false;

            foreach (var opener in Openers)
            {
                // The opener alone is not a request, but "stop" or "party" after it is: only cut before a word.
                if (t.Length > opener.Length && t[opener.Length] == ' ' && t.StartsWith(opener, StringComparison.Ordinal))
                {
                    t = t[(opener.Length + 1)..];
                    cut = true;
                }
            }

            foreach (var closer in Closers)
            {
                if (t.Length > closer.Length && t[^(closer.Length + 1)] == ' ' && t.EndsWith(closer, StringComparison.Ordinal))
                {
                    t = t[..^(closer.Length + 1)];
                    cut = true;
                }
            }
        }
        while (cut);

        return t;
    }

    internal static string Normalize(string text)
    {
        Span<char> buffer = text.Length <= 256 ? stackalloc char[text.Length] : new char[text.Length];
        var n = 0;

        for (var i = 0; i < text.Length; i++)
        {
            var c = char.ToLowerInvariant(text[i]);

            // "1,200" is one number.
            if (c == ',' && i > 0 && i + 1 < text.Length && char.IsAsciiDigit(text[i - 1]) && char.IsAsciiDigit(text[i + 1]))
            {
                continue;
            }

            if (c is '\u2018' or '\u2019')
            {
                c = '\'';
            }

            if (char.IsLetterOrDigit(c) || c == '\'')
            {
                buffer[n++] = c;
            }
            else if (n > 0 && buffer[n - 1] != ' ')
            {
                buffer[n++] = ' ';
            }
        }

        return new string(buffer[..n].TrimEnd(' '));
    }

    // Takes the first whole-word name out of the line.
    private static bool TryCut(ref string t, string name)
    {
        for (var at = t.IndexOf(name, StringComparison.Ordinal); at >= 0; at = t.IndexOf(name, at + 1, StringComparison.Ordinal))
        {
            var end = at + name.Length;

            if ((at == 0 || t[at - 1] == ' ') && (end == t.Length || t[end] == ' '))
            {
                t = $"{t.AsSpan(0, at).TrimEnd()} {t.AsSpan(end).TrimStart()}".Trim();
                return true;
            }
        }

        return false;
    }

    // Does the line start with one of these, as whole words? The rest is what follows it.
    private static bool Starts(string t, string[] phrases, out string rest)
    {
        foreach (var phrase in phrases)
        {
            if (t.StartsWith(phrase, StringComparison.Ordinal) && (t.Length == phrase.Length || t[phrase.Length] == ' '))
            {
                rest = t[phrase.Length..].Trim();
                return true;
            }
        }

        rest = "";
        return false;
    }

    // "where's the bank", "I'm looking for the bank, can you take me?", "take me there, I'm looking for the bank".
    private static BotRequest AskedPlace(string text, string t)
    {
        var take = false;

        if (Starts(t, TakeMe, out var after) && Starts(after, AskStarts, out _))
        {
            take = true;
            t = after;
        }

        if (!Starts(t, AskStarts, out var place))
        {
            return null;
        }

        bool cut;

        do
        {
            cut = false;

            if (TryCutEnd(ref place, TakeMe))
            {
                take = cut = true;

                while (TryCutEnd(ref place, TakeMeOpeners))
                {
                }
            }

            cut |= TryCutEnd(ref place, AskClosers);
        }
        while (cut);

        // "do you know where the way to the bank is"
        foreach (var way in WayTo)
        {
            if (place.StartsWith(way, StringComparison.Ordinal))
            {
                place = place[way.Length..];
                break;
            }
        }

        var name = BotPlaces.CleanName(place);
        return name.Length == 0 && !take ? null : new BotRequest(BotRequestKind.Guide, text, name) { Question = !take };
    }

    private static readonly string[] WayTo = { "the way to ", "a way to ", "way to ", "the road to " };

    // Takes one of these off the end, if whole words and not all there is.
    private static bool TryCutEnd(ref string t, string[] ends)
    {
        foreach (var end in ends)
        {
            if (t.Length > end.Length && t[^(end.Length + 1)] == ' ' && t.EndsWith(end, StringComparison.Ordinal))
            {
                t = t[..^(end.Length + 1)];
                return true;
            }
        }

        return false;
    }

    private static bool TryNumber(string word, out int n) =>
        NumberWords.TryGetValue(word, out n) || int.TryParse(word, out n) && n > 0;

    // "two" then "hundred"; no amount before counts as one. Capped, whatever a player types.
    private static int Times(int amount, int n) => (int)Math.Min((long)Math.Max(1, amount) * n, 1_000_000);

    private static BotRequest Goods(BotRequestKind kind, string text, string item)
    {
        var amount = 0;
        bool cut;

        if (Starts(item, NoItemStarts, out _))
        {
            return null;
        }

        // "50 boards for 200 gold": the price is the seller's to name, and 200 is no amount.
        var price = item.IndexOf(" for ", StringComparison.Ordinal);

        if (price > 0 && price + 5 < item.Length && char.IsAsciiDigit(item[price + 5]))
        {
            item = item[..price];
        }

        do
        {
            cut = false;

            foreach (var filler in ItemFillers)
            {
                if (item.Length > filler.Length && item[filler.Length] == ' ' && item.StartsWith(filler, StringComparison.Ordinal))
                {
                    item = item[(filler.Length + 1)..];
                    cut = true;
                }
            }

            foreach (var closer in ItemClosers)
            {
                if (item.Length > closer.Length && item[^(closer.Length + 1)] == ' ' && item.EndsWith(closer, StringComparison.Ordinal))
                {
                    item = item[..^(closer.Length + 1)];
                    cut = true;
                }
            }

            var space = item.IndexOf(' ');

            if (space > 0 && TryNumber(item[..space], out var n) && (amount == 0 || item[..space] is "dozen" or "hundred"))
            {
                amount = Times(amount, n);
                item = item[(space + 1)..];
                cut = true;
            }

            // "sell me boards 50"
            space = item.LastIndexOf(' ');

            if (amount == 0 && space > 0 && int.TryParse(item.AsSpan(space + 1), out n) && n > 0)
            {
                amount = n;
                item = item[..space];
                cut = true;
            }
        }
        while (cut);

        return item.Length < 2 || Starts(item, NoItemStarts, out _) ? null : new BotRequest(kind, text, Item: item, Amount: amount);
    }
}
