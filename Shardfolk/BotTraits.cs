// =====================================================================================
//  Shardfolk / BotTraits.cs
//
//  A bot's lasting personality as four numbers, 0-100 with 50 = neutral: Warmth (grumpy ..
//  friendly), Greed (generous .. greedy), Nerve (cautious .. brave) and Talk (quiet ..
//  talkative, the profile's Chattiness). The core only stores them in BotProfile and hands
//  them out here; a personality add-on rolls them and decides what they change. While no
//  installed add-on provides traits (IBotAddon.ProvidesTraits), Of() reports every bot as
//  neutral, so values left in bots.json by a removed add-on change nothing.
// =====================================================================================

using System;

namespace Server.Shardfolk;

public readonly record struct BotTraits(int Warmth, int Greed, int Nerve, int Talk)
{
    public const int NeutralValue = 50;

    /// <summary>Every trait at 50 (Talk too).</summary>
    public static readonly BotTraits Neutral = new(NeutralValue, NeutralValue, NeutralValue, NeutralValue);

    /// <summary>True if Warmth, Greed and Nerve are all 50 (Talk is not counted: it is the bot's Chattiness).</summary>
    public bool IsNeutral => Warmth == NeutralValue && Greed == NeutralValue && Nerve == NeutralValue;

    /// <summary>
    /// The traits to act on for <paramref name="profile"/>: the stored Warmth, Greed and Nerve while
    /// an installed add-on provides traits, else 50s; Talk is always its Chattiness. Game loop.
    /// </summary>
    public static BotTraits Of(BotProfile profile)
    {
        if (profile == null)
        {
            return Neutral;
        }

        if (!BotAddons.TraitsActive)
        {
            return Neutral with { Talk = Clamp(profile.Chattiness) };
        }

        return new BotTraits(Clamp(profile.Warmth), Clamp(profile.Greed), Clamp(profile.Nerve), Clamp(profile.Chattiness));
    }

    /// <summary>The stored traits, whether or not an add-on provides them (for staff commands and tests).</summary>
    public static BotTraits Stored(BotProfile profile) =>
        profile == null
            ? Neutral
            : new BotTraits(Clamp(profile.Warmth), Clamp(profile.Greed), Clamp(profile.Nerve), Clamp(profile.Chattiness));

    public static int Clamp(int value) => Math.Clamp(value, 0, 100);
}

/// <summary>A value the core lets add-ons adjust at a decision point (IBotAddon.Tune).</summary>
public enum BotKnob
{
    /// <summary>Percent of max hits at or below which the bot flees (shardfolk.fleeHealthPercent). Read when a fight starts.</summary>
    FleeHealthPercent,

    /// <summary>Threat/power ratio at or above which a fighter flees at once (shardfolk.fleeDanger). Read when a fight starts.</summary>
    FleeDanger,

    /// <summary>Threat/power ratio at or above which the bot will not hunt or go back for its corpse (shardfolk.huntMaxDanger).</summary>
    HuntMaxDanger,

    /// <summary>Percent chance (0-100) that the bot greets a player who comes close; the core's value is its Chattiness.</summary>
    GreetChance,

    /// <summary>Seconds a hangout or stroll lasts, as rolled by the planner.</summary>
    HangoutSeconds,

    /// <summary>Gold the bot may spend at player vendors in an hour (shardfolk.vendorSpendPerHour); never asked when that is 0 (no limit).</summary>
    VendorSpendPerHour,

    /// <summary>
    /// Percent of a crafter's choices that go to an item it can still learn from (shardfolk.crafterTrainPercent).
    /// What is added to the setting goes only to items that earn it gold.
    /// </summary>
    CrafterTrainPercent,
}

/// <summary>Which canned line the core wants (IBotAddon.CannedLine).</summary>
public enum BotLineKind
{
    Greeting,
    Thanks,
    Farewell,

    /// <summary>A reply to a line that is no greeting, thanks, farewell, trade talk or question. May use {0} (what it is doing) and {1} (its trade).</summary>
    General,

    /// <summary>An idle text emote, with its asterisks ("*yawns*").</summary>
    Emote,

    /// <summary>A neutral line or a polite no, said instead of agreeing to something the bot will not do (a dropped promise, a request it does not act on). Never an agreement. May use {0} and {1}.</summary>
    Decline,
}
