// =====================================================================================
//  Shardfolk.Parties / CompanionDanger.cs
//
//  How dangerous a creature is for a given companion, as one number: the creature's threat
//  divided by the companion's power (BotCombat.DangerRatio, shared with the core's hunting).
//  Both scores use what a player would judge by:
//
//    threat = HitsMax / 10 + 2 x average melee damage + Fame / 250
//             + Magery / 5 for a creature that casts (less when it has under 100 mana)
//             + a quarter of one full-health fire breath
//    power  = HitsMax / 10 + (best combat skill + Tactics, or Evaluating Intelligence
//             for a pure mage) / 4
//
//  For a typical adventurer (power ~43) an orc rates ~0.6, an ogre ~1.0, a lich ~2.5 and a
//  dragon ~4.0. CompanionGrowth uses the same ratio to scale what a kill teaches.
// =====================================================================================

using Server.Mobiles;

namespace Server.Shardfolk;

public enum DangerLevel
{
    Fair,
    Dangerous,
    Hopeless
}

public static class CompanionDanger
{
    private static readonly string[] DangerousLines =
    {
        "That's a nasty one, watch my back!",
        "Careful, this one bites hard.",
        "Stay close. This one could hurt us."
    };

    /// <summary>Threat / power. 0 for anything that is not a creature (players, bots).</summary>
    public static double Ratio(PlayerMobile bot, Mobile foe) => BotCombat.DangerRatio(bot, foe, PartyConfig.MinCombatSkill);

    public static DangerLevel Rate(PlayerMobile bot, Mobile foe)
    {
        if (!PartyConfig.Danger)
        {
            return DangerLevel.Fair;
        }

        var ratio = Ratio(bot, foe);

        return ratio >= PartyConfig.DangerRefuse ? DangerLevel.Hopeless
            : ratio >= PartyConfig.DangerWarn ? DangerLevel.Dangerous
            : DangerLevel.Fair;
    }

    /// <summary>The companion's best weapon skill or Magery.</summary>
    public static double CombatSkill(PlayerMobile bot) => BotCombat.CombatSkill(bot);

    /// <summary>What multiplies the combat skill's damage: Tactics for a fighter, Evaluating
    /// Intelligence for a pure mage, so equally skilled mages and fighters rate alike.</summary>
    public static double SupportSkill(PlayerMobile bot) => BotCombat.SupportSkill(bot, PartyConfig.MinCombatSkill);

    public static string DangerousLine() => DangerousLines[Utility.Random(DangerousLines.Length)];

    public static string RefuseLine(Mobile foe) => $"That {Bare(foe.Name)} will kill us both. Say it again if you really mean it.";

    /// <summary>A creature name without its article: "a dragon" -> "dragon".</summary>
    private static string Bare(string name)
    {
        foreach (var article in new[] { "a ", "an ", "the " })
        {
            if (name?.StartsWith(article, System.StringComparison.OrdinalIgnoreCase) == true)
            {
                return name[article.Length..];
            }
        }

        return name;
    }

    public const string ConfirmedLine = "You're sure? Fine, it's your funeral.";
}
