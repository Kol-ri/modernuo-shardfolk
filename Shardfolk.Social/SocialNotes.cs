// =====================================================================================
//  Shardfolk.Social / SocialNotes.cs
//
//  The text side of the social memory: note lines, the prompt line about a speaker, the
//  summary line of folded notes and greetings. Facts only: every line comes from a note,
//  a count or a date, never from a guess. Pure string work on plain data.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Text;

namespace Server.Shardfolk;

public static class SocialNotes
{
    /// <summary>Cuts <paramref name="text"/> to <see cref="SocialNote.MaxText"/> characters, at a space where it can.</summary>
    public static string Clip(string text)
    {
        text = (text ?? "").ReplaceLineEndings(" ").Trim();

        if (text.Length <= SocialNote.MaxText)
        {
            return text;
        }

        var cut = text.LastIndexOf(' ', SocialNote.MaxText - 1);
        return (cut > 40 ? text[..cut] : text[..SocialNote.MaxText]).TrimEnd(',', ';', ' ');
    }

    /// <summary>
    /// Adds a note to <paramref name="pair"/>: the same fact as its newest note only counts up;
    /// past <paramref name="limit"/> notes the least important, then oldest, goes.
    /// </summary>
    public static void AddTo(SocialPair pair, SocialNoteKind kind, string text, string place, DateTime at, int limit)
    {
        text = Clip(text);
        var notes = pair.Notes;

        if (notes.Count > 0 && notes[^1] is { } last && last.Kind == kind && last.Text == text && last.Place == place)
        {
            last.Count++;
            last.At = at;
            return;
        }

        notes.Add(new SocialNote { At = at, Kind = kind, Text = text, Place = place });

        while (notes.Count > limit)
        {
            notes.RemoveAt(WeakestIndex(notes));
        }
    }

    /// <summary>The least important note, the oldest among equals.</summary>
    public static int WeakestIndex(List<SocialNote> notes)
    {
        var weakest = 0;

        for (var i = 1; i < notes.Count; i++)
        {
            if (SocialNote.KeepRank(notes[i].Kind) < SocialNote.KeepRank(notes[weakest].Kind))
            {
                weakest = i;
            }
        }

        return weakest;
    }

    /// <summary>Up to <paramref name="max"/> notes, most important first, newest first among equals.</summary>
    public static List<SocialNote> Best(List<SocialNote> notes, int max)
    {
        var list = new List<SocialNote>(notes);
        list.Sort((a, b) =>
            SocialNote.Importance(b.Kind) != SocialNote.Importance(a.Kind)
                ? SocialNote.Importance(b.Kind) - SocialNote.Importance(a.Kind)
                : b.At.CompareTo(a.At)
        );

        if (list.Count > max)
        {
            list.RemoveRange(max, list.Count - max);
        }

        return list;
    }

    /// <summary>"bought a katana from their vendor (3 times), Minoc, 4 Dec".</summary>
    public static string Line(SocialNote n, DateTime now)
    {
        using var sb = ValueStringBuilder.Create(128);
        sb.Append(n.Text);

        if (n.Count > 1)
        {
            sb.Append($" ({Times(n.Count)})");
        }

        if (!string.IsNullOrEmpty(n.Place))
        {
            sb.Append($", {n.Place}");
        }

        sb.Append($", {Date(n.At, now)}");
        return sb.ToString();
    }

    /// <summary>"2 Dec", or "2 Dec 2025" for another year.</summary>
    public static string Date(DateTime at, DateTime now) => at.Year == now.Year ? at.ToString("d MMM") : at.ToString("d MMM yyyy");

    public static string Times(int n) =>
        n switch
        {
            1 => "once",
            2 => "twice",
            _ => $"{n} times"
        };

    /// <summary>"earlier: traded 3 times, partied twice, since Mar 2026", or null.</summary>
    public static string Summary(SocialFolded f)
    {
        if (f == null || f.IsEmpty)
        {
            return null;
        }

        var parts = new List<string>(11);
        Part(parts, f.Met, "met");
        Part(parts, f.Traded, "traded");
        Part(parts, f.Partied, "partied");
        Part(parts, f.FoughtBeside, "fought side by side");
        Part(parts, f.Helped, "helped you");
        Part(parts, f.GaveGold, "gave you gold");
        Part(parts, f.Healed, "healed you");
        Part(parts, f.Resurrected, "brought you back to life");
        Part(parts, f.Insulted, "insulted you");
        Part(parts, f.AttackedBy, "attacked you");
        Part(parts, f.Killed, "killed you");

        var since = f.Since is { } s ? $" since {s:MMM yyyy}" : "";
        return $"earlier: {string.Join(", ", parts)}{since}";
    }

    private static void Part(List<string> parts, int n, string what)
    {
        if (n > 0)
        {
            parts.Add($"{what} {Times(n)}");
        }
    }

    /// <summary>
    /// The prompt line about <paramref name="pair"/>'s player: "About Kolri (talked 9 times,
    /// earlier: ...): note; note; note." Notes are separated by "; " so BotPrompt can drop them
    /// one at a time from the end (the least important come last). With a <paramref name="standing"/> it says
    /// whom the bot counts a friend or holds a grudge against.
    /// </summary>
    public static string PromptLine(SocialPair pair, int maxNotes, DateTime now, int? standing = null)
    {
        using var sb = ValueStringBuilder.Create(512);
        var known = BotStanding.IsFriend(standing) ? "whom you count a friend" :
            BotStanding.IsGrudge(standing) ? "against whom you hold a grudge" : "whom you know";
        sb.Append($"About {pair.PlayerName}, {known}");

        var head = new List<string>(2);

        if (pair.Talks > 0)
        {
            head.Add($"talked {Times(pair.Talks)}");
        }

        if (Summary(pair.Folded) is { } summary)
        {
            head.Add(summary);
        }

        if (head.Count > 0)
        {
            sb.Append($" ({string.Join(", ", head)})");
        }

        var notes = Best(pair.Notes, maxNotes);

        if (notes.Count == 0)
        {
            sb.Append('.');
            return sb.ToString();
        }

        sb.Append(": ");

        for (var i = 0; i < notes.Count; i++)
        {
            if (i > 0)
            {
                sb.Append("; ");
            }

            sb.Append(Line(notes[i], now));
        }

        sb.Append('.');
        return sb.ToString();
    }

    /// <summary>
    /// A greeting that remembers the player: warm for a friend, cold for one it holds a grudge against, else
    /// from the most important note. Null to leave it to the core.
    /// </summary>
    public static string Greeting(SocialPair pair, int? standing = null)
    {
        if (pair == null || string.IsNullOrEmpty(pair.PlayerName))
        {
            return null;
        }

        var first = FirstName(pair.PlayerName);

        if (BotStanding.IsFriend(standing))
        {
            string[] warm = [$"{first}, my friend! Good to see you.", $"Hail {first}! Always a pleasure.", $"{first}! Come here, friend, how are you?"];
            return warm[Utility.Random(warm.Length)];
        }

        if (BotStanding.IsGrudge(standing))
        {
            string[] cold = [$"You again, {first}. Keep your distance.", $"{first}. I remember you.", $"Oh. It's {first}."];
            return cold[Utility.Random(cold.Length)];
        }

        // With a standing, an old blow it has got over is not thrown in the player's face.
        var notes = standing == null ? pair.Notes : pair.Notes.FindAll(n => !SocialNote.IsHostile(n.Kind) && n.Kind != SocialNoteKind.Insulted);
        var best = Best(notes, 1);
        var kind = best.Count > 0 ? best[0].Kind : SocialNoteKind.Met;

        string[] lines = kind switch
        {
            SocialNoteKind.AttackedBy or SocialNoteKind.Killed or SocialNoteKind.Insulted =>
                [$"You again, {first}. Keep your distance.", $"{first}. I remember you."],
            SocialNoteKind.Helped or SocialNoteKind.Resurrected or SocialNoteKind.Healed or SocialNoteKind.GaveGold =>
                [$"{first}! Thanks again for the help.", $"Hail {first}, I owe you one."],
            SocialNoteKind.Partied or SocialNoteKind.FoughtBeside =>
                [$"Hail {first}! Good to see you again.", $"{first}! Up for another trip?"],
            SocialNoteKind.Traded       => [$"Hail {first}! Still selling at your vendor?", $"Hey {first}, good trading with you."],
            _ when pair.Talks > 0       => [$"Hail {first}, good to see you again.", $"Hey {first}!"],
            _                           => null
        };

        return lines?[Utility.Random(lines.Length)];
    }

    public static string FirstName(string name)
    {
        name = (name ?? "").Trim();
        var space = name.IndexOf(' ');
        return space > 0 ? name[..space] : name;
    }
}
