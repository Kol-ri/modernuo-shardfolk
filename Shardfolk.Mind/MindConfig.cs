// =====================================================================================
//  Shardfolk.Mind / MindConfig.cs
//
//  Settings for the Mind add-on, read once at start-up from modernuo.json under
//  "shardfolk.mind.*" (e.g. "shardfolk.mind.traitSpread": "100"). A missing key uses the
//  default here; keys are never written back. Shardfolk.Mind/README.md lists every key.
// =====================================================================================

using System;

namespace Server.Shardfolk;

public static class MindConfig
{
    private static int Int(string key, int defaultValue) => ServerConfiguration.GetSetting(ShardfolkSettings.Key("mind." + key), defaultValue);

    private static bool Bool(string key, bool defaultValue) => ServerConfiguration.GetSetting(ShardfolkSettings.Key("mind." + key), defaultValue);

    /// <summary>shardfolk.mind.enabled: off = the add-on does not register.</summary>
    public static readonly bool Enabled = Bool("enabled", true);

    /// <summary>shardfolk.mind.personality: bots have traits that shape their speech and choices. Off = every bot acts neutral.</summary>
    public static readonly bool Personality = Bool("personality", true);

    /// <summary>shardfolk.mind.traitSpread: how far traits move behaviour, in percent (0 = not at all, 100 = as designed, at most 200).</summary>
    public static readonly int TraitSpread = Math.Clamp(Int("traitSpread", 100), 0, 200);

    /// <summary>shardfolk.mind.nerveFleeRange: points of fleeHealthPercent the bravest or most cautious bot moves (0-50).</summary>
    public static readonly int NerveFleeRange = Math.Clamp(Int("nerveFleeRange", 15), 0, 50);
}
