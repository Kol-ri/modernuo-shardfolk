// =====================================================================================
//  Shardfolk.Mind / MindTraits.cs
//
//  Rolling a bot's Warmth, Greed and Nerve (BotTraits; Talk is its Chattiness and is never
//  changed here). An existing bot's traits come from words in its persona text, measured
//  against the average persona of all bots (persona words are lopsided), plus a spread fixed
//  by its serial: the same bot gets the same traits while the population is the same. A new
//  bot gets a random temperament before its job is rolled (cautious bots lean to crafting,
//  mining and trade, brave ones to adventuring), then its traits are fitted to that job's
//  range. Pure functions apart from the random rolls and the running average; game loop.
// =====================================================================================

using System;

namespace Server.Shardfolk;

public static class MindTraits
{
    // Persona words and how far each moves Warmth, Greed and Nerve. Matched case-insensitively
    // anywhere in the persona ("complain" also matches "complains").
    private static readonly (string Word, int Warmth, int Greed, int Nerve)[] Keywords =
    {
        ("gruff", -15, 0, 0),
        ("blunt", -8, 0, 0),
        ("sarcastic", -6, 0, 0),
        ("complain", -4, 0, 0),
        ("judges people", -8, 0, 0),
        ("arrogant", -12, 0, 10),
        ("prefers the wilderness", -3, 0, 5),
        ("long conversation", -8, 0, 0),
        ("friendly", 20, 0, 0),
        ("polite", 15, 0, 0),
        ("chatty", 12, 0, 0),
        ("gossip", 8, 0, 0),
        ("trading news", 5, 0, 0),
        ("to anyone who will listen", 5, 0, 0),
        ("likes giving", 5, -5, 0),
        ("unasked-for tips", 8, -5, 0),
        ("asks others for advice", 8, 0, -8),
        ("holds the town together", 5, -5, 0),
        ("haggles", 0, 12, 0),
        ("shrewd", 0, 10, 0),
        ("profit", 0, 6, 0),
        ("bargain", 0, 5, 0),
        ("short of gold", 0, 6, 0),
        ("collector", 0, 5, 0),
        ("wealthy", 0, 5, 0),
        ("saving up", 0, 5, 0),
        ("battle-scarred", 0, 0, 15),
        ("dangerous monsters", 0, 0, 5),
        ("confident", 0, 0, 15),
        ("veteran", 0, 0, 12),
        ("battle mage", 0, 0, 12),
        ("used to hunt", 0, 0, 5),
        ("nervous", 0, 0, -20),
        ("superstitious", 0, 0, -6),
        ("apprentice", 0, 0, -8),
        ("newcomer", 0, 0, -12),
        ("still learning", 0, 0, -5),
        ("counting their reagents", 0, 5, -5),
    };

    // Each trait's own spread around what the persona says, from the serial: +/- this many points.
    private const int SerialSpread = 18;

    // How far a persona may pull a trait away from the population's average, either way.
    private const int MaxLean = 20;

    // Running total of every known bot's persona lean, for its average (game loop only).
    private static long _sumWarmth, _sumGreed, _sumNerve;
    private static int _leanCount;

    // Rolled traits stay off the very ends, so every bot keeps a little of each side.
    private const int Lowest = 5;
    private const int Highest = 95;

    // Salts so the three traits (and a re-roll) do not move together.
    private const ulong WarmthSalt = 0x57A3;
    private const ulong GreedSalt = 0x6E1D;
    private const ulong NerveSalt = 0x4C29;

    /// <summary>How far the persona's words move each trait (sum of the matching keywords).</summary>
    public static (int Warmth, int Greed, int Nerve) PersonaLean(string persona)
    {
        int w = 0, g = 0, n = 0;

        if (string.IsNullOrEmpty(persona))
        {
            return (w, g, n);
        }

        foreach (var (word, dw, dg, dn) in Keywords)
        {
            if (persona.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                w += dw;
                g += dg;
                n += dn;
            }
        }

        return (w, g, n);
    }

    /// <summary>
    /// The average persona lean of every bot noted so far. Persona words are lopsided (many more
    /// grumpy words than friendly ones, and only greedy words for Greed), so a persona is measured
    /// against this average: it still pulls its bot, but common words do not tip the whole population.
    /// </summary>
    public static (int Warmth, int Greed, int Nerve) Centre =>
        _leanCount == 0
            ? (0, 0, 0)
            : ((int)Math.Round((double)_sumWarmth / _leanCount), (int)Math.Round((double)_sumGreed / _leanCount),
                (int)Math.Round((double)_sumNerve / _leanCount));

    /// <summary>Adds one bot's persona to <see cref="Centre"/>. Game loop.</summary>
    public static void NoteLean(string persona)
    {
        var (w, g, n) = PersonaLean(persona);
        _sumWarmth += w;
        _sumGreed += g;
        _sumNerve += n;
        _leanCount++;
    }

    /// <summary>Forgets every noted persona (start-up and tests).</summary>
    public static void ResetCentre()
    {
        _sumWarmth = _sumGreed = _sumNerve = 0;
        _leanCount = 0;
    }

    /// <summary>The persona's lean against <paramref name="centre"/>, each trait within +/- MaxLean.</summary>
    public static (int Warmth, int Greed, int Nerve) RelativeLean(string persona, (int Warmth, int Greed, int Nerve) centre)
    {
        var (w, g, n) = PersonaLean(persona);
        return (
            Math.Clamp(w - centre.Warmth, -MaxLean, MaxLean),
            Math.Clamp(g - centre.Greed, -MaxLean, MaxLean),
            Math.Clamp(n - centre.Nerve, -MaxLean, MaxLean)
        );
    }

    /// <summary>
    /// Traits for a bot that has none yet: its persona's lean (against <see cref="Centre"/>) plus a
    /// spread from <paramref name="seed"/> (its serial, so the result is the same on every run while
    /// the population stays the same). Talk is <paramref name="chattiness"/>.
    /// </summary>
    public static BotTraits Roll(string persona, ulong seed, int chattiness) => Roll(persona, seed, chattiness, Centre);

    public static BotTraits Roll(string persona, ulong seed, int chattiness, (int Warmth, int Greed, int Nerve) centre)
    {
        var (w, g, n) = RelativeLean(persona, centre);

        return new BotTraits(
            Fit(BotTraits.NeutralValue + w + Spread(seed, WarmthSalt)),
            Fit(BotTraits.NeutralValue + g + Spread(seed, GreedSalt)),
            Fit(BotTraits.NeutralValue + n + Spread(seed, NerveSalt)),
            BotTraits.Clamp(chattiness)
        );
    }

    /// <summary>A random temperament for a new bot, before its job is rolled.</summary>
    public static BotTraits Temperament() =>
        new(Utility.RandomMinMax(15, 85), Utility.RandomMinMax(15, 85), Utility.RandomMinMax(15, 85), BotTraits.NeutralValue);

    /// <summary>
    /// A new bot's traits: its temperament (a fresh one if none) moved by its persona's words, then
    /// fitted into its job's range. Talk is its Chattiness.
    /// </summary>
    public static BotTraits ForNewBot(BotProfile profile, BotTraits? temperament)
    {
        var t = temperament ?? Temperament();
        var (w, g, n) = RelativeLean(profile.Persona, Centre);
        var r = RangeOf(profile.Job);

        return new BotTraits(
            Math.Clamp(t.Warmth + w / 2, r.Warmth.Min, r.Warmth.Max),
            Math.Clamp(t.Greed + g / 2, r.Greed.Min, r.Greed.Max),
            Math.Clamp(t.Nerve + n / 2, r.Nerve.Min, r.Nerve.Max),
            BotTraits.Clamp(profile.Chattiness)
        );
    }

    /// <summary>
    /// A job's weight in a new bot's roll: a brave temperament favours adventurers and mages, a
    /// cautious one crafters, miners and merchants, by up to half again. Neutral Nerve changes nothing.
    /// </summary>
    public static int JobWeight(BotTraits temperament, string job, int weight)
    {
        if (weight <= 0)
        {
            return weight;
        }

        var lean = (temperament.Nerve - BotTraits.NeutralValue) / 50.0;
        var fighter = job is "adventurer" or "mage";
        var careful = job is "crafter" or "miner" or "merchant";

        var factor = lean switch
        {
            > 0 when fighter  => 1 + 0.5 * lean,
            < 0 when careful  => 1 - 0.5 * lean,
            _                 => 1.0
        };

        return Math.Max(1, (int)Math.Round(weight * factor));
    }

    /// <summary>Stores <paramref name="traits"/> in the profile and marks it rolled. Talk (Chattiness) is left alone.</summary>
    public static void Apply(BotProfile profile, BotTraits traits)
    {
        profile.Warmth = traits.Warmth;
        profile.Greed = traits.Greed;
        profile.Nerve = traits.Nerve;
        profile.TraitsRolled = true;
    }

    /// <summary>The seed an existing bot's traits are rolled from: its serial.</summary>
    public static ulong SeedOf(uint serial) => serial;

    // +/- SerialSpread, fixed by the seed and the trait's salt (SplitMix64 finaliser).
    private static int Spread(ulong seed, ulong salt)
    {
        var z = seed * 0x9E3779B97F4A7C15UL + salt;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;

        return (int)(z % (2 * SerialSpread + 1)) - SerialSpread;
    }

    private static int Fit(int value) => Math.Clamp(value, Lowest, Highest);

    private readonly record struct Range(int Min, int Max);

    private readonly record struct JobRange(Range Warmth, Range Greed, Range Nerve);

    // What each job's people tend to be like. Warmth and Greed stay roughly centred on 50, so no job
    // tips the population; Nerve leans by job (adventurers brave, miners and crafters careful).
    // Unknown jobs take the wide default.
    private static JobRange RangeOf(string job) =>
        job?.ToLowerInvariant() switch
        {
            "adventurer" => new JobRange(new Range(20, 80), new Range(25, 75), new Range(45, 95)),
            "mage"       => new JobRange(new Range(20, 80), new Range(25, 75), new Range(35, 90)),
            "crafter"    => new JobRange(new Range(20, 80), new Range(25, 75), new Range(15, 65)),
            "miner"      => new JobRange(new Range(20, 75), new Range(25, 75), new Range(15, 65)),
            "merchant"   => new JobRange(new Range(25, 80), new Range(30, 85), new Range(15, 60)),
            "builder"    => new JobRange(new Range(25, 80), new Range(25, 80), new Range(20, 65)),
            "socialite"  => new JobRange(new Range(35, 90), new Range(20, 75), new Range(20, 70)),
            _            => new JobRange(new Range(Lowest, Highest), new Range(Lowest, Highest), new Range(Lowest, Highest))
        };
}
