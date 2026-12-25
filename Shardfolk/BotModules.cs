// =====================================================================================
//  Shardfolk / BotModules.cs
//
//  Which parts of Shardfolk are installed and on, for [BotModules and the [Bots panel's
//  Modules page: add-ons that declared themselves (BotAddons.Declare), the shipped ones that
//  are not in this build (KnownAddons), and registered ones that never declared.
//
//  Switching an add-on saves its "enabled" setting to modernuo.json (ShardfolkConfigFile: a
//  backup first, only that key changes). The running add-on is not stopped or started: the
//  choice applies at the next restart, and is shown as pending until then.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Commands;
using Server.Logging;

namespace Server.Shardfolk;

/// <summary>
/// One add-on as the staff see it. <paramref name="Setting"/> is its on/off setting without
/// "shardfolk." (null: it has no switch), <paramref name="Enabled"/> its value at start-up, and
/// <paramref name="Pending"/> the value saved since, if it differs.
/// </summary>
public sealed record AddonInfo(string Name, string Setting, bool Installed, bool Enabled, string Summary, bool? Pending = null)
{
    public bool HasSwitch => Installed && Setting != null;

    /// <summary>What the next restart will use.</summary>
    public bool Next => Pending ?? Enabled;

    public string State =>
        this switch
        {
            { Installed: false } => "Not installed",
            { Setting: null }    => "On (no switch)",
            { Pending: true }    => "On after restart",
            { Pending: false }   => "Off after restart",
            { Enabled: true }    => "On",
            _                    => "Off"
        };

    /// <summary>"Market" for Shardfolk.Market; another prefix is kept.</summary>
    public string ShortName =>
        Name.StartsWith(BotModules.NamePrefix, StringComparison.OrdinalIgnoreCase) ? Name[BotModules.NamePrefix.Length..] : Name;
}

public static class BotModules
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotModules));

    internal const string NamePrefix = "Shardfolk.";

    internal const string CoreSummary = "The bots themselves. To take Shardfolk out, use Uninstall on the Admin page.";

    /// <summary>The add-ons shipped with the module, as text only: a build without one still lists it.</summary>
    internal static readonly (string Name, string Summary)[] KnownAddons =
    [
        ("Shardfolk.Parties", "Players can invite bots into their party as companions."),
        ("Shardfolk.Social", "Bots remember the players they meet and chat with each other."),
        ("Shardfolk.Market", "Market prices, wts/wtb trades with players, and bot shops."),
        ("Shardfolk.Mind", "Lasting personalities that shape what bots say and choose."),
        ("Shardfolk.PvP", "Some bots are killers and some hunt them, on the facets you switch on.")
    ];

    internal static string CoreState => BotConfig.Enabled ? "On" : "Off (shardfolk.enabled is false)";

    /// <summary>Every add-on: the shipped ones first, then others that declared, then registered ones that did not.</summary>
    public static List<AddonInfo> List()
    {
        var list = new List<AddonInfo>();
        var declared = BotAddons.Declared;

        foreach (var (name, summary) in KnownAddons)
        {
            if (IndexOf(declared, name) is var i and >= 0)
            {
                list.Add(declared[i]);
            }
            else if (!IsRegistered(name))
            {
                list.Add(new AddonInfo(name, null, false, false, summary));
            }
        }

        foreach (var info in declared)
        {
            if (IndexOf(list, info.Name) < 0)
            {
                list.Add(info);
            }
        }

        foreach (var addon in BotAddons.All)
        {
            if (IndexOf(list, addon.Name) < 0)
            {
                list.Add(new AddonInfo(addon.Name, null, true, true, "It did not declare a setting, so it cannot be switched here."));
            }
        }

        return list;
    }

    private static bool IsRegistered(string name)
    {
        foreach (var addon in BotAddons.All)
        {
            if (addon.Name.InsensitiveEquals(name))
            {
                return true;
            }
        }

        return false;
    }

    internal static int IndexOf(IReadOnlyList<AddonInfo> list, string name)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].Name.InsensitiveEquals(name))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>The add-on called <paramref name="name"/>, by full or short name, any case; or null.</summary>
    public static AddonInfo Find(string name)
    {
        foreach (var info in List())
        {
            if (info.Name.InsensitiveEquals(name) || info.ShortName.InsensitiveEquals(name))
            {
                return info;
            }
        }

        return null;
    }

    /// <summary>"Add-ons: Parties on, Market off (restart pending)", for the Overview page. Only installed ones.</summary>
    internal static string OverviewLine()
    {
        var parts = new List<string>();

        foreach (var info in List())
        {
            if (info.Installed)
            {
                parts.Add($"{info.ShortName} {(info.Next ? "on" : "off")}{(info.Pending != null ? " (restart pending)" : "")}");
            }
        }

        return parts.Count == 0 ? "Add-ons: none installed" : $"Add-ons: {string.Join(", ", parts)}";
    }

    /// <summary>
    /// Game thread. Saves an add-on's on/off setting for the next restart. Refused (and says why)
    /// below Administrator, after [BotUninstall, for an unknown or not installed add-on, and for one
    /// without a switch. Allowed while bots.json is read-only: it touches no profile.
    /// </summary>
    public static (bool Ok, string Message) SetEnabled(Mobile from, string name, bool value)
    {
        if (from == null || from.AccessLevel < AccessLevel.Administrator)
        {
            return (false, "Switching an add-on needs Administrator access.");
        }

        if (BotManager.Uninstalled)
        {
            return (false, "Shardfolk was uninstalled: nothing can be switched until the server restarts with it enabled.");
        }

        if (Find(name) is not { } info)
        {
            return (false, $"There is no add-on '{name}'. {Switchable()}");
        }

        if (!info.Installed)
        {
            return (false, $"{info.Name} is not installed in this build. {Switchable()}");
        }

        if (!info.HasSwitch)
        {
            return (false, $"{info.Name} has no switch. {Switchable()}");
        }

        var word = value ? "on" : "off";

        if (info.Next == value)
        {
            return (true, $"{info.Name} is already {word}{(info.Pending != null ? " from the next restart" : "")}; nothing was written.");
        }

        var (error, backup) = ShardfolkConfigFile.Write([(info.Setting, value ? "true" : "false")]);

        if (error != null)
        {
            return (false, error);
        }

        BotAddons.SetPending(info.Name, value == info.Enabled ? null : value);

        logger.Information(
            "Shardfolk: {Staff} set {Key} {Value} (applies at restart); modernuo.json backed up to {Backup}",
            from.Name, ShardfolkSettings.Prefix + info.Setting, value ? "true" : "false", backup
        );

        return (
            true,
            value == info.Enabled
                ? $"{info.Name} stays {word}: saved, and there is nothing to restart for."
                : $"{info.Name} is saved as {word}. It takes effect after a restart; until then it keeps {(value ? "being off" : "running")}."
        );
    }

    private static string Switchable()
    {
        var names = new List<string>();

        foreach (var info in List())
        {
            if (info.HasSwitch)
            {
                names.Add(info.ShortName.ToLowerInvariant());
            }
        }

        return names.Count == 0 ? "No installed add-on has a switch." : $"Installed: {string.Join(", ", names)}.";
    }

    [Usage("BotModules [<name> on|off]")]
    [Description("Shows which Shardfolk add-ons are installed and on. With a name (parties, social, market, mind, or the full name) and on or off, an Administrator saves the choice to modernuo.json (backed up first); it takes effect at the next restart.")]
    internal static void BotModules_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;

        if (e.Length == 0)
        {
            BotReply.Send(from, $"Shardfolk {BotVersion.Version} (core): {CoreState}");

            foreach (var info in List())
            {
                BotReply.Send(from, $"{info.Name}: {info.State}. {info.Summary}");
            }

            return;
        }

        bool? on = e.Length != 2
            ? null
            : e.GetString(1).ToLowerInvariant() switch
            {
                "on"  => true,
                "off" => false,
                _     => null
            };

        if (on == null)
        {
            BotReply.Send(from, 33, "Usage: [BotModules [<name> on|off]");
            return;
        }

        var (ok, message) = SetEnabled(from, e.GetString(0), on.Value);
        BotReply.Send(from, ok ? 0x3B2 : 33, message);
    }
}
