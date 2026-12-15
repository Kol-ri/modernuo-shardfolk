// =====================================================================================
//  Shardfolk.Social / SocialConfig.cs
//
//  Settings for the social add-on, read once at start-up from modernuo.json under
//  "shardfolk.social.*" (e.g. "shardfolk.social.chatterMinutes": "5"). A missing key uses
//  the default here; keys are never written back. Shardfolk.Social/README.md lists every key.
// =====================================================================================

using System;

namespace Server.Shardfolk;

public static class SocialConfig
{
    private static int Int(string key, int defaultValue) => ServerConfiguration.GetSetting(ShardfolkSettings.Key("social." + key), defaultValue);

    private static bool Bool(string key, bool defaultValue) => ServerConfiguration.GetSetting(ShardfolkSettings.Key("social." + key), defaultValue);

    private static string Text(string key, string defaultValue) => ServerConfiguration.GetSetting(ShardfolkSettings.Key("social." + key), defaultValue);

    /// <summary>shardfolk.social.enabled: off = the add-on does not register.</summary>
    public static readonly bool Enabled = Bool("enabled", true);

    /// <summary>shardfolk.social.notesPerPlayer: notes a bot keeps about one player (json storage).</summary>
    public static readonly int NotesPerPlayer = Math.Clamp(Int("notesPerPlayer", 6), 1, 50);

    /// <summary>shardfolk.social.playersPerBot: players a bot remembers (json storage); the least recently seen go first.</summary>
    public static readonly int PlayersPerBot = Math.Clamp(Int("playersPerBot", 20), 1, 1000);

    /// <summary>shardfolk.social.chatterMinutes: at most one bot chat per area this often (0 = no chatter).</summary>
    public static readonly int ChatterMinutes = Math.Max(0, Int("chatterMinutes", 5));

    /// <summary>shardfolk.social.chatterLlm: let the LLM write a chat when it has nothing else to do.</summary>
    public static readonly bool ChatterLlm = Bool("chatterLlm", true);

    /// <summary>shardfolk.social.chatterMaxTokens: the most tokens one LLM-written chat may use.</summary>
    public static readonly int ChatterMaxTokens = Math.Clamp(Int("chatterMaxTokens", 100), 20, 1000);

    /// <summary>shardfolk.social.storage: "json" (social.json) or "sqlite" (social.db; needs SHARDFOLK_SQLITE, see Shardfolk.Social/README.md).</summary>
    public static readonly string Storage = (Text("storage", "json") ?? "json").Trim().ToLowerInvariant();

    /// <summary>shardfolk.social.promptNotes: notes about the speaker put in the LLM prompt.</summary>
    public static readonly int PromptNotes = Math.Clamp(Int("promptNotes", 6), 0, 20);

    /// <summary>shardfolk.social.sqliteNotesPerPlayer: notes kept per bot and player in social.db before folding.</summary>
    public static readonly int SqliteNotesPerPlayer = Math.Clamp(Int("sqliteNotesPerPlayer", 200), 10, 100_000);

    /// <summary>shardfolk.social.sqlitePlayersPerBot: players a bot remembers in social.db.</summary>
    public static readonly int SqlitePlayersPerBot = Math.Clamp(Int("sqlitePlayersPerBot", 500), 10, 1_000_000);

    /// <summary>shardfolk.social.sqliteMaxDays: notes older than this are folded into the summary line.</summary>
    public static readonly int SqliteMaxDays = Math.Clamp(Int("sqliteMaxDays", 365), 1, 36_500);

    /// <summary>shardfolk.social.sqliteMaxMB: social.db (with its -wal) above this is pruned harder, with a warning.</summary>
    public static readonly int SqliteMaxMB = Math.Clamp(Int("sqliteMaxMB", 200), 5, 100_000);
}
