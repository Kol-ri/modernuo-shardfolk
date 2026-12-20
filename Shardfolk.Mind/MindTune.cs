// =====================================================================================
//  Shardfolk.Mind / MindTune.cs
//
//  How a bot's traits move the values the core asks about at its decision points
//  (IBotAddon.Tune). Each trait counts from 50: -1 at 0, +1 at 100. A trait at 50 leaves
//  its knobs exactly as set, and traitSpread scales every change (0 = none).
//    Nerve:  flees later when brave (fleeHealthPercent - nerveFleeRange points at most), and
//            stands up to / hunts a stronger foe (fleeDanger, huntMaxDanger up to +25%).
//    Warmth: greets more when friendly, less when grumpy (greet chance, up to +/-50%).
//    Talk:   a talkative bot lingers longer at a hangout (up to +/-40%).
//    Greed:  a greedy bot spends less at player vendors, a generous one more (up to -/+40%).
// =====================================================================================

using System;

namespace Server.Shardfolk;

public static class MindTune
{
    /// <summary><paramref name="value"/> for <paramref name="knob"/> after this bot's traits, with spread <paramref name="spreadPercent"/> and flee range <paramref name="fleeRange"/>.</summary>
    public static double Apply(BotTraits t, BotKnob knob, double value, int spreadPercent, int fleeRange)
    {
        var s = spreadPercent / 100.0;

        // A trait at 50 (or no spread) leaves the value exactly as it came, even outside the clamps below.
        if (s <= 0 || Lean(TraitFor(t, knob)) == 0)
        {
            return value;
        }

        return knob switch
        {
            BotKnob.FleeHealthPercent  => Math.Clamp(value - Lean(t.Nerve) * fleeRange * s, 0, 100),
            BotKnob.FleeDanger         => Math.Max(0.01, value * (1 + 0.25 * Lean(t.Nerve) * s)),
            BotKnob.HuntMaxDanger      => Math.Max(0.01, value * (1 + 0.25 * Lean(t.Nerve) * s)),
            BotKnob.GreetChance        => Math.Clamp(value * (1 + 0.5 * Lean(t.Warmth) * s), 0, 100),
            BotKnob.HangoutSeconds     => Math.Max(1, value * (1 + 0.4 * Lean(t.Talk) * s)),
            BotKnob.VendorSpendPerHour => Math.Max(1, value * (1 - 0.4 * Lean(t.Greed) * s)),
            _                          => value
        };
    }

    // The trait that moves each knob.
    private static int TraitFor(BotTraits t, BotKnob knob) =>
        knob switch
        {
            BotKnob.FleeHealthPercent or BotKnob.FleeDanger or BotKnob.HuntMaxDanger => t.Nerve,
            BotKnob.GreetChance                                                    => t.Warmth,
            BotKnob.HangoutSeconds                                                 => t.Talk,
            BotKnob.VendorSpendPerHour                                             => t.Greed,
            _                                                                      => BotTraits.NeutralValue
        };

    /// <summary>A trait as -1 (0) .. 0 (50) .. +1 (100).</summary>
    public static double Lean(int trait) => (BotTraits.Clamp(trait) - BotTraits.NeutralValue) / 50.0;
}
