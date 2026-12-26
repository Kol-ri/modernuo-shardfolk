// =====================================================================================
//  Shardfolk / BotSaveManifest.cs
//
//  The Shardfolk/ folder inside each world save: copies of the module's files as they were at
//  that save, and manifest.json, written last: module version, time (UTC), number of
//  profiles, and a SHA-256 per file. BotSaveWriter writes it; ModernUO's backups and
//  archives carry it with the world, so any of them can be restored with its own bots.json.
//  Nothing in ModernUO reads the folder.
//
//  BotSaveCheck compares it with the bots.json that was loaded, at start-up. Only bots.json
//  counts: market.json and social.json are also written at shutdown. When the two differ it
//  warns and sets both sides aside at once, before the first world save replaces them:
//    Data/Shardfolk/bots.json.mismatch-<time>     the bots.json that was loaded
//    Backups/Shardfolk/mismatch-<time>/           the files from the world save
//  Each is kept once per different content and never deleted. No file is ever swapped in:
//  bots.json may have been edited by hand on purpose, which looks the same.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Server.Logging;

namespace Server.Shardfolk;

/// <summary>manifest.json in a world save's Shardfolk/ folder.</summary>
public sealed class BotSaveManifest
{
    public const string FolderName = "Shardfolk";
    public const string FileName = "manifest.json";
    internal const string BotsFile = "bots.json";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>The module version that wrote the save.</summary>
    public string ModuleVersion { get; set; }

    /// <summary>When the world was saved (UTC).</summary>
    public DateTime SavedAt { get; set; }

    /// <summary>Bot profiles at that moment.</summary>
    public int Profiles { get; set; }

    /// <summary>SHA-256 (hex) of each file in the folder, by file name.</summary>
    public SortedDictionary<string, string> Files { get; set; } = new(StringComparer.Ordinal);

    internal byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, Options);

    internal static BotSaveManifest FromBytes(byte[] bytes) => JsonSerializer.Deserialize<BotSaveManifest>(bytes, Options);

    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    internal static bool SameHash(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Writes a file that is either whole or absent under its own name: path.tmp, flushed, then renamed. Throws.</summary>
    internal static void WriteWhole(string path, byte[] bytes)
    {
        var tmp = path + ".tmp";

        try
        {
            BotSaveWriter.WriteDurably(tmp, bytes, null);
            File.Move(tmp, path, true);
        }
        catch
        {
            BotSaveWriter.TryDelete(tmp);
            throw;
        }
    }
}

/// <summary>Do the world save and bots.json come from the same moment? Checked at start-up, shown until the next world save.</summary>
public static class BotSaveCheck
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotSaveCheck));

    // In Backups/Shardfolk, next to the profileBackups snapshots (bots-*.json), whose pruning leaves it alone.
    private const string KeptPrefix = "mismatch-";

    /// <summary>What [BotStats and the panel show. Detail may be null.</summary>
    internal sealed record Status(bool Mismatch, bool Red, string Text, string Detail);

    // Set on the loop at start-up and by the world-save writer thread after each save: one immutable record swapped whole.
    private static volatile Status _status;

    internal static Status Current => _status;

    /// <summary>True from a start-up that found the two different until bots.json is written with a world save.</summary>
    public static bool Mismatch => _status is { Mismatch: true };

    internal static void SetForTests(Status status) => _status = status;

    /// <summary>World-save writer thread: bots.json and the world now come from the same save.</summary>
    internal static void SavedTogether(string text, bool red) => _status = new Status(false, red, text, null);

    /// <summary>
    /// Call right after BotProfileStore.Load, before a profile changes: compares the bots.json that was read with the
    /// manifest in <paramref name="savePath"/>. Never throws; changes neither file.
    /// </summary>
    internal static void AtStartup(string savePath)
    {
        _status = null;
        var loaded = BotProfileStore.TakeLoaded();

        if (!BotConfig.CopyIntoWorldSave || BotProfileStore.ReadOnly || loaded == null || string.IsNullOrEmpty(savePath))
        {
            return;
        }

        try
        {
            Check(Path.Combine(savePath, BotSaveManifest.FolderName), loaded);
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk: could not compare bots.json with the world save");
        }
    }

    private static void Check(string folder, BotProfileStore.LoadedFile loaded)
    {
        if (Read(folder, out var manifestBytes, out var why) is not { } manifest)
        {
            logger.Information("Shardfolk: bots.json not compared with the world save: {Reason}", why);
            return;
        }

        var hash = BotSaveManifest.Hash(loaded.Bytes);
        var worldAt = Utc(manifest.SavedAt);

        if (BotSaveManifest.SameHash(hash, manifest.Files[BotSaveManifest.BotsFile]))
        {
            logger.Information("Shardfolk: {File} matches the world save of {At} ({Count} profiles)", loaded.Name, worldAt, loaded.Count);
            _status = new Status(false, false, $"World save and bots.json: match (world save of {worldAt}, {loaded.Count} profiles)", null);
            return;
        }

        // Advice to copy a damaged file back would make things worse.
        if (!HoldsBots(folder, manifest.Files[BotSaveManifest.BotsFile]))
        {
            logger.Warning("Shardfolk: bots.json not compared with the world save: the copy in {Folder} is missing or damaged", folder);
            return;
        }

        var stamp = DateTime.Now.ToString("yyyy-MM-dd-HH-mm-ss", CultureInfo.InvariantCulture);
        var kept = KeepLoaded(loaded, hash, stamp);
        var files = KeepSaveFiles(folder, manifest, manifestBytes, stamp);
        var restoredFrom = KeptFolderWith(hash);
        var loadedAt = Utc(loaded.WrittenAt);

        // Without this, the steps below followed after a world save would lead to the same steps again.
        if (restoredFrom != null)
        {
            logger.Warning(
                "Shardfolk: bots.json is the one kept in {Folder} ({Count} profiles), and the world has been saved since ({WorldAt}, {WorldCount} profiles). " +
                "If you just followed the steps of the earlier warning, nothing more to do: the next world save makes the two match. " +
                "Bots made or deleted in between are listed below as orphans or removed profiles. " +
                "If you restored another world save since: stop the server, copy the files in {Files} over those in {DataDir}, and start again",
                restoredFrom, loaded.Count, worldAt, manifest.Profiles, files ?? folder, ShardfolkPaths.DataDir
            );

            _status = new Status(
                true, true,
                $"World save and bots.json: different moments (world {worldAt}, {manifest.Profiles} bots; bots.json {loaded.Count} bots)",
                $"bots.json was restored from Backups/Shardfolk/{Path.GetFileName(restoredFrom)}: nothing more to do if you just did that (see the log)"
            );

            return;
        }

        logger.Warning(
            "Shardfolk: the world save and bots.json come from different moments. World save: {WorldAt}, {WorldCount} profiles. " +
            "{File}: written {LoadedAt}, {LoadedCount} profiles. " +
            "If you restored one without the other: stop the server, copy the files in {Folder} over those in {DataDir}, and start again. " +
            "Best done before the next autosave: the world moves on after that, and bots made or deleted since then no longer match{Expires}. " +
            "If you edited bots.json by hand while the server was stopped, this is expected: leave it, the next world save makes the two match again. " +
            "{Kept}",
            worldAt, manifest.Profiles, loaded.Name, loadedAt, loaded.Count, files ?? folder, ShardfolkPaths.DataDir,
            files == null ? "; that world save also moves this folder into ModernUO's backups" : "",
            kept != null ? $"The bots.json loaded now is kept as {kept}" : "The bots.json loaded now could not be kept aside: copy it yourself before the next world save"
        );

        _status = new Status(
            true, true,
            $"World save and bots.json: DIFFERENT moments (world {worldAt}, {manifest.Profiles} bots; bots.json {loadedAt}, {loaded.Count} bots)",
            $"Restore the files in {(files != null ? $"Backups/Shardfolk/{Path.GetFileName(files)}" : "Saves/Shardfolk")}, or leave it if you edited bots.json (see the log)"
        );
    }

    // Null, and why, if there is nothing to compare with.
    private static BotSaveManifest Read(string folder, out byte[] bytes, out string why)
    {
        bytes = null;
        var path = Path.Combine(folder, BotSaveManifest.FileName);

        if (!File.Exists(path))
        {
            why = "the save holds no Shardfolk manifest (made before 2.22.0, or with shardfolk.copyIntoWorldSave off)";
            return null;
        }

        BotSaveManifest manifest;

        try
        {
            bytes = File.ReadAllBytes(path);
            manifest = BotSaveManifest.FromBytes(bytes);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            why = $"its manifest could not be read ({ex.Message})";
            return null;
        }

        if (manifest?.Files == null || string.IsNullOrEmpty(manifest.Files.GetValueOrDefault(BotSaveManifest.BotsFile)))
        {
            why = "its manifest lists no bots.json";
            return null;
        }

        why = null;
        return manifest;
    }

    /// <summary>Keeps the loaded file as bots.json.mismatch-*, once per content. Its path, or null if it could not be written.</summary>
    private static string KeepLoaded(BotProfileStore.LoadedFile loaded, string hash, string stamp)
    {
        var prefix = BotSaveManifest.BotsFile + ".mismatch-";

        try
        {
            foreach (var old in Directory.GetFiles(ShardfolkPaths.DataDir, prefix + "*"))
            {
                if (!old.EndsWith(".tmp", StringComparison.Ordinal) && new FileInfo(old).Length == loaded.Bytes.Length &&
                    BotSaveManifest.SameHash(BotSaveManifest.Hash(File.ReadAllBytes(old)), hash))
                {
                    return old;
                }
            }

            var path = Path.Combine(ShardfolkPaths.DataDir, prefix + stamp);
            BotSaveManifest.WriteWhole(path, loaded.Bytes);
            return path;
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk: could not keep a copy of the loaded bots.json");
            return null;
        }
    }

    /// <summary>
    /// Copies the world save's files to Backups/Shardfolk/mismatch-*, once per manifest: the next world save takes them
    /// out of Saves/. The folder's path, or null if it could not be written.
    /// </summary>
    private static string KeepSaveFiles(string folder, BotSaveManifest manifest, byte[] manifestBytes, string stamp)
    {
        try
        {
            Directory.CreateDirectory(ShardfolkPaths.BackupDir);

            foreach (var old in Directory.GetDirectories(ShardfolkPaths.BackupDir, KeptPrefix + "*"))
            {
                var oldManifest = Path.Combine(old, BotSaveManifest.FileName);

                if (!old.EndsWith(".tmp", StringComparison.Ordinal) && File.Exists(oldManifest) &&
                    File.ReadAllBytes(oldManifest).AsSpan().SequenceEqual(manifestBytes) && HoldsBots(old, manifest.Files[BotSaveManifest.BotsFile]))
                {
                    return old;
                }
            }

            // Whole or absent under its own name, like a single file.
            var path = Path.Combine(ShardfolkPaths.BackupDir, KeptPrefix + stamp);
            var tmp = path + ".tmp";
            Directory.CreateDirectory(tmp);

            foreach (var (name, hash) in manifest.Files)
            {
                var source = Path.Combine(folder, Path.GetFileName(name));
                var bytes = File.Exists(source) ? File.ReadAllBytes(source) : null;

                if (bytes != null && BotSaveManifest.SameHash(BotSaveManifest.Hash(bytes), hash))
                {
                    BotSaveWriter.WriteDurably(Path.Combine(tmp, Path.GetFileName(name)), bytes, null);
                }
                else
                {
                    logger.Warning("Shardfolk: {Path} is missing or damaged and was not kept", source);
                }
            }

            BotSaveWriter.WriteDurably(Path.Combine(tmp, BotSaveManifest.FileName), manifestBytes, null);
            Directory.Move(tmp, path);
            return path;
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk: could not copy the world save's files to {Dir}", ShardfolkPaths.BackupDir);
            return null;
        }
    }

    private static bool HoldsBots(string folder, string hash)
    {
        var path = Path.Combine(folder, BotSaveManifest.BotsFile);
        return File.Exists(path) && BotSaveManifest.SameHash(BotSaveManifest.Hash(File.ReadAllBytes(path)), hash);
    }

    /// <summary>The folder an earlier mismatch kept that holds exactly this bots.json, or null.</summary>
    private static string KeptFolderWith(string hash)
    {
        try
        {
            if (!Directory.Exists(ShardfolkPaths.BackupDir))
            {
                return null;
            }

            foreach (var folder in Directory.GetDirectories(ShardfolkPaths.BackupDir, KeptPrefix + "*"))
            {
                if (!folder.EndsWith(".tmp", StringComparison.Ordinal) && HoldsBots(folder, hash))
                {
                    return folder;
                }
            }
        }
        catch (Exception ex)
        {
            // The plain warning still has to come.
            logger.Error(ex, "Shardfolk: could not look through {Dir}", ShardfolkPaths.BackupDir);
        }

        return null;
    }

    internal static string Utc(DateTime at) => at.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
}
