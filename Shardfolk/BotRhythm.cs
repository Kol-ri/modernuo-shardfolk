// =====================================================================================
//  BotRhythm.cs
// -------------------------------------------------------------------------------------
//  The daily rhythm (shardfolk.dailyRhythm): the share of each home facet's bots that is
//  online follows a smooth curve over the day, from rhythmLowPercent at rhythmLowHour up to
//  rhythmPeakPercent at rhythmPeakHour and back. Each bot has a play style (early, evening,
//  night) saved in its profile; its score for an hour says how much it wants to play then,
//  so the same bots are on at the same times. A 15-second tick asks the lowest-scoring
//  online bots to log out, or the highest-scoring offline bots to log in, a few at a time.
//
//  Only bots with a brain follow the rhythm (dormant bots over maxActive stay as they are).
//  Logging out and in is done by the brain (BotBrain.RequestLogout, TryLogin).
//  [BotRhythm on|off (Administrator, also the [Bots panel's Admin page) switches it until restart.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Commands;
using Server.Logging;
using Server.Regions;

namespace Server.Shardfolk;

public static class BotRhythm
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotRhythm));

    public const string Early = "early";
    public const string Evening = "evening";
    public const string Night = "night";

    private const int TickSeconds = 15;

    // At most 1 bot per this many on a facet changes per tick: about 24 a minute at 2,600 bots,
    // well above the curve's steepest hour, and it spreads a catch-up (after pauseWhenEmpty).
    private const int BotsPerMovePerTick = 400;

    // Rhythm off: the bots still logged out come back over about this many ticks (3 minutes).
    private const int BringBackTicks = 12;

    private static TimeZoneInfo _zone;
    private static bool _zoneRead;
    private static int _bringBackPerTick;

    // ---- The curve --------------------------------------------------------------------

    /// <summary>
    /// The online share (0-100) at <paramref name="hour"/> (0-24, fractional): a half cosine
    /// from <paramref name="lowPercent"/> at <paramref name="lowHour"/> up to
    /// <paramref name="peakPercent"/> at <paramref name="peakHour"/>, and another back down.
    /// </summary>
    public static double SharePercent(double hour, int lowPercent, int lowHour, int peakPercent, int peakHour)
    {
        var rise = ((peakHour - lowHour) % 24 + 24) % 24;

        if (rise == 0)
        {
            return peakPercent;
        }

        var fall = 24 - rise;
        var sinceLow = ((hour - lowHour) % 24 + 24) % 24;

        if (sinceLow <= rise)
        {
            return lowPercent + (peakPercent - lowPercent) * (1 - Math.Cos(Math.PI * sinceLow / rise)) / 2;
        }

        return peakPercent + (lowPercent - peakPercent) * (1 - Math.Cos(Math.PI * (sinceLow - rise) / fall)) / 2;
    }

    public static double SharePercentNow() =>
        SharePercent(HourNow(), BotConfig.RhythmLowPercent, BotConfig.RhythmLowHour, BotConfig.RhythmPeakPercent, BotConfig.RhythmPeakHour);

    // ---- Play styles ------------------------------------------------------------------

    // A fixed mix from the serial (30% early, 50% evening, 20% night), so the same bot always
    // gets the same style and a population gets the same mix.
    private static uint Hash(uint serial)
    {
        var h = serial * 2654435761u;
        h ^= h >> 15;
        h *= 2246822519u;
        h ^= h >> 13;
        return h;
    }

    public static string StyleFor(uint serial) => (Hash(serial) % 100) switch
    {
        < 30 => Early,
        < 80 => Evening,
        _    => Night
    };

    /// <summary>The hour a play style most wants to be on: early 5 hours after rhythmLowHour,
    /// evening at rhythmPeakHour, night 5 hours after it.</summary>
    public static int StylePeakHour(string style, int lowHour, int peakHour) => style switch
    {
        Early => (lowHour + 5) % 24,
        Night => (peakHour + 5) % 24,
        _     => peakHour
    };

    /// <summary>
    /// How much a bot wants to play at <paramref name="hour"/>: near its style's peak hour
    /// high, opposite it low, plus a fixed part from its serial so bots of one style do not
    /// all switch at once. Higher = online first.
    /// </summary>
    public static double Score(string style, uint serial, double hour, int lowHour, int peakHour)
    {
        var peak = StylePeakHour(style, lowHour, peakHour);
        var jitter = (Hash(serial ^ 0x5bd1e995u) % 1000) / 1000.0 * 0.6;
        return Math.Cos(2 * Math.PI * (hour - peak) / 24) + jitter;
    }

    internal static double ScoreNow(BotBrain brain, double hour) =>
        Score(brain.Profile.PlayStyle ?? StyleFor(brain.Profile.Serial), brain.Profile.Serial, hour, BotConfig.RhythmLowHour, BotConfig.RhythmPeakHour);

    /// <summary>Gives a profile without one its play style. True if it was missing.</summary>
    internal static bool AssignStyle(BotProfile profile)
    {
        if (profile.PlayStyle is Early or Evening or Night)
        {
            return false;
        }

        profile.PlayStyle = StyleFor(profile.Serial);
        return true;
    }

    // ---- The clock --------------------------------------------------------------------

    /// <summary>Now on the rhythmTimeZone clock (server local time if unset or unknown).</summary>
    public static DateTime Now()
    {
        if (!_zoneRead)
        {
            _zoneRead = true;
            var id = BotConfig.RhythmTimeZone?.Trim() ?? "";

            if (id.Length > 0)
            {
                try
                {
                    _zone = TimeZoneInfo.FindSystemTimeZoneById(id);
                }
                catch (Exception)
                {
                    logger.Warning("Shardfolk: unknown rhythmTimeZone '{Zone}'; using the server's local time", id);
                }
            }
        }

        return _zone == null ? DateTime.Now : TimeZoneInfo.ConvertTime(DateTime.UtcNow, _zone);
    }

    public static double HourNow()
    {
        var now = Now();
        return now.Hour + now.Minute / 60.0;
    }

    /// <summary>"morning", "evening", ... for the LLM prompt.</summary>
    public static string TimeOfDay(double hour) => hour switch
    {
        < 5  => "night",
        < 9  => "early morning",
        < 12 => "morning",
        < 17 => "afternoon",
        < 21 => "evening",
        _    => "night"
    };

    // ---- The tick ---------------------------------------------------------------------

    public static void Start() =>
        Timer.StartTimer(TimeSpan.FromSeconds(TickSeconds), TimeSpan.FromSeconds(TickSeconds), Tick);

    private static readonly Dictionary<string, List<BotBrain>> _byFacet = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<BotBrain> _pick = new();

    private static readonly List<BotBrain> _gone = new();

    // An offline bot does not think, so its own think never notices a deleted body ([remove, [Delete
    // on the internal map): forget it here, as a thinking bot forgets itself.
    internal static void ForgetDeletedOffline()
    {
        foreach (var brain in BotManager.AllBrains)
        {
            if (!brain.Profile.Online && brain.Body is not { Deleted: false })
            {
                _gone.Add(brain);
            }
        }

        foreach (var brain in _gone)
        {
            BotManager.ForgetDeletedBot(brain);
        }

        _gone.Clear();
    }

    internal static void Tick()
    {
        ForgetDeletedOffline();

        if (!BotConfig.DailyRhythm)
        {
            BringBack();
            return;
        }

        // A bring-back is over once the rhythm runs; the next one counts the offline bots afresh.
        _bringBackPerTick = 0;

        // Frozen while nobody is online; the first player in starts the catch-up, spread by the cap.
        if (BotConfig.PauseWhenEmpty && BotManager.PlayersOnline == 0)
        {
            return;
        }

        var hour = HourNow();
        var share = SharePercentNow() / 100.0;

        foreach (var list in _byFacet.Values)
        {
            list.Clear();
        }

        foreach (var brain in BotManager.AllBrains)
        {
            var facet = brain.Profile.HomeMap;

            if (!_byFacet.TryGetValue(facet, out var list))
            {
                _byFacet[facet] = list = new List<BotBrain>();
            }

            list.Add(brain);
        }

        foreach (var list in _byFacet.Values)
        {
            if (list.Count > 0)
            {
                Balance(list, share, hour);
            }
        }
    }

    private static void Balance(List<BotBrain> facet, double share, double hour)
    {
        var target = (int)Math.Round(share * facet.Count);
        var online = 0;

        foreach (var b in facet)
        {
            if (b.Profile.Online && !b.LogoutPending)
            {
                online++;
            }
        }

        var cap = Math.Max(1, facet.Count / BotsPerMovePerTick);

        if (online > target)
        {
            _pick.Clear();

            foreach (var b in facet)
            {
                if (b.Profile.Online && !b.LogoutPending && !b.IsControlled)
                {
                    _pick.Add(b);
                }
            }

            _pick.Sort((a, b) => ScoreNow(a, hour).CompareTo(ScoreNow(b, hour)));

            for (var i = 0; i < Math.Min(online - target, Math.Min(cap, _pick.Count)); i++)
            {
                _pick[i].RequestLogout();
            }

            return;
        }

        var wanted = Math.Min(target - online, cap);

        if (wanted <= 0)
        {
            return;
        }

        // Bots on their way out stay first, then the keenest offline ones come in.
        _pick.Clear();

        foreach (var b in facet)
        {
            if (b.LogoutPending || !b.Profile.Online)
            {
                _pick.Add(b);
            }
        }

        _pick.Sort((a, b) => ScoreNow(b, hour).CompareTo(ScoreNow(a, hour)));

        var tries = 0;

        foreach (var b in _pick)
        {
            if (wanted <= 0 || tries >= cap * 3)
            {
                break;
            }

            tries++;

            if (b.LogoutPending)
            {
                b.CancelLogout();
                wanted--;
            }
            else if (b.TryLogin())
            {
                wanted--;
            }
        }
    }

    /// <summary>Rhythm off: every logged-out bot comes back over about three minutes, and none leaves.</summary>
    private static void BringBack()
    {
        var offline = 0;

        foreach (var b in BotManager.AllBrains)
        {
            if (b.LogoutPending)
            {
                b.CancelLogout();
            }

            if (!b.Profile.Online)
            {
                offline++;
            }
        }

        if (offline == 0)
        {
            _bringBackPerTick = 0;
            return;
        }

        if (_bringBackPerTick == 0)
        {
            _bringBackPerTick = Math.Max(1, (offline + BringBackTicks - 1) / BringBackTicks);
            logger.Information("Shardfolk: dailyRhythm is off; bringing back {Count} logged-out bots", offline);
        }

        var left = _bringBackPerTick;
        _pick.Clear();

        foreach (var b in BotManager.AllBrains)
        {
            if (!b.Profile.Online)
            {
                _pick.Add(b);
            }
        }

        foreach (var b in _pick)
        {
            if (left <= 0)
            {
                break;
            }

            if (b.TryLogin())
            {
                left--;
            }
        }
    }

    // ---- Switching it at runtime ([BotRhythm, the [Bots panel) ----------------------------

    internal static int BringBackPerTickForTests => _bringBackPerTick;

    /// <summary>
    /// Turns the rhythm on or off until restart. Either way a bring-back in progress ends: off
    /// starts a fresh one on the next tick, on hands the bots to the curve, whose per-tick cap
    /// spreads the logouts. False if it already was in that state.
    /// </summary>
    internal static bool SetEnabled(bool on, Mobile by)
    {
        if (BotConfig.DailyRhythm == on)
        {
            return false;
        }

        BotConfig.DailyRhythm = on;
        _bringBackPerTick = 0;
        logger.Information(
            "Shardfolk: {Who} turned the daily rhythm {State} (until restart; shardfolk.dailyRhythm is {Setting})",
            by?.Name ?? "the server", on ? "on" : "off", BotConfig.DailyRhythmSetting ? "on" : "off"
        );
        return true;
    }

    [Usage("BotRhythm [on|off]")]
    [Description("Shows the daily rhythm and the online/offline bots, or turns the rhythm on or off until the next restart.")]
    internal static void BotRhythm_OnCommand(CommandEventArgs e)
    {
        if (e.Length >= 1)
        {
            var on = e.GetString(0).ToLowerInvariant() switch
            {
                "on"  => true,
                "off" => false,
                _     => (bool?)null
            };

            if (on == null)
            {
                BotReply.Send(e.Mobile, "Usage: [BotRhythm [on|off]");
                return;
            }

            if (!SetEnabled(on.Value, e.Mobile))
            {
                BotReply.Send(e.Mobile, $"The daily rhythm is already {(on.Value ? "on" : "off")}.");
            }
            else if (on.Value)
            {
                BotReply.Send(e.Mobile, $"Daily rhythm on: bots log out and in by the curve, at most 1 per {BotsPerMovePerTick} bots of a facet every {TickSeconds} seconds.");
            }
            else
            {
                BotReply.Send(e.Mobile, $"Daily rhythm off: the logged-out bots come back over about {BringBackTicks * TickSeconds / 60} minutes.");
            }
        }

        var (online, offline) = Totals();
        BotReply.Send(
            e.Mobile,
            $"Daily rhythm is {(BotConfig.DailyRhythm ? "on" : "off")} until restart (shardfolk.dailyRhythm in modernuo.json, {(BotConfig.DailyRhythmSetting ? "on" : "off")}, sets it for good); {online} online, {offline} offline, online share now {SharePercentNow():F0}%."
        );
        BotReply.Send(
            e.Mobile,
            $"Online per home facet: {CountsLine()}; logins {BotStats.LastHour(BotStat.RhythmLogin)}, logouts {BotStats.LastHour(BotStat.RhythmLogout)} in the last hour."
        );
    }

    // ---- Counts and plans (for [BotList, [BotStats, [BotWatch, the panel) -------------------

    /// <summary>Online and offline bots (with a brain) per home facet.</summary>
    internal static SortedDictionary<string, (int Online, int Offline)> CountsPerFacet()
    {
        var counts = new SortedDictionary<string, (int Online, int Offline)>(StringComparer.OrdinalIgnoreCase);

        foreach (var b in BotManager.AllBrains)
        {
            var (on, off) = counts.GetValueOrDefault(b.Profile.HomeMap);
            counts[b.Profile.HomeMap] = b.Profile.Online ? (on + 1, off) : (on, off + 1);
        }

        return counts;
    }

    /// <summary>Online and offline bots with a brain, all facets.</summary>
    internal static (int Online, int Offline) Totals()
    {
        int on = 0, off = 0;

        foreach (var b in BotManager.AllBrains)
        {
            if (b.Profile.Online)
            {
                on++;
            }
            else
            {
                off++;
            }
        }

        return (on, off);
    }

    /// <summary>"Trammel 50 on / 30 off, ..." for [BotList and [BotStats.</summary>
    internal static string CountsLine()
    {
        var parts = new List<string>();

        foreach (var (facet, (on, off)) in CountsPerFacet())
        {
            parts.Add($"{facet} {on} on / {off} off");
        }

        return parts.Count == 0 ? "none" : string.Join(", ", parts);
    }

    /// <summary>
    /// When the rhythm next changes this bot's state, by the curve and its facet's scores: the
    /// first 10-minute mark in the next 24 hours where it ranks on the other side of the
    /// target. Cold path ([BotWatch).
    /// </summary>
    internal static string NextChange(BotBrain brain)
    {
        if (!BotConfig.DailyRhythm)
        {
            return "none (dailyRhythm off)";
        }

        var facet = new List<BotBrain>();

        foreach (var b in BotManager.AllBrains)
        {
            if (b.Profile.HomeMap.Equals(brain.Profile.HomeMap, StringComparison.OrdinalIgnoreCase))
            {
                facet.Add(b);
            }
        }

        var now = Now();
        var start = now.Hour + now.Minute / 60.0;
        var online = brain.Profile.Online && !brain.LogoutPending;

        for (var step = 1; step <= 144; step++)
        {
            var hour = (start + step / 6.0) % 24;
            var share = SharePercent(hour, BotConfig.RhythmLowPercent, BotConfig.RhythmLowHour, BotConfig.RhythmPeakPercent, BotConfig.RhythmPeakHour);
            var target = (int)Math.Round(share / 100.0 * facet.Count);
            var mine = ScoreNow(brain, hour);
            var above = 0;

            foreach (var b in facet)
            {
                if (b != brain && ScoreNow(b, hour) > mine)
                {
                    above++;
                }
            }

            var wantsOnline = above < target;

            if (wantsOnline != online)
            {
                var at = now.AddMinutes(step * 10);
                return $"{(wantsOnline ? "logs in" : "logs out")} around {at:HH:mm}";
            }
        }

        return "no change in the next 24 hours";
    }

    // ---- Inn areas ------------------------------------------------------------------------

    // ModernUO's inns are regions with NoLogoutDelay (most are unnamed rooms inside towns; a few
    // small towns have it as a whole). Only areas up to this many tiles count as an inn.
    private const int InnMaxTiles = 1600;
    private const int InnRange = 100;

    private static List<(Map Map, Point3D Center)> _inns;

    internal static int InnCount => Inns().Count;

    private static List<(Map Map, Point3D Center)> Inns()
    {
        if (_inns != null)
        {
            return _inns;
        }

        _inns = new List<(Map Map, Point3D Center)>();

        foreach (var region in Region.Regions)
        {
            if (region is not BaseRegion { NoLogoutDelay: true } r || r.Map == null || r.Area.Length == 0)
            {
                continue;
            }

            long tiles = 0;

            foreach (var a in r.Area)
            {
                tiles += (long)a.Width * a.Height;
            }

            if (tiles > InnMaxTiles)
            {
                continue;
            }

            var first = r.Area[0];
            _inns.Add((r.Map, new Point3D(first.Start.X + first.Width / 2, first.Start.Y + first.Height / 2, first.Start.Z)));
        }

        return _inns;
    }

    /// <summary>The middle of the nearest inn within 100 tiles of <paramref name="p"/>, if any.</summary>
    internal static bool TryNearestInn(Map map, Point3D p, out Point3D inn)
    {
        inn = default;
        var best = int.MaxValue;

        foreach (var (m, center) in Inns())
        {
            if (m != map)
            {
                continue;
            }

            var d = BotEconomy.Distance(p, center);

            if (d <= InnRange && d < best)
            {
                best = d;
                inn = center;
            }
        }

        return best != int.MaxValue;
    }
}
