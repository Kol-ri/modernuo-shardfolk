// =====================================================================================
//  Shardfolk.Parties / BotParties.cs
//
//  Registers the party companion add-on with the core (BotAddons) and keeps the per-bot
//  party state, so the core holds nothing party-specific. Nothing here is saved: parties
//  do not survive a restart, so neither do companions or pending invites.
// =====================================================================================

using System.Collections.Generic;
using Server.Mobiles;

namespace Server.Shardfolk;

public sealed class BotParties : IBotAddon
{
    private static readonly BotParties Instance = new();

    // Bot brain -> its companion state, while it is in a player's party.
    private static readonly Dictionary<BotBrain, BotCompanion> _companions = new();

    // Bot brain -> tick count at which it answers a pending invitation.
    private static readonly Dictionary<BotBrain, long> _pendingInvites = new();

    public static void Configure()
    {
        BotAddons.Declare(
            "Shardfolk.Parties", "parties.enabled", PartyConfig.Enabled, "Players can invite bots into their party as companions."
        );

        if (BotConfig.Enabled && PartyConfig.Enabled)
        {
            BotAddons.Register(Instance);
        }
    }

    public string Name => "Shardfolk.Parties";

    public bool AcceptsPartyInvites => true;

    public bool OnThink(BotBrain brain, PlayerMobile bot) => BotCompanion.CheckInvite(brain, bot);

    public bool OnSpeech(Mobile speaker, string text) => BotCompanionHooks.TryHandleSpeech(speaker, text);

    public BotRequestResult TryRequest(BotBrain brain, PlayerMobile player, BotRequest request) =>
        request.Kind == BotRequestKind.PartyUp ? BotCompanion.TryPartyUp(brain, player, request) : BotRequestResult.NotHandled;

    public void OnBrainStopped(BotBrain brain)
    {
        _pendingInvites.Remove(brain);
        GetCompanion(brain)?.End(null);
    }

    public string Describe(BotBrain brain) =>
        GetCompanion(brain)?.Master is { } master ? $"companion of {master.Name}" : null;

    // Its master's companion follows them (or holds where they said): it may say so.
    public bool FollowsPlayer(BotBrain brain, Mobile player) => player != null && GetCompanion(brain)?.Master == player;

    internal static BotCompanion GetCompanion(BotBrain brain) =>
        brain != null && _companions.TryGetValue(brain, out var c) ? c : null;

    internal static void SetCompanion(BotBrain brain, BotCompanion companion) => _companions[brain] = companion;

    /// <summary>Forgets <paramref name="companion"/> if it is still the brain's current one.</summary>
    internal static void ClearCompanion(BotBrain brain, BotCompanion companion)
    {
        if (GetCompanion(brain) == companion)
        {
            _companions.Remove(brain);
        }
    }

    internal static bool TryGetPendingInvite(BotBrain brain, out long answerAt) =>
        _pendingInvites.TryGetValue(brain, out answerAt);

    internal static void SetPendingInvite(BotBrain brain, long answerAt) => _pendingInvites[brain] = answerAt;

    internal static void ClearPendingInvite(BotBrain brain) => _pendingInvites.Remove(brain);
}
