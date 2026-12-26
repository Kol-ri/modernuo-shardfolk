// =====================================================================================
//  Shardfolk.Social / JsonSocialStore.cs
//
//  The default store: every pair in memory, saved as Data/Shardfolk/social.json with the
//  world saves and at shutdown, through the same writer as bots.json (BotSaveWriter: copied
//  on the loop, serialized and written on the world-save writer thread, tmp + flush + swap
//  with social.json.bak kept). Small limits: shardfolk.social.notesPerPlayer notes per pair,
//  shardfolk.social.playersPerBot pairs per bot, the least recently seen dropped.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Server.Logging;

namespace Server.Shardfolk;

public sealed class JsonSocialStore : ISocialStore
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(JsonSocialStore));

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    private readonly Dictionary<uint, Dictionary<uint, SocialPair>> _bots = new();
    private readonly string _path;
    private readonly int _notesPerPair;
    private readonly int _pairsPerBot;
    private readonly SaveJob _job;

    private bool _dirty;
    private long _pairs;
    private long _notes;

    // Set by the writer thread, read on the loop for [BotStats: one immutable record swapped whole.
    private volatile WriteInfo _lastWrite;

    private sealed record WriteInfo(DateTime At, double Ms, long Bytes, bool Ok);

    /// <summary>The file layout of social.json.</summary>
    public sealed class FileData
    {
        public int Version { get; set; } = 1;
        public List<SocialPair> Pairs { get; set; } = new();
    }

    public JsonSocialStore(string path, int notesPerPair, int pairsPerBot)
    {
        _path = path;
        _notesPerPair = notesPerPair;
        _pairsPerBot = pairsPerBot;
        _job = new SaveJob(this);
    }

    public string Mode => "json";

    /// <summary>Path of social.json.</summary>
    public string FilePath => _path;

    /// <summary>Registers the world-save writer. Call from Configure (before any save).</summary>
    public void RegisterWriter() => BotSaveWriter.Register(_job);

    public bool Start()
    {
        var data = Read(_path) ?? Read(_path + ".bak");

        if (data == null)
        {
            return true;
        }

        foreach (var pair in data.Pairs)
        {
            if (pair == null || pair.Bot == 0 || pair.Player == 0)
            {
                continue;
            }

            pair.Notes ??= new List<SocialNote>();

            if (SocialConfig.Standing && pair.Score == null)
            {
                pair.Score = SocialStanding.Estimate(pair.Notes, pair.Folded, pair.Talks, pair.LastSeen);
                _dirty = true;
            }

            Pairs(pair.Bot)[pair.Player] = pair;
            _pairs++;
            _notes += pair.Notes.Count;
        }

        logger.Information("Shardfolk.Social: social.json loaded, {Pairs} bot+player pairs, {Notes} notes", _pairs, _notes);
        return true;
    }

    /// <summary>The file read, or null (missing or unreadable; an unreadable one is kept as .broken-*).</summary>
    public static FileData Read(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<FileData>(File.ReadAllText(path), Options) ?? new FileData();
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk.Social: could not read {Path}", path);

            try
            {
                File.Copy(path, $"{path}.broken-{DateTime.Now:yyyy-MM-dd-HH-mm-ss}", true);
            }
            catch
            {
                // Best effort: the copy is only for inspection.
            }

            return null;
        }
    }

    private Dictionary<uint, SocialPair> Pairs(uint bot)
    {
        if (!_bots.TryGetValue(bot, out var pairs))
        {
            _bots[bot] = pairs = new Dictionary<uint, SocialPair>();
        }

        return pairs;
    }

    public SocialPair Get(uint bot, uint player) =>
        _bots.TryGetValue(bot, out var pairs) && pairs.TryGetValue(player, out var pair) ? pair : null;

    public List<SocialPair> PairsOf(uint bot)
    {
        var list = _bots.TryGetValue(bot, out var pairs) ? new List<SocialPair>(pairs.Values) : new List<SocialPair>();
        list.Sort((a, b) => b.LastSeen.CompareTo(a.LastSeen));
        return list;
    }

    private SocialPair GetOrAdd(uint bot, string botName, uint player, string playerName, string place, DateTime now)
    {
        var pairs = Pairs(bot);

        if (!pairs.TryGetValue(player, out var pair))
        {
            if (pairs.Count >= _pairsPerBot)
            {
                DropLeastRecent(pairs);
            }

            pair = new SocialPair { Bot = bot, Player = player, FirstMet = now, FirstPlace = place, LastSeen = now };
            pairs[player] = pair;
            _pairs++;
            SocialNotes.AddTo(pair, SocialNoteKind.Met, place != null ? $"you met in {place}" : "you met", null, now, _notesPerPair);
            _notes++;
        }

        pair.BotName = botName;
        pair.PlayerName = playerName;
        pair.LastSeen = now;
        _dirty = true;
        return pair;
    }

    private void DropLeastRecent(Dictionary<uint, SocialPair> pairs)
    {
        SocialPair oldest = null;

        foreach (var p in pairs.Values)
        {
            if (oldest == null || p.LastSeen < oldest.LastSeen)
            {
                oldest = p;
            }
        }

        if (oldest != null)
        {
            pairs.Remove(oldest.Player);
            _pairs--;
            _notes -= oldest.Notes.Count;
        }
    }

    public void Touch(uint bot, string botName, uint player, string playerName, string place, bool talked)
    {
        var now = DateTime.UtcNow;
        var pair = GetOrAdd(bot, botName, player, playerName, place, now);

        if (talked)
        {
            pair.Talks++;
            Count(pair, StandingDeed.Talked, now, 0);
        }
    }

    public void AddNote(uint bot, string botName, uint player, string playerName, SocialNoteKind kind, string text, string place, int gold = 0)
    {
        var now = DateTime.UtcNow;
        var pair = GetOrAdd(bot, botName, player, playerName, place, now);
        var before = pair.Notes.Count;
        SocialNotes.AddTo(pair, kind, text, place, now, _notesPerPair);
        _notes += pair.Notes.Count - before;

        if (SocialStanding.DeedOf(kind) is { } deed)
        {
            Count(pair, deed, now, gold);
        }
    }

    private static void Count(SocialPair pair, StandingDeed deed, DateTime now, int gold)
    {
        if (SocialConfig.Standing)
        {
            (pair.Score ??= new SocialStanding()).Add(deed, now, gold);
        }
    }

    public bool ResetStanding(uint bot, uint player)
    {
        if (Get(bot, player) is not { } pair)
        {
            return false;
        }

        pair.Score = new SocialStanding();
        _dirty = true;
        return true;
    }

    public int Forget(uint bot, uint? player)
    {
        if (!_bots.TryGetValue(bot, out var pairs))
        {
            return 0;
        }

        if (player is { } p)
        {
            if (!pairs.Remove(p, out var pair))
            {
                return 0;
            }

            _pairs--;
            _notes -= pair.Notes.Count;
            _dirty = true;
            return 1;
        }

        var n = pairs.Count;
        DropBot(bot);
        return n;
    }

    public void DropBot(uint bot)
    {
        if (_bots.Remove(bot, out var pairs))
        {
            foreach (var pair in pairs.Values)
            {
                _notes -= pair.Notes.Count;
            }

            _pairs -= pairs.Count;
            _dirty = true;
        }
    }

    public void DropEarlierOwner(uint bot, DateTime created)
    {
        if (!_bots.TryGetValue(bot, out var pairs))
        {
            return;
        }

        var dropped = 0;

        foreach (var pair in new List<SocialPair>(pairs.Values))
        {
            if (BotIdentity.IsFromEarlierOwner(pair.FirstMet, created))
            {
                pairs.Remove(pair.Player);
                _pairs--;
                _notes -= pair.Notes.Count;
                _dirty = true;
                dropped++;
            }
        }

        if (dropped > 0)
        {
            logger.Information("Shardfolk.Social: forgot {Pairs} players an earlier bot with serial {Serial} knew", dropped, bot);
        }
    }

    public void DropPlayer(uint player)
    {
        foreach (var pairs in _bots.Values)
        {
            if (pairs.Remove(player, out var pair))
            {
                _pairs--;
                _notes -= pair.Notes.Count;
                _dirty = true;
            }
        }
    }

    /// <summary>Every bot serial with pairs, and every player serial in them (start-up clean-up).</summary>
    public void Serials(HashSet<uint> bots, HashSet<uint> players)
    {
        foreach (var (bot, pairs) in _bots)
        {
            bots.Add(bot);

            foreach (var player in pairs.Keys)
            {
                players.Add(player);
            }
        }
    }

    /// <summary>Every pair (for [BotSocial migrate, which copies them).</summary>
    public IEnumerable<SocialPair> AllPairs()
    {
        foreach (var pairs in _bots.Values)
        {
            foreach (var pair in pairs.Values)
            {
                yield return pair;
            }
        }
    }

    public void OnPlayerLogin(uint player)
    {
    }

    public void OnWorldSave()
    {
        // BotSaveWriter calls the job itself.
    }

    public void Shutdown()
    {
        // BotSaveWriter calls the job's WriteAtShutdown.
    }

    public SocialStoreStats Stats()
    {
        var w = _lastWrite;
        long bytes;

        try
        {
            bytes = File.Exists(_path) ? new FileInfo(_path).Length : 0;
        }
        catch
        {
            bytes = w?.Bytes ?? 0;
        }

        return new SocialStoreStats(Mode, null, bytes, _pairs, _notes, 0, w?.At, w?.Ms ?? 0, w is { Ok: false } ? "last write failed, see log" : null);
    }

    // Game loop: a deep copy of every pair, or null if nothing changed since the last write.
    private List<SocialPair> Copy()
    {
        // A failed write leaves the file behind the memory: write again even with no new change.
        if (!_dirty && _lastWrite is not { Ok: false })
        {
            return null;
        }

        _dirty = false;
        var copy = new List<SocialPair>((int)Math.Max(0, _pairs));

        foreach (var pairs in _bots.Values)
        {
            foreach (var pair in pairs.Values)
            {
                copy.Add(pair.Copy());
            }
        }

        return copy;
    }

    private static string ToText(List<SocialPair> pairs) => JsonSerializer.Serialize(new FileData { Pairs = pairs }, Options);

    // Writer thread (or the loop at shutdown). No text: it could not be made.
    private void RecordWrite(List<SocialPair> pairs, string when, string text, bool ok, double ms)
    {
        var length = text?.Length ?? 0;
        _lastWrite = new WriteInfo(DateTime.Now, ms, length, ok);

        logger.Information(
            "Shardfolk.Social: social.json {When}: {Pairs} pairs, {Kb} KB, serialize+write {Ms:F1} ms",
            when, pairs.Count, length / 1024, ms
        );
    }

    private sealed class SaveJob : BotSaveJob
    {
        private readonly JsonSocialStore _store;
        private double _copyMs;

        public SaveJob(JsonSocialStore store) => _store = store;

        public override string Name => "social.json";

        public override object Capture()
        {
            var start = Stopwatch.GetTimestamp();
            var copy = _store.Copy();
            _copyMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

            if (copy != null && _copyMs >= 10)
            {
                logger.Warning("Shardfolk.Social: copying social memory for the world save took {Ms:F1} ms on the game loop", _copyMs);
            }

            return copy;
        }

        // A copy the writer never took: the loop copies afresh, so mark the data changed again.
        public override void Discard(object state) => _store._dirty = true;

        public override string FilePath => _store._path;

        public override string ToText(object state) => JsonSocialStore.ToText((List<SocialPair>)state);

        public override void Written(object state, string text, bool ok, double ms) =>
            _store.RecordWrite((List<SocialPair>)state, $"for the world save (copy {_copyMs:F1} ms on the loop)", text, ok, ms);

        public override void WriteAtShutdown()
        {
            if (_store.Copy() is not { } copy)
            {
                return;
            }

            var start = Stopwatch.GetTimestamp();
            var text = JsonSocialStore.ToText(copy);
            var ok = BotSaveWriter.WriteAtomic(_store._path, text);
            _store.RecordWrite(copy, "at shutdown", text, ok, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
    }
}
