// =====================================================================================
//  Shardfolk / BotNews.cs
//
//  What happened lately, for bots to tell: a bot died, a place became dangerous, a bot opened
//  a shop, a strong creature fell near a bot. A small list in memory, never saved, never with
//  a player's name in it ("a player", as BotCombat.Describe says). Each item has an id and a
//  kind. Added to as things happen (no timer), read when somebody asks. Game loop only.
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
    StrongKill
}

/// <param name="Id">Rises by one with each item, from 1 at start-up.</param>
/// <param name="Map">The facet it happened on.</param>
/// <param name="At">Where.</param>
/// <param name="Tick">Core.TickCount when it happened.</param>
/// <param name="Text">A clause without a full stop: "Bob Hale was killed by an orc at the old mine".</param>
/// <param name="Subject">The serial of the bot it is about, or 0.</param>
public sealed record BotNewsItem(long Id, BotNewsKind Kind, Map Map, Point3D At, long Tick, string Text, uint Subject);

public static class BotNews
{
    public const int MaxItems = 50;

    /// <summary>Older than this is no news.</summary>
    public const int KeepMs = 3 * 60 * 60 * 1000;

    /// <summary>Among items this new, the nearest is told; else the newest.</summary>
    public const int FreshMs = 15 * 60 * 1000;

    /// <summary>
    /// A creature of at least this threat (<see cref="BotCombat.Threat"/>) is worth a word when it falls: above an
    /// ogre or a troll (about 45), below a lich (about 90).
    /// </summary>
    public const double StrongThreat = 60;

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

    /// <summary>Adds an item. The text must not name a player.</summary>
    public static void Add(BotNewsKind kind, Map map, Point3D at, string text, uint subject = 0)
    {
        if (map == null || map == Map.Internal || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        Prune();

        if (_items.Count >= MaxItems)
        {
            _items.RemoveAt(0);
        }

        _items.Add(new BotNewsItem(++_lastId, kind, map, at, Core.TickCount, text, subject));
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
        Add(BotNewsKind.BotDied, map, at, $"{brain.Profile.Name} was killed by {BotCombat.Describe(bot.LastKiller)} {place}", brain.Profile.Serial);
    }

    /// <summary>A bot opened a shop for the first time (an add-on that runs shops says so).</summary>
    public static void ShopOpened(BotBrain brain, Map map, Point3D at)
    {
        if (brain != null)
        {
            Add(BotNewsKind.ShopOpened, map, at, $"{brain.Profile.Name} opened a shop in {BotDanger.RegionName(map, at)}", brain.Profile.Serial);
        }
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

            if (item.Map != map || only != null && item.Kind != only || notAbout != 0 && item.Subject == notAbout)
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
    public static bool IsStrong(BaseCreature bc) =>
        !bc.Controlled && !bc.Summoned && !bc.NoKillAwards && !bc.IsBonded && BotCombat.Threat(bc) >= StrongThreat;

    // Runs for every creature that dies anywhere: the strength check goes first and ends nearly all of them.
    [OnEvent(nameof(CreatureEvents.CreatureDeathEvent))]
    public static void OnCreatureDeath(BaseCreature bc)
    {
        if (!BotConfig.Enabled || !IsStrong(bc) || bc.Map == null || bc.Map == Map.Internal)
        {
            return;
        }

        foreach (var m in bc.Map.GetMobilesInRange<PlayerMobile>(bc.Location, NearTiles))
        {
            if (!m.Alive || !BotManager.IsBot(m))
            {
                continue;
            }

            var by = bc.LastKiller == null ? "" : BotManager.GetBrain(bc.LastKiller) is { } killer ? $" by {killer.Profile.Name}" : $" by {BotCombat.Describe(bc.LastKiller)}";
            Add(BotNewsKind.StrongKill, bc.Map, bc.Location, $"{BotCombat.Describe(bc)} was brought down{by} in {BotDanger.RegionName(bc.Map, bc.Location)}");
            return;
        }
    }

    internal static void AddForTests(BotNewsItem item) => _items.Add(item);

    internal static void ClearForTests() => _items.Clear();
}
