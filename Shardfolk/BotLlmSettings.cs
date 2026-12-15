// =====================================================================================
//  Shardfolk / BotLlmSettings.cs
//
//  The LLM connection settings as the [Bots panel edits them (Admin page, Owner only):
//  validation, saving to modernuo.json and applying without a restart.
//
//  Saving goes through ModernUO's ServerConfiguration.SetSetting, which rewrites the whole
//  modernuo.json from the settings the server loaded (delete, then write) on every call: one
//  rewrite per changed setting, and hand edits made to the file while the server runs are
//  lost. So every save first copies modernuo.json to Backups/Shardfolk (the last BackupsKept
//  are kept). The API key is never logged.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using Server.Logging;

namespace Server.Shardfolk;

public sealed record LlmSettings(
    bool Enabled, string BaseUrl, string Model, string ApiKey, int MaxTokens, int TimeoutSeconds, int MaxConcurrent
);

public static class BotLlmSettings
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotLlmSettings));

    public const int MinTokens = 1;
    public const int MaxTokens = 2000;
    public const int MinTimeout = 1;
    public const int MaxTimeout = 300;
    public const int MinConcurrent = 1;
    public const int MaxConcurrent = 16;
    public const int MaxUrlLength = 200;
    public const int MaxModelLength = 100;
    public const int MaxKeyLength = 400;
    public const int BackupsKept = 5;

    /// <summary>Shown next to the panel's Save button and in docs/staff-panel.md.</summary>
    public const string SaveWarning = "Saving here rewrites modernuo.json; hand edits made while the server runs are lost.";

    private const string BackupPrefix = "modernuo-";

    public static LlmSettings Current => new(
        BotConfig.LlmEnabled, BotConfig.LlmBaseUrl, BotConfig.LlmModel, BotConfig.LlmApiKey,
        BotConfig.LlmMaxTokens, BotConfig.LlmTimeoutSeconds, BotConfig.LlmMaxConcurrent
    );

    /// <summary>
    /// Reads the panel's text into settings. <paramref name="key"/>: empty keeps the current key,
    /// "-" clears it. Returns null and the settings, or the reason they are refused.
    /// </summary>
    public static string TryParse(
        bool enabled, string url, string model, string key, string tokens, string timeout, string concurrent,
        string currentKey, out LlmSettings settings
    )
    {
        settings = null;
        key = key?.Trim() ?? "";

        if (!int.TryParse(tokens?.Trim(), out var t))
        {
            return "Max tokens must be a whole number.";
        }

        if (!int.TryParse(timeout?.Trim(), out var s))
        {
            return "Timeout must be a whole number of seconds.";
        }

        if (!int.TryParse(concurrent?.Trim(), out var c))
        {
            return "Max concurrent must be a whole number.";
        }

        var candidate = new LlmSettings(
            enabled, url?.Trim() ?? "", model?.Trim() ?? "", key.Length == 0 ? currentKey ?? "" : key == "-" ? "" : key, t, s, c
        );

        if (Validate(candidate) is { } error)
        {
            return error;
        }

        settings = candidate with { BaseUrl = candidate.BaseUrl.TrimEnd('/') };
        return null;
    }

    /// <summary>Null if <paramref name="s"/> is usable, else why not.</summary>
    public static string Validate(LlmSettings s) =>
        ValidateUrl(s.BaseUrl) ?? ValidateModel(s.Model) ?? ValidateKey(s.ApiKey) ??
        Range("Max tokens", s.MaxTokens, MinTokens, MaxTokens) ??
        Range("Timeout seconds", s.TimeoutSeconds, MinTimeout, MaxTimeout) ??
        Range("Max concurrent", s.MaxConcurrent, MinConcurrent, MaxConcurrent);

    /// <summary>An absolute http or https URL with a host, no spaces, no user name or password, no query.</summary>
    public static string ValidateUrl(string url)
    {
        if (string.IsNullOrEmpty(url))
        {
            return "The base URL is empty.";
        }

        if (url.Length > MaxUrlLength)
        {
            return $"The base URL is longer than {MaxUrlLength} characters.";
        }

        foreach (var ch in url)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                return "The base URL must not contain spaces.";
            }
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.IsFile || uri.IsUnc)
        {
            return "The base URL must be an absolute URL, e.g. http://127.0.0.1:5001/v1.";
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return "The base URL must start with http:// or https://.";
        }

        if (string.IsNullOrEmpty(uri.Host))
        {
            return "The base URL has no host.";
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return "The base URL must not contain a user name or password (it is logged); use the API key.";
        }

        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            return "The base URL must not have a query (?) or fragment (#).";
        }

        return null;
    }

    private static string ValidateModel(string model)
    {
        if (string.IsNullOrEmpty(model))
        {
            return "The model is empty (KoboldCpp ignores it, but the request needs one: koboldcpp).";
        }

        if (model.Length > MaxModelLength)
        {
            return $"The model is longer than {MaxModelLength} characters.";
        }

        foreach (var ch in model)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                return "The model must not contain spaces.";
            }
        }

        return null;
    }

    private static string ValidateKey(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        if (key.Length > MaxKeyLength)
        {
            return $"The API key is longer than {MaxKeyLength} characters.";
        }

        foreach (var ch in key)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch) || ch > '~')
            {
                return "The API key must be printable ASCII with no spaces.";
            }
        }

        return null;
    }

    private static string Range(string what, int value, int min, int max) =>
        value < min || value > max ? $"{what} must be from {min} to {max}." : null;

    /// <summary>"set (hidden)" or "none": the key as anyone but its typist sees it.</summary>
    public static string MaskKey(string key) => string.IsNullOrEmpty(key) ? "none" : "set (hidden)";

    /// <summary>
    /// Game thread. Backs up modernuo.json, writes the changed settings to it, applies them (new
    /// HTTP client for new requests, back-off cleared) and logs who changed what. Refuses
    /// anyone below Owner and invalid settings. Returns the line to show.
    /// </summary>
    public static (bool Ok, string Message, string Backup) Save(Mobile who, LlmSettings next)
    {
        if (who == null || who.AccessLevel < AccessLevel.Owner)
        {
            return (false, "Only an Owner can change the LLM settings.", null);
        }

        if (Validate(next) is { } error)
        {
            return (false, error, null);
        }

        var old = Current;
        var changes = new List<(string Name, string Value, string Log)>();

        Compare(changes, "llmEnabled", old.Enabled, next.Enabled);
        Compare(changes, "llmBaseUrl", old.BaseUrl, next.BaseUrl);
        Compare(changes, "llmModel", old.Model, next.Model);
        Compare(changes, "llmMaxTokens", old.MaxTokens, next.MaxTokens);
        Compare(changes, "llmTimeoutSeconds", old.TimeoutSeconds, next.TimeoutSeconds);
        Compare(changes, "llmMaxConcurrent", old.MaxConcurrent, next.MaxConcurrent);

        if (old.ApiKey != next.ApiKey)
        {
            changes.Add(("llmApiKey", next.ApiKey, string.IsNullOrEmpty(next.ApiKey) ? "llmApiKey cleared" : "llmApiKey changed"));
        }

        if (changes.Count == 0)
        {
            return (true, "Nothing changed, so nothing was written or backed up.", null);
        }

        string backup;

        try
        {
            backup = Backup();
        }
        catch (Exception ex)
        {
            logger.Warning(ex, "Shardfolk: could not back up modernuo.json; LLM settings not saved");
            return (false, $"Could not back up modernuo.json ({ex.Message}); nothing was saved.", null);
        }

        try
        {
            foreach (var (name, value, _) in changes)
            {
                ServerConfiguration.SetSetting(ShardfolkSettings.Key(name), value);
            }
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk: writing modernuo.json failed; the copy from before is {Backup}", backup);
            return (false, $"Writing modernuo.json failed ({ex.Message}); the copy from before is {backup}.", backup);
        }

        Apply(next);

        var summary = string.Join(", ", changes.ConvertAll(c => c.Log));
        logger.Information("Shardfolk: {Staff} changed the LLM settings: {Changes}; modernuo.json backed up to {Backup}", who.Name, summary, backup);
        return (true, $"Saved and applied: {summary}.", backup);
    }

    /// <summary>Game thread. Uses <paramref name="s"/> from the next request on.</summary>
    internal static void Apply(LlmSettings s)
    {
        BotConfig.LlmEnabled = s.Enabled;
        BotConfig.LlmBaseUrl = s.BaseUrl;
        BotConfig.LlmModel = s.Model;
        BotConfig.LlmApiKey = s.ApiKey ?? "";
        BotConfig.LlmMaxTokens = s.MaxTokens;
        BotConfig.LlmTimeoutSeconds = s.TimeoutSeconds;
        BotConfig.LlmMaxConcurrent = s.MaxConcurrent;
        BotLlm.Rebuild();
    }

    private static void Compare(List<(string, string, string)> changes, string name, string old, string next)
    {
        if (old != next)
        {
            changes.Add((name, next, $"{name} {old} -> {next}"));
        }
    }

    private static void Compare(List<(string, string, string)> changes, string name, int old, int next)
    {
        if (old != next)
        {
            changes.Add((name, next.ToString(), $"{name} {old} -> {next}"));
        }
    }

    private static void Compare(List<(string, string, string)> changes, string name, bool old, bool next)
    {
        if (old != next)
        {
            changes.Add((name, next.ToString(), $"{name} {old} -> {next}"));
        }
    }

    /// <summary>Copies modernuo.json to Backups/Shardfolk/modernuo-yyyyMMdd-HHmmss.json and keeps the newest BackupsKept.</summary>
    internal static string Backup()
    {
        var source = Path.Join(Core.BaseDirectory, ServerConfiguration.ConfigurationFilePath);
        Directory.CreateDirectory(ShardfolkPaths.BackupDir);

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var target = Path.Combine(ShardfolkPaths.BackupDir, $"{BackupPrefix}{stamp}.json");

        for (var i = 2; File.Exists(target); i++)
        {
            target = Path.Combine(ShardfolkPaths.BackupDir, $"{BackupPrefix}{stamp}-{i}.json");
        }

        File.Copy(source, target);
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
