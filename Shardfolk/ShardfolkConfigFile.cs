// =====================================================================================
//  Shardfolk / ShardfolkConfigFile.cs
//
//  Writing settings to modernuo.json at run time (the [Bots panel's LLM settings,
//  [BotUninstall). ModernUO's ServerConfiguration.SetSetting rewrites the whole file from the
//  settings the server loaded (delete, then write) on every call: one rewrite per setting,
//  and hand edits made to the file while the server runs are lost. So every write first
//  copies modernuo.json to Backups/Shardfolk (the newest BackupsKept are kept).
// =====================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using Server.Logging;

namespace Server.Shardfolk;

public static class ShardfolkConfigFile
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(ShardfolkConfigFile));

    public const int BackupsKept = 5;

    private const string BackupPrefix = "modernuo-";

    // Tests: the file to back up, and a writer that stands in for ServerConfiguration.SetSetting,
    // so a test never rewrites the test host's modernuo.json.
    private static string _pathForTests;
    private static Action<string, string> _writerForTests;

    internal static void SetForTests(string path, Action<string, string> writer)
    {
        _pathForTests = path;
        _writerForTests = writer;
    }

    private static string SourcePath => _pathForTests ?? Path.Join(Core.BaseDirectory, ServerConfiguration.ConfigurationFilePath);

    /// <summary>
    /// Game thread. Backs up modernuo.json, then writes each (full key, value). Returns null and
    /// the backup path, or why it failed (nothing written if the backup failed; the backup path
    /// if a write failed part way).
    /// </summary>
    public static (string Error, string Backup) Write(IReadOnlyList<(string Key, string Value)> settings)
    {
        string backup;

        try
        {
            backup = Backup();
        }
        catch (Exception ex)
        {
            logger.Warning(ex, "Shardfolk: could not back up modernuo.json; nothing written");
            return ($"Could not back up modernuo.json ({ex.Message}); nothing was written.", null);
        }

        try
        {
            foreach (var (key, value) in settings)
            {
                if (_writerForTests != null)
                {
                    _writerForTests(key, value);
                }
                else
                {
                    ServerConfiguration.SetSetting(key, value);
                }
            }
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk: writing modernuo.json failed; the copy from before is {Backup}", backup);
            return ($"Writing modernuo.json failed ({ex.Message}); the copy from before is {backup}.", backup);
        }

        return (null, backup);
    }

    /// <summary>Copies modernuo.json to Backups/Shardfolk/modernuo-yyyyMMdd-HHmmss.json and keeps the newest BackupsKept.</summary>
    internal static string Backup()
    {
        Directory.CreateDirectory(ShardfolkPaths.BackupDir);

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var target = Path.Combine(ShardfolkPaths.BackupDir, $"{BackupPrefix}{stamp}.json");

        for (var i = 2; File.Exists(target); i++)
        {
            target = Path.Combine(ShardfolkPaths.BackupDir, $"{BackupPrefix}{stamp}-{i}.json");
        }

        File.Copy(SourcePath, target);
        File.SetLastWriteTimeUtc(target, DateTime.UtcNow);
        Prune(ShardfolkPaths.BackupDir, BackupsKept);
        return target;
    }

    /// <summary>Deletes all but the newest <paramref name="keep"/> modernuo-*.json copies in <paramref name="dir"/>.</summary>
    internal static void Prune(string dir, int keep)
    {
        var files = Directory.GetFiles(dir, $"{BackupPrefix}*.json");

        if (files.Length <= keep)
        {
            return;
        }

        Array.Sort(files, (a, b) => File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)));

        for (var i = keep; i < files.Length; i++)
        {
            File.Delete(files[i]);
        }
    }
}
