// =====================================================================================
//  Shardfolk.PvP / PvpCommands.cs
//
//  [BotPvp       facets, killers, hunters, who is red or lies low; Administrators switch a facet.
//  [BotPvpTest   only with devCommands: set a role or counts, make hours short, send a bot at a target.
// =====================================================================================

using System.Collections.Generic;
using Server.Commands;
using Server.Mobiles;
using Server.Targeting;

namespace Server.Shardfolk;

public static class PvpCommands
{
    private const int MaxListed = 20;
    private const int MaxTestCounts = 100;

    internal static void Register()
    {
        CommandSystem.Register("BotPvp", AccessLevel.GameMaster, BotPvp_OnCommand);

        if (BotConfig.DevCommands)
        {
            CommandSystem.Register("BotPvpTest", AccessLevel.GameMaster, BotPvpTest_OnCommand);
        }
    }

    [Usage("BotPvp [<facet> on|off]")]
    [Description("PvP by bots per facet: on, off or blocked, killers and hunters, and which are red or lying low. With a facet and on or off, an Administrator switches it at once; the choice is saved to modernuo.json (backed up first). It controls bots only.")]
    private static void BotPvp_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;

        if (e.Length == 0)
        {
            foreach (var line in Report())
            {
                BotReply.Send(from, line);
            }

            return;
        }

        bool? on = e.Length != 2 ? null : e.GetString(1).ToLowerInvariant() switch
        {
            "on"  => true,
            "off" => false,
            _     => null
        };

        if (on == null)
        {
            BotReply.Send(from, 33, "Usage: [BotPvp [<facet> on|off]");
            return;
        }

        if (PvpFacets.Find(e.GetString(0)) is not { } map)
        {
            BotReply.Send(from, 33, $"There is no facet '{e.GetString(0)}'.");
            return;
        }

        var (ok, message) = PvpFacets.Set(from, map, on.Value);
        BotReply.Send(from, ok ? 0x3B2 : 33, message);
    }

    internal static List<string> Report()
    {
        var lines = new List<string>();

        foreach (var map in PvpFacets.Shown())
        {
            lines.Add(
                PvpFacets.IsOn(map)
                    ? $"PvP by bots on {map.Name}: on; {PvpRoles.Count(map, PvpRole.Killer)} killers, {PvpRoles.Count(map, PvpRole.Hunter)} hunters"
                    : $"PvP by bots on {map.Name}: {PvpFacets.StateOf(map)}"
            );
        }

        if (!ServerFeatureFlags.PvPCombat)
        {
            lines.Add("The server's pvp_combat flag is off: bots attack nobody.");
        }

        var listed = 0;
        var more = 0;

        foreach (var state in PvpRoles.All)
        {
            if (World.FindMobile((Serial)state.Profile.Serial) is not PlayerMobile bot || !bot.Murderer && !state.LyingLow)
            {
                continue;
            }

            if (listed >= MaxListed)
            {
                more++;
                continue;
            }

            listed++;
            lines.Add($"  {state.Profile.Name} ({state.Profile.HomeMap}): {PvpStats.Counts(state, bot)}");
        }

        if (more > 0)
        {
            lines.Add($"  and {more} more");
        }

        return lines;
    }

    private const string TestUsage =
        "Usage: [BotPvpTest killer|hunter|none|attack <bot name> | murders <bot name> <counts> | fast | normal";

    [Usage("BotPvpTest killer|hunter|none|attack <bot name> | murders <bot name> <counts> | fast | normal")]
    [Description("Testing PvP by bots. killer, hunter, none: gives a bot that role, for good. murders: that many murder counts. fast: an hour lasts a minute for the counts, until restart. attack: click a target and the bot goes for it; every safety rule still counts, and it says which one stops it. Only with devCommands.")]
    private static void BotPvpTest_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;
        var what = e.Length > 0 ? e.GetString(0).ToLowerInvariant() : "";

        if (e.Length == 1 && what is "fast" or "normal")
        {
            PvpMurders.Fast = what == "fast";
            BotReply.Send(from, $"Murder counts: an hour of running lasts {(PvpMurders.Fast ? "a minute, until restart" : "an hour")}.");
            return;
        }

        var counts = 0;
        var isMurders = what == "murders";

        if (e.Length < (isMurders ? 3 : 2) || what is not ("killer" or "hunter" or "none" or "attack" or "murders") ||
            isMurders && (!int.TryParse(e.Arguments[^1], out counts) || counts is < 0 or > MaxTestCounts))
        {
            BotReply.Send(from, 33, TestUsage);
            return;
        }

        var name = string.Join(" ", e.Arguments, 1, e.Length - (isMurders ? 2 : 1));

        if (BotManager.FindBrainByName(name) is not { Body: { Deleted: false } bot } brain)
        {
            BotReply.Send(from, 33, $"No bot called \"{name}\".");
            return;
        }

        switch (what)
        {
            case "attack":
                {
                    BotReply.Send(from, $"Whom should {bot.Name} attack?");
                    from.BeginTarget(12, false, TargetFlags.None, (m, targeted) => BotReply.Send(m, Attack(brain, targeted as Mobile)));
                    return;
                }
            case "murders":
                {
                    var state = PvpRoles.Get(brain) ?? PvpRoles.SetRole(brain.Profile, PvpRole.None, false);
                    PvpMurders.SetForTest(state, bot, counts);
                    BotReply.Send(from, $"{bot.Name}: {PvpStats.Counts(state, bot)}.");
                    return;
                }
            default:
                {
                    var role = what == "killer" ? PvpRole.Killer : what == "hunter" ? PvpRole.Hunter : PvpRole.None;
                    var state = PvpRoles.SetRole(brain.Profile, role, true);
                    BotReply.Send(
                        from,
                        role == PvpRole.None ? $"{bot.Name} has no role now, and will get none by itself." :
                        $"{bot.Name} is a {what} now{(state.Active ? "" : $", but PvP by bots is off on {brain.Profile.HomeMap}, where it lives")}."
                    );
                    return;
                }
        }
    }

    /// <summary>Sends the bot at a target if every rule lets it; its own doubts (a target too strong, the dice) do not count here.</summary>
    internal static string Attack(BotBrain brain, Mobile target)
    {
        if (brain.Body is not { Deleted: false } bot)
        {
            return "That bot is gone.";
        }

        var state = PvpRoles.Get(brain);

        if (PvpTargets.WhyNotSelf(state, brain, bot) is { } self)
        {
            return $"{bot.Name} attacks nobody: {self}.";
        }

        if (PvpTargets.WhyNotStart(state, brain, bot, target) is { } why)
        {
            return $"{bot.Name} does not attack: {why}.";
        }

        var person = (PlayerMobile)target;
        var ratio = PvpTargets.Ratio(bot, person);

        return PvpFight.Start(state, brain, bot, person, false) == null
            ? $"{bot.Name} could not start."
            : $"{bot.Name} goes for {target.Name}; it rates itself {ratio:F2} to 1{(PvpTargets.CanWin(bot, person, BotTraits.Of(brain.Profile)) ? "" : ", and would not have dared on its own")}.";
    }
}
