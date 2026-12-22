// =====================================================================================
//  Shardfolk.Social / SocialInsults.cs
//
//  Is this line an insult to the bot it is said to? A short list of words (and
//  shardfolk.social.insultWords), taken as an insult only when it is aimed: "you idiot",
//  "you're a fool", "Bob, idiot", not "that idiot attacked me" or "I'm such an idiot".
//  When in doubt it is none. Pure string work.
// =====================================================================================

using System;
using System.Collections.Generic;

namespace Server.Shardfolk;

public static class SocialInsults
{
    private static readonly string[][] Insults = Build();

    // Words that may stand between "you" and the insult.
    private static readonly string[] Between =
    {
        "a", "an", "the", "are", "such", "real", "right", "complete", "total", "utter", "absolute", "bloody", "damn", "damned",
        "fucking", "stupid", "dumb", "little", "big", "old", "ugly", "filthy", "worthless", "useless", "just", "really", "so"
    };

    private static readonly string[] You = { "you", "you're", "youre", "ur", "u", "ya", "thou" };

    private static string[][] Build()
    {
        var words = new List<string>
        {
            "idiot", "moron", "imbecile", "fool", "dimwit", "halfwit", "scum", "coward", "loser", "stupid", "worthless", "pathetic",
            "bastard", "bitch", "asshole", "arsehole", "dumbass", "jackass", "dickhead", "prick", "cunt", "wanker", "fuck you", "screw you"
        };

        foreach (var extra in SocialConfig.InsultWords.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            words.Add(extra);
        }

        var all = new List<string[]>(words.Count);

        foreach (var word in words)
        {
            var parts = Words(word);

            if (parts.Count > 0)
            {
                all.Add(parts.ToArray());
            }
        }

        return all.ToArray();
    }

    /// <summary>True if <paramref name="text"/>, said to a bot called <paramref name="botName"/>, insults it.</summary>
    public static bool IsInsult(string text, string botName)
    {
        var words = Words(text);
        RemoveName(words, botName);

        for (var i = 0; i < words.Count; i++)
        {
            foreach (var insult in Insults)
            {
                if (Matches(words, i, insult) && IsAimed(words, i, insult))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsAimed(List<string> words, int at, string[] insult)
    {
        var end = at + insult.Length;

        // "fuck you" says whom it means; so does "idiot" with "you" right after, at the end of the line.
        if (insult[^1] == "you" || end == words.Count - 1 && words[end] == "you")
        {
            return at == 0 || words[at - 1] is "oh" or "well" or "just" or "and" or "so";
        }

        var bare = true;
        var i = at - 1;

        while (i >= 0 && Array.IndexOf(Between, words[i]) >= 0)
        {
            bare &= words[i] is not ("a" or "an" or "the" or "are");
            i--;
        }

        if (i >= 0)
        {
            // "did you fool the guards?" is a question about a deed.
            return Array.IndexOf(You, words[i]) >= 0 &&
                   !(i == at - 1 && i > 0 && words[i - 1] is "did" or "can" or "could" or "do" or "would" or "will");
        }

        // Nothing before it: the whole line is the insult ("idiot!", "stupid fool"), else it is about someone.
        return bare && end == words.Count;
    }

    private static bool Matches(List<string> words, int at, string[] insult)
    {
        if (at + insult.Length > words.Count)
        {
            return false;
        }

        for (var i = 0; i < insult.Length; i++)
        {
            if (words[at + i] != insult[i])
            {
                return false;
            }
        }

        return true;
    }

    // Lower case, letters, digits and apostrophes only.
    private static List<string> Words(string text)
    {
        var words = new List<string>();
        var span = (text ?? "").AsSpan();
        var start = -1;

        for (var i = 0; i <= span.Length; i++)
        {
            if (i < span.Length && (char.IsLetterOrDigit(span[i]) || span[i] is '\'' or '\u2019'))
            {
                start = start < 0 ? i : start;
            }
            else if (start >= 0)
            {
                words.Add(span[start..i].ToString().Replace('\u2019', '\'').ToLowerInvariant());
                start = -1;
            }
        }

        return words;
    }

    // "Bob, you idiot", "you idiot Bob": the name says whom, not what.
    private static void RemoveName(List<string> words, string botName)
    {
        foreach (var part in Words(botName))
        {
            words.Remove(part);
        }

        // "hey idiot".
        if (words.Count > 0 && words[0] is "hey" or "oi" or "hail" or "hello")
        {
            words.RemoveAt(0);
        }
    }
}
