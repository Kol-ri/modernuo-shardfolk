// =====================================================================================
//  Shardfolk.PvP / PvpReactions.cs
//
//  Killers and hunters react like people: each thing they do waits a fresh random moment
//  between reactionMinMs and reactionMaxMs, now and then a slow one, now and then one they miss
//  and try again. Their traits lean on it; neutral traits leave only the chance.
// =====================================================================================

using System;

namespace Server.Shardfolk;

public static class PvpReactions
{
    // In percent: twice as slow, and missed altogether (three times).
    private const int SlowPercent = 10;
    private const int MissedPercent = 5;

    // How much of the range a fearless bot cuts off its waits (and a timid one adds).
    private const double NerveShare = 0.3;

    private const int ChaseMs = 12_000;
    private const int MinChaseMs = 5_000;

    /// <summary>Tests: decides every chance; gets n, returns 0 to n - 1.</summary>
    internal static Func<int, int> DiceForTests;

    internal static int Roll(int n) => DiceForTests?.Invoke(n) ?? Utility.Random(n);

    /// <summary>-1 to 1: how far a trait leans from neutral.</summary>
    internal static double Lean(int trait) => (Math.Clamp(trait, 0, 100) - BotTraits.NeutralValue) / (double)BotTraits.NeutralValue;

    /// <summary>A fresh wait before the next thing it does.</summary>
    public static int Delay(BotTraits traits)
    {
        var range = PvpConfig.ReactionMaxMs - PvpConfig.ReactionMinMs;
        var at = Roll(1001) / 1000.0 - Lean(traits.Nerve) * NerveShare;
        var ms = PvpConfig.ReactionMinMs + (int)(range * Math.Clamp(at, 0, 1));
        var slip = Roll(100);

        return slip < MissedPercent ? ms * 3 : slip < MissedPercent + SlowPercent ? ms * 2 : ms;
    }

    /// <summary>How long it keeps after a target it cannot reach: a greedy bot too long.</summary>
    public static int ChaseFor(BotTraits traits) => Math.Max(MinChaseMs, (int)(ChaseMs * (1 + 0.8 * Lean(traits.Greed))));

    /// <summary>Once per fight, when a badly hurt target runs: a warm bot may let it go.</summary>
    public static bool LetsGo(BotTraits traits) => Lean(traits.Warmth) is var lean and > 0 && Roll(100) < lean * 60;

    /// <summary>Once per fight: a talkative bot says something first, which costs it a moment. Only with a personality add-on.</summary>
    public static bool Taunts(BotTraits traits) =>
        BotAddons.TraitsActive && Lean(traits.Talk) is var lean and > 0 && Roll(100) < lean * 60;
}
