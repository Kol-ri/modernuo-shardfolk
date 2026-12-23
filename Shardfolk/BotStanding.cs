// =====================================================================================
//  Shardfolk / BotStanding.cs
//
//  The scale on which bots like players: -100 to 100, 0 = neutral. An add-on keeps the score
//  (IBotAddon.Standing); the core and the other add-ons only ask for it (BotAddons.StandingOf),
//  and get null where nobody keeps one.
// =====================================================================================

namespace Server.Shardfolk;

/// <summary>How a bot receives a player it notices.</summary>
public enum BotWelcome
{
    /// <summary>As usual: a greeting, if it feels like it.</summary>
    Greet,

    /// <summary>Not a word. Other bots may still greet the player.</summary>
    Silent,

    /// <summary>It walks off, if it is free to; else not a word.</summary>
    StepAway
}

public static class BotStanding
{
    public const int Max = 100;

    /// <summary>At or above this the player is a friend.</summary>
    public const int Friend = 40;

    /// <summary>At or below this the bot holds a grudge.</summary>
    public const int Grudge = -20;

    public static bool IsFriend(int? standing) => standing >= Friend;

    public static bool IsGrudge(int? standing) => standing <= Grudge;

    /// <summary>"52 (friend)", for staff.</summary>
    public static string Describe(int standing) =>
        $"{standing} ({(IsFriend(standing) ? "friend" : IsGrudge(standing) ? "grudge" : "neutral")})";
}
