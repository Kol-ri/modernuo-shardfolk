// =====================================================================================
//  Shardfolk / ShardfolkPaths.cs
//
//  Where the module keeps its files: Distribution/Data/Shardfolk (bots.json, waypoints.json,
//  spawnpoints.json, road graphs) and Distribution/Backups/Shardfolk (profile snapshots).
//  On first use a shard set up before 2.0.0 gets its old data folder copied across
//  (ShardfolkLegacy.CopyData).
// =====================================================================================

using System;
using System.IO;

namespace Server.Shardfolk;

public static class ShardfolkPaths
{
    private static readonly string _dataDir = Path.Combine(AppContext.BaseDirectory, "Data", "Shardfolk");

    private static bool _migrationChecked;

    /// <summary>Distribution/Data/Shardfolk, copied from a pre-2.0 data folder on first use if needed.</summary>
    public static string DataDir
    {
        get
        {
            if (!_migrationChecked)
            {
                _migrationChecked = true;
                ShardfolkLegacy.CopyData(_dataDir);
            }

            return _dataDir;
        }
    }

    /// <summary>Where the per-world-save profile snapshots go (Distribution/Backups/Shardfolk).</summary>
    public static string BackupDir { get; } = Path.Combine(AppContext.BaseDirectory, "Backups", "Shardfolk");
}
