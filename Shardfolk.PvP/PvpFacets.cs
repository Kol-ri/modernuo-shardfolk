// =====================================================================================
//  Shardfolk.PvP / PvpFacets.cs
//
//  The facets PvP by bots is switched on for (shardfolk.pvp.facets), and switching one: at
//  once, and saved the way the [Bots panel saves settings. It controls bots only; what
//  players may do to each other stays with the map's rules. A facet whose rules restrict harm
//  can never be on, whatever the setting says.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Logging;

namespace Server.Shardfolk;

public static class PvpFacets
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(PvpFacets));

    private static readonly HashSet<Map> _on = new();

    /// <summary>True if at least one facet is switched on.</summary>
    public static bool AnyOn => _on.Count > 0;

    /// <summary>The facet's rules forbid harming innocents: no PvP by bots there.</summary>
    public static bool IsBlocked(Map map) => (map.Rules & MapRules.HarmfulRestrictions) != 0;

    /// <summary>Switched on, and its rules allow it now.</summary>
    public static bool IsOn(Map map) => map != null && _on.Contains(map) && !IsBlocked(map);

    /// <summary>The home facet of a bot is on.</summary>
    public static bool IsHomeOn(BotProfile profile)
    {
        foreach (var map in _on)
        {
            if (map.Name.InsensitiveEquals(profile.HomeMap))
            {
                return !IsBlocked(map);
            }
        }

        return false;
    }

    /// <summary>"on", "off" or "blocked by facet rules".</summary>
    public static string StateOf(Map map) => IsBlocked(map) ? "blocked by facet rules" : _on.Contains(map) ? "on" : "off";

    /// <summary>The facet called <paramref name="name"/>, or null.</summary>
    public static Map Find(string name)
    {
        foreach (var map in Map.AllMaps)
        {
            if (map != null && map != Map.Internal && map.Name.InsensitiveEquals(name))
            {
                return map;
            }
        }

        return null;
    }

    /// <summary>The facets staff see: those bots live on, and any that is on.</summary>
    public static List<Map> Shown()
    {
        var shown = new List<Map>();

        foreach (var map in Map.AllMaps)
        {
            if (map != null && map != Map.Internal && (BotConfig.IsListedFacet(map.Name) || _on.Contains(map)))
            {
                shown.Add(map);
            }
        }

        return shown;
    }

    /// <summary>At start-up, once the maps are there.</summary>
    internal static void Load(string setting)
    {
        _on.Clear();

        foreach (var name in setting.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Find(name) is not { } map)
            {
                logger.Warning("Shardfolk.PvP: shardfolk.pvp.facets names '{Facet}', which is no facet here", name);
            }
            else if (IsBlocked(map))
            {
                logger.Warning("Shardfolk.PvP: {Facet} is blocked by its facet rules; no PvP by bots there", map.Name);
            }
            else
            {
                _on.Add(map);
            }
        }
    }

    /// <summary>Switches a facet for bots, at once, and saves it. Off: the PvP fights there end and the bots go back to work.</summary>
    public static (bool Ok, string Message) Set(Mobile from, Map map, bool on)
    {
        if (from == null || from.AccessLevel < AccessLevel.Administrator)
        {
            return (false, "Switching PvP by bots needs Administrator access.");
        }

        if (on && IsBlocked(map))
        {
            return (false, $"{map.Name} is blocked by its facet rules: they do not allow harming the innocent.");
        }

        if (_on.Contains(map) == on)
        {
            return (true, $"PvP by bots is already {(on ? "on" : "off")} on {map.Name}; nothing was written.");
        }

        var names = new List<string>();

        foreach (var m in Map.AllMaps)
        {
            if (m != null && (m == map ? on : _on.Contains(m)))
            {
                names.Add(m.Name);
            }
        }

        var (error, backup) = ShardfolkConfigFile.Write([("pvp.facets", string.Join(",", names))]);

        if (error != null)
        {
            return (false, error);
        }

        Apply(map, on);
        logger.Information(
            "Shardfolk.PvP: {Staff} switched PvP by bots {State} on {Facet}; modernuo.json backed up to {Backup}",
            from.Name, on ? "on" : "off", map.Name, backup
        );

        return on
            ? (true, $"PvP by bots is on for {map.Name}: {PvpRoles.Count(map, PvpRole.Killer)} killers, {PvpRoles.Count(map, PvpRole.Hunter)} hunters.")
            : (true, $"PvP by bots is off for {map.Name}. Its fights are over; murder counts keep wearing off.");
    }

    internal static void Apply(Map map, bool on)
    {
        if (on)
        {
            _on.Add(map);
            PvpRoles.Assign();
            return;
        }

        _on.Remove(map);
        PvpFight.EndAll(map, "PvP by bots was switched off here");
        PvpScene.OnSwitchedOff(map);
        PvpRoles.OnSwitchedOff(map);
    }

    internal static void ClearForTests() => _on.Clear();
}
