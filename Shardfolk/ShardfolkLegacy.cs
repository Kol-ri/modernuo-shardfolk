// =====================================================================================
//  Shardfolk / ShardfolkLegacy.cs
//
//  The upgrade path for shards set up before 2.0.0, when the module was called PlayerBots.
//  This is the only code file that names it: the old setting prefix "playerBots." (read when
//  the shardfolk.* key is missing) and the old data folder Data/PlayerBots (copied once to
//  Data/Shardfolk). Remove it only in a MAJOR release, together with docs/upgrading-from-1.x.md
//  ("Upgrading from versions before 2.0.0").
// =====================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using Server.Logging;

namespace Server.Shardfolk;

public static class ShardfolkLegacy
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(ShardfolkLegacy));

    public const string SettingPrefix = "playerBots.";

    public const string DataFolderName = "PlayerBots";

    // Old keys read because no shardfolk.* key replaced them, and old keys ignored because one did.
    private static readonly SortedSet<string> _used = new(StringComparer.Ordinal);
    private static readonly SortedSet<string> _ignored = new(StringComparer.Ordinal);
    private static bool _reported;

    /// <summary>
    /// The full key to read for <paramref name="name"/>: <paramref name="key"/> (shardfolk.name),
    /// or the pre-2.0 key when only that one is set according to <paramref name="isSet"/>.
    /// </summary>
    public static string Resolve(string name, string key, Func<string, bool> isSet)
    {
        var legacy = SettingPrefix + name;

        if (!isSet(legacy))
        {
            return key;
        }

        var useLegacy = !isSet(key);
        var added = useLegacy ? _used.Add(legacy) : _ignored.Add(legacy);

        // A config class first read after the start-up report still gets its warning.
        if (added && _reported)
        {
            logger.Warning(
                useLegacy
                    ? "Shardfolk: modernuo.json uses the old setting name {Old}; rename it to {New}"
                    : "Shardfolk: modernuo.json has both {Old} and {New}; the old one is ignored, remove it",
                legacy,
                key
            );
        }

        return useLegacy ? legacy : key;
    }

    /// <summary>
    /// The key that holds <paramref name="name"/> in a config file being written: the pre-2.0 key
    /// when only that one is set there, else <paramref name="key"/>. Notes nothing for the report.
    /// </summary>
    internal static string KeyIn(string name, string key, Func<string, bool> isSet) =>
        !isSet(key) && isSet(SettingPrefix + name) ? SettingPrefix + name : key;

    /// <summary>Logs, once, every pre-2.0 setting key read so far. Called at start-up.</summary>
    public static void ReportKeys()
    {
        if (_reported)
        {
            return;
        }

        _reported = true;

        if (_used.Count == 0 && _ignored.Count == 0)
        {
            return;
        }

        logger.Warning(
            "Shardfolk: modernuo.json still uses old pre-2.0 setting names (playerBots.*). Rename them to " +
            "shardfolk.* (same values) for: {Used}{Ignored}",
            _used.Count > 0 ? string.Join(", ", _used) : "(none)",
            _ignored.Count > 0
                ? $". Ignored because the shardfolk.* key is also set, remove: {string.Join(", ", _ignored)}"
                : ""
        );
    }

    /// <summary>
    /// If <paramref name="dataDir"/> does not exist and the pre-2.0 data folder next to it does,
    /// copies the whole folder across, into a temporary folder first so a failed copy never
    /// leaves a half-filled data folder. The old folder is left untouched as a backup and is not
    /// read again. Returns the number of files copied (0 when nothing was to copy).
    /// </summary>
    public static int CopyData(string dataDir) =>
        CopyData(Path.Combine(Path.GetDirectoryName(dataDir) ?? "", DataFolderName), dataDir);

    /// <summary>As <see cref="CopyData(string)"/>, from <paramref name="legacyDir"/>.</summary>
    public static int CopyData(string legacyDir, string dataDir)
    {
        if (Directory.Exists(dataDir) || !Directory.Exists(legacyDir))
        {
            return 0;
        }

        var tmp = dataDir + ".copying";

        try
        {
            if (Directory.Exists(tmp))
            {
                Directory.Delete(tmp, true);
            }

            var files = CopyTree(legacyDir, tmp);
            Directory.Move(tmp, dataDir);

            logger.Warning(
                "Shardfolk: copied {Files} files from {Old} to {New}. The old folder is left as a backup and no longer read; delete it once you are happy",
                files,
                legacyDir,
                dataDir
            );

            return files;
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk: could not copy {Old} to {New}; copy it by hand while the server is stopped", legacyDir, dataDir);
            return 0;
        }
    }

    private static int CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        var count = 0;

        foreach (var file in Directory.GetFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            File.SetLastWriteTimeUtc(Path.Combine(to, Path.GetFileName(file)), File.GetLastWriteTimeUtc(file));
            count++;
        }

        foreach (var dir in Directory.GetDirectories(from))
        {
            count += CopyTree(dir, Path.Combine(to, Path.GetFileName(dir)));
        }

        return count;
    }
}
