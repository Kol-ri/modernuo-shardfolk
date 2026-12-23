// =====================================================================================
//  Shardfolk / BotDeeds.cs
//
//  What players do to and for bots, told to add-ons as one event (BotEvents.PlayerDeed): an
//  attack, a kill, a heal, a resurrection (here), a trade or a gift of gold (raised by the
//  add-on that runs trades).
//
//  An attack counts only if the player struck first. Every harmful act between a bot and a
//  player (pets and summons act for their master) goes through EventSink.AggressiveAction:
//  the first one opens a fight and says who started it, later ones by either side keep it
//  open, and two quiet minutes close it. A companion ordered onto a player starts the fight
//  itself, so what that player does back is no attack.
//
//  Heals and resurrections come from the ModernUO patches (patches/README.md). Without them
//  they are simply never told. Game loop only; nothing here is saved.
// =====================================================================================

using System.Collections.Generic;
using Server.Collections;
using Server.Mobiles;

namespace Server.Shardfolk;

/// <summary>What a player did to a bot.</summary>
public enum BotDeed
{
    /// <summary>Struck first, once per fight.</summary>
    Attacked,

    /// <summary>Killed it, having struck first. The attack is told before it.</summary>
    Killed,

    /// <summary>Gave it back lost health.</summary>
    Healed,

    Resurrected,

    /// <summary>Finished a trade with it.</summary>
    Traded,

    /// <summary>Gave it gold for nothing.</summary>
    GaveGold
}

/// <summary>
/// One deed: <paramref name="Gold"/> for a gift, <paramref name="What"/> for a trade ("you sold 50 boards to
/// them for 200 gold"), <paramref name="ByPet"/> when the player's pet or summon did it.
/// </summary>
public readonly record struct BotPlayerDeed(BotDeed Kind, int Gold = 0, string What = null, bool ByPet = false);

public static class BotDeeds
{
    // A fight neither side has renewed for this long is over: the next blow starts another.
    private const int FightMs = 2 * 60 * 1000;

    // Mending what they did themselves earns a player nothing for this long. Also how long a record is kept.
    private const int HurtMs = 10 * 60 * 1000;

    // Several bandages in one fight are one deed.
    private const int HealGapMs = 60 * 1000;

    private const int PruneAt = 256;

    private sealed class Dealings
    {
        // A fight is open, who started it, and when either last struck.
        public bool Fighting;
        public bool PlayerFirst;
        public long StruckAt;

        public bool Hurt;
        public long HurtAt;

        public bool Healed;
        public long HealedAt;
    }

    private static readonly Dictionary<(uint Bot, uint Player), Dealings> _dealings = new();

    internal static void Start() => EventSink.AggressiveAction += OnAggressiveAction;

    internal static void ClearForTests() => _dealings.Clear();

    /// <summary>The real player behind a mobile: themselves, or the master of a pet or summon. Null for bots and wild creatures.</summary>
    public static PlayerMobile PlayerBehind(Mobile m, out bool pet)
    {
        var player = m switch
        {
            PlayerMobile pm                                                  => pm,
            BaseCreature { Controlled: true, ControlMaster: PlayerMobile pm } => pm,
            BaseCreature { Summoned: true, SummonMaster: PlayerMobile pm }    => pm,
            _                                                                => null
        };

        pet = player != null && player != m;
        return player is { Deleted: false } && !BotManager.IsBot(player) && !BotManager.IsDormant(player) ? player : null;
    }

    private static void OnAggressiveAction(AggressiveActionEventArgs e) => NoteStrike(e.Aggressed, e.Aggressor);

    /// <summary>One harmful act, by anyone on anyone; only those between a bot and a player matter.</summary>
    internal static void NoteStrike(Mobile struck, Mobile by)
    {
        if (BotManager.GetBrain(struck) is { } brain)
        {
            if (PlayerBehind(by, out var pet) is { } attacker)
            {
                var d = Get(brain, attacker);
                d.Hurt = true;
                d.HurtAt = Core.TickCount;

                if (Strike(d, true))
                {
                    BotEvents.RaisePlayerDeed(brain, attacker, new BotPlayerDeed(BotDeed.Attacked, ByPet: pet));
                }
            }
        }
        else if (BotManager.GetBrain(by) is { } striker && PlayerBehind(struck, out _) is { } victim)
        {
            Strike(Get(striker, victim), false);
        }
    }

    // True if this blow opened a fight the player started.
    private static bool Strike(Dealings d, bool byPlayer)
    {
        var now = Core.TickCount;
        var opens = !d.Fighting || now - d.StruckAt >= FightMs;
        d.Fighting = true;
        d.StruckAt = now;

        if (opens)
        {
            d.PlayerFirst = byPlayer;
        }

        return opens && byPlayer;
    }

    /// <summary>
    /// The bot died by <paramref name="killer"/>. A death with no blow on record counts as the player's own attack.
    /// An add-on that has taken over a bot, and so handles its death, calls this once when it dies.
    /// </summary>
    public static void NoteDeath(BotBrain brain, Mobile killer)
    {
        if (brain == null || PlayerBehind(killer, out var pet) is not { } player)
        {
            return;
        }

        var d = Get(brain, player);
        var known = d.Fighting;
        var playerFirst = d.PlayerFirst;

        // The next blow, after it is back on its feet, is a new fight.
        d.Fighting = false;
        d.Hurt = true;
        d.HurtAt = Core.TickCount;

        if (known && !playerFirst)
        {
            return;
        }

        if (!known)
        {
            BotEvents.RaisePlayerDeed(brain, player, new BotPlayerDeed(BotDeed.Attacked, ByPet: pet));
        }

        BotEvents.RaisePlayerDeed(brain, player, new BotPlayerDeed(BotDeed.Killed, ByPet: pet));
    }

    /// <summary>
    /// <paramref name="from"/> gave the bot back <paramref name="restored"/> health. Only a real player counts,
    /// not one who (or whose pet) hurt the bot lately, and once a minute.
    /// </summary>
    internal static void NoteHeal(BotBrain brain, int restored, Mobile from)
    {
        if (restored <= 0 || Helper(brain, from) is not { } player)
        {
            return;
        }

        var d = Get(brain, player);
        var now = Core.TickCount;

        if (HurtBy(brain.Body, d, player) || d.Healed && now - d.HealedAt < HealGapMs)
        {
            return;
        }

        d.Healed = true;
        d.HealedAt = now;
        BotEvents.RaisePlayerDeed(brain, player, new BotPlayerDeed(BotDeed.Healed));
    }

    /// <summary><paramref name="healer"/> brought the bot back to life. Not a deed if they (or their pet) hurt or killed it lately.</summary>
    internal static void NoteResurrection(BotBrain brain, Mobile healer)
    {
        if (Helper(brain, healer) is { } player && !HurtBy(brain.Body, Get(brain, player), player))
        {
            BotEvents.RaisePlayerDeed(brain, player, new BotPlayerDeed(BotDeed.Resurrected));
        }
    }

    // A player in person: not the bot itself, another bot, an NPC or a pet.
    private static PlayerMobile Helper(BotBrain brain, Mobile from) =>
        brain?.Body is { } bot && from is PlayerMobile && from != bot ? PlayerBehind(from, out _) : null;

    private static bool HurtBy(PlayerMobile bot, Dealings d, PlayerMobile player)
    {
        if (d.Hurt && Core.TickCount - d.HurtAt < HurtMs)
        {
            return true;
        }

        foreach (var entry in bot.DamageEntries)
        {
            if (!entry.HasExpired && PlayerBehind(entry.Damager, out _) == player)
            {
                return true;
            }
        }

        return false;
    }

    private static Dealings Get(BotBrain brain, PlayerMobile player)
    {
        var key = (brain.Profile.Serial, player.Serial.Value);

        if (!_dealings.TryGetValue(key, out var d))
        {
            Prune();
            _dealings[key] = d = new Dealings();
        }

        return d;
    }

    private static void Prune()
    {
        if (_dealings.Count < PruneAt)
        {
            return;
        }

        var now = Core.TickCount;

        // Removing while enumerating is allowed for Dictionary.
        foreach (var (key, d) in _dealings)
        {
            if ((!d.Fighting || now - d.StruckAt >= HurtMs) && (!d.Hurt || now - d.HurtAt >= HurtMs) &&
                (!d.Healed || now - d.HealedAt >= HealGapMs))
            {
                _dealings.Remove(key);
            }
        }
    }

    /// <summary>The bot is gone: what happened between it and players goes.</summary>
    internal static void Forget(uint bot)
    {
        foreach (var key in _dealings.Keys)
        {
            if (key.Bot == bot)
            {
                _dealings.Remove(key);
            }
        }
    }
}
