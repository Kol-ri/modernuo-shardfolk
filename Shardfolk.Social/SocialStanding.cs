// =====================================================================================
//  Shardfolk.Social / SocialStanding.cs
//
//  How much a bot likes one player, -100 to 100: a small record kept with their pair, not
//  worked out from the notes. Each deed is worth points that halve every
//  standingHalfLifeDays from its own date. Halving has no memory: the sum of many deeds,
//  each fading from its own day, is one number fading at the same rate. So one number per
//  kind of deed holds the whole history, however the notes are merged, folded or dropped,
//  and knows its cap; a staff reset is a record of zeros.
//
//  A pair from before the record existed starts from an estimate: its notes (and folded
//  counts) played through the same rules in the order they happened.
//
//  Plain data and arithmetic: used on the game loop and on the social.db writer thread.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using Server.Text;

namespace Server.Shardfolk;

/// <summary>A deed that moves a player's standing. The number is its slot in the stored record: add at the end only.</summary>
public enum StandingDeed
{
    Talked,
    Traded,
    Partied,
    GaveGold,
    FoughtBeside,

    /// <summary>Healed or resurrected.</summary>
    Healed,

    Helped,
    Insulted,
    Attacked,
    Killed
}

public sealed class SocialStanding
{
    private const int Slots = (int)StandingDeed.Killed + 1;
    private const int FormatVersion = 1;

    // Points in the record are as of _at.
    private readonly double[] _points = new double[Slots];
    private DateTime _at;

    // The UTC day (days since 1970) the two running totals are for.
    private int _day;
    private double _gainedToday;
    private double _giftsToday;

    /// <summary>When this player last killed the bot, or null.</summary>
    public DateTime? KilledAt { get; private set; }

    /// <summary>Points for one deed and its cap (0 = none). Gifts: per whole 100 gold.</summary>
    public static (int Points, int Cap) Worth(StandingDeed deed) =>
        deed switch
        {
            StandingDeed.Talked       => (1, 5),
            StandingDeed.Traded       => (4, 12),
            StandingDeed.Partied      => (10, 12),
            StandingDeed.GaveGold     => (2, 20),
            StandingDeed.FoughtBeside => (8, 24),
            StandingDeed.Healed       => (12, 24),
            StandingDeed.Helped       => (15, 45),
            StandingDeed.Insulted     => (-8, -40),
            StandingDeed.Attacked     => (-30, 0),
            StandingDeed.Killed       => (-50, 0),
            _                         => (0, 0)
        };

    private static int DayOf(DateTime at) => (int)Math.Floor((at - DateTime.UnixEpoch).TotalDays);

    private static double Fade(TimeSpan passed) =>
        passed <= TimeSpan.Zero ? 1 : Math.Pow(0.5, passed.TotalDays / SocialConfig.StandingHalfLifeDays);

    /// <summary>
    /// Counts one deed done at <paramref name="at"/>. A gain stops at its kind's cap, the day's limit and,
    /// for a gift of <paramref name="gold"/>, the day's gift limit; losses have no daily limit.
    /// </summary>
    public void Add(StandingDeed deed, DateTime at, int gold = 0)
    {
        MoveTo(at);

        var (points, cap) = Worth(deed);
        double change = deed == StandingDeed.GaveGold ? points * (Math.Max(0, gold) / 100) : points;
        ref var slot = ref _points[(int)deed];

        if (change < 0)
        {
            slot = cap < 0 ? Math.Max(cap, slot + change) : slot + change;

            if (deed == StandingDeed.Killed)
            {
                KilledAt = at;
            }

            return;
        }

        var today = DayOf(at);

        if (today > _day)
        {
            _day = today;
            _gainedToday = 0;
            _giftsToday = 0;
        }

        change = Math.Min(change, Math.Min(cap - slot, SocialConfig.StandingGainPerDay - _gainedToday));

        if (deed == StandingDeed.GaveGold)
        {
            change = Math.Min(change, SocialConfig.GiftStandingPerDay - _giftsToday);
        }

        if (change <= 0)
        {
            return;
        }

        slot += change;
        _gainedToday += change;
        _giftsToday += deed == StandingDeed.GaveGold ? change : 0;
    }

    // Fades every number up to a time. A clock set back moves nothing.
    private void MoveTo(DateTime at)
    {
        if (at <= _at)
        {
            return;
        }

        var fade = Fade(at - _at);

        for (var i = 0; i < Slots; i++)
        {
            _points[i] *= fade;
        }

        _at = at;
    }

    /// <summary>The standing at <paramref name="now"/>, -100 to 100.</summary>
    public int Total(DateTime now)
    {
        var sum = 0.0;

        for (var i = 0; i < Slots; i++)
        {
            sum += _points[i];
        }

        return sum == 0 ? 0 : (int)Math.Round(Math.Clamp(sum * Fade(now - _at), -BotStanding.Max, BotStanding.Max));
    }

    /// <summary>What one kind of deed is worth at <paramref name="now"/> (staff, tests).</summary>
    public double Points(StandingDeed deed, DateTime now) => _points[(int)deed] * Fade(now - _at);

    public SocialStanding Copy()
    {
        var copy = new SocialStanding { _at = _at, _day = _day, _gainedToday = _gainedToday, _giftsToday = _giftsToday, KilledAt = KilledAt };
        _points.CopyTo(copy._points, 0);
        return copy;
    }

    // ---- Stored form -----------------------------------------------------------------

    /// <summary>"1|at|day|gained|gifts|killed at|points,...": one short line, the same in social.json and social.db.</summary>
    public string ToText()
    {
        var c = CultureInfo.InvariantCulture;
        using var sb = ValueStringBuilder.Create(160);
        sb.Append(string.Create(c, $"{FormatVersion}|{_at.Ticks}|{_day}|{_gainedToday:R}|{_giftsToday:R}|{KilledAt?.Ticks ?? 0}|"));

        for (var i = 0; i < Slots; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }

            sb.Append(_points[i].ToString("R", c));
        }

        return sb.ToString();
    }

    /// <summary>The record in <paramref name="text"/>, or null if there is none or it cannot be read (it is then estimated again).</summary>
    public static SocialStanding Parse(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var c = CultureInfo.InvariantCulture;
        var parts = text.Split('|');

        if (parts.Length != 7 || parts[0] != "1" || !TryTime(parts[1], out var at) || !int.TryParse(parts[2], c, out var day) ||
            !TryNumber(parts[3], out var gained) || !TryNumber(parts[4], out var gifts) || !TryTime(parts[5], out var killed))
        {
            return null;
        }

        var standing = new SocialStanding
        {
            _at = at, _day = day, _gainedToday = gained, _giftsToday = gifts, KilledAt = killed.Ticks == 0 ? null : killed
        };
        var points = parts[6].Split(',');

        for (var i = 0; i < Math.Min(points.Length, Slots); i++)
        {
            if (!TryNumber(points[i], out standing._points[i]))
            {
                return null;
            }
        }

        return standing;

        bool TryNumber(string s, out double value) => double.TryParse(s, NumberStyles.Float, c, out value) && double.IsFinite(value);

        bool TryTime(string s, out DateTime value)
        {
            var ok = long.TryParse(s, c, out var ticks) && ticks >= 0 && ticks <= DateTime.MaxValue.Ticks;
            value = new DateTime(ok ? ticks : 0, DateTimeKind.Utc);
            return ok;
        }
    }

    // ---- The estimate ------------------------------------------------------------------

    /// <summary>The deed a note stands for, or null (a first meeting).</summary>
    public static StandingDeed? DeedOf(SocialNoteKind kind) =>
        kind switch
        {
            SocialNoteKind.Traded                                  => StandingDeed.Traded,
            SocialNoteKind.Partied                                 => StandingDeed.Partied,
            SocialNoteKind.FoughtBeside                            => StandingDeed.FoughtBeside,
            SocialNoteKind.Helped                                  => StandingDeed.Helped,
            SocialNoteKind.AttackedBy                              => StandingDeed.Attacked,
            SocialNoteKind.Insulted                                => StandingDeed.Insulted,
            SocialNoteKind.GaveGold                                => StandingDeed.GaveGold,
            SocialNoteKind.Resurrected or SocialNoteKind.Healed    => StandingDeed.Healed,
            SocialNoteKind.Killed                                  => StandingDeed.Killed,
            _                                                      => null
        };

    // More of one kind than this adds nothing a cap or the scale's end would let through.
    private const int MostEstimated = 200;

    /// <summary>
    /// A first record for a pair that has none. Notes keep only the newest date of a repeated fact, and
    /// folded ones only the oldest, so a player who did much long ago may come out a little off.
    /// </summary>
    public static SocialStanding Estimate(IEnumerable<SocialNote> notes, SocialFolded folded, int talks, DateTime lastSeen)
    {
        var deeds = new List<(DateTime At, StandingDeed Deed, int Count, int Gold)>();

        void Deed(DateTime at, StandingDeed deed, int count, int gold = 0)
        {
            if (count > 0)
            {
                deeds.Add((at, deed, Math.Min(count, MostEstimated), gold));
            }
        }

        foreach (var n in notes)
        {
            if (DeedOf(n.Kind) is not { } deed)
            {
                continue;
            }

            // Before kills had a kind of their own they were attacks with this text.
            if (deed == StandingDeed.Attacked && IsKillText(n.Text))
            {
                Deed(n.At, StandingDeed.Killed, n.Count);
            }

            Deed(n.At, deed, n.Count, deed == StandingDeed.GaveGold ? GoldIn(n.Text) : 0);
        }

        if (folded is { IsEmpty: false })
        {
            var since = folded.Since ?? lastSeen;
            Deed(since, StandingDeed.Traded, folded.Traded);
            Deed(since, StandingDeed.Partied, folded.Partied);
            Deed(since, StandingDeed.FoughtBeside, folded.FoughtBeside);
            Deed(since, StandingDeed.Helped, folded.Helped);
            Deed(since, StandingDeed.Attacked, folded.AttackedBy);
            Deed(since, StandingDeed.Insulted, folded.Insulted);
            Deed(since, StandingDeed.GaveGold, folded.GaveGold, 100);
            Deed(since, StandingDeed.Healed, folded.Resurrected + folded.Healed);
            Deed(since, StandingDeed.Killed, folded.Killed);
        }

        Deed(lastSeen, StandingDeed.Talked, talks);
        deeds.Sort((a, b) => a.At.CompareTo(b.At));

        var standing = new SocialStanding();

        foreach (var (at, deed, count, gold) in deeds)
        {
            for (var i = 0; i < count; i++)
            {
                standing.Add(deed, at, gold);
            }
        }

        return standing;
    }

    internal static bool IsKillText(string text) => text is "they killed you" or "their pet killed you";

    // "they gave you 200 gold" -> 200.
    private static int GoldIn(string text)
    {
        foreach (var word in (text ?? "").Split(' '))
        {
            if (int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var gold))
            {
                return gold;
            }
        }

        return 0;
    }
}
