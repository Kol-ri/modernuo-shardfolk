// =====================================================================================
//  Shardfolk / BotNews.cs
//
//  What happened lately, for bots to tell: a bot died, a place became dangerous, a bot opened
//  a shop, a strong creature fell near a bot, a bot reached a great goal, a killer bot murdered
//  somebody. A small list in memory, never saved, never with a player's name in it ("a player", as BotCombat.Describe
//  says). Each item has an id and a kind. Added to as things happen (no timer), read when
//  somebody asks. Game loop only.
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
public sealed record BotNewsItem(long Id, BotNewsKind Kind, Map Map, Point3D At, long Tick, string Text, uint Subject, uint Creature = 0);

/// <summary>A strong creature's fall, for <see cref="BotNews.AddKill"/>.</summary>
public sealed record BotKill(uint Creature, Map Map, Point3D At, string Text);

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

    /// <summary>Adds an item. The text must not name a player.</summary>
    public static void Add(BotNewsKind kind, Map map, Point3D at, string text, uint subject = 0) => Add(kind, map, at, text, subject, 0);

    private static void Add(BotNewsKind kind, Map map, Point3D at, string text, uint subject, uint creature)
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

        _items.Add(new BotNewsItem(++_lastId, kind, map, at, Core.TickCount, text, subject, creature));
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

        Add(
            murder ? BotNewsKind.Murder : BotNewsKind.BotDied, map, at,
            $"{brain.Profile.Name} was {(murder ? "murdered" : "killed")} by {BotCombat.Describe(bot.LastKiller)} {place}", brain.Profile.Serial
        );
    }

    /// <summary>A bot known as a killer killed a real player at <paramref name="p"/>. An add-on whose bots do that says so; the player is not named.</summary>
    public static void PlayerMurdered(Mobile killer, Map map, Point3D p)
    {
        if (map == null || map == Map.Internal)
        {
            return;
        }

        var place = BotDanger.DescribeDeathPlace(ref map, p, out var at);
        Add(BotNewsKind.Murder, map, at, $"a player was murdered by {BotCombat.Describe(killer)} {place}");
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

        Add(BotNewsKind.GoalReached, map, at, $"{brain.Profile.Name} {deed}", brain.Profile.Serial);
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

            if (item.Map != map || only != null && item.Kind != only && !(only == BotNewsKind.BotDied && item.Kind == BotNewsKind.Murder) || notAbout != 0 && item.Subject == notAbout)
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

    /// <summary>The kill as news, taken at the death event. Never names a player. Null if nobody can say on which facet it was.</summary>
    public static BotKill KillOf(BaseCreature bc)
    {
        if (!TryFell(bc, out var map, out var at))
        {
            return null;
        }

        var by = bc.LastKiller == null ? "" : BotManager.GetBrain(bc.LastKiller) is { } killer ? $" by {killer.Profile.Name}" : $" by {BotCombat.Describe(bc.LastKiller)}";
        return new BotKill(bc.Serial.Value, map, at, $"{BotCombat.Describe(bc)} was brought down{by} {BotDanger.Where(map, at)}");
    }

    /// <summary>Adds a strong kill a bot knows of, unless it is in the news already.</summary>
    public static void AddKill(BotKill kill)
    {
        foreach (var item in _items)
        {
            if (item.Creature == kill.Creature)
            {
                return;
            }
        }

        Add(BotNewsKind.StrongKill, kill.Map, kill.At, kill.Text, 0, kill.Creature);
    }

    internal static void AddForTests(BotNewsItem item) => _items.Add(item);

    internal static void ClearForTests() => _items.Clear();
}
