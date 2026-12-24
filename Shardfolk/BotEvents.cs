// =====================================================================================
//  Shardfolk / BotEvents.cs
//
//  Things that happen to bots, for add-ons to listen to. Raised on the game loop by the
//  core (purchases, fights, deaths) or by an add-on through the Raise methods (party
//  changes), so add-ons hear about each other's doings without naming each other.
//  Handlers run inside the core's own step: keep them short and never let them throw.
// =====================================================================================

using System;
using Server.Items;
using Server.Logging;
using Server.Mobiles;

namespace Server.Shardfolk;

/// <summary>How a fight ended, from the bot's side.</summary>
public enum BotFightOutcome
{
    /// <summary>It defended itself against an attacker.</summary>
    Defended,

    /// <summary>It hunted a creature.</summary>
    Hunted,

    /// <summary>It ran from an attacker that has stopped chasing it.</summary>
    Fled,

    /// <summary>It fought under an add-on's control (a party companion, say).</summary>
    Controlled,
}

public static class BotEvents
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotEvents));

    /// <summary>
    /// A bot bought from a vendor: (brain, vendor, owner, item, amount, total price). The owner
    /// is the player who owns a player vendor, null for an NPC shop.
    /// </summary>
    public static event Action<BotBrain, Mobile, Mobile, string, int, int> VendorBought;

    /// <summary>
    /// A bot bought <c>item</c> from a player vendor and holds it now: (brain, vendor, owner, item,
    /// total price). Raised after <see cref="VendorBought"/>.
    /// </summary>
    public static event Action<BotBrain, Mobile, Mobile, Item, int> ItemBought;

    /// <summary>A bot joined (true) or left (false) a player's party: (brain, player, joined).</summary>
    public static event Action<BotBrain, Mobile, bool> PartyChanged;

    /// <summary>A bot's fight with <c>foe</c> is over: (brain, foe, outcome, foe killed).</summary>
    public static event Action<BotBrain, Mobile, BotFightOutcome, bool> FightEnded;

    /// <summary>A bot died: (brain, killer or null, place as text, e.g. "at Britain Mine").</summary>
    public static event Action<BotBrain, Mobile, string> Died;

    /// <summary>
    /// A real player did something to a bot, or for it: (brain, player, deed). An attack or a kill only if
    /// the player struck first (<see cref="BotDeeds"/>).
    /// </summary>
    public static event Action<BotBrain, PlayerMobile, BotPlayerDeed> PlayerDeed;

    internal static void RaiseVendorBought(BotBrain brain, Mobile vendor, Mobile owner, string item, int amount, int price)
    {
        if (brain != null && VendorBought != null)
        {
            Run(() => VendorBought(brain, vendor, owner, item, amount, price));
        }
    }

    internal static void RaiseItemBought(BotBrain brain, Mobile vendor, Mobile owner, Item item, int price)
    {
        if (brain != null && item != null && ItemBought != null)
        {
            Run(() => ItemBought(brain, vendor, owner, item, price));
        }
    }

    /// <summary>For an add-on that puts bots in parties. Game loop.</summary>
    public static void RaisePartyChanged(BotBrain brain, Mobile player, bool joined)
    {
        if (brain != null && player != null && PartyChanged != null)
        {
            Run(() => PartyChanged(brain, player, joined));
        }
    }

    /// <summary>For the core and for add-ons that fight with bots (companions). Game loop.</summary>
    public static void RaiseFightEnded(BotBrain brain, Mobile foe, BotFightOutcome outcome, bool killed)
    {
        if (brain != null && foe != null && FightEnded != null)
        {
            Run(() => FightEnded(brain, foe, outcome, killed));
        }
    }

    internal static void RaiseDied(BotBrain brain, Mobile killer, string place)
    {
        if (brain != null && Died != null)
        {
            Run(() => Died(brain, killer, place));
        }
    }

    /// <summary>A bot stands at its own corpse and is about to take its belongings back: (brain, corpse).</summary>
    public static event Action<BotBrain, Corpse> CorpseReached;

    internal static void RaiseCorpseReached(BotBrain brain, Corpse corpse)
    {
        if (brain != null && CorpseReached != null)
        {
            Run(() => CorpseReached(brain, corpse));
        }
    }

    /// <summary>For the core, and for an add-on that trades with players. Game loop.</summary>
    public static void RaisePlayerDeed(BotBrain brain, PlayerMobile player, BotPlayerDeed deed)
    {
        if (brain != null && player != null && PlayerDeed != null)
        {
            Run(() => PlayerDeed(brain, player, deed));
        }
    }

    // A listener's bug must not break the bot's step that raised the event.
    private static void Run(Action raise)
    {
        try
        {
            raise();
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk: a bot event listener failed");
        }
    }
}
