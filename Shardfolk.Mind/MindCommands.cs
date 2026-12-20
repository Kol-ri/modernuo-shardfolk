// =====================================================================================
//  Shardfolk.Mind / MindCommands.cs
//
//  [BotMind <name>          a bot's traits and the values they give it (GameMaster)
//  [BotMind <name> reroll   rolls its traits again (saved with the next world save)
// =====================================================================================

using System;
using Server.Commands;

namespace Server.Shardfolk;

public static class MindCommands
{
    private const string Usage = "Usage: [BotMind <bot name> [reroll]";

    // A sample hangout length for showing how Talk stretches it.
    private const int SampleHangoutSeconds = 60;

    internal static void Register() => CommandSystem.Register("BotMind", AccessLevel.GameMaster, BotMind_OnCommand);

    private static void BotMind_OnCommand(CommandEventArgs e)
    {
        var m = e.Mobile;
        var arg = e.ArgString.Trim();

        if (arg.Length == 0)
        {
            BotReply.Send(m, Usage);
            return;
        }

        var reroll = false;

        if (arg.EndsWith(" reroll", StringComparison.OrdinalIgnoreCase))
        {
            reroll = true;
            arg = arg[..^" reroll".Length].Trim();
        }

        var profile = FindProfile(arg);

        if (profile == null)
        {
            BotReply.Send(m, $"No bot named '{arg}'.");
            return;
        }

        if (!MindConfig.Personality)
        {
            BotReply.Send(m, "Personality is off (shardfolk.mind.personality): every bot acts neutral.");
        }

        if (reroll)
        {
            // A fresh seed, not the serial: a re-roll should come out different.
            MindTraits.Apply(profile, MindTraits.Roll(profile.Persona, (ulong)Utility.RandomMinMax(1, int.MaxValue), profile.Chattiness));
            BotManager.SaveProfiles();
            BotReply.Send(m, $"Rolled new traits for {profile.Name} (saved with the next world save).");
        }

        BotReply.Send(m, TraitsLine(profile));
        BotReply.Send(m, $"Persona: {profile.Persona}");

        if (MindConfig.Personality)
        {
            SendTuned(m, profile);
        }
    }

    /// <summary>"Mind: Warmth 62, Greed 40, Nerve 55, Talk 35 (friendly, curt)".</summary>
    internal static string TraitsLine(BotProfile profile)
    {
        var t = BotTraits.Stored(profile);
        var words = MindTone.Words(t);
        var manner = words.Count > 0 ? $" ({string.Join(", ", words)})" : " (middling)";
        var rolled = profile.TraitsRolled ? "" : ", not rolled yet";
        return $"Mind: Warmth {t.Warmth}, Greed {t.Greed}, Nerve {t.Nerve}, Talk {t.Talk}{manner}{rolled}";
    }

    private static void SendTuned(Mobile m, BotProfile profile)
    {
        var brain = BotManager.GetBrain(World.FindMobile((Serial)profile.Serial));

        BotReply.Send(
            m,
            $"Flees at {Tuned(brain, profile, BotKnob.FleeHealthPercent, BotConfig.FleeHealthPercent):F0}% hits (setting {BotConfig.FleeHealthPercent}), from foes rated {Tuned(brain, profile, BotKnob.FleeDanger, BotConfig.FleeDanger):F2}+ ({BotConfig.FleeDanger:F2}), hunts below {Tuned(brain, profile, BotKnob.HuntMaxDanger, BotConfig.HuntMaxDanger):F2} ({BotConfig.HuntMaxDanger:F2})"
        );

        var spend = BotConfig.VendorSpendPerHour > 0
            ? $"{Tuned(brain, profile, BotKnob.VendorSpendPerHour, BotConfig.VendorSpendPerHour):F0}/h ({BotConfig.VendorSpendPerHour})"
            : "no limit";

        BotReply.Send(
            m,
            $"Greets {Tuned(brain, profile, BotKnob.GreetChance, profile.Chattiness):F0}% (Chattiness {profile.Chattiness}), hangout {Tuned(brain, profile, BotKnob.HangoutSeconds, SampleHangoutSeconds):F0}s per {SampleHangoutSeconds}s, vendor spend {spend}"
        );

        if (MindTone.PromptLine(BotTraits.Of(profile)) is { } line)
        {
            BotReply.Send(m, $"Prompt: {line}");
        }
    }

    // Through every add-on for a running bot; Mind's own rule for a bot without a brain.
    private static double Tuned(BotBrain brain, BotProfile profile, BotKnob knob, double value) =>
        brain != null
            ? BotAddons.Tune(brain, knob, value)
            : MindTune.Apply(BotTraits.Of(profile), knob, value, MindConfig.TraitSpread, MindConfig.NerveFleeRange);

    private static BotProfile FindProfile(string name)
    {
        if (BotManager.FindBrainByName(name) is { } brain)
        {
            return brain.Profile;
        }

        foreach (var p in BotManager.AllBotProfiles)
        {
            if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return p;
            }
        }

        return null;
    }
}
