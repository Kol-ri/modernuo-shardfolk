// =====================================================================================
//  BotPrompt.cs
// -------------------------------------------------------------------------------------
//  The LLM system prompt. Stable parts first, so the LLM server (KoboldCpp) can reuse the
//  cached prefix: the world note and the rules are the same for every bot, the persona and
//  job the same for one bot; the place, activity and memory change and come last, and the
//  add-ons' text (IBotAddon.PromptExtra) last of all. The chat history goes as separate
//  messages (BotChatHistory), not in here.
//
//  Add-on text for the stable part (IBotAddon.PromptStable, a personality) follows the persona.
//  The whole prompt stays under MaxChars (about 350 tokens at 4 characters a token): add-on
//  text goes first (each from its end, one "; "-separated piece at a time), then memory notes,
//  oldest first, then the extras of the context line, and the stable add-on text last of all.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Text;

namespace Server.Shardfolk;

public static class BotPrompt
{
    public const int MaxChars = 1400;

    public const string Rules =
        "Reply with ONE short in-character chat line (under 15 words). No quotation marks, no actions in asterisks, " +
        "no emojis. Write only the words you say aloud, in first person; never describe what you or anyone else does " +
        "(no nods, walks or gestures), not even in first person (no 'I nod' or 'I turn toward'). " +
        "Never say you are an AI or a bot. Never describe the game from outside.";

    private const string TalkedWith = "Talked with ";

    /// <summary>Everything the prompt says, as plain strings (captured on the game thread).</summary>
    public sealed class Parts
    {
        public string WorldNote = "";
        public string Name = "";
        public string Persona = "";
        public string Job = "";
        public string TimeOfDay;
        public string Place;
        public string NearWaypoint;
        public string Activity;
        public string Sells;
        public string Wants;
        public string Lately;
        public IReadOnlyList<string> Memory = Array.Empty<string>();

        /// <summary>Add-on text for the stable part (IBotAddon.PromptStable), right after the persona and trade.</summary>
        public IReadOnlyList<string> Stable = Array.Empty<string>();

        /// <summary>Add-on text, one entry per add-on, each on its own line at the end.</summary>
        public IReadOnlyList<string> Extra = Array.Empty<string>();
    }

    /// <summary>The system prompt for <paramref name="p"/>, at most <paramref name="maxChars"/> long where trimming allows.</summary>
    public static string Build(Parts p, int maxChars = MaxChars)
    {
        var memory = CompactMemory(p.Memory, p.Lately);
        var sells = p.Sells;
        var wants = p.Wants;
        var near = p.NearWaypoint;
        var lately = p.Lately;
        var extra = new List<string>();
        var stable = new List<string>();

        foreach (var s in p.Stable ?? Array.Empty<string>())
        {
            if (!string.IsNullOrWhiteSpace(s))
            {
                stable.Add(s.Trim());
            }
        }

        foreach (var e in p.Extra ?? Array.Empty<string>())
        {
            if (!string.IsNullOrWhiteSpace(e))
            {
                extra.Add(e.Trim());
            }
        }

        while (true)
        {
            var text = Compose(p, stable, memory, near, sells, wants, lately, extra);

            if (text.Length <= maxChars)
            {
                return text;
            }

            if (extra.Count > 0)
            {
                TrimLastExtra(extra);
            }
            else if (memory.Count > 0)
            {
                memory.RemoveAt(0);
            }
            else if (lately != null)
            {
                lately = null;
            }
            else if (sells != null || wants != null)
            {
                sells = wants = null;
            }
            else if (near != null)
            {
                near = null;
            }
            else if (stable.Count > 0)
            {
                stable.RemoveAt(stable.Count - 1);
            }
            else
            {
                return text;
            }
        }
    }

    /// <summary>Drops the last "; "-separated piece of the last extra, or the whole entry if it has one piece.</summary>
    private static void TrimLastExtra(List<string> extra)
    {
        var last = extra[^1];
        var cut = last.LastIndexOf("; ", StringComparison.Ordinal);

        if (cut > 0)
        {
            extra[^1] = last[..cut].TrimEnd() + ".";
        }
        else
        {
            extra.RemoveAt(extra.Count - 1);
        }
    }

    private static string Compose(Parts p, List<string> stable, List<string> memory, string near, string sells, string wants, string lately, List<string> extra)
    {
        using var sb = ValueStringBuilder.Create(1024);

        if (!string.IsNullOrWhiteSpace(p.WorldNote))
        {
            sb.Append(p.WorldNote.Trim());
            sb.Append(' ');
        }

        sb.Append(Rules);
        sb.Append($" You are {p.Name}, a player in the online game Ultima Online.");

        if (!string.IsNullOrWhiteSpace(p.Persona))
        {
            sb.Append(' ');
            sb.Append(p.Persona.Trim());
        }

        sb.Append($" Your trade is {p.Job}.");

        foreach (var s in stable)
        {
            sb.Append(' ');
            sb.Append(s);
        }

        sb.Append("\nNow: ");
        sb.Append(p.TimeOfDay ?? "day");
        sb.Append($", at {p.Place ?? "an unknown place"}");

        if (near != null)
        {
            sb.Append($" near {near}");
        }

        if (p.Activity != null)
        {
            sb.Append($", {p.Activity}");
        }

        sb.Append('.');

        if (sells != null && wants != null)
        {
            sb.Append($" You sell {sells} and want {wants}.");
        }
        else if (sells != null)
        {
            sb.Append($" You sell {sells}.");
        }
        else if (wants != null)
        {
            sb.Append($" You want {wants}.");
        }

        if (lately != null)
        {
            sb.Append($" Lately: {lately}.");
        }

        if (memory.Count > 0)
        {
            sb.Append(" You remember: ");

            for (var i = 0; i < memory.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append("; ");
                }

                sb.Append(memory[i]);
            }

            sb.Append('.');
        }

        foreach (var e in extra)
        {
            sb.Append('\n');
            sb.Append(e);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Memory notes for the prompt, oldest first: "Talked with X." notes merged into one
    /// "talked with A, B" entry (at the place of the newest of them), repeats and the note
    /// already shown as Lately dropped, end punctuation trimmed. bots.json is not changed.
    /// </summary>
    public static List<string> CompactMemory(IReadOnlyList<string> notes, string lately)
    {
        var result = new List<string>();
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var talkedAt = -1;

        if (notes == null)
        {
            return result;
        }

        foreach (var raw in notes)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var note = raw.Trim().TrimEnd('.');

            if (note.StartsWith(TalkedWith, StringComparison.OrdinalIgnoreCase))
            {
                var name = note[TalkedWith.Length..].Trim();
                names.Remove(name);
                names.Add(name);
                talkedAt = result.Count;
                continue;
            }

            if (lately != null && DeathSummary(raw) == lately || !seen.Add(note))
            {
                continue;
            }

            result.Add(note);
        }

        if (names.Count > 0)
        {
            result.Insert(Math.Min(talkedAt, result.Count), $"talked with {string.Join(", ", names)}");
        }

        return result;
    }

    /// <summary>"killed by a troll at Britain Mine" from a BotDanger death note, else null.</summary>
    public static string DeathSummary(string note)
    {
        if (note == null || !note.StartsWith("Was killed by ", StringComparison.Ordinal))
        {
            return null;
        }

        var text = note["Was ".Length..].Trim();
        var cut = text.IndexOf(" and had to be resurrected", StringComparison.Ordinal);
        return (cut > 0 ? text[..cut] : text).TrimEnd('.');
    }

    /// <summary>The newest death note as a "Lately" summary, or null.</summary>
    public static string LatestDeath(IReadOnlyList<string> notes)
    {
        for (var i = (notes?.Count ?? 0) - 1; i >= 0; i--)
        {
            if (DeathSummary(notes[i]) is { } s)
            {
                return s;
            }
        }

        return null;
    }

    /// <summary>"WoodenBox" -> "wooden box".</summary>
    public static string Words(string typeName)
    {
        if (string.IsNullOrEmpty(typeName))
        {
            return typeName;
        }

        using var sb = ValueStringBuilder.Create(typeName.Length + 8);

        for (var i = 0; i < typeName.Length; i++)
        {
            var c = typeName[i];

            if (i > 0 && char.IsUpper(c) && !char.IsUpper(typeName[i - 1]))
            {
                sb.Append(' ');
            }

            sb.Append(char.ToLowerInvariant(c));
        }

        return sb.ToString();
    }
}
