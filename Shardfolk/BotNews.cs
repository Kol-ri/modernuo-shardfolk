// =====================================================================================
//  Shardfolk / BotNews.cs
//
//  What happened lately, for bots to tell: a bot died, a place became dangerous, a bot opened
//  a shop, a strong creature fell near a bot, a bot reached a great goal, a killer bot murdered
//  somebody. A small list, its texts never with a player's name in it ("a player", as BotCombat.Describe
//  says). Each item has an id and a kind. Added to as things happen (no timer), read when
//  somebody asks. Which bot knows of an item is up to BotRumours, which also has the list saved;
//  with shardfolk.rumours off it is in memory only and every bot knows it all. Game loop only.
// =====================================================================================

using System;
using System.Collections.Generic;
using ModernUO.CodeGeneratedEvents;
using Server.Mobiles;

namespace Server.Shardfolk;

public enum BotNewsKind
{
    BotDied,
    PlaceDangerous,
    ShopOpened,
    StrongKill,
    GoalReached,

    /// <summary>A bot known as a killer killed somebody. Also an answer to who died lately.</summary>
    Murder
}

/// <param name="Id">Rises by one with each item, from 1 at start-up.</param>
/// <param name="Map">The facet it happened on.</param>
/// <param name="At">Where.</param>
/// <param name="Tick">Core.TickCount when it happened.</param>
/// <param name="Text">A clause without a full stop: "Bob Hale was killed by an orc at the old mine".</param>
/// <param name="Subject">The serial of the bot it is about, or 0.</param>
/// <param name="Creature">For a strong kill, the serial of what fell, so that one kill is one item; else 0.</param>
public sealed record BotNewsItem(long Id, BotNewsKind Kind, Map Map, Point3D At, long Tick, string Text, uint Subject, uint Creature = 0)
{
    // The rest is for rumours only (BotRumours).

    /// <summary>The text once the details have worn off: the kind and the place.</summary>
    internal string Vague { get; init; }

    /// <summary>The text with the real player in it named, or null if there is none to name.</summary>
    internal string Named { get; init; }

    /// <summary>The named text as told to that player: "you were murdered by ...".</summary>
    internal string ToThem { get; init; }

    internal uint Player { get; init; }

    /// <summary>What others called the player when it happened: a disguise holds.</summary>
    internal string PlayerName { get; init; }

    /// <summary>The serial of the bot that did it (the murder, the strong kill), or 0.</summary>
    internal uint Doer { get; init; }

    /// <summary><see cref="BotManager.RunningMs"/> when it happened: a rumour does not age while all bots are paused.</summary>
    internal long RanAt { get; init; }

    /// <summary>Made up by [BotRumourTest.</summary>
    internal bool IsTest { get; init; }
}

/// <summary>A strong creature's fall, for <see cref="BotNews.AddKill(BotKill)"/>.</summary>
public sealed record BotKill(uint Creature, Map Map, Point3D At, string Text)
{
    internal string Named { get; init; }
    internal string ToThem { get; init; }
    internal BotShownPlayer? Player { get; init; }
    internal uint Doer { get; init; }
}

public static class BotNews
{
    public const int MaxItems = 50;

    /// <summary>Older than this is no news.</summary>
    public const int KeepMs = 3 * 60 * 60 * 1000;

    /// <summary>Among items this new, the nearest is told; else the newest.</summary>
    public const int FreshMs = 15 * 60 * 1000;

    /// <summary>
    /// A creature of at least this threat (<see cref="BotCombat.Threat"/>) is worth a word when it falls: above an
    /// ogre or a troll (about 45), below a lich (about 108).
    /// </summary>
    public const double StrongThreat = 60;

    // Bots warn of a place for this long after a murder there.
    private const int MurderWarnMs = 60 * 60 * 1000;

    // A kill counts as near a bot within this many tiles.
    private const int NearTiles = 14;

    // Oldest first.
    private static readonly List<BotNewsItem> _items = new(MaxItems);
    private static long _lastId;

    /// <summary>Everything still news, oldest first.</summary>
    public static IReadOnlyList<BotNewsItem> Items
    {
        get
        {
            Prune();
            return _items;
        }
    }

    /// <summary>
    /// Adds an item. The text must not name a player. With shardfolk.rumours only the bot it is about and the bots
    /// that could see the spot know of it at first, and after two tellings it is said without the details.
    /// </summary>
    public static void Add(BotNewsKind kind, Map map, Point3D at, string text, uint subject = 0)
    {
        if (IsReal(map))
        {
            Add(Made(kind, map, at, text, subject) with { Vague = VagueAt(kind, map, at) }, map, at);
        }
    }

    // Id 0: Add gives it one.
    private static BotNewsItem Made(BotNewsKind kind, Map map, Point3D at, string text, uint subject) =>
        new(0, kind, map, at, Core.TickCount, text, subject);

    // Only rumours need it, and finding the place in words has a cost.
    private static string VagueAt(BotNewsKind kind, Map map, Point3D at) =>
        BotRumours.On ? BotRumours.VagueText(kind, BotDanger.Where(map, at)) : null;

    // seenOn and seenAt: where a bot had to be near to see it; null = nobody saw it. The item, or null if it was none.
    private static BotNewsItem Add(BotNewsItem item, Map seenOn, Point3D seenAt)
    {
        if (!IsReal(item.Map) || string.IsNullOrWhiteSpace(item.Text))
        {
            return null;
        }

        Prune();

        if (_items.Count >= MaxItems)
        {
            if (BotRumours.On)
            {
                BotStats.Add(BotStat.NewsPushedOut);
                BotStats.Add(BotStat.NewsStayedMinutes, (Core.TickCount - _items[0].Tick) / 60_000);
            }

            _items.RemoveAt(0);
        }

        item = item with { Id = NextId(), RanAt = BotManager.RunningMs };
        _items.Add(item);

        if (BotRumours.On)
        {
            BotStats.Add(BotStat.NewsItem);
            BotRumours.Happened(item, seenOn, seenAt);
        }

        return item;
    }

    internal static long NextId() => ++_lastId;

    /// <summary>At start-up: the list as it was saved. New ids go on after every one in <paramref name="ids"/>.</summary>
    internal static void Restore(List<BotNewsItem> items, IEnumerable<long> ids)
    {
        foreach (var id in ids)
        {
            _lastId = Math.Max(_lastId, id);
        }

        // Everything here counts on oldest first.
        items.Sort((a, b) => a.Id.CompareTo(b.Id));
        items.RemoveRange(0, Math.Max(0, items.Count - MaxItems));
        _items.Clear();
        _items.AddRange(items);
    }

    /// <summary>
    /// A bot died: call it once, while its body lies there. For the core, and for an add-on that handles its
    /// bots' deaths itself. Names the bot, the killer's kind and the place; never the bot's master.
    /// </summary>
    public static void BotDied(BotBrain brain, PlayerMobile bot)
    {
        if (brain == null || bot == null)
        {
            return;
        }

        var map = bot.Map;
        var place = BotDanger.DescribeDeathPlace(ref map, bot.Location, out var at);
        var murder = BotAddons.ReputeOf(bot.LastKiller) is { Murders: true };
        var kind = murder ? BotNewsKind.Murder : BotNewsKind.BotDied;
        var fate = $"{brain.Profile.Name} was {(murder ? "murdered" : "killed")} by";

        // As it was at the moment of death, if that was noted.
        var slayer = brain.SlainBy is { } noted && noted.By == (bot.LastKiller?.Serial.Value ?? 0) ? noted.Shown : BotRumours.Shown(bot.LastKiller);
        brain.SlainBy = null;

        var item = Made(kind, map, at, $"{fate} {BotCombat.Describe(bot.LastKiller)} {place}", brain.Profile.Serial) with
        {
            Vague = BotRumours.VagueText(kind, place), Doer = murder ? bot.LastKiller.Serial.Value : 0
        };

        // In a dungeon the item is at the entrance, the body is not.
        Add(slayer is { } player ? Naming(item, player, $"{fate} {player.Name} {place}", $"{fate} you {place}") : item, bot.Map, bot.Location);
    }

    private static BotNewsItem Naming(BotNewsItem item, BotShownPlayer player, string named, string toThem) =>
        item with { Named = named, ToThem = toThem, Player = player.Serial, PlayerName = player.Name };

    /// <summary>A bot known as a killer killed a real player at <paramref name="p"/>. An add-on whose bots do that says so; the player is not named.</summary>
    public static void PlayerMurdered(Mobile killer, Map map, Point3D p) => PlayerMurdered(killer, map, p, null);

    /// <summary>
    /// The same, for the player who just died: rumours may name them (shardfolk.rumourPlayerNames), the item's text
    /// does not. Call it while the corpse is there: it keeps the name others saw.
    /// </summary>
    public static void PlayerMurdered(Mobile killer, PlayerMobile victim) =>
        PlayerMurdered(killer, victim.Map, victim.Location, BotRumours.ShownDead(victim));

    private static void PlayerMurdered(Mobile killer, Map map, Point3D p, BotShownPlayer? victim)
    {
        if (!IsReal(map))
        {
            return;
        }

        var seenOn = map;
        var place = BotDanger.DescribeDeathPlace(ref map, p, out var at);
        var fate = $"murdered by {BotCombat.Describe(killer)} {place}";

        var item = Made(BotNewsKind.Murder, map, at, $"a player was {fate}", 0) with
        {
            Vague = BotRumours.VagueText(BotNewsKind.Murder, place), Doer = BotManager.IsBot(killer) ? killer.Serial.Value : 0
        };

        Add(victim is { } player ? Naming(item, player, $"{player.Name} was {fate}", $"you were {fate}") : item, seenOn, p);
    }

    /// <summary>A place is marked dangerous: at first only <paramref name="brain"/>, whose death did it, tells of that.</summary>
    internal static void PlaceDangerous(BotBrain brain, Map map, Point3D p, string text)
    {
        if (Add(Made(BotNewsKind.PlaceDangerous, map, p, text, 0) with { Vague = text }, null, p) is { } item)
        {
            BotRumours.Hold(brain.Profile.Serial, item, 0, 0);
        }
    }

    /// <summary>Was somebody murdered within <paramref name="tiles"/> of here in the last hour?</summary>
    public static bool MurderNear(Map map, Point3D p, int tiles)
    {
        var now = Core.TickCount;

        for (var i = _items.Count - 1; i >= 0 && now - _items[i].Tick < MurderWarnMs; i--)
        {
            if (_items[i].Kind == BotNewsKind.Murder && _items[i].Map == map && BotEconomy.Distance(_items[i].At, p) <= tiles)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A bot opened a shop for the first time (an add-on that runs shops says so).</summary>
    public static void ShopOpened(BotBrain brain, Map map, Point3D at)
    {
        if (brain != null)
        {
            Add(BotNewsKind.ShopOpened, map, at, $"{brain.Profile.Name} opened a shop {BotDanger.Where(map, at)}", brain.Profile.Serial);
        }
    }

    /// <summary>One such item per facet in this long: hundreds of bots reach goals, and other news must not drown in them.</summary>
    public const int GoalEveryMs = 10 * 60 * 1000;

    /// <summary>
    /// A bot reached something worth telling. <paramref name="deed"/> follows its name: "became a grandmaster of
    /// tailoring". False if the facet had such news within <see cref="GoalEveryMs"/>: then it is left out.
    /// </summary>
    public static bool GoalReached(BotBrain brain, Map map, Point3D at, string deed)
    {
        if (brain == null || map == null || map == Map.Internal)
        {
            return false;
        }

        var now = Core.TickCount;

        for (var i = _items.Count - 1; i >= 0 && now - _items[i].Tick < GoalEveryMs; i--)
        {
            if (_items[i].Kind == BotNewsKind.GoalReached && _items[i].Map == map)
            {
                return false;
            }
        }

        Add(Made(BotNewsKind.GoalReached, map, at, $"{brain.Profile.Name} {deed}", brain.Profile.Serial) with { Vague = $"somebody {deed}" }, map, at);
        return true;
    }

    /// <summary>
    /// What a bot at <paramref name="from"/> would tell: the nearest of the fresh items on this facet, else the
    /// newest; null if there is none. <paramref name="only"/> limits it to one kind, <paramref name="notAbout"/>
    /// leaves out news about that bot (itself).
    /// </summary>
    public static BotNewsItem Latest(Map map, Point3D from, BotNewsKind? only = null, uint notAbout = 0)
    {
        Prune();
        var now = Core.TickCount;
        BotNewsItem best = null;
        var bestDist = int.MaxValue;

        for (var i = _items.Count - 1; i >= 0; i--)
        {
            var item = _items[i];

            if (item.Map != map || !IsOfKind(item, only) || notAbout != 0 && item.Subject == notAbout)
            {
                continue;
            }

            if (now - item.Tick >= FreshMs)
            {
                // From here on everything is older still.
                return best ?? item;
            }

            var d = BotEconomy.Distance(from, item.At);

            if (d < bestDist)
            {
                best = item;
                bestDist = d;
            }
        }

        return best;
    }

    /// <summary>Is it of this kind (null = any)? A murder is a death too.</summary>
    internal static bool IsOfKind(BotNewsItem item, BotNewsKind? only) =>
        only == null || item.Kind == only || only == BotNewsKind.BotDied && item.Kind == BotNewsKind.Murder;

    private static void Prune()
    {
        var now = Core.TickCount;
        var old = 0;

        while (old < _items.Count && now - _items[old].Tick >= KeepMs)
        {
            old++;
        }

        if (old > 0)
        {
            _items.RemoveRange(0, old);
        }
    }

    /// <summary>True for a wild creature strong enough to talk about.</summary>
    // IsWild and not just Controlled: at its death event a pet is deleted and not Controlled any more, but it had an owner.
    public static bool IsStrong(BaseCreature bc) =>
        bc.IsWild && !bc.Summoned && !bc.NoKillAwards && !bc.IsBonded && BotCombat.Threat(bc) >= StrongThreat;

    // Where a creature fell. A deleted one has no map: its corpse has, and with no corpse, whoever killed it.
    private static bool TryFell(BaseCreature bc, out Map map, out Point3D at)
    {
        at = bc.Location;
        map = bc.Map;

        if (IsReal(map))
        {
            return true;
        }

        if (bc.Corpse is { Deleted: false } corpse && IsReal(corpse.Map))
        {
            at = corpse.GetWorldLocation();
            map = corpse.Map;
            return true;
        }

        map = bc.LastKiller?.Map;
        return IsReal(map);
    }

    private static bool IsReal(Map map) => map != null && map != Map.Internal;

    // Runs for every creature that dies anywhere: the strength check goes first and ends nearly all of them.
    [OnEvent(nameof(CreatureEvents.CreatureDeathEvent))]
    public static void OnCreatureDeath(BaseCreature bc)
    {
        if (!BotConfig.Enabled || !IsStrong(bc) || !TryFell(bc, out var map, out var at))
        {
            return;
        }

        foreach (var m in map.GetMobilesInRange<PlayerMobile>(at, NearTiles))
        {
            if (!m.Alive || !BotManager.IsBot(m))
            {
                continue;
            }

            AddKill(KillOf(bc));
            return;
        }
    }

    /// <summary>The kill as news, taken at the death event. Its text never names a player. Null if nobody can say on which facet it was.</summary>
    public static BotKill KillOf(BaseCreature bc)
    {
        if (!TryFell(bc, out var map, out var at))
        {
            return null;
        }

        var killer = BotManager.GetBrain(bc.LastKiller);
        var by = bc.LastKiller == null ? "" : killer != null ? $" by {killer.Profile.Name}" : $" by {BotCombat.Describe(bc.LastKiller)}";
        var fell = $"{BotCombat.Describe(bc)} was brought down";
        var place = BotDanger.Where(map, at);
        var kill = new BotKill(bc.Serial.Value, map, at, $"{fell}{by} {place}") { Doer = killer?.Profile.Serial ?? 0 };

        return BotRumours.Shown(bc.LastKiller) is { } player
            ? kill with { Player = player, Named = $"{fell} by {player.Name} {place}", ToThem = $"{fell} by you {place}" }
            : kill;
    }

    /// <summary>Adds a strong kill bots near it could see, unless it is in the news already.</summary>
    public static void AddKill(BotKill kill) => AddKill(kill, null);

    /// <summary>
    /// The same for a kill <paramref name="heard"/> speaks of though no bot was near when it fell: it knows of it from
    /// then on, as something it was told.
    /// </summary>
    public static void AddKill(BotKill kill, BotBrain heard)
    {
        BotNewsItem item = null;

        foreach (var known in _items)
        {
            if (known.Creature == kill.Creature)
            {
                item = known;
                break;
            }
        }

        if (item == null)
        {
            item = Made(BotNewsKind.StrongKill, kill.Map, kill.At, kill.Text, 0) with
            {
                Creature = kill.Creature, Doer = kill.Doer, Vague = VagueAt(BotNewsKind.StrongKill, kill.Map, kill.At)
            };

            // The kill is a while ago by the time a bot speaks of it: whoever is there now did not see it.
            item = Add(kill.Player is { } player ? Naming(item, player, kill.Named, kill.ToThem) : item, heard == null ? kill.Map : null, kill.At);
        }

        if (heard != null && item != null)
        {
            BotRumours.Hold(heard.Profile.Serial, item, 1, 0);
        }
    }

    internal static void AddForTests(BotNewsItem item) => _items.Add(item);

    internal static void ClearForTests() => _items.Clear();
}
