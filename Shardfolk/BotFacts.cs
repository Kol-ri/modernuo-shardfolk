// =====================================================================================
//  Shardfolk / BotFacts.cs
//
//  What a bot knows right now, as plain strings: its trade and activity, the time of day,
//  where it is, something it sells or wants and what it costs at an NPC shop, a dangerous
//  place near it. The LLM prompt's context line uses part of it; add-ons use it to give
//  bots something real to talk about. Captured on the game loop (BotBrain.Facts), so it is
//  safe to hand to a background request.
// =====================================================================================

namespace Server.Shardfolk;

public sealed record BotFacts(
    string Name,
    string Job,
    string Activity,
    string TimeOfDay,
    string Place,
    string NearWaypoint,
    string Sells,
    string Wants,
    string PriceItem,
    int Price,
    string DangerPlace,
    string LatestDeath
)
{
    /// <summary>
    /// The news it would tell (not about itself), a clause without a full stop, or null: with shardfolk.rumours what
    /// it knows (<see cref="BotRumours"/>), and then it may name a player; else from <see cref="BotNews"/>.
    /// </summary>
    public string News { get; init; }

    /// <summary>The bot's first name ("Hank" for "Hank Ironhand").</summary>
    public string FirstName => Name is { } n && n.IndexOf(' ') is var i and > 0 ? n[..i] : Name;
}
