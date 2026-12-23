// =====================================================================================
//  Shardfolk / BotReply.cs
//
//  The Shardfolk commands send their replies through BotReply.Send, which sends exactly
//  what Mobile.SendMessage sends. While the [Bots panel runs a command for one staff member
//  (BotReply.Capture), the lines sent to that mobile are also kept, so the panel can show
//  the command's result at the top when it reopens. Mobile.SendMessage writes straight to
//  the client and has no hook, hence this wrapper. Outside a capture nothing is kept and
//  nothing is allocated beyond what SendMessage does.
//
//  On a test shard, lines in the normal colour that contain one of the texts of
//  shardfolk.statsHighlight are sent in yellow.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Buffers;

namespace Server.Shardfolk;

public static class BotReply
{
    /// <summary>Lines kept per capture: the last ones, which the panel shows.</summary>
    public const int MaxLines = 5;

    private static Mobile _captureFor;
    private static int _total;
    private static readonly List<(int Hue, string Text)> _lines = new();

    /// <summary>Mobile.SendMessage's own colour.</summary>
    internal const int NormalHue = 0x3B2;

    internal const int HighlightHue = 0x35;

    /// <summary>Does this line contain one of the texts of shardfolk.statsHighlight?</summary>
    internal static bool IsHighlighted(ReadOnlySpan<char> text)
    {
        foreach (var wanted in BotConfig.StatsHighlight)
        {
            if (text.Contains(wanted, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // A line with a colour of its own (red, green) keeps it.
    private static int HueOf(int hue, ReadOnlySpan<char> text) => hue == NormalHue && IsHighlighted(text) ? HighlightHue : hue;

    public static void Send(Mobile m, ReadOnlySpan<char> text) => Send(m, NormalHue, text);

    public static void Send(Mobile m, int hue, ReadOnlySpan<char> text)
    {
        hue = HueOf(hue, text);
        m.SendMessage(hue, text);
        Keep(m, hue, text);
    }

    public static void Send(Mobile m, ref RawInterpolatedStringHandler text) => Send(m, NormalHue, ref text);

    public static void Send(Mobile m, int hue, ref RawInterpolatedStringHandler text)
    {
        hue = HueOf(hue, text.Text);
        m.SendMessage(hue, text.Text);
        Keep(m, hue, text.Text);
        text.Clear();
    }

    private static void Keep(Mobile m, int hue, ReadOnlySpan<char> text)
    {
        if (_captureFor == null || m != _captureFor)
        {
            return;
        }

        _total++;

        if (_lines.Count == MaxLines)
        {
            _lines.RemoveAt(0);
        }

        _lines.Add((hue, text.ToString()));
    }

    /// <summary>
    /// Runs <paramref name="action"/> and returns the last lines (at most <see cref="MaxLines"/>)
    /// it sent to <paramref name="m"/> through BotReply, and how many it sent in all. Game loop
    /// only; not re-entrant.
    /// </summary>
    public static (List<(int Hue, string Text)> Lines, int Total) Capture(Mobile m, Action action)
    {
        _lines.Clear();
        _total = 0;
        _captureFor = m;

        try
        {
            action();
        }
        finally
        {
            _captureFor = null;
        }

        var result = new List<(int, string)>(_lines);
        _lines.Clear();
        return (result, _total);
    }
}
