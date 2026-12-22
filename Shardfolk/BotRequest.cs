// =====================================================================================
//  Shardfolk / BotRequest.cs
//
//  Something a player asks a bot to do ("wait here", "take me to the bank", "sell me 50
//  boards"). An add-on that understands speech builds a BotRequest and calls BotRequests.Ask;
//  the first add-on whose TryRequest takes it starts the deed or refuses, and says so itself.
//  When none does, the bot says an honest canned no. Every line about a deed is canned, and a
//  yes is only ever said once the deed has started. Game loop only.
// =====================================================================================

using System;
using Server.Mobiles;

namespace Server.Shardfolk;

public enum BotRequestKind
{
    /// <summary>The bot follows the player.</summary>
    Follow,

    /// <summary>The bot leads the player to a place.</summary>
    Guide,

    /// <summary>The bot stays where it is.</summary>
    Wait,

    /// <summary>The bot walks off and leaves the player alone.</summary>
    GoAway,

    /// <summary>The player wants to buy from the bot (wtb).</summary>
    Buy,

    /// <summary>The player wants to sell to the bot (wts).</summary>
    Sell,

    /// <summary>The bot joins the player's party.</summary>
    PartyUp,

    WhatAreYouDoing
}

/// <summary>What became of a request when it was made.</summary>
public enum BotRequestOutcome
{
    /// <summary>No add-on does this: the core refuses for the bot.</summary>
    NotHandled,

    /// <summary>The deed has started (or the question was answered).</summary>
    Started,

    /// <summary>The bot said no and why.</summary>
    Refused,

    /// <summary>The bot asked something back first ("How many boards?").</summary>
    Asked
}

/// <summary>How a started request ended.</summary>
public enum BotRequestEnd
{
    /// <summary>A guide reached the place.</summary>
    Arrived,
    TimeUp,

    /// <summary>The player let the bot go, or asked it for something else.</summary>
    Released,

    /// <summary>The player fell too far behind.</summary>
    LeftBehind,

    /// <summary>The way led out of the guards.</summary>
    Unguarded,

    /// <summary>The walk gave up.</summary>
    Blocked,
    Attacked,

    /// <summary>The player logged out, died or left the facet.</summary>
    PlayerGone,

    /// <summary>Something else took the bot (a trade, a party, staff, death).</summary>
    Interrupted
}

/// <param name="Kind">What is asked.</param>
/// <param name="Text">The player's line as said.</param>
/// <param name="Place">Guide: the place as the player named it.</param>
/// <param name="Item">Buy and Sell: the goods as the player named them.</param>
/// <param name="Amount">Buy and Sell: how many, 0 when the player did not say.</param>
public sealed record BotRequest(BotRequestKind Kind, string Text, string Place = null, string Item = null, int Amount = 0)
{
    /// <summary>Guide: the place itself, when the asker already knows it (Market: a bot's shop).</summary>
    public BotPlace? Target { get; init; }

    /// <summary>
    /// Guide: only asked where it is ("where's the bank?", "I'm looking for the bank"), not to be taken. If
    /// the bot knows no such place, the line was talk about something else.
    /// </summary>
    public bool Question { get; init; }

    /// <summary>
    /// Only asks whether the bot would do it: the add-on answers Started or Refused and neither
    /// starts nor says anything.
    /// </summary>
    public bool Probe { get; init; }
}

/// <param name="Outcome">What became of it.</param>
/// <param name="Why">A short reason for [BotWatch, or null.</param>
public readonly record struct BotRequestResult(BotRequestOutcome Outcome, string Why = null)
{
    public static readonly BotRequestResult NotHandled = new(BotRequestOutcome.NotHandled);
    public static readonly BotRequestResult Started = new(BotRequestOutcome.Started);
    public static readonly BotRequestResult Asked = new(BotRequestOutcome.Asked);

    public static BotRequestResult Refused(string why) => new(BotRequestOutcome.Refused, why);
}

public static class BotRequests
{
    /// <summary>Tests: runs for each line said about a request, as it is handed over to be typed.</summary>
    internal static Action<BotBrain, string> SaidForTests;

    /// <summary>
    /// Puts <paramref name="request"/> to the bot: the first add-on that handles it wins; with none,
    /// the bot says a polite no. Counted in [BotStats. The caller has picked the bot. Game loop.
    /// </summary>
    public static BotRequestResult Ask(BotBrain brain, PlayerMobile player, BotRequest request)
    {
        if (brain?.Body is not { Deleted: false, Alive: true } || player == null || request == null)
        {
            return BotRequestResult.NotHandled;
        }

        var result = BotAddons.TryRequest(brain, player, request);

        if (request.Probe)
        {
            return result;
        }

        BotStats.AddRequest(request.Kind, result.Outcome);
        brain.Watch?.Add($"request {request.Kind} from {player.Name}: {result.Outcome}{(result.Why != null ? $" ({result.Why})" : "")}");

        if (result.Outcome == BotRequestOutcome.NotHandled)
        {
            Reply(brain, player, request.Text, brain.DeclineLine());
        }

        return result;
    }

    /// <summary>
    /// The bot says a canned <paramref name="line"/> to the player after its typing delay: they are
    /// now talking, and the exchange is in its chat history, so a later LLM reply knows of it.
    /// <paramref name="stillTrue"/> false when the typing is done = nothing is said.
    /// </summary>
    public static void Reply(BotBrain brain, PlayerMobile player, string heard, string line, Func<bool> stillTrue = null)
    {
        if (brain?.Body is not { Deleted: false, Alive: true } bot || player == null || string.IsNullOrEmpty(line))
        {
            return;
        }

        SaidForTests?.Invoke(brain, line);
        brain.Watch?.Add($"says (request): {line}");

        // Sent away: saying so does not start a talk with them again.
        if (!brain.IsAvoiding(player))
        {
            BotManager.NoteAnswer(player, bot);
        }

        brain.SayTyped(line, player, null, stillTrue);

        if (heard == null)
        {
            return;
        }

        var situation = $"{player.Name} says: {heard}";
        BotChatHistory.Add(bot.Serial.Value, player.Serial.Value, situation, line, Core.TickCount);

        foreach (var addon in BotAddons.All)
        {
            addon.OnAnswered(brain, player, situation, line);
        }
    }
}
