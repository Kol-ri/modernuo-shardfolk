// =====================================================================================
//  Shardfolk / ShardfolkSettings.cs
//
//  Resolves setting keys. Settings live under "shardfolk.*" in modernuo.json. Shards set up
//  before 2.0.0 may still use the old setting names: ShardfolkLegacy reads those when the
//  shardfolk.* key is missing, and start-up logs one warning naming every old key to rename.
//  Keys are only read, never written.
// =====================================================================================

namespace Server.Shardfolk;

public static class ShardfolkSettings
{
    public const string Prefix = "shardfolk.";

    private static bool Has(string key) => ServerConfiguration.GetSetting(key, (string)null) != null;

    /// <summary>
    /// The full key to read for <paramref name="name"/> (e.g. "maxBots" or "parties.leash"):
    /// shardfolk.name, or the pre-2.0 name when only that one is set.
    /// </summary>
    public static string Key(string name) => ShardfolkLegacy.Resolve(name, Prefix + name, Has);

    /// <summary>Logs, once, every old setting name read so far. Called at start-up.</summary>
    public static void ReportLegacyKeys() => ShardfolkLegacy.ReportKeys();
}
