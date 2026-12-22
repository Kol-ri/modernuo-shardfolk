// =====================================================================================
//  Shardfolk / BotChat.cs
//
//  Text checks for bot chat: is a bot named in a line, does a line contain a word or
//  phrase, and what kind of line is it (greeting, thanks, ...). Pure string work with no
//  allocations and no game state, so it is safe from any thread (BotLlm uses it off the
//  game loop).
// =====================================================================================

using System;
using System.Collections.Generic;

namespace Server.Shardfolk;

/// <summary>What a heard line is about, for picking a canned reply.</summary>
public enum ChatTopic
{
    General,
    Greeting,
    Thanks,
    Farewell,
    Trade,
    Question,
}

public static class BotChat
{
    private static readonly string[] GreetingWords =
        {
            "hi", "hello", "hail", "hey", "greetings", "gm", "good morning", "good evening",
            "hai", "hiya", "heya", "howdy", "ahoy"
        };

    private static readonly string[] ThanksWords = { "thanks", "thank", "ty", "thx" };

    private static readonly string[] FarewellWords = { "bye", "farewell", "cya", "later", "gn" };

    private static readonly string[] TradeWords = { "wts", "wtb", "buy", "sell", "selling", "buying", "price", "gold" };

    // First names that are also ordinary English words ("I will go" must not call Will). Such a
    // name only counts when the line is addressed to it (see IsAddressed). Includes the common
    // words among BotNames' MaleFirst/FemaleFirst; a shard's own bots may have others.
    // Read-only after construction, so lookups are safe from any thread.
    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> PlainWordNames =
        new HashSet<string>(
            [
                "will", "rose", "mark", "bill", "pat", "grace", "hope", "joy", "faith", "may",
                "june", "april", "august", "rob", "sue", "frank", "art", "jack", "ray", "dawn",
                "rich", "chase", "hunter", "robin", "holly", "ivy", "reed", "ash", "wren", "willow",
                "rowan", "sable", "finn", "brant", "amber", "angel", "autumn", "summer", "bell",
                "brook", "cliff", "crystal", "daisy", "dean", "drew", "earl", "gale", "glen",
                "heather", "iris", "jade", "lily", "max", "miles", "nick", "olive", "pearl",
                "penny", "sage", "sandy", "skip", "sky", "stone", "violet", "wade", "warren", "briar",
                "fern", "hazel", "merle", "zinnia", "bryony", "piers"
            ],
            StringComparer.OrdinalIgnoreCase
        ).GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>True if <paramref name="firstName"/> is also an ordinary word, so it names a bot only when addressed.</summary>
    internal static bool IsPlainWordName(string firstName) => PlainWordNames.Contains(firstName);

    /// <summary>
    /// True if <paramref name="botName"/>, or its first name (up to the first space), is in
    /// <paramref name="text"/> as a whole word: "thanks" does not name Hank, and "Bob" names
    /// "Bob Ironhand". Case-insensitive. A first name that is also a common word (Will, Rose,
    /// Willow, ...) names the bot only where the line is addressed to it: "hail Will", "Will,"
    /// or "... Will?" do, "I will go" does not. A full name ("Will Cooper") names it anywhere.
    /// </summary>
    public static bool IsNamed(string text, string botName)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(botName))
        {
            return false;
        }

        var name = botName.AsSpan().Trim();
        var space = name.IndexOf(' ');

        if (space > 0)
        {
            if (ContainsWord(text, name))
            {
                return true;
            }

            name = name[..space];
        }

        return PlainWordNames.Contains(name) ? IsAddressed(text, name) : ContainsWord(text, name);
    }

    /// <summary>
    /// True if <paramref name="word"/> (a word or a phrase) occurs in <paramref name="text"/>
    /// with no letter or digit directly before or after it. Case-insensitive.
    /// </summary>
    public static bool ContainsWord(ReadOnlySpan<char> text, ReadOnlySpan<char> word) => IndexOfWord(text, word, 0) >= 0;

    /// <summary>Where the first whole-word <paramref name="word"/> at or after <paramref name="offset"/> starts, or -1.</summary>
    private static int IndexOfWord(ReadOnlySpan<char> text, ReadOnlySpan<char> word, int offset)
    {
        if (word.IsEmpty)
        {
            return -1;
        }

        while (offset <= text.Length - word.Length)
        {
            var index = text[offset..].IndexOf(word, StringComparison.OrdinalIgnoreCase);

            if (index < 0)
            {
                return -1;
            }

            var start = offset + index;
            var end = start + word.Length;

            if ((start == 0 || !char.IsLetterOrDigit(text[start - 1])) &&
                (end == text.Length || !char.IsLetterOrDigit(text[end])))
            {
                return start;
            }

            offset = start + 1;
        }

        return -1;
    }

    /// <summary>
    /// True if the line speaks to <paramref name="name"/>: the whole line is the name (end
    /// punctuation aside), or the name occurs as a whole word followed by , : ! or ?, or after a
    /// greeting, thanks or farewell word, or "@". A name that merely ends the line does not count:
    /// "I know what I will." is not addressed to Will.
    /// </summary>
    private static bool IsAddressed(ReadOnlySpan<char> text, ReadOnlySpan<char> name)
    {
        if (text.Trim().TrimEnd(".!?,:; ").Equals(name, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var start = IndexOfWord(text, name, 0);

        while (start >= 0)
        {
            if (IsAddressedAfter(text[(start + name.Length)..]) || IsAddressedBefore(text[..start]))
            {
                return true;
            }

            start = IndexOfWord(text, name, start + 1);
        }

        return false;
    }

    private static bool IsAddressedAfter(ReadOnlySpan<char> rest)
    {
        rest = rest.TrimStart();
        return !rest.IsEmpty && rest[0] is ',' or ':' or '!' or '?';
    }

    private static bool IsAddressedBefore(ReadOnlySpan<char> head)
    {
        head = head.TrimEnd();

        if (head.EndsWith('@'))
        {
            return true;
        }

        head = head.TrimEnd(", ");

        return EndsWithAnyWord(head, GreetingWords) || EndsWithAnyWord(head, ThanksWords) ||
               EndsWithAnyWord(head, FarewellWords);
    }

    private static bool EndsWithAnyWord(ReadOnlySpan<char> text, string[] words)
    {
        for (var i = 0; i < words.Length; i++)
        {
            var word = words[i];

            if (text.EndsWith(word, StringComparison.OrdinalIgnoreCase) &&
                (text.Length == word.Length || !char.IsLetterOrDigit(text[^(word.Length + 1)])))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True if any of <paramref name="words"/> is in <paramref name="text"/> as a whole word or phrase.</summary>
    public static bool ContainsAnyWord(ReadOnlySpan<char> text, string[] words)
    {
        for (var i = 0; i < words.Length; i++)
        {
            if (ContainsWord(text, words[i]))
            {
                return true;
            }
        }

        return false;
    }

    // Things a player asks a bot to do that no core rule acts on. Answered with canned lines, such a
    // line gets a polite no (BotLineKind.Decline), never a general line that could sound like a yes.
    private static readonly string[] RequestPhrases =
    {
        "follow me", "come with me", "come here", "wait here", "wait for me", "stay here", "sell me", "give me",
        "hunt with me", "come hunt", "lead the way", "show me the way", "take me to", "take me there", "can you take me", "could you take me", "lead me", "meet me", "dance for me",
        "party up", "join my party", "join me"
    };

    /// <summary>True if <paramref name="text"/> asks the bot to do something ("follow me", "sell me some ore", "wait here").</summary>
    public static bool IsRequest(ReadOnlySpan<char> text) => ContainsAnyWord(text, RequestPhrases);

    /// <summary>The kind of line <paramref name="text"/> is, checked in this order: greeting, thanks, farewell, trade, question.</summary>
    public static ChatTopic Classify(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return ChatTopic.General;
        }

        if (ContainsAnyWord(text, GreetingWords))
        {
            return ChatTopic.Greeting;
        }

        if (ContainsAnyWord(text, ThanksWords))
        {
            return ChatTopic.Thanks;
        }

        if (ContainsAnyWord(text, FarewellWords))
        {
            return ChatTopic.Farewell;
        }

        if (ContainsAnyWord(text, TradeWords))
        {
            return ChatTopic.Trade;
        }

        return text.AsSpan().TrimEnd().EndsWith("?") ? ChatTopic.Question : ChatTopic.General;
    }

    /// <summary>True if two lines are the same, ignoring case, spaces and end punctuation.</summary>
    public static bool SameLine(string a, string b) =>
        a != null && b != null &&
        a.AsSpan().Trim().TrimEnd(".!? ").Equals(b.AsSpan().Trim().TrimEnd(".!? "), StringComparison.OrdinalIgnoreCase);
}
