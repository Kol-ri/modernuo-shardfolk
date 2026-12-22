// =====================================================================================
//  Shardfolk / BotPromises.cs
//
//  Does a chat line agree to a deed: to follow, come along, wait, lead the way or fetch
//  something? A model words that in endless ways ("yes, yes, I can show you the way", "happy to
//  take you there", "shall I walk you over?"), so the words are read, not a list of sentences:
//  a deed ("show you the way") with the speaker before it ("I", "let me") and nothing but
//  willing words between ("can", "gladly", "be happy to"). Any other word there ends it, so
//  "I can't take you", "the guard will show you the way" and "I once led you" are plain talk.
//  Pure string work, any thread. BotLlm.IsPromise uses it next to its fixed phrases.
// =====================================================================================

using System;

namespace Server.Shardfolk;

public static class BotPromises
{
    // Done while following or waiting for the player.
    private static readonly string[] FollowDeeds =
    {
        "follow you", "follow along", "following you", "come with you", "coming with you", "come along", "coming along", "go with you", "going with you",
        "walk with you", "tag along", "join you", "accompany you", "stay with you", "be right behind you", "right behind you",
        "wait here", "wait right here", "wait there", "wait for you", "wait for ye", "wait until you", "wait till you", "stay here", "stay right here", "stay put", "hold here"
    };

    // Done while leading the player somewhere.
    private static readonly string[] LeadDeeds =
    {
        "show you the way", "show you there", "show you to", "show you where", "show you how to get", "show ye the way", "take you", "taking you", "take ye",
        "lead you", "leading you", "lead ye", "lead the way", "leading the way", "lead on", "guide you", "guiding you", "guide ye", "walk you", "walking you",
        "bring you to", "bring you there", "bringing you to", "escort you", "escorting you"
    };

    // Never done for a player.
    private static readonly string[] FetchDeeds =
    {
        "fetch you", "fetch it", "fetch that", "fetch one", "fetch them", "fetch some for you", "get you", "getting you", "get it for you", "get that for you",
        "get one for you", "get some for you", "bring you", "bringing you", "bring it to you", "go get it", "grab you", "be right back"
    };

    // "I might take you up on that" leads nowhere.
    private const string UpOn = " up on";

    // The speaker: a deed after one of these, with only Willing words between, is a promise.
    private static readonly string[] Speakers = { "i", "i'll", "i'd", "i'm", "ill", "im", "i've", "me", "we", "we'll", "we're", "lemme" };

    private static readonly string[] Willing =
    {
        "can", "could", "will", "shall", "would", "may", "might", "be", "am", "are", "do", "love", "like", "want", "have", "got", "need", "going", "gonna", "to", "let",
        "happy", "glad", "gladly", "happily", "pleased", "delighted", "willing", "ready", "able", "honored", "honoured", "free", "just", "surely", "certainly",
        "definitely", "of", "course", "always", "also", "even", "well", "better", "best", "then", "now", "quickly", "try", "go", "come", "and", "think", "guess", "suppose",
        "personally", "myself", "probably", "sure", "yes", "yeah", "aye", "ok", "okay", "alright", "right"
    };

    // Said to be followed, when that is the whole sentence or clause.
    private static readonly string[] LeadWhole =
    {
        "this way", "right this way", "this way then", "this way friend", "stay close", "stay close to me", "stay close friend", "keep up", "keep up then", "walk with me", "stick with me",
        "after me", "come along", "come along then"
    };

    // A clause that says yes to whatever was asked.
    private static readonly string[] WillDo = { "will do", "consider it done", "be right back" };

    /// <summary>
    /// True if <paramref name="line"/> agrees to a deed that is not going on: <paramref name="following"/> =
    /// the bot is following or waiting for the listener, <paramref name="leading"/> = it is leading them.
    /// </summary>
    public static bool Agrees(ReadOnlySpan<char> line, bool following, bool leading)
    {
        // Whole sentences ("I can, of course, take you there"), then the clauses in them ("the bank, happy to show you the way").
        return AnyPart(line, ".!?;:", following, leading) || AnyPart(line, ".!?;:,", following, leading);
    }

    private static bool AnyPart(ReadOnlySpan<char> line, ReadOnlySpan<char> enders, bool following, bool leading)
    {
        while (!line.IsEmpty)
        {
            var end = line.IndexOfAny(enders);
            var t = BotIntent.Normalize((end < 0 ? line : line[..end]).ToString());
            line = end < 0 ? default : line[(end + 1)..];

            if (t.Length == 0)
            {
                continue;
            }

            if (Array.IndexOf(WillDo, t) >= 0 || !leading && (Array.IndexOf(LeadWhole, t) >= 0 || HasPromised(t, LeadDeeds) || HasPromised(t, FetchDeeds)) ||
                !following && !leading && HasPromised(t, FollowDeeds))
            {
                return true;
            }

            // Leading, "I'll bring you there" is true; "I'll fetch it" still is not.
            if (leading && !HasPromised(t, LeadDeeds) && HasPromised(t, FetchDeeds))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasPromised(string clause, string[] deeds)
    {
        foreach (var deed in deeds)
        {
            for (var at = clause.IndexOf(deed, StringComparison.Ordinal); at >= 0; at = clause.IndexOf(deed, at + 1, StringComparison.Ordinal))
            {
                var end = at + deed.Length;

                if ((at == 0 || clause[at - 1] == ' ') && (end == clause.Length || clause[end] == ' ') &&
                    !clause.AsSpan(end).StartsWith(UpOn, StringComparison.Ordinal) && IsSpeakers(clause.AsSpan(0, at)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // Walks back over willing words to the speaker. With no speaker, a clause of willing words alone
    // ("happy to", "can") still means the bot; a bare deed ("show you the way?") is only an echo.
    private static bool IsSpeakers(ReadOnlySpan<char> before)
    {
        before = before.TrimEnd(' ');

        if (before.IsEmpty)
        {
            return false;
        }

        while (!before.IsEmpty)
        {
            var space = before.LastIndexOf(' ');
            var word = before[(space + 1)..];

            if (Has(Speakers, word))
            {
                return true;
            }

            if (!Has(Willing, word))
            {
                return false;
            }

            before = space < 0 ? default : before[..space];
        }

        return true;
    }

    private static bool Has(string[] words, ReadOnlySpan<char> word)
    {
        foreach (var w in words)
        {
            if (word.SequenceEqual(w))
            {
                return true;
            }
        }

        return false;
    }
}
