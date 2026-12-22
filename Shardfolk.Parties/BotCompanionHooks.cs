// =====================================================================================
//  Shardfolk.Parties / BotCompanionHooks.cs
//
//  How a player talks to their companions.
//
//  ORDERS come from the companion's master only, either
//    - in party chat ("/" prefix in the client): unaddressed orders go to every companion,
//      e.g. "/follow", "/attack"; or "/Bob stay" for one of them
//    - spoken aloud: must be addressed, e.g. "Bob follow", "all attack"
//
//    follow | follow me            follow the master (default)
//    stay | hold | wait | stop     hold the current spot (still fights within the leash)
//    come | come here | regroup    break off any fight and come back
//    attack | kill | get           the master gets a target cursor: pick the foe
//    heal | heal me                heal / cure the master first
//    aggressive | defensive | passive    fighting stance
//    status | report               HP, mana, bandages, stance
//    leave | dismiss | go home     leave the party and go back to work
//    help | orders | commands      list these
//
//  Follow, stay and status may also be asked in plain words, with the name anywhere in the
//  line: "Bob, follow me to the bank", "please wait here, Bob" (the core's BotIntent).
//
//  Anything else said in party chat that names a companion is passed to the normal bot
//  chat (LLM) so companions can be talked to as well as ordered about.
//
//  Party chat has no event, so the party command handler is wrapped: our subclass runs
//  the normal behaviour, then shows the message to the companions.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Engines.PartySystem;
using Server.Logging;
using Server.Mobiles;
using Server.Targeting;

namespace Server.Shardfolk;

public static class BotCompanionHooks
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotCompanionHooks));

    // Runs after PartyCommandHandlers.Initialize (default priority 50) has installed the stock handler.
    [CallPriority(100)]
    public static void Initialize()
    {
        if (!BotConfig.Enabled || !PartyConfig.Enabled)
        {
            return;
        }

        if (PartyCommands.Handler?.GetType() == typeof(PartyCommandHandlers))
        {
            PartyCommands.Handler = new BotCompanionPartyHandler();
        }
        else
        {
            logger.Warning(
                "Shardfolk: party handler is {Type}, not the stock one; companions will only hear spoken orders",
                PartyCommands.Handler?.GetType().Name ?? "null"
            );
        }
    }

    /// <summary>Party chat from anyone. <paramref name="to"/> is set for a private party message.</summary>
    internal static void OnPartyChat(Mobile from, string text, Mobile to)
    {
        if (from?.NetState == null || string.IsNullOrWhiteSpace(text) || BotManager.IsBot(from))
        {
            return;
        }

        if (TryHandleOrder(from, text, true, to))
        {
            return;
        }

        // Not an order: let a companion that was named (or whispered to) answer in its own words.
        var party = Party.Get(from);

        if (party == null)
        {
            return;
        }

        for (var i = 0; i < party.Members.Count; i++)
        {
            var m = party.Members[i].Mobile;

            if (m == from || (to != null && m != to) || BotManager.GetBrain(m) is not { } brain)
            {
                continue;
            }

            if (to != null || BotChat.IsNamed(text, m.Name))
            {
                brain.OnHeard(from, text);
            }
        }
    }

    /// <summary>Spoken aloud (from the core's speech hook, via BotParties.OnSpeech). Returns true if it was an order, so the bots don't also chat about it.</summary>
    internal static bool TryHandleSpeech(Mobile speaker, string text) => TryHandleOrder(speaker, text, false, null);

    private static bool TryHandleOrder(Mobile master, string text, bool viaParty, Mobile onlyTo)
    {
        var party = Party.Get(master);

        if (party == null)
        {
            return false;
        }

        // This master's companions.
        var mine = new List<BotCompanion>();
        for (var i = 0; i < party.Members.Count; i++)
        {
            var m = party.Members[i].Mobile;

            if ((onlyTo == null || m == onlyTo) && BotParties.GetCompanion(BotManager.GetBrain(m)) is { } c && c.Master == master)
            {
                mine.Add(c);
            }
        }

        if (mine.Count == 0)
        {
            return false;
        }

        var words = text.Trim().TrimEnd('!', '.', '?').Trim();

        // Who is addressed: "all ...", "<name> ...", or (party chat / whisper only) everyone.
        List<BotCompanion> addressed;
        var byName = true;

        if (StartsWithWord(words, "all", out var rest))
        {
            addressed = mine;
        }
        else if (FindNamed(mine, words, out var named, out rest))
        {
            addressed = new List<BotCompanion> { named };
        }
        else if (mine.Find(c => BotChat.IsNamed(words, c.Body?.Name)) is { } inside)
        {
            // The name is not first ("please follow me, Bob"): plain words only, since "kill Bob" or
            // "heal Bob" is not an order to Bob.
            if (PlainOrder(words, inside.Body.Name, true) is not { } plain)
            {
                return false;
            }

            if (inside.Body.Alive)
            {
                inside.Order(plain, viaParty);
            }

            return true;
        }
        else if (viaParty)
        {
            addressed = mine;
            rest = words;
            byName = false;
        }
        else
        {
            return false;
        }

        rest = rest.TrimStart(',', ':', ' ').ToLowerInvariant();

        // A ghost takes no orders and does not chat; it only follows until it is revived. What
        // was said to it is still consumed, so nearby bots do not answer for it.
        addressed = addressed.FindAll(c => c.Body?.Alive == true);

        if (addressed.Count == 0)
        {
            return true;
        }

        if (rest is "attack" or "kill" or "get" or "attack that" or "kill that" or "get them" or "attack this")
        {
            master.SendMessage(0x3B2, "Whom should they attack?");
            master.Target = new CompanionAttackTarget(addressed);
            return true;
        }

        CompanionOrder? order = rest switch
        {
            "follow" or "follow me"                                   => CompanionOrder.Follow,
            "stay" or "hold" or "wait" or "stop" or "stay here"       => CompanionOrder.Stay,
            "come" or "come here" or "regroup" or "to me"             => CompanionOrder.Come,
            "aggressive" or "attack at will"                          => CompanionOrder.Aggressive,
            "defensive" or "guard" or "guard me" or "defend" or "protect me" => CompanionOrder.Defensive,
            "passive" or "hold fire" or "peace"                       => CompanionOrder.Passive,
            "heal" or "heal me" or "cure" or "cure me"                => CompanionOrder.HealMe,
            "status" or "report"                                      => CompanionOrder.Status,
            "leave" or "dismiss" or "go home" or "you're dismissed"   => CompanionOrder.Leave,
            "help" or "orders" or "commands"                          => CompanionOrder.Help,
            _                                                         => PlainOrder(rest, null, byName)
        };

        if (order == null)
        {
            return false;
        }

        // "help" once is enough, not once per companion.
        if (order == CompanionOrder.Help)
        {
            addressed[0].Order(CompanionOrder.Help, viaParty);
            return true;
        }

        // Order() can end a companion (leave), which changes nothing we iterate here.
        foreach (var c in addressed)
        {
            c.Order(order.Value, viaParty);
        }

        return true;
    }

    /// <summary>
    /// The order in plain words, or null: "could you follow me please", "wait right here", "come here", and,
    /// said to a companion by name, "what are you doing". <paramref name="name"/> is taken out of the line first.
    /// </summary>
    internal static CompanionOrder? PlainOrder(string text, string name, bool byName)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > BotIntent.MaxLength)
        {
            return null;
        }

        if (BotIntent.Strip(text, name) is "come" or "come here" or "come over here" or "come back" or "come to me")
        {
            return CompanionOrder.Come;
        }

        return BotIntent.Parse(text, name)?.Kind switch
        {
            BotRequestKind.Follow                    => CompanionOrder.Follow,
            BotRequestKind.Wait                      => CompanionOrder.Stay,
            BotRequestKind.WhatAreYouDoing when byName => CompanionOrder.Status,
            _                                        => null
        };
    }

    private static bool StartsWithWord(string text, string word, out string rest)
    {
        if (text.StartsWith(word, StringComparison.OrdinalIgnoreCase) &&
            (text.Length == word.Length || text[word.Length] is ' ' or ','))
        {
            rest = text[word.Length..];
            return true;
        }

        rest = null;
        return false;
    }

    // Full names across all companions first: with "Hank Holt" and "Hank Ironhand", "Hank Ironhand
    // attack" is for Hank Ironhand, not the first Hank in the list.
    private static bool FindNamed(List<BotCompanion> companions, string text, out BotCompanion named, out string rest)
    {
        var names = new string[companions.Count];

        for (var i = 0; i < names.Length; i++)
        {
            names[i] = companions[i].Body?.Name;
        }

        var index = MatchName(names, text, out rest);
        named = index >= 0 ? companions[index] : null;
        return named != null;
    }

    /// <summary>Which of <paramref name="names"/> starts the order (full names first, then first names), or -1; <paramref name="rest"/> is the order after it.</summary>
    internal static int MatchName(string[] names, string text, out string rest)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < names.Length; i++)
            {
                var name = names[i];

                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                var space = name.IndexOf(' ');
                var word = pass == 0 ? name : space > 0 ? name[..space] : name;

                if (StartsWithWord(text, word, out rest))
                {
                    return i;
                }
            }
        }

        rest = null;
        return -1;
    }
}

/// <summary>The stock party handler, plus: companions hear party chat.</summary>
public class BotCompanionPartyHandler : PartyCommandHandlers
{
    public override void OnPublicMessage(Mobile from, string text)
    {
        base.OnPublicMessage(from, text);
        BotCompanionHooks.OnPartyChat(from, text, null);
    }

    public override void OnPrivateMessage(Mobile from, Mobile target, string text)
    {
        base.OnPrivateMessage(from, target, text);
        BotCompanionHooks.OnPartyChat(from, text, target);
    }
}

/// <summary>Given to the master by an "attack" order; the chosen mobile becomes the companions' target.</summary>
public class CompanionAttackTarget : Target
{
    private readonly List<BotCompanion> _companions;

    public CompanionAttackTarget(List<BotCompanion> companions) : base(PartyConfig.ScanRange, false, TargetFlags.Harmful) =>
        _companions = companions;

    protected override void OnTarget(Mobile from, object targeted)
    {
        if (targeted is not Mobile m)
        {
            from.SendMessage(0x3B2, "They can only attack living things.");
            return;
        }

        foreach (var c in _companions)
        {
            // A companion may have left the party while the cursor was up.
            if (c.Master == from)
            {
                c.OrderAttack(m);
            }
        }
    }
}
