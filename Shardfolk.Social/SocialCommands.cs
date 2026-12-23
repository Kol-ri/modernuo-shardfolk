// =====================================================================================
//  Shardfolk.Social / SocialCommands.cs
//
//  [BotSocial <bot>                     what a bot remembers about players (GameMaster)
//  [BotSocial forget <bot> [player]     forgets one player, or all (GameMaster)
//  [BotSocial standing <bot> <player> [reset]   what the bot thinks of a player; reset = neutral, notes kept (GameMaster)
//  [BotSocial vacuum                    compacts social.db now (GameMaster, sqlite storage)
//  [BotSocial migrate                   copies social.json into an empty social.db (Administrator)
//  Names with a space go in quotes: [BotSocial forget "Hank Ironhand" Kolri
//  And the social lines of [BotStats.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using Server.Commands;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class SocialCommands
{
    private const int MaxListed = 15;

    internal static void Register() =>
        CommandSystem.Register("BotSocial", AccessLevel.GameMaster, BotSocial_OnCommand);

    [Usage("BotSocial <bot> | forget <bot> [player] | standing <bot> <player> [reset] | vacuum | migrate")]
    [Description("Shows or forgets what a bot remembers about players; standing shows what it thinks of one, reset makes it neutral; vacuum compacts social.db; migrate (Administrator) copies social.json into an empty social.db.")]
    private static void BotSocial_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;
        var args = Split(e.ArgString);

        if (BotSocial.Store == null)
        {
            BotReply.Send(from, "Shardfolk.Social is not running.");
            return;
        }

        if (args.Count == 0)
        {
            BotReply.Send(from, "Usage: [BotSocial <bot> | forget <bot> [player] | standing <bot> <player> [reset] | vacuum | migrate");
            return;
        }

        switch (args[0].ToLowerInvariant())
        {
            case "forget" when args.Count >= 2:
                {
                    Forget(from, args[1], args.Count >= 3 ? string.Join(' ', args.GetRange(2, args.Count - 2)) : null);
                    return;
                }
            case "standing" when args.Count >= 3:
                {
                    var reset = args.Count >= 4 && args[^1].Equals("reset", StringComparison.OrdinalIgnoreCase);
                    ShowStanding(from, args[1], string.Join(' ', args.GetRange(2, args.Count - (reset ? 3 : 2))), reset);
                    return;
                }
            case "standing":
                {
                    BotReply.Send(from, "Usage: [BotSocial standing <bot> <player> [reset] (names with a space in quotes)");
                    return;
                }
            case "vacuum":
                {
                    Vacuum(from);
                    return;
                }
            case "migrate":
                {
                    Migrate(from);
                    return;
                }
            default:
                {
                    Show(from, string.Join(' ', args));
                    return;
                }
        }
    }

    /// <summary>Words, with "quoted phrases" kept together.</summary>
    internal static List<string> Split(string text)
    {
        var result = new List<string>();
        text ??= "";
        var i = 0;

        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
                continue;
            }

            if (text[i] == '"')
            {
                var close = text.IndexOf('"', i + 1);
                var end = close < 0 ? text.Length : close;
                result.Add(text[(i + 1)..end].Trim());
                i = end + 1;
                continue;
            }

            var start = i;

            while (i < text.Length && !char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            result.Add(text[start..i]);
        }

        return result;
    }

    private static BotBrain FindBot(Mobile from, string name)
    {
        var brain = BotManager.FindBrainByName(name);

        if (brain == null)
        {
            BotReply.Send(from, $"No bot named '{name}' (use quotes for a first and last name).");
        }

        return brain;
    }

    private static void Show(Mobile from, string name)
    {
        if (FindBot(from, name) is not { } brain)
        {
            return;
        }

        var pairs = BotSocial.Store.PairsOf(brain.Profile.Serial);
        var now = DateTime.UtcNow;
        var cached = BotSocial.Store.Mode == "sqlite" ? " in the cache (players load when they log in)" : "";
        BotReply.Send(from, $"{brain.Profile.Name} remembers {pairs.Count} players{cached}:");

        for (var i = 0; i < pairs.Count && i < MaxListed; i++)
        {
            var p = pairs[i];
            var notes = SocialNotes.Best(p.Notes, 3);
            var lines = new List<string>(notes.Count);

            foreach (var n in notes)
            {
                lines.Add(SocialNotes.Line(n, now));
            }

            var summary = SocialNotes.Summary(p.Folded) is { } s ? $"; {s}" : "";
            BotReply.Send(
                from,
                $"{p.PlayerName}: met {SocialNotes.Date(p.FirstMet, now)}, seen {SocialNotes.Date(p.LastSeen, now)}, talked {p.Talks}{summary}; {string.Join("; ", lines)}"
            );
        }

        if (pairs.Count > MaxListed)
        {
            BotReply.Send(from, $"... and {pairs.Count - MaxListed} more.");
        }
    }

    private static void Forget(Mobile from, string botName, string playerName)
    {
        if (FindBot(from, botName) is not { } brain)
        {
            return;
        }

        var bot = brain.Profile.Serial;

        if (playerName == null)
        {
            var all = BotSocial.Store.Forget(bot, null);
            BotReply.Send(from, $"{brain.Profile.Name} forgot every player ({all} in memory now; the stored ones go with the next write).");
            return;
        }

        if (FindPlayer(bot, playerName) is not { } serial)
        {
            BotReply.Send(from, $"{brain.Profile.Name} does not remember '{playerName}' (name, or serial of a player who is not online).");
            return;
        }

        BotSocial.Store.Forget(bot, serial);
        BotReply.Send(from, $"{brain.Profile.Name} forgot {playerName}.");
    }

    private static void ShowStanding(Mobile from, string botName, string playerName, bool reset)
    {
        if (!SocialConfig.Standing)
        {
            BotReply.Send(from, "Standing is off (shardfolk.social.standing): every player is neutral.");
            return;
        }

        if (FindBot(from, botName) is not { } brain)
        {
            return;
        }

        var bot = brain.Profile.Serial;

        if (FindPlayer(bot, playerName) is not { } serial)
        {
            BotReply.Send(from, $"{brain.Profile.Name} does not remember '{playerName}' (name, or serial of a player who is not online).");
            return;
        }

        if (reset)
        {
            var known = BotSocial.Store.ResetStanding(bot, serial);
            BotReply.Send(
                from,
                known ? $"{brain.Profile.Name} is neutral towards {playerName} now; it keeps its memories." :
                BotSocial.Store.Mode == "sqlite" ? $"{playerName} is not in memory now; a stored standing with {brain.Profile.Name} is set to neutral." :
                $"{brain.Profile.Name} does not know {playerName}: nothing to reset."
            );
            return;
        }

        if (BotSocial.Store.Get(bot, serial)?.Score is not { } score)
        {
            BotReply.Send(from, $"{brain.Profile.Name} has no standing for {playerName} in memory (0, or not loaded: players load when they log in).");
            return;
        }

        var now = DateTime.UtcNow;
        var parts = new List<string>();

        foreach (var deed in Enum.GetValues<StandingDeed>())
        {
            var points = score.Points(deed, now);

            if (Math.Abs(points) >= 0.05)
            {
                parts.Add($"{DeedName(deed)} {points:+0.#;-0.#}");
            }
        }

        BotReply.Send(from, $"{brain.Profile.Name} on {playerName}: {BotStanding.Describe(score.Total(now))}");

        if (parts.Count > 0)
        {
            BotReply.Send(from, $"  {string.Join(", ", parts)}");
        }

        if (score.KilledAt is { } killed)
        {
            BotReply.Send(from, $"  last killed by them {SocialNotes.Date(killed, now)} {killed:HH:mm} UTC");
        }
    }

    private static string DeedName(StandingDeed deed) =>
        deed switch
        {
            StandingDeed.GaveGold     => "gave gold",
            StandingDeed.FoughtBeside => "fought beside",
            StandingDeed.Healed       => "healed or resurrected",
            _                         => deed.ToString().ToLowerInvariant()
        };

    // By name among those the bot knows, then among those online; else a serial.
    private static uint? FindPlayer(uint bot, string playerName)
    {
        uint? serial = null;

        foreach (var p in BotSocial.Store.PairsOf(bot))
        {
            if (string.Equals(p.PlayerName, playerName, StringComparison.OrdinalIgnoreCase))
            {
                serial = p.Player;
                break;
            }
        }

        if (serial == null)
        {
            foreach (var pm in BotManager.OnlinePlayers)
            {
                if (pm != null && string.Equals(pm.Name, playerName, StringComparison.OrdinalIgnoreCase))
                {
                    serial = pm.Serial.Value;
                    break;
                }
            }
        }

        if (serial == null && TryParseSerial(playerName, out var raw))
        {
            serial = raw;
        }

        return serial;
    }

    private static bool TryParseSerial(string text, out uint serial)
    {
        text = text.Trim();

        return text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? uint.TryParse(text.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out serial) && serial > 0
            : uint.TryParse(text, out serial) && serial > 0;
    }

    private static void Vacuum(Mobile from)
    {
#if SHARDFOLK_SQLITE
        if (BotSocial.Sqlite is { } db)
        {
            BotReply.Send(from, "Vacuuming social.db in the background...");
            db.Vacuum(text => BotReply.Send(from, text));
            return;
        }
#endif
        BotReply.Send(from, "Vacuum only applies to sqlite storage; this shard uses social.json.");
    }

    private static void Migrate(Mobile from)
    {
        if (from.AccessLevel < AccessLevel.Administrator)
        {
            BotReply.Send(from, "[BotSocial migrate needs Administrator access.");
            return;
        }

#if SHARDFOLK_SQLITE
        if (BotSocial.Sqlite is { } db)
        {
            BotReply.Send(from, "Copying social.json into social.db in the background...");
            db.Migrate(
                BotSocial.JsonPath,
                text =>
                {
                    BotReply.Send(from, text);

                    // The cache fills again from the database for everyone online.
                    foreach (var pm in BotManager.OnlinePlayers)
                    {
                        if (pm?.NetState != null && !BotManager.IsBot(pm))
                        {
                            db.OnPlayerLogin(pm.Serial.Value);
                        }
                    }
                }
            );
            return;
        }
#endif
        BotReply.Send(
            from,
            BotSocial.Fallback != null
                ? $"Refused: social.db is not in use ({BotSocial.Fallback})."
                : "Refused: set shardfolk.social.storage to sqlite (in a build with SHARDFOLK_SQLITE) and restart first."
        );
    }

    // ---- [BotStats ---------------------------------------------------------------------

    internal static void AddStatsLines(List<string> lines)
    {
        if (BotSocial.Store is not { } store)
        {
            return;
        }

        var s = store.Stats();
        var mode = BotSocial.Fallback != null ? $"json (sqlite asked for: {BotSocial.Fallback})" : s.Mode;
        var file = s.Mode == "sqlite" ? "social.db + -wal" : "social.json";
        var last = s.LastWrite is { } at ? $"{at:HH:mm:ss} ({s.LastWriteMs:F1} ms)" : "not yet";
        var cache = "";

#if SHARDFOLK_SQLITE
        if (BotSocial.Sqlite is { } db)
        {
            cache = $", cached pairs {db.CachedPairs}, writer queue {s.QueueLength}";
        }
#endif

        lines.Add(
            $"Social memory: {mode}, {file} {Size(s.FileBytes)}, {s.Pairs} pairs, {s.Notes} notes{cache}, last write {last}{(s.LastError != null ? $", error: {s.LastError}" : "")}"
        );
        lines.Add(
            $"Bot chatter since start: canned {SocialChatter.Canned}, LLM {SocialChatter.Llm} (fell back to canned {SocialChatter.LlmFellBack}), interrupted {SocialChatter.Interrupted}, areas tried {SocialChatter.Tried}, now {SocialChatter.Active}"
        );
    }

    private static string Size(long bytes) =>
        bytes switch
        {
            >= 1024 * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
            >= 1024        => $"{bytes / 1024.0:F1} KB",
            _              => $"{bytes} B"
        };
}
