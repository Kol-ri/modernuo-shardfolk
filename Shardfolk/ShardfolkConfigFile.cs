// =====================================================================================
//  Shardfolk / ShardfolkConfigFile.cs
//
//  Writing settings to modernuo.json at run time (the [Bots panel's LLM settings,
//  [BotUninstall). ModernUO's ServerConfiguration.SetSetting rewrites the whole file from the
//  settings the server loaded, which loses hand edits made while the server runs. So this reads
//  the file as it is now and replaces only the values being saved: every other byte (other
//  settings, comments, layout) stays. The result goes to modernuo.json.tmp, is flushed, then
//  renamed over the file, so a crash leaves the old file or the new one, never half of one.
//  Before that, modernuo.json is copied to Backups/Shardfolk (the newest BackupsKept are kept).
//
//  The server's loaded settings get the same values, without a write: ModernUO's own SetSetting
//  (factions, ethics, [PathCache) still writes the whole file from them and would undo the save.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Server.Json;
using Server.Logging;

namespace Server.Shardfolk;

public static class ShardfolkConfigFile
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(ShardfolkConfigFile));

    public const int BackupsKept = 5;

    private const string BackupPrefix = "modernuo-";

    // Tests: the file to write. The server's loaded settings are then left alone.
    private static string _pathForTests;

    internal static void SetForTests(string path) => _pathForTests = path;

    private static string SourcePath => _pathForTests ?? Path.Join(Core.BaseDirectory, ServerConfiguration.ConfigurationFilePath);

    /// <summary>
    /// Game thread. Backs up modernuo.json, then sets each (name without "shardfolk.", value) in
    /// it with one atomic write. Returns null and the backup path, or why it failed: nothing is
    /// written then (the backup path is given if the backup was made).
    /// </summary>
    public static (string Error, string Backup) Write(IReadOnlyList<(string Name, string Value)> settings)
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

        var written = new List<(string Key, string Value)>(settings.Count);

        try
        {
            // A rename would replace a symbolic link itself, not the file it points to.
            var path = File.ResolveLinkTarget(SourcePath, true)?.FullName ?? SourcePath;
            var json = File.ReadAllBytes(path);

            foreach (var (name, value) in settings)
            {
                // The file decides, not the loaded settings: a key may have been renamed by hand.
                var key = ShardfolkLegacy.KeyIn(name, ShardfolkSettings.Prefix + name, k => Scan(json, k).ValueStart >= 0);
                json = SetValue(json, key, value);
                written.Add((key, value));
            }

            Replace(path, json);
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk: writing modernuo.json failed; it is unchanged");
            return ($"Writing modernuo.json failed ({ex.Message}); it is unchanged.", backup);
        }

        if (_pathForTests == null)
        {
            foreach (var (key, value) in written)
            {
                if (!Remember(key, value))
                {
                    logger.Warning(
                        "Shardfolk: {Key} is saved in modernuo.json but could not be set in the server's loaded settings; ModernUO may write the old value back",
                        key
                    );
                }
            }
        }

        return (null, backup);
    }

    // ServerConfiguration can only set a loaded setting together with a rewrite of the file.
    private static readonly FieldInfo _loadedSettings =
        typeof(ServerConfiguration).GetField("_settings", BindingFlags.NonPublic | BindingFlags.Static);

    /// <summary>Sets a value in the server's loaded settings without writing modernuo.json. False if this ModernUO keeps them elsewhere.</summary>
    internal static bool Remember(string key, string value)
    {
        if (_loadedSettings?.GetValue(null) is not ServerSettings { Settings: { } loaded })
        {
            return false;
        }

        loaded[key] = value;
        return true;
    }

    private static void Replace(string path, byte[] json)
    {
        var tmp = path + ".tmp";

        try
        {
            // The file can hold an API key, so the new one gets the old one's permissions.
            UnixFileMode? mode = OperatingSystem.IsWindows() ? null : File.GetUnixFileMode(path);
            File.Delete(tmp);
            BotSaveWriter.WriteDurably(tmp, json, mode);
            File.Move(tmp, path, true);
        }
        catch
        {
            BotSaveWriter.TryDelete(tmp);
            throw;
        }
    }

    // ---- Editing the text -----------------------------------------------------------

    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    /// <summary>
    /// Where a key's value is in modernuo.json's "settings" block (-1: not set), and where a new
    /// key would go: InsertAt, after the last setting (whose name starts at LastName), or right
    /// after the opening brace of an empty block (LastName -1).
    /// </summary>
    private readonly record struct Place(int ValueStart, int ValueEnd, int InsertAt, int LastName);

    /// <summary>
    /// <paramref name="json"/> with the setting <paramref name="key"/> set to <paramref name="value"/>
    /// and nothing else changed. Throws JsonException if the text is not a valid modernuo.json.
    /// </summary>
    internal static byte[] SetValue(byte[] json, string key, string value)
    {
        var place = Scan(json, key);
        var text = JsonSerializer.Serialize(value, JsonConfig.DefaultOptions);

        if (place.ValueStart >= 0)
        {
            return Splice(json, place.ValueStart, place.ValueEnd, text);
        }

        var entry = $"{JsonSerializer.Serialize(key, JsonConfig.DefaultOptions)}: {text}";

        if (place.LastName < 0)
        {
            return Splice(json, place.InsertAt, place.InsertAt, entry);
        }

        // The new line is indented like the one before it.
        var blank = place.LastName;

        while (blank > 0 && json[blank - 1] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            blank--;
        }

        var indent = Encoding.UTF8.GetString(json, blank, place.LastName - blank);
        return Splice(json, place.InsertAt, place.InsertAt, $",{indent}{entry}");
    }

    private static byte[] Splice(byte[] json, int start, int end, string text) =>
        [.. json.AsSpan(0, start), .. Encoding.UTF8.GetBytes(text), .. json.AsSpan(end)];

    // Reads to the end, so a file that is broken anywhere is refused rather than written back.
    private static Place Scan(byte[] json, string key)
    {
        var bom = json.AsSpan().StartsWith(Utf8Bom) ? Utf8Bom.Length : 0;

        // The same leniency ModernUO reads the file with (JsonConfig).
        var reader = new Utf8JsonReader(
            json.AsSpan(bom),
            new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }
        );

        Place? place = null;

        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("it does not hold a JSON object");
        }

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var isSettings = reader.ValueTextEquals("settings"u8);
            reader.Read();

            if (isSettings && reader.TokenType == JsonTokenType.StartObject)
            {
                place = ScanSettings(ref reader, key, bom);
            }
            else
            {
                reader.Skip();
            }
        }

        // Anything after the closing brace is an error the reader throws.
        reader.Read();

        return place ?? throw new JsonException("it has no \"settings\" block");
    }

    private static Place ScanSettings(ref Utf8JsonReader reader, string key, int bom)
    {
        var place = new Place(-1, -1, bom + (int)reader.BytesConsumed, -1);

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var name = bom + (int)reader.TokenStartIndex;
            var isKey = reader.ValueTextEquals(key);
            reader.Read();
            var start = bom + (int)reader.TokenStartIndex;
            reader.Skip();
            var end = bom + (int)reader.BytesConsumed;

            // Of a key given twice the last one counts, as when ModernUO reads the file.
            place = isKey ? new Place(start, end, end, name) : place with { InsertAt = end, LastName = name };
        }

        return place;
    }

    // ---- Backups --------------------------------------------------------------------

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
