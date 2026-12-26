// =====================================================================================
//  Shardfolk.Social / SocialChatter.cs
//
//  Bots chatting with each other where a player can see them. Driven from the online-player
//  list, never from a pass over the bots: every few seconds, for each player, the bots in
//  sight are found with a spatial query. Two idle bots (BotBrain.IsIdle: not walking,
//  working, fighting, fleeing, offline or under an add-on) within 3 tiles of each other may
//  talk, at most once per shardfolk.social.chatterMinutes per area (facet + region, or a
//  32-tile cell outside regions), and only if both pass their Chattiness roll.
//
//  They face each other and say 2-4 lines about something they really know (BotFacts: a
//  price, a dangerous place, the time of day, their trades). The lines are canned; with
//  chatterLlm, when no LLM request is in flight, one background request writes the whole
//  chat instead (each line through the core's reply filter, canned lines if it fails). A
//  player's own request cancels it (BotLlm.RequestBackground); that chat is skipped. A player
//  speaking near either bot, or naming one, ends the chat; normal chat routing takes over.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Collections;
using Server.Mobiles;
using Server.Text;

namespace Server.Shardfolk;

public static class SocialChatter
{
    private const int ScanSeconds = 5;
    private const int SightRange = 14;
    private const int PairRange = 3;
    private const int InterruptRange = 4;
    private const int CellSize = 32;
    private const int GapMs = 1200;
    private const int HoldSeconds = 90;

    private sealed class Exchange
    {
        public BotBrain A;
        public BotBrain B;
        public List<(bool ByA, string Text)> Lines;
        public int Next;
        public bool Ended;
        public bool WaitingLlm;
        public bool ByLlm;

        // What A tells B in this chat, until A has said it.
        public BotRumour? Tells;
    }

    private static readonly List<Exchange> _active = new();
    private static readonly Dictionary<(Map, string, int, int), long> _areaUntil = new();
    private static Timer _timer;

    // Since start-up, for [BotStats.
    internal static long Canned;
    internal static long Llm;
    internal static long LlmFellBack;
    internal static long Interrupted;
    internal static long Tried;

    public static void Start()
    {
        if (SocialConfig.ChatterMinutes <= 0 || _timer != null)
        {
            return;
        }

        _timer = Timer.DelayCall(TimeSpan.FromSeconds(ScanSeconds), TimeSpan.FromSeconds(ScanSeconds), Scan);
    }

    internal static int Active => _active.Count;

    private static void Scan()
    {
        if (BotManager.PlayersOnline == 0)
        {
            return;
        }

        var now = Core.TickCount;
        PruneAreas(now);

        foreach (var player in BotManager.OnlinePlayers)
        {
            if (player?.NetState == null || player.Map is not { } map || map == Map.Internal || BotManager.IsBot(player))
            {
                continue;
            }

            TryStartNear(player, map, now);
        }
    }

    private static void TryStartNear(PlayerMobile player, Map map, long now)
    {
        using var idle = PooledRefList<BotBrain>.Create();

        foreach (var m in map.GetMobilesInRange<PlayerMobile>(player.Location, SightRange))
        {
            if (BotManager.GetBrain(m) is { IsIdle: true } brain && !InExchange(brain) && player.CanSee(m))
            {
                idle.Add(brain);
            }
        }

        if (idle.Count < 2)
        {
            return;
        }

        for (var i = 0; i < idle.Count; i++)
        {
            var a = idle[i].Body;

            for (var j = i + 1; j < idle.Count; j++)
            {
                var b = idle[j].Body;

                if (a == null || b == null || !a.InRange(b, PairRange) || a.Location == b.Location)
                {
                    continue;
                }

                var area = AreaOf(map, a.Location);

                if (_areaUntil.TryGetValue(area, out var until) && now - until < 0)
                {
                    return;
                }

                // One try per area per period, whatever the rolls say: chatter stays rare.
                _areaUntil[area] = now + SocialConfig.ChatterMinutes * 60_000L;
                Tried++;

                if (idle[i].RollChattiness() && idle[j].RollChattiness())
                {
                    Begin(idle[i], idle[j]);
                }

                return;
            }
        }
    }

    // A town is one area, whatever regions its buildings have.
    internal static (Map, string, int, int) AreaOf(Map map, Point3D p) =>
        BotPlaces.NameOf(Region.Find(p, map)) is { } name ? (map, name, 0, 0) : (map, null, p.X / CellSize, p.Y / CellSize);

    private static void PruneAreas(long now)
    {
        if (_areaUntil.Count < 256)
        {
            return;
        }

        List<(Map, string, int, int)> old = null;

        foreach (var (key, until) in _areaUntil)
        {
            if (now - until >= 0)
            {
                (old ??= new List<(Map, string, int, int)>()).Add(key);
            }
        }

        if (old != null)
        {
            foreach (var key in old)
            {
                _areaUntil.Remove(key);
            }
        }
    }

    private static bool InExchange(BotBrain brain)
    {
        foreach (var x in _active)
        {
            if (x.A == brain || x.B == brain)
            {
                return true;
            }
        }

        return false;
    }

    private static void Begin(BotBrain a, BotBrain b)
    {
        var x = new Exchange { A = a, B = b };
        _active.Add(x);
        Hold(x);
        Face(x);

        var factsA = a.Facts();
        var factsB = b.Facts();
        var count = 2 + Utility.Random(3);
        var rumour = BotRumours.ForChat(a, b);

        if (BotConfig.Rumours)
        {
            factsA = factsA with { News = rumour is { } r ? BotRumours.TextFor(r) : null };
        }

        var canned = CannedLines(factsA, factsB, count);
        x.Tells = canned.Topic == Topic.News ? rumour : null;

        if (SocialConfig.ChatterLlm && BotLlm.InFlight == 0)
        {
            var system = ChatPrompt(a, b, factsA, factsB, canned.Topic, count);
            var user = $"Write the chat now, {count} lines, starting with {factsA.FirstName}.";

            x.WaitingLlm = BotLlm.RequestBackground(
                system, user, SocialConfig.ChatterMaxTokens,
                (reply, cancelled) => OnLlmReply(x, factsA, factsB, canned.Lines, count, reply, cancelled)
            );

            if (x.WaitingLlm)
            {
                return;
            }
        }

        x.Lines = canned.Lines;
        Canned++;
        SayNext(x);
    }

    private static void OnLlmReply(Exchange x, BotFacts a, BotFacts b, List<(bool, string)> canned, int count, string reply, bool cancelled)
    {
        x.WaitingLlm = false;

        if (x.Ended)
        {
            return;
        }

        if (cancelled)
        {
            // A player's request took the LLM: this chat is skipped, not replaced.
            Interrupted++;
            End(x);
            return;
        }

        if (!StillTogether(x))
        {
            End(x);
            return;
        }

        var lines = ParseChat(reply, a, b, count);

        if (lines == null)
        {
            LlmFellBack++;
            Canned++;
            x.Lines = canned;
        }
        else
        {
            Llm++;
            x.ByLlm = true;
            x.Lines = lines;
        }

        Hold(x);
        SayNext(x);
    }

    private static void SayNext(Exchange x)
    {
        if (x.Ended)
        {
            return;
        }

        if (x.Next >= x.Lines.Count || !StillTogether(x))
        {
            End(x);
            return;
        }

        var (byA, text) = x.Lines[x.Next++];
        var speaker = byA ? x.A : x.B;
        var other = byA ? x.B : x.A;

        BotManager.Say(
            speaker, text, other.Body,
            () =>
            {
                // The news is in A's first line.
                if (byA && x.Tells is { } rumour)
                {
                    x.Tells = null;
                    BotRumours.Said(x.A, x.B, rumour);
                }

                Timer.StartTimer(TimeSpan.FromMilliseconds(GapMs), () => SayNext(x));
            },
            () => !x.Ended,
            false
        );
    }

    private static bool StillTogether(Exchange x)
    {
        var a = x.A.Body;
        var b = x.B.Body;

        return a is { Deleted: false, Alive: true } && b is { Deleted: false, Alive: true } && a.Map == b.Map &&
               a.InRange(b, PairRange + 1) && !x.A.InFight && !x.B.InFight && !x.A.IsControlled && !x.B.IsControlled &&
               x.A.Profile.Online && x.B.Profile.Online;
    }

    private static void Hold(Exchange x)
    {
        x.A.PauseFor(TimeSpan.FromSeconds(HoldSeconds));
        x.B.PauseFor(TimeSpan.FromSeconds(HoldSeconds));
    }

    private static void Face(Exchange x)
    {
        if (x.A.Body is { } a && x.B.Body is { } b)
        {
            a.Direction = a.GetDirectionTo(b);
            b.Direction = b.GetDirectionTo(a);
        }
    }

    private static void End(Exchange x)
    {
        if (x.Ended)
        {
            return;
        }

        x.Ended = true;
        _active.Remove(x);
        x.A.PauseFor(TimeSpan.Zero);
        x.B.PauseFor(TimeSpan.Zero);
    }

    /// <summary>A player spoke: a chat within earshot of them, or with a bot they named, ends. Returns nothing; routing goes on.</summary>
    public static void OnPlayerSpeech(Mobile speaker, string text)
    {
        for (var i = _active.Count - 1; i >= 0; i--)
        {
            var x = _active[i];

            if (Near(speaker, x.A) || Near(speaker, x.B) || BotChat.IsNamed(text, x.A.Profile.Name) || BotChat.IsNamed(text, x.B.Profile.Name))
            {
                Interrupted++;

                if (x.WaitingLlm)
                {
                    BotLlm.CancelBackground();
                }

                End(x);
            }
        }
    }

    private static bool Near(Mobile speaker, BotBrain brain) =>
        brain.Body is { } body && body.Map == speaker.Map && body.InRange(speaker, InterruptRange);

    /// <summary>The bot is gone: its chat ends.</summary>
    public static void OnBrainStopped(BotBrain brain)
    {
        for (var i = _active.Count - 1; i >= 0; i--)
        {
            if (_active[i].A == brain || _active[i].B == brain)
            {
                End(_active[i]);
            }
        }
    }

    // ---- Lines -----------------------------------------------------------------------

    public enum Topic
    {
        Price,
        Danger,
        Death,
        TimeOfDay,
        Trade,
        News,
    }

    /// <summary>A topic both bots have facts for, and canned lines about it (A first, alternating).</summary>
    public static (Topic Topic, List<(bool, string)> Lines) CannedLines(BotFacts a, BotFacts b, int count)
    {
        var topics = new List<Topic> { Topic.TimeOfDay, Topic.Trade };

        if (a.PriceItem != null)
        {
            topics.Add(Topic.Price);
        }

        if (a.DangerPlace != null)
        {
            topics.Add(Topic.Danger);
        }

        if (a.LatestDeath != null)
        {
            topics.Add(Topic.Death);
        }

        if (a.News != null)
        {
            topics.Add(Topic.News);
        }

        var topic = topics[Utility.Random(topics.Count)];
        string[] lines = topic switch
        {
            Topic.Price =>
            [
                $"Shops want {a.Price} gold for {a.PriceItem}. Fair, you think?",
                $"{a.Price} gold? I've seen worse, {a.FirstName}.",
                "Still adds up when you need a lot of it.",
                "True enough. Buy it when it's in stock."
            ],
            Topic.Danger =>
            [
                $"Stay clear of {a.DangerPlace}. Folk keep dying there.",
                $"Thanks for the warning, {a.FirstName}.",
                "Wouldn't go there alone.",
                "Nor me. Not without a healer."
            ],
            Topic.Death =>
            [
                $"Got {a.LatestDeath} not long ago.",
                "Ouch. Glad you made it back.",
                "Cost me a trip to the healer.",
                "Could have been worse."
            ],
            Topic.News =>
            [
                $"Have you heard? {char.ToUpperInvariant(a.News[0])}{a.News[1..]}.",
                "No! When was this?",
                "Not long ago, by what I hear.",
                "Well. I'll keep my eyes open."
            ],
            Topic.TimeOfDay =>
            [
                $"Quiet {a.TimeOfDay}, isn't it?",
                $"Aye. Good time for some {b.Job} work.",
                $"Same for {a.Job} work.",
                "Back to it, then."
            ],
            _ =>
            [
                $"How's the {b.Job} trade, {b.FirstName}?",
                "Can't complain. And yours?",
                $"{a.Job} work never ends.",
                "That's the truth."
            ]
        };

        var result = new List<(bool, string)>(count);

        for (var i = 0; i < count && i < lines.Length; i++)
        {
            result.Add((i % 2 == 0, lines[i]));
        }

        return (topic, result);
    }

    private static string ChatPrompt(BotBrain a, BotBrain b, BotFacts fa, BotFacts fb, Topic topic, int count)
    {
        using var sb = ValueStringBuilder.Create(1024);

        if (!string.IsNullOrWhiteSpace(BotConfig.LlmWorldNote))
        {
            sb.Append(BotConfig.LlmWorldNote.Trim());
            sb.Append(' ');
        }

        sb.Append(
            $"Write a short chat between two players of the online game Ultima Online, {count} lines, alternating, starting with {fa.FirstName}. " +
            $"Each line is 'Name: text', under 15 words. No narration, no quotation marks, no actions in asterisks, no emojis. " +
            "Never mention AI, bots or the game from outside."
        );

        sb.Append(Who(fa, a.Profile.Persona));
        sb.Append(Who(fb, b.Profile.Persona));

        sb.Append($"\nIt is {fa.TimeOfDay ?? "day"}");

        if (fa.Place != null)
        {
            sb.Append($", in {fa.Place}");
        }

        if (fa.NearWaypoint != null)
        {
            sb.Append($" near {fa.NearWaypoint}");
        }

        sb.Append('.');

        var about = topic switch
        {
            Topic.Price when fa.PriceItem != null       => $" They talk about prices: NPC shops sell {fa.PriceItem} for {fa.Price} gold.",
            Topic.Danger when fa.DangerPlace != null    => $" They talk about danger: bots and players keep dying at {fa.DangerPlace}.",
            Topic.Death when fa.LatestDeath != null     => $" {fa.FirstName} was recently {fa.LatestDeath}.",
            Topic.News when fa.News != null             => $" {fa.FirstName} tells the news: {fa.News}.",
            Topic.TimeOfDay                             => " They pass the time.",
            _                                           => " They talk about their trades."
        };

        sb.Append(about);
        return sb.ToString();
    }

    private static string Who(BotFacts f, string persona) =>
        string.IsNullOrWhiteSpace(persona)
            ? $"\n{f.FirstName}: a {f.Job}, now {f.Activity}."
            : $"\n{f.FirstName}: a {f.Job}, now {f.Activity}. {persona.Trim()}";

    /// <summary>
    /// The model's chat as lines, alternating A/B: "Name: text" lines whose name is either bot's
    /// first or full name, each through the reply filter (which also drops narration about either
    /// bot). Null unless at least 2 lines pass and they alternate; at most <paramref name="count"/> are kept.
    /// </summary>
    public static List<(bool ByA, string Text)> ParseChat(string reply, BotFacts a, BotFacts b, int count)
    {
        if (string.IsNullOrWhiteSpace(reply))
        {
            return null;
        }

        var result = new List<(bool, string)>(count);

        foreach (var raw in reply.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var line = raw.TrimStart('-', '*', ' ');
            var colon = line.IndexOf(':');

            if (colon <= 0)
            {
                continue;
            }

            var name = line[..colon].Trim().Trim('*').Trim();
            bool byA;

            if (IsName(name, a))
            {
                byA = true;
            }
            else if (IsName(name, b))
            {
                byA = false;
            }
            else
            {
                continue;
            }

            if (result.Count > 0 && result[^1].Item1 == byA)
            {
                return result.Count >= 2 ? result : null;
            }

            var text = BotLlm.CleanLine(line[(colon + 1)..], a.Name, b.Name);

            if (text == null)
            {
                return result.Count >= 2 ? result : null;
            }

            result.Add((byA, text));

            if (result.Count == count)
            {
                break;
            }
        }

        return result.Count >= 2 && result[0].Item1 ? result : null;
    }

    private static bool IsName(string name, BotFacts f) =>
        name.Equals(f.FirstName, StringComparison.OrdinalIgnoreCase) || name.Equals(f.Name, StringComparison.OrdinalIgnoreCase);
}
