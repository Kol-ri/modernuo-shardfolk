// =====================================================================================
//  Shardfolk / BotRumours.cs
//
//  Which bot knows which news (BotNews), and how it travels: a bot knows what it saw and what
//  another bot told it. Bots swap news where they gather, at the end of a walk (OnArrived), and
//  Social's chatter passes it on in front of a player. The details wear off with the second
//  telling, and a rumour ends after rumourTellings tellings or rumourHours hours.
//
//  A rumour holds the news item itself: BotNews keeps only its newest items, a rumour outlives them.
//  Its age goes by the time the bots ran (BotManager.RunningMs), so an empty, paused shard ages nothing.
//  Talk only: nothing here changes what a bot does. No timer and no work per think: only when
//  something happens, a bot arrives, or somebody asks. Game loop only. Off with shardfolk.rumours.
// =====================================================================================

using System;
using System.Collections.Generic;
using ModernUO.CodeGeneratedEvents;
using Server.Mobiles;
using Server.Text;

namespace Server.Shardfolk;

/// <summary>One piece of news as one bot knows it.</summary>
/// <param name="Item">What happened.</param>
/// <param name="Tellings">How often it was passed on from the event to this bot; 0 = it saw it.</param>
/// <param name="Teller">The serial of the bot that told it, or 0.</param>
/// <param name="HeardAt"><see cref="BotManager.RunningMs"/> when it saw or heard it.</param>
public readonly record struct BotRumour(BotNewsItem Item, int Tellings, uint Teller, long HeardAt);

/// <summary>A real player as others saw them at one moment.</summary>
internal readonly record struct BotShownPlayer(uint Serial, string Name);

public static class BotRumours
{
    /// <summary>A bot holds this many; the oldest goes.</summary>
    public const int MaxHeld = 8;

    /// <summary>At most this many bots know an event because they saw it, besides those it is about.</summary>
    public const int MaxWitnesses = 10;

    /// <summary>From this telling on the names and details are gone.</summary>
    public const int VagueFrom = 2;

    /// <summary>A bot swaps news at most once in this long.</summary>
    public const int SwapEveryMs = 60 * 1000;

    /// <summary>A player's name in a rumour is cut to this length.</summary>
    public const int MaxNameLength = 30;

    private const int SightTiles = 14;
    private const int SwapTiles = 6;

    // Where on a body a witness looks, above the ground it lies on.
    private const int BodyHeight = 10;

    private sealed class Holder
    {
        // Oldest event first (by the item's id).
        public readonly List<BotRumour> Held = new(MaxHeld);

        // Core.TickCount of the last swap; null = none yet.
        public long? SwappedAt;
    }

    // By bot serial and not in the brain: a dormant bot has a profile but no brain.
    private static readonly Dictionary<uint, Holder> _holders = new();

    internal static bool On => BotConfig.Rumours;

    internal static long MaxAgeMs => BotConfig.RumourHours * 60L * 60 * 1000;

    internal static long AgeMs(BotNewsItem item) => BotManager.RunningMs - item.RanAt;

    // ---- Who knows it first ------------------------------------------------------------

    /// <summary>
    /// A new item: the bot it is about knows it, and with <paramref name="seenOn"/> the living bots that could see
    /// <paramref name="seenAt"/>, which for a death in a dungeon is not where the item says it was (the entrance).
    /// </summary>
    internal static void Happened(BotNewsItem item, Map seenOn, Point3D seenAt)
    {
        if (!On)
        {
            return;
        }

        if (item.Subject != 0)
        {
            Hold(item.Subject, item, 0, 0);
        }

        if (item.Doer != 0)
        {
            Hold(item.Doer, item, 0, 0);
        }

        if (seenOn == null || seenOn == Map.Internal)
        {
            return;
        }

        var body = new Point3D(seenAt.X, seenAt.Y, seenAt.Z + BodyHeight);
        var seen = 0;

        foreach (var m in seenOn.GetMobilesInRange<PlayerMobile>(seenAt, SightTiles))
        {
            if (seen >= MaxWitnesses)
            {
                break;
            }

            if (m.Alive && BotManager.GetBrain(m) is { Profile.Online: true } && m.InLOS(body) && Hold(m.Serial.Value, item, 0, 0))
            {
                seen++;
            }
        }
    }

    /// <summary>This bot knows the item from now on. False if it knew it, may not know it, or holds only newer ones.</summary>
    internal static bool Hold(uint bot, BotNewsItem item, int tellings, uint teller)
    {
        if (!On || !CanTake(bot, item))
        {
            return false;
        }

        Insert(bot, new BotRumour(item, tellings, teller, BotManager.RunningMs));
        return true;
    }

    // Its murderer never tells of it, so it never gets to hold it.
    private static bool MayKnow(uint bot, BotNewsItem item) => item.Kind != BotNewsKind.Murder || item.Doer != bot;

    private static bool CanTake(uint bot, BotNewsItem item)
    {
        if (!MayKnow(bot, item))
        {
            return false;
        }

        if (Get(bot) is not { } held)
        {
            return true;
        }

        foreach (var r in held)
        {
            if (r.Item.Id == item.Id)
            {
                return false;
            }
        }

        return held.Count < MaxHeld || held[0].Item.Id < item.Id;
    }

    private static void Insert(uint bot, BotRumour rumour)
    {
        if (!_holders.TryGetValue(bot, out var holder))
        {
            _holders[bot] = holder = new Holder();
        }

        var held = holder.Held;

        if (held.Count >= MaxHeld)
        {
            held.RemoveAt(0);
        }

        var at = held.Count;

        while (at > 0 && held[at - 1].Item.Id > rumour.Item.Id)
        {
            at--;
        }

        held.Insert(at, rumour);
    }

    // What the bot holds, without what is too old by now; null if it never held anything.
    private static List<BotRumour> Get(uint bot)
    {
        if (!_holders.TryGetValue(bot, out var holder))
        {
            return null;
        }

        var held = holder.Held;

        for (var i = held.Count - 1; i >= 0; i--)
        {
            if (AgeMs(held[i].Item) >= MaxAgeMs)
            {
                held.RemoveAt(i);
            }
        }

        return held;
    }

    /// <summary>What a bot holds, oldest event first.</summary>
    public static IReadOnlyList<BotRumour> HeldBy(BotBrain brain) =>
        On && brain != null && Get(brain.Profile.Serial) is { } held ? held : Array.Empty<BotRumour>();

    /// <summary>The bot is deleted or retired: what it knew goes with it.</summary>
    internal static void Forget(uint bot) => _holders.Remove(bot);

    // ---- Passing it on -----------------------------------------------------------------

    /// <summary>A walk ended. Where bots gather, it swaps news with one other bot standing there.</summary>
    internal static void OnArrived(BotBrain brain, PlayerMobile bot, BotStep step)
    {
        if (!On || _holders.Count == 0 || step == null || !IsGathering(step.SpotKind) || !brain.CanSwapNews || !Rested(brain))
        {
            return;
        }

        // A bot that found the place full went elsewhere, and its step still names the place.
        if (bot.Map != step.Map || BotEconomy.Distance(bot.Location, step.Anchor) > BotSpots.MaxRingTiles)
        {
            return;
        }

        BotBrain with = null;
        var found = 0;

        foreach (var m in bot.Map.GetMobilesInRange<PlayerMobile>(bot.Location, SwapTiles))
        {
            if (m != bot && BotManager.GetBrain(m) is { CanSwapNews: true, IsUnderWay: false } other && Rested(other) &&
                (NextFor(brain, other) != null || NextFor(other, brain) != null) && Utility.Random(++found) == 0)
            {
                with = other;
            }
        }

        if (with != null)
        {
            Swap(brain, with);
        }
    }

    private static bool IsGathering(SpotKind kind) =>
        kind is SpotKind.Hangout or SpotKind.Npc or SpotKind.Dungeon or SpotKind.Mine or SpotKind.Tree or SpotKind.Forge or SpotKind.ForgeAndAnvil;

    private static bool Rested(BotBrain brain) =>
        !_holders.TryGetValue(brain.Profile.Serial, out var holder) || holder.SwappedAt is not { } at || Core.TickCount - at >= SwapEveryMs;

    /// <summary>Each tells the other at most one thing it does not know.</summary>
    internal static void Swap(BotBrain a, BotBrain b)
    {
        // Both chosen first: neither tells back what it has just heard.
        var fromA = NextFor(a, b);
        var fromB = NextFor(b, a);

        if (fromA == null && fromB == null)
        {
            return;
        }

        if (fromA is { } first)
        {
            Tell(a, b, first);
        }

        if (fromB is { } second)
        {
            Tell(b, a, second);
        }

        // Only a bot that holds something can have told or heard it, so both are there now.
        _holders[a.Profile.Serial].SwappedAt = Core.TickCount;
        _holders[b.Profile.Serial].SwappedAt = Core.TickCount;
        BotStats.Add(BotStat.RumourSwap);
    }

    /// <summary>The newest thing <paramref name="from"/> may still pass on that <paramref name="to"/> does not know, or null.</summary>
    internal static BotRumour? NextFor(BotBrain from, BotBrain to)
    {
        if (Get(from.Profile.Serial) is not { } held)
        {
            return null;
        }

        for (var i = held.Count - 1; i >= 0; i--)
        {
            if (held[i].Tellings < BotConfig.RumourTellings && CanTake(to.Profile.Serial, held[i].Item))
            {
                return held[i];
            }
        }

        return null;
    }

    private static void Tell(BotBrain from, BotBrain to, BotRumour rumour)
    {
        if (!Hold(to.Profile.Serial, rumour.Item, rumour.Tellings + 1, from.Profile.Serial))
        {
            return;
        }

        BotStats.Add(BotStat.RumourTold);

        // The decision log names no player.
        from.Watch?.Add($"tells {to.Profile.Name}: {PlainText(rumour.Item, rumour.Tellings)}");
        to.Watch?.Add($"hears from {from.Profile.Name} (telling {rumour.Tellings + 1}): {PlainText(rumour.Item, rumour.Tellings)}");
    }

    /// <summary>
    /// What <paramref name="a"/> would tell <paramref name="b"/> aloud: the newest thing the other does not know, else
    /// something both know. About neither of them. Null if there is nothing.
    /// </summary>
    public static BotRumour? ForChat(BotBrain a, BotBrain b)
    {
        if (!On || Get(a.Profile.Serial) is not { } held)
        {
            return null;
        }

        BotRumour? known = null;

        for (var i = held.Count - 1; i >= 0; i--)
        {
            var r = held[i];

            if (IsAbout(r.Item, a.Profile.Serial) || IsAbout(r.Item, b.Profile.Serial))
            {
                continue;
            }

            if (r.Tellings < BotConfig.RumourTellings && CanTake(b.Profile.Serial, r.Item))
            {
                return r;
            }

            if (known == null && Knows(b, r.Item))
            {
                known = r;
            }
        }

        return known;
    }

    /// <summary><paramref name="a"/> has said it to <paramref name="b"/> aloud: it knows it now, by the same limits as a swap.</summary>
    public static void Said(BotBrain a, BotBrain b, BotRumour rumour)
    {
        if (On && rumour.Tellings < BotConfig.RumourTellings && AgeMs(rumour.Item) < MaxAgeMs)
        {
            Tell(a, b, rumour);
        }
    }

    internal static bool Knows(BotBrain brain, BotNewsItem item)
    {
        foreach (var r in HeldBy(brain))
        {
            if (r.Item.Id == item.Id)
            {
                return true;
            }
        }

        return false;
    }

    // ---- What it says ------------------------------------------------------------------

    // A bot that brought down a strong creature is as much a part of the news as one that died.
    private static bool IsAbout(BotNewsItem item, uint bot) => item.Subject == bot || item.Doer == bot;

    /// <summary>
    /// What this bot would tell somebody who asks, by the choice of <see cref="BotNews.Latest"/> among what it holds:
    /// the nearest of the fresh ones on its facet, else the newest, nothing about itself.
    /// </summary>
    public static BotRumour? Latest(BotBrain brain, BotNewsKind? only = null)
    {
        if (!On || brain?.Body is not { } bot || Get(brain.Profile.Serial) is not { } held)
        {
            return null;
        }

        BotRumour? best = null;
        var bestDist = int.MaxValue;

        for (var i = held.Count - 1; i >= 0; i--)
        {
            var item = held[i].Item;

            if (item.Map != bot.Map || !BotNews.IsOfKind(item, only) || IsAbout(item, brain.Profile.Serial))
            {
                continue;
            }

            if (AgeMs(item) >= BotNews.FreshMs)
            {
                // From here on everything is older still.
                return best ?? held[i];
            }

            var d = BotEconomy.Distance(bot.Location, item.At);

            if (d < bestDist)
            {
                best = held[i];
                bestDist = d;
            }
        }

        return best;
    }

    /// <summary>
    /// The rumour in words, a clause without a full stop: in full from a bot that saw it or had it from one that did,
    /// vague after that. A player it names who is <paramref name="listener"/> is "you", if they still go by that name.
    /// </summary>
    public static string TextFor(BotRumour rumour, Mobile listener = null)
    {
        var item = rumour.Item;

        if (rumour.Tellings >= VagueFrom || !BotConfig.RumourPlayerNames || item.Named == null)
        {
            return PlainText(item, rumour.Tellings);
        }

        // The serial alone would tell a player in disguise that they were seen through.
        return listener != null && item.ToThem != null && listener.Serial.Value == item.Player && CleanName(listener.Name) == item.PlayerName
            ? item.ToThem
            : item.Named;
    }

    private static string PlainText(BotNewsItem item, int tellings) =>
        tellings < VagueFrom ? item.Text : item.Vague ?? VagueText(item.Kind, BotDanger.Where(item.Map, item.At));

    /// <summary>The kind and the place, with nobody's name.</summary>
    internal static string VagueText(BotNewsKind kind, string place) =>
        kind switch
        {
            BotNewsKind.BotDied        => $"somebody was killed {place}",
            BotNewsKind.Murder         => $"somebody was murdered by a killer {place}",
            BotNewsKind.PlaceDangerous => $"folk keep dying {place}",
            BotNewsKind.ShopOpened     => $"somebody opened a shop {place}",
            BotNewsKind.StrongKill     => $"something strong was brought down {place}",
            BotNewsKind.GoalReached    => $"somebody has done well for themselves {place}",
            _                          => $"something happened {place}"
        };

    /// <summary>The first name of the bot that told it, or null if it saw it itself or that bot is gone.</summary>
    public static string TellerName(BotRumour rumour)
    {
        if (rumour.Teller == 0 || BotManager.GetBrain(World.FindMobile((Serial)rumour.Teller)) is not { Profile.Name: { Length: > 0 } name })
        {
            return null;
        }

        var space = name.IndexOf(' ');
        return space > 0 ? name[..space] : name;
    }

    // ---- Players' names ----------------------------------------------------------------

    /// <summary>
    /// The real player behind <paramref name="m"/> (or behind a pet) as others see them now, or null where a rumour says
    /// "a player": names are off, they are staff, or nobody could see them.
    /// </summary>
    internal static BotShownPlayer? Shown(Mobile m) =>
        On && BotConfig.RumourPlayerNames && BotDeeds.PlayerBehind(m, out _) is { Hidden: false, AccessLevel: AccessLevel.Player } player &&
        CleanName(player.Name) is { } name
            ? new BotShownPlayer(player.Serial.Value, name)
            : null;

    /// <summary>
    /// A player who just died, as others saw them: death ends a disguise before anybody hears of it, but the corpse
    /// keeps the name. Without one nobody can say it.
    /// </summary>
    internal static BotShownPlayer? ShownDead(PlayerMobile player) =>
        Shown(player) != null && player.Corpse is { Deleted: false } corpse && CleanName(corpse.Name) is { } name
            ? new BotShownPlayer(player.Serial.Value, name)
            : null;

    /// <summary>A name somebody typed, as plain text for a line or a prompt: no line breaks or marks, and not too long. Null if nothing is left.</summary>
    internal static string CleanName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        using var sb = new ValueStringBuilder(stackalloc char[MaxNameLength]);

        foreach (var c in name)
        {
            if (sb.Length == MaxNameLength)
            {
                break;
            }

            if (char.IsLetterOrDigit(c) || c is '\'' or '-' or '.' or ',')
            {
                sb.Append(c);
            }
            else if (char.IsWhiteSpace(c) && sb.Length > 0 && sb[sb.Length - 1] != ' ')
            {
                sb.Append(' ');
            }
        }

        var clean = sb.ToString().TrimEnd();
        return clean.Length > 0 ? clean : null;
    }

    // A bot's death becomes news only at its next think, when a pet that did it may be gone and its master hidden.
    [OnEvent(nameof(PlayerMobile.PlayerDeathEvent))]
    public static void OnPlayerDeath(PlayerMobile m)
    {
        if (On && BotManager.GetBrain(m) is { } brain)
        {
            brain.SlainBy = (m.LastKiller?.Serial.Value ?? 0, Shown(m.LastKiller));
        }
    }

    // ---- For staff ---------------------------------------------------------------------

    /// <summary>How many bots hold anything now.</summary>
    internal static int HoldingCount()
    {
        var n = 0;

        foreach (var bot in _holders.Keys)
        {
            if (Get(bot) is { Count: > 0 })
            {
                n++;
            }
        }

        return n;
    }

    internal static string StatsLine()
    {
        var out60 = BotStats.LastHour(BotStat.NewsPushedOut);
        var outAll = BotStats.SinceStart(BotStat.NewsPushedOut);
        var stayed = outAll == 0
            ? "none yet"
            : $"{out60}/{outAll}, after {(out60 > 0 ? BotStats.LastHour(BotStat.NewsStayedMinutes) / out60 : 0)}/{BotStats.SinceStart(BotStat.NewsStayedMinutes) / outAll} min on average";

        return $"Rumours: news items {Pair(BotStat.NewsItem)}, bots holding any now {HoldingCount()}, swaps {Pair(BotStat.RumourSwap)}, " +
               $"told {Pair(BotStat.RumourTold)}; pushed out of the {BotNews.MaxItems} news: {stayed}";

        static string Pair(BotStat stat) => $"{BotStats.LastHour(stat)}/{BotStats.SinceStart(stat)}";
    }

    /// <summary>How far one item has travelled.</summary>
    internal sealed class Spread
    {
        public BotNewsItem Item;
        public int Bots;
        public int Tellings;
        public int Farthest;
    }

    /// <summary>Every item in the news or held by a bot, oldest first. Goes over all holders: for a command only.</summary>
    internal static List<Spread> Report()
    {
        var byId = new SortedDictionary<long, Spread>();

        foreach (var item in BotNews.Items)
        {
            byId[item.Id] = new Spread { Item = item };
        }

        foreach (var bot in _holders.Keys)
        {
            if (Get(bot) is not { Count: > 0 } held)
            {
                continue;
            }

            var body = World.FindMobile((Serial)bot);
            var map = BotManager.EffectiveMap(body);
            var at = body == null ? Point3D.Zero : body.Map == Map.Internal ? body.LogoutLocation : body.Location;

            foreach (var r in held)
            {
                if (!byId.TryGetValue(r.Item.Id, out var spread))
                {
                    byId[r.Item.Id] = spread = new Spread { Item = r.Item };
                }

                spread.Bots++;
                spread.Tellings = Math.Max(spread.Tellings, r.Tellings);

                if (map != null)
                {
                    spread.Farthest = Math.Max(spread.Farthest, BotDungeons.TravelTiles(r.Item.Map, r.Item.At, map, at));
                }
            }
        }

        return [.. byId.Values];
    }

    // ---- [BotRumourTest ----------------------------------------------------------------

    /// <summary>This bot alone saw a made-up death where it stands. Not in the news list: the item must not push real news out.</summary>
    internal static BotRumour Plant(BotBrain brain, PlayerMobile bot)
    {
        var id = BotNews.NextId();
        var place = BotDanger.Where(bot.Map, bot.Location);

        var item = new BotNewsItem(id, BotNewsKind.BotDied, bot.Map, bot.Location, Core.TickCount, $"test {id}: Tess Dummy was killed by a test orc {place}", 0)
        {
            Vague = $"test {id}: somebody was killed {place}", RanAt = BotManager.RunningMs, IsTest = true
        };

        Hold(brain.Profile.Serial, item, 0, 0);
        return new BotRumour(item, 0, 0, BotManager.RunningMs);
    }

    /// <summary>
    /// The first tells the second its newest unknown rumour now, or the rule that stops it. The place, the distance and the
    /// minute between swaps are not asked for, so that a chain of tellings can be tried without waiting.
    /// </summary>
    internal static string TellNow(BotBrain from, BotBrain to, out BotRumour told)
    {
        told = default;

        if (from == to)
        {
            return "that is the same bot";
        }

        foreach (var brain in new[] { from, to })
        {
            if (brain.WhyNoSwap is { } why)
            {
                return $"{brain.Profile.Name} {why}";
            }
        }

        if (HeldBy(from) is not { Count: > 0 } held)
        {
            return $"{from.Profile.Name} knows no news";
        }

        if (NextFor(from, to) is { } next)
        {
            Tell(from, to, next);
            told = next with { Tellings = next.Tellings + 1, Teller = from.Profile.Serial };
            return null;
        }

        var worn = 0;
        var murders = 0;

        foreach (var r in held)
        {
            if (!MayKnow(to.Profile.Serial, r.Item))
            {
                murders++;
            }
            else if (r.Tellings >= BotConfig.RumourTellings && !Knows(to, r.Item))
            {
                worn++;
            }
        }

        return worn > 0 ? $"it went through {BotConfig.RumourTellings} tellings (shardfolk.rumourTellings), and what else {from.Profile.Name} knows {to.Profile.Name} knows too" :
            murders > 0 ? $"{to.Profile.Name} is the killer in it, and never tells of that" :
            $"{to.Profile.Name} knows it all already, or holds {MaxHeld} newer things";
    }

    /// <summary>Drops the made-up items everywhere; returns from how many bots.</summary>
    internal static int ClearTests()
    {
        var bots = 0;

        foreach (var holder in _holders.Values)
        {
            if (holder.Held.RemoveAll(r => r.Item.IsTest) > 0)
            {
                bots++;
            }
        }

        return bots;
    }

    // ---- For rumours.json (BotRumourStore) ----------------------------------------------

    /// <summary>What every bot holds, for a save.</summary>
    internal static List<(uint Bot, BotRumour Rumour)> CopyHeld()
    {
        var all = new List<(uint, BotRumour)>(_holders.Count * 2);

        foreach (var bot in _holders.Keys)
        {
            if (Get(bot) is { } held)
            {
                foreach (var r in held)
                {
                    all.Add((bot, r));
                }
            }
        }

        return all;
    }

    /// <summary>At start-up: this bot held it when the world was saved.</summary>
    internal static void Restore(uint bot, BotRumour rumour)
    {
        if (On && AgeMs(rumour.Item) < MaxAgeMs && CanTake(bot, rumour.Item))
        {
            Insert(bot, rumour);
        }
    }

    internal static void ClearForTests() => _holders.Clear();
}
