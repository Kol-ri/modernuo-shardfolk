// =====================================================================================
//  Shardfolk.Social / SqliteSocialStore.cs
//
//  Optional store: Data/Shardfolk/social.db (SQLite, WAL, synchronous=NORMAL), for shards
//  that want bots to remember many players for a long time. Compiled only when the shard
//  defines SHARDFOLK_SQLITE and references Microsoft.Data.Sqlite (see Shardfolk.Social/README.md, "Storage"); the module
//  itself ships neither.
//
//  THREADING. The game loop never touches the database:
//    - Reads come from a hot cache in memory (about the json store's size per pair: the
//      best shardfolk.social.notesPerPlayer notes). When a player logs in, a background
//      query loads their pairs into it; bots answer from what the cache holds meanwhile.
//    - Writes go on a queue (ConcurrentQueue: the thread boundary, not game state). One
//      writer thread owns the connection: it saves the queue in one transaction every few
//      seconds, at each world save and at shutdown (then checkpoints the WAL), runs the
//      login queries and posts their results back with Core.LoopContext.Post, folds and
//      prunes past the limits, and vacuums weekly. It holds off while a world save is
//      pending or running.
//  A kill loses at most the last few seconds of queued notes; committed ones survive it
//  (WAL), and the file is never left half-written.
// =====================================================================================

#if SHARDFOLK_SQLITE
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Threading;
using Microsoft.Data.Sqlite;
using Server.Logging;

namespace Server.Shardfolk;

public sealed class SqliteSocialStore : ISocialStore
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(SqliteSocialStore));

    private const int WriteIntervalMs = 5000;
    private const int MaintenanceIntervalMs = 60 * 60 * 1000;
    private const int CountIntervalMs = 5 * 60 * 1000;
    private const int VacuumDays = 7;

    // Pairs kept in the hot cache; above it, pairs of players who are not online go first.
    private const int CachePairsLimit = 50_000;

    private readonly string _path;
    private readonly int _cacheNotes;

    // ---- Game loop -------------------------------------------------------------------

    private readonly Dictionary<uint, Dictionary<uint, SocialPair>> _cache = new();

    // Pairs made in the cache before the player's login query came back: their "you met"
    // note is dropped if the database already knew the pair.
    private readonly HashSet<(uint Bot, uint Player)> _provisional = new();
    private int _cachedPairs;

    // ---- Thread boundary -------------------------------------------------------------

    private readonly ConcurrentQueue<Op> _queue = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly ManualResetEventSlim _ready = new(false);
    private Thread _thread;
    private volatile bool _stopping;
    private volatile bool _opened;
    private volatile string _openError;

    // Writer-thread figures for [BotStats, swapped whole.
    private volatile WriterInfo _info = new(null, 0, 0, 0, null);

    private sealed record WriterInfo(DateTime? LastWrite, double LastWriteMs, long Pairs, long Notes, string LastError);

    // ---- Writer thread only ------------------------------------------------------------

    private SqliteConnection _db;
    private long _pairsCount;
    private long _notesCount;
    private long _lastCountAt;
    private long _lastMaintenanceAt;
    private DateTime _lastSizeWarning = DateTime.MinValue;

    private abstract record Op;

    private sealed record TouchOp(uint Bot, string BotName, uint Player, string PlayerName, string Place, DateTime At, bool Talked) : Op;

    private sealed record NoteOp(uint Bot, string BotName, uint Player, string PlayerName, SocialNoteKind Kind, string Text, string Place, DateTime At) : Op;

    private sealed record ForgetOp(uint Bot, uint? Player) : Op;

    private sealed record DropPlayerOp(uint Player) : Op;

    private sealed record EarlierOwnerOp(uint Bot, DateTime Before) : Op;

    private sealed record LoadOp(uint Player) : Op;

    private sealed record VacuumOp(Action<string> Done) : Op;

    private sealed record MigrateOp(string JsonPath, Action<string> Done) : Op;

    private sealed record SerialsOp(Action<uint[], uint[]> Done) : Op;

    public SqliteSocialStore(string path, int cacheNotes)
    {
        _path = path;
        _cacheNotes = cacheNotes;
    }

    public string Mode => "sqlite";

    // =================================================================================
    //  Game loop side
    // =================================================================================

    /// <summary>Start-up (before the loop runs): opens the database on the writer thread and waits for the result.</summary>
    public bool Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Shardfolk social writer" };
        _thread.Start();

        if (!_ready.Wait(TimeSpan.FromSeconds(30)))
        {
            _openError = "the database did not open within 30 s";
        }

        if (_opened)
        {
            return true;
        }

        _stopping = true;
        _wake.Set();
        return false;
    }

    /// <summary>Why Start failed, or null.</summary>
    public string OpenError => _openError;

    private void Enqueue(Op op)
    {
        _queue.Enqueue(op);
    }

    private Dictionary<uint, SocialPair> Pairs(uint bot)
    {
        if (!_cache.TryGetValue(bot, out var pairs))
        {
            _cache[bot] = pairs = new Dictionary<uint, SocialPair>();
        }

        return pairs;
    }

    public SocialPair Get(uint bot, uint player) =>
        _cache.TryGetValue(bot, out var pairs) && pairs.TryGetValue(player, out var pair) ? pair : null;

    public List<SocialPair> PairsOf(uint bot)
    {
        var list = _cache.TryGetValue(bot, out var pairs) ? new List<SocialPair>(pairs.Values) : new List<SocialPair>();
        list.Sort((a, b) => b.LastSeen.CompareTo(a.LastSeen));
        return list;
    }

    private SocialPair CacheGetOrAdd(uint bot, string botName, uint player, string playerName, string place, DateTime now)
    {
        var pairs = Pairs(bot);

        if (!pairs.TryGetValue(player, out var pair))
        {
            pair = new SocialPair { Bot = bot, Player = player, FirstMet = now, FirstPlace = place, LastSeen = now };
            pairs[player] = pair;
            _cachedPairs++;
            _provisional.Add((bot, player));
            SocialNotes.AddTo(pair, SocialNoteKind.Met, MetText(place), null, now, _cacheNotes);
        }

        pair.BotName = botName;
        pair.PlayerName = playerName;
        pair.LastSeen = now;
        return pair;
    }

    private static string MetText(string place) => place != null ? $"you met in {place}" : "you met";

    public void Touch(uint bot, string botName, uint player, string playerName, string place, bool talked)
    {
        var now = DateTime.UtcNow;
        var pair = CacheGetOrAdd(bot, botName, player, playerName, place, now);

        if (talked)
        {
            pair.Talks++;
        }

        Enqueue(new TouchOp(bot, botName, player, playerName, place, now, talked));
    }

    public void AddNote(uint bot, string botName, uint player, string playerName, SocialNoteKind kind, string text, string place)
    {
        var now = DateTime.UtcNow;
        text = SocialNotes.Clip(text);
        var pair = CacheGetOrAdd(bot, botName, player, playerName, place, now);
        SocialNotes.AddTo(pair, kind, text, place, now, _cacheNotes);
        Enqueue(new NoteOp(bot, botName, player, playerName, kind, text, place, now));
    }

    public int Forget(uint bot, uint? player)
    {
        var n = 0;

        if (_cache.TryGetValue(bot, out var pairs))
        {
            if (player is { } p)
            {
                n = pairs.Remove(p) ? 1 : 0;
            }
            else
            {
                n = pairs.Count;
                _cache.Remove(bot);
            }

            _cachedPairs -= n;
        }

        Enqueue(new ForgetOp(bot, player));
        return n;
    }

    public void DropBot(uint bot) => Forget(bot, null);

    public void DropEarlierOwner(uint bot, DateTime created)
    {
        if (_cache.TryGetValue(bot, out var pairs))
        {
            foreach (var pair in new List<SocialPair>(pairs.Values))
            {
                if (BotIdentity.IsFromEarlierOwner(pair.FirstMet, created))
                {
                    pairs.Remove(pair.Player);
                    _cachedPairs--;
                }
            }
        }

        Enqueue(new EarlierOwnerOp(bot, BotIdentity.OldestOwnRecord(created)));
        _wake.Set();
    }

    public void DropPlayer(uint player)
    {
        foreach (var pairs in _cache.Values)
        {
            if (pairs.Remove(player))
            {
                _cachedPairs--;
            }
        }

        Enqueue(new DropPlayerOp(player));
    }

    public void OnPlayerLogin(uint player)
    {
        Enqueue(new LoadOp(player));
        _wake.Set();
    }

    public void OnWorldSave()
    {
        _wake.Set();
        TrimCache();
    }

    /// <summary>Above the cache limit, drops pairs of players who are not online, least recently seen first.</summary>
    private void TrimCache()
    {
        if (_cachedPairs <= CachePairsLimit)
        {
            return;
        }

        var online = new HashSet<uint>();

        foreach (var pm in BotManager.OnlinePlayers)
        {
            if (pm?.NetState != null)
            {
                online.Add(pm.Serial.Value);
            }
        }

        var candidates = new List<SocialPair>();

        foreach (var pairs in _cache.Values)
        {
            foreach (var pair in pairs.Values)
            {
                if (!online.Contains(pair.Player))
                {
                    candidates.Add(pair);
                }
            }
        }

        candidates.Sort((a, b) => a.LastSeen.CompareTo(b.LastSeen));
        var drop = Math.Min(candidates.Count, _cachedPairs - CachePairsLimit * 9 / 10);

        for (var i = 0; i < drop; i++)
        {
            var p = candidates[i];

            if (_cache.TryGetValue(p.Bot, out var pairs) && pairs.Remove(p.Player))
            {
                _cachedPairs--;
                _provisional.Remove((p.Bot, p.Player));
            }
        }
    }

    /// <summary>Game loop: merges pairs the login query loaded. The cache's own changes since are kept.</summary>
    private void MergeLoaded(uint player, List<SocialPair> loaded)
    {
        var current = World.FindMobile((Serial)player);

        foreach (var db in loaded)
        {
            // Gone, or renamed since: the bot would be remembering someone else.
            if (current == null || db.PlayerName != null && !string.Equals(current.Name, db.PlayerName, StringComparison.Ordinal))
            {
                DropPlayer(player);
                return;
            }

            if (BotIdentity.TryGetCreated(db.Bot, out var created) && BotIdentity.IsFromEarlierOwner(db.FirstMet, created))
            {
                DropEarlierOwner(db.Bot, created);
                continue;
            }

            var pairs = Pairs(db.Bot);

            if (!pairs.TryGetValue(player, out var mine))
            {
                pairs[player] = db;
                _cachedPairs++;
                continue;
            }

            if (_provisional.Remove((db.Bot, player)))
            {
                mine.Notes.RemoveAll(n => n.Kind == SocialNoteKind.Met);
                mine.FirstMet = db.FirstMet;
                mine.FirstPlace = db.FirstPlace;
            }

            mine.Talks = Math.Max(mine.Talks, db.Talks);
            mine.Folded = db.Folded;

            foreach (var n in db.Notes)
            {
                if (!mine.Notes.Exists(m => m.Kind == n.Kind && m.Text == n.Text && m.Place == n.Place && m.At == n.At))
                {
                    mine.Notes.Add(n);
                }
            }

            mine.Notes.Sort((a, b) => a.At.CompareTo(b.At));

            while (mine.Notes.Count > _cacheNotes)
            {
                mine.Notes.RemoveAt(SocialNotes.WeakestIndex(mine.Notes));
            }
        }
    }

    /// <summary>Game loop. VACUUMs on the writer thread; <paramref name="done"/> gets the result on the loop.</summary>
    public void Vacuum(Action<string> done)
    {
        Enqueue(new VacuumOp(done));
        _wake.Set();
    }

    /// <summary>Game loop. Copies social.json into an empty social.db on the writer thread (see [BotSocial migrate).</summary>
    public void Migrate(string jsonPath, Action<string> done)
    {
        Enqueue(new MigrateOp(jsonPath, done));
        _wake.Set();
    }

    /// <summary>Game loop. Every bot and player serial in the database, handed to <paramref name="done"/> on the loop.</summary>
    public void Serials(Action<uint[], uint[]> done)
    {
        Enqueue(new SerialsOp(done));
        _wake.Set();
    }

    /// <summary>Shutdown, game loop: the writer saves the queue, checkpoints and closes; waited for up to 30 s.</summary>
    public void Shutdown()
    {
        _stopping = true;
        _wake.Set();

        if (_thread != null && !_thread.Join(TimeSpan.FromSeconds(30)))
        {
            logger.Error("Shardfolk.Social: the social.db writer did not finish within 30 s; {Count} queued notes may be lost", _queue.Count);
        }
    }

    public SocialStoreStats Stats()
    {
        var info = _info;
        return new SocialStoreStats(Mode, null, FileBytes(), info.Pairs, info.Notes, _queue.Count, info.LastWrite, info.LastWriteMs, info.LastError);
    }

    /// <summary>social.db plus its -wal, in bytes. Any thread.</summary>
    public long FileBytes()
    {
        long Size(string p)
        {
            try
            {
                return File.Exists(p) ? new FileInfo(p).Length : 0;
            }
            catch
            {
                return 0;
            }
        }

        return Size(_path) + Size(_path + "-wal");
    }

    /// <summary>Pairs cached now (loop).</summary>
    public int CachedPairs => _cachedPairs;

    // =================================================================================
    //  Writer thread
    // =================================================================================

    private void Run()
    {
        try
        {
            InstallAssemblyResolver();
            InstallNativeResolver();
            Open();
            _opened = true;
        }
        catch (Exception ex)
        {
            var root = ex;

            while (root.InnerException != null)
            {
                root = root.InnerException;
            }

            _openError = $"{root.GetType().Name}: {root.Message}";
            _db?.Dispose();
            _db = null;
            _ready.Set();
            return;
        }

        _ready.Set();
        _lastMaintenanceAt = Stopwatch.GetTimestamp();

        while (true)
        {
            _wake.WaitOne(WriteIntervalMs);

            if (_stopping)
            {
                break;
            }

            // Yield to the world save: its snapshot and write come first.
            if (World.WorldState is WorldState.PendingSave or WorldState.Saving)
            {
                Thread.Sleep(250);
                _wake.Set();
                continue;
            }

            Step();
        }

        try
        {
            Drain();
            Exec("PRAGMA wal_checkpoint(TRUNCATE);");
            logger.Information("Shardfolk.Social: social.db saved and checkpointed at shutdown");
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk.Social: could not finish social.db at shutdown");
        }
        finally
        {
            _db.Dispose();
            _db = null;
            SqliteConnection.ClearAllPools();
        }
    }

    private void Step()
    {
        try
        {
            Drain();

            if (Stopwatch.GetElapsedTime(_lastMaintenanceAt).TotalMilliseconds >= MaintenanceIntervalMs)
            {
                _lastMaintenanceAt = Stopwatch.GetTimestamp();
                Maintain();
            }

            if (_lastCountAt == 0 || Stopwatch.GetElapsedTime(_lastCountAt).TotalMilliseconds >= CountIntervalMs)
            {
                Count();
            }
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk.Social: social.db writer step failed");
            Publish(error: ex.Message);
        }
    }

    // Microsoft.Data.Sqlite loads SQLitePCLRaw.batteries_v2 by its bare name (no version), which
    // ModernUO's resolver, matching full names only, refuses. The default context's Resolving
    // event runs before it: SQLitePCLRaw assemblies are loaded from beside UOContent.dll here.
    // Kept apart from InstallNativeResolver, whose body names a SQLitePCL type (loaded on JIT).
    private static int _assemblyResolverSet;

    private static void InstallAssemblyResolver()
    {
        if (Interlocked.Exchange(ref _assemblyResolverSet, 1) != 0)
        {
            return;
        }

        var dir = Path.GetDirectoryName(typeof(SqliteSocialStore).Assembly.Location) ?? AppContext.BaseDirectory;

        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            if (name.Name?.StartsWith("SQLitePCLRaw.", StringComparison.Ordinal) != true)
            {
                return null;
            }

            var path = Path.Combine(dir, $"{name.Name}.dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
    }

    // ModernUO loads UOContent with LoadFromAssemblyPath, so the runtime never probes its
    // runtimes/<rid>/native folder (only the host's deps.json is used): e_sqlite3 is found here.
    private static int _resolverSet;

    private static void InstallNativeResolver()
    {
        if (Interlocked.Exchange(ref _resolverSet, 1) != 0)
        {
            return;
        }

        try
        {
            NativeLibrary.SetDllImportResolver(typeof(SQLitePCL.SQLite3Provider_e_sqlite3).Assembly, ResolveNative);
        }
        catch (InvalidOperationException)
        {
            // Someone set one already; it gets the chance to find the library.
        }
    }

    private static IntPtr ResolveNative(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name != "e_sqlite3")
        {
            return IntPtr.Zero;
        }

        if (NativeLibrary.TryLoad(name, assembly, searchPath, out var handle))
        {
            return handle;
        }

        var dir = Path.GetDirectoryName(assembly.Location) ?? AppContext.BaseDirectory;
        var file = OperatingSystem.IsWindows() ? "e_sqlite3.dll" : OperatingSystem.IsMacOS() ? "libe_sqlite3.dylib" : "libe_sqlite3.so";

        foreach (var rid in RuntimeIds())
        {
            var path = Path.Combine(dir, "runtimes", rid, "native", file);

            if (File.Exists(path) && NativeLibrary.TryLoad(path, out handle))
            {
                return handle;
            }
        }

        return IntPtr.Zero;
    }

    private static IEnumerable<string> RuntimeIds()
    {
        var arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64   => "x64",
            Architecture.Arm64 => "arm64",
            Architecture.X86   => "x86",
            Architecture.Arm   => "arm",
            var a              => a.ToString().ToLowerInvariant()
        };

        if (OperatingSystem.IsWindows())
        {
            yield return $"win-{arch}";
        }
        else if (OperatingSystem.IsMacOS())
        {
            yield return $"osx-{arch}";
        }
        else
        {
            yield return $"linux-{arch}";
            yield return $"linux-musl-{arch}";
        }
    }

    private void Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ToString());
        _db.Open();

        Exec("PRAGMA journal_mode=WAL;");
        Exec("PRAGMA synchronous=NORMAL;");
        Exec("PRAGMA foreign_keys=OFF;");
        Exec(
            """
            CREATE TABLE IF NOT EXISTS pairs (
                bot INTEGER NOT NULL, player INTEGER NOT NULL,
                bot_name TEXT, player_name TEXT,
                first_met INTEGER NOT NULL, first_place TEXT, last_seen INTEGER NOT NULL,
                talks INTEGER NOT NULL DEFAULT 0,
                summary TEXT,
                f_met INTEGER NOT NULL DEFAULT 0, f_traded INTEGER NOT NULL DEFAULT 0,
                f_partied INTEGER NOT NULL DEFAULT 0, f_fought INTEGER NOT NULL DEFAULT 0,
                f_helped INTEGER NOT NULL DEFAULT 0, f_attacked INTEGER NOT NULL DEFAULT 0,
                f_since INTEGER,
                PRIMARY KEY (bot, player)
            ) WITHOUT ROWID;
            CREATE INDEX IF NOT EXISTS pairs_player ON pairs (player, bot);
            CREATE TABLE IF NOT EXISTS notes (
                id INTEGER PRIMARY KEY,
                bot INTEGER NOT NULL, player INTEGER NOT NULL,
                at INTEGER NOT NULL, kind INTEGER NOT NULL, importance INTEGER NOT NULL,
                text TEXT NOT NULL, place TEXT, count INTEGER NOT NULL DEFAULT 1
            );
            CREATE INDEX IF NOT EXISTS notes_pair ON notes (player, bot, at);
            CREATE INDEX IF NOT EXISTS notes_at ON notes (at);
            CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT) WITHOUT ROWID;
            """
        );

        Count();
    }

    private void Exec(string sql)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static long Unix(DateTime t) => new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc)).ToUnixTimeSeconds();

    private static DateTime FromUnix(long s) => DateTimeOffset.FromUnixTimeSeconds(s).UtcDateTime;

    /// <summary>Saves the queue in one transaction, then runs the login queries and other jobs queued with it.</summary>
    private void Drain()
    {
        if (_queue.IsEmpty)
        {
            return;
        }

        var start = Stopwatch.GetTimestamp();
        var later = new List<Op>();
        var touched = new HashSet<(uint, uint)>();
        var bots = new HashSet<uint>();
        var writes = 0;

        using (var tx = _db.BeginTransaction())
        {
            while (_queue.TryDequeue(out var op))
            {
                switch (op)
                {
                    case TouchOp t:
                        {
                            Upsert(tx, t.Bot, t.BotName, t.Player, t.PlayerName, t.Place, t.At, t.Talked ? 1 : 0);
                            touched.Add((t.Bot, t.Player));
                            bots.Add(t.Bot);
                            writes++;
                            break;
                        }
                    case NoteOp n:
                        {
                            Upsert(tx, n.Bot, n.BotName, n.Player, n.PlayerName, n.Place, n.At, 0);
                            AddNote(tx, n);
                            touched.Add((n.Bot, n.Player));
                            bots.Add(n.Bot);
                            writes++;
                            break;
                        }
                    case ForgetOp f:
                        {
                            Delete(tx, "bot = $b" + (f.Player != null ? " AND player = $p" : ""), f.Bot, f.Player ?? 0);
                            writes++;
                            break;
                        }
                    case DropPlayerOp d:
                        {
                            Delete(tx, "player = $p", 0, d.Player);
                            writes++;
                            break;
                        }
                    case EarlierOwnerOp e:
                        {
                            writes += DeleteMetBefore(tx, e.Bot, e.Before);
                            break;
                        }
                    default:
                        {
                            later.Add(op);
                            break;
                        }
                }
            }

            foreach (var (bot, player) in touched)
            {
                FoldPair(tx, bot, player, SocialConfig.SqliteNotesPerPlayer);
            }

            foreach (var bot in bots)
            {
                LimitPairs(tx, bot);
            }

            tx.Commit();
        }

        if (writes > 0)
        {
            Publish(lastWrite: DateTime.Now, lastWriteMs: Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }

        foreach (var op in later)
        {
            RunLater(op);
        }
    }

    private void RunLater(Op op)
    {
        switch (op)
        {
            case LoadOp l:
                {
                    var loaded = Load(l.Player);
                    Core.LoopContext.Post(() => MergeLoaded(l.Player, loaded));
                    break;
                }
            case VacuumOp v:
                {
                    var result = VacuumNow();
                    Core.LoopContext.Post(() => v.Done?.Invoke(result));
                    break;
                }
            case MigrateOp m:
                {
                    var result = MigrateNow(m.JsonPath);
                    Core.LoopContext.Post(() => m.Done?.Invoke(result));
                    break;
                }
            case SerialsOp s:
                {
                    var (b, p) = AllSerials();
                    Core.LoopContext.Post(() => s.Done?.Invoke(b, p));
                    break;
                }
        }
    }

    private void Upsert(SqliteTransaction tx, uint bot, string botName, uint player, string playerName, string place, DateTime at, int talks)
    {
        using var cmd = _db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            """
            INSERT INTO pairs (bot, player, bot_name, player_name, first_met, first_place, last_seen, talks)
            VALUES ($b, $p, $bn, $pn, $at, $place, $at, $t)
            ON CONFLICT (bot, player) DO UPDATE SET
                bot_name = excluded.bot_name, player_name = excluded.player_name,
                last_seen = MAX(last_seen, excluded.last_seen), talks = talks + excluded.talks
            RETURNING (first_met = $at AND talks = $t) AS fresh;
            """;
        cmd.Parameters.AddWithValue("$b", (long)bot);
        cmd.Parameters.AddWithValue("$p", (long)player);
        cmd.Parameters.AddWithValue("$bn", (object)botName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$pn", (object)playerName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$at", Unix(at));
        cmd.Parameters.AddWithValue("$place", (object)place ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$t", talks);

        var fresh = cmd.ExecuteScalar() is long f && f == 1;

        // A new pair gets its "you met" note, as in the json store.
        if (fresh && !HasNotes(tx, bot, player))
        {
            InsertNote(tx, bot, player, at, SocialNoteKind.Met, MetText(place), null, 1);
        }
    }

    private bool HasNotes(SqliteTransaction tx, uint bot, uint player)
    {
        using var cmd = _db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT EXISTS (SELECT 1 FROM notes WHERE player = $p AND bot = $b);";
        cmd.Parameters.AddWithValue("$b", (long)bot);
        cmd.Parameters.AddWithValue("$p", (long)player);
        return cmd.ExecuteScalar() is long n && n == 1;
    }

    private void AddNote(SqliteTransaction tx, NoteOp n)
    {
        // The same fact as the pair's newest note only counts up.
        using (var cmd = _db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                UPDATE notes SET count = count + 1, at = $at
                WHERE id = (SELECT id FROM notes WHERE player = $p AND bot = $b ORDER BY at DESC, id DESC LIMIT 1)
                  AND kind = $k AND text = $text AND place IS $place;
                """;
            cmd.Parameters.AddWithValue("$b", (long)n.Bot);
            cmd.Parameters.AddWithValue("$p", (long)n.Player);
            cmd.Parameters.AddWithValue("$at", Unix(n.At));
            cmd.Parameters.AddWithValue("$k", (int)n.Kind);
            cmd.Parameters.AddWithValue("$text", n.Text);
            cmd.Parameters.AddWithValue("$place", (object)n.Place ?? DBNull.Value);

            if (cmd.ExecuteNonQuery() > 0)
            {
                return;
            }
        }

        InsertNote(tx, n.Bot, n.Player, n.At, n.Kind, n.Text, n.Place, 1);
    }

    private void InsertNote(SqliteTransaction tx, uint bot, uint player, DateTime at, SocialNoteKind kind, string text, string place, int count)
    {
        using var cmd = _db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            "INSERT INTO notes (bot, player, at, kind, importance, text, place, count) VALUES ($b, $p, $at, $k, $i, $text, $place, $c);";
        cmd.Parameters.AddWithValue("$b", (long)bot);
        cmd.Parameters.AddWithValue("$p", (long)player);
        cmd.Parameters.AddWithValue("$at", Unix(at));
        cmd.Parameters.AddWithValue("$k", (int)kind);
        cmd.Parameters.AddWithValue("$i", SocialNote.Importance(kind));
        cmd.Parameters.AddWithValue("$text", SocialNotes.Clip(text));
        cmd.Parameters.AddWithValue("$place", (object)place ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$c", count);
        cmd.ExecuteNonQuery();
    }

    // first_met of 0 or less is a pair with no known time (default(DateTime) is stored negative): kept.
    private int DeleteMetBefore(SqliteTransaction tx, uint bot, DateTime before)
    {
        var players = new List<uint>();

        using (var cmd = _db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT player FROM pairs WHERE bot = $b AND first_met > 0 AND first_met < $t;";
            cmd.Parameters.AddWithValue("$b", (long)bot);
            cmd.Parameters.AddWithValue("$t", Unix(before));

            using var r = cmd.ExecuteReader();

            while (r.Read())
            {
                players.Add((uint)r.GetInt64(0));
            }
        }

        foreach (var player in players)
        {
            Delete(tx, "bot = $b AND player = $p", bot, player);
        }

        if (players.Count > 0)
        {
            logger.Information("Shardfolk.Social: forgot {Pairs} players an earlier bot with serial {Serial} knew", players.Count, bot);
        }

        return players.Count;
    }

    private void Delete(SqliteTransaction tx, string where, uint bot, uint player)
    {
        foreach (var table in new[] { "notes", "pairs" })
        {
            using var cmd = _db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"DELETE FROM {table} WHERE {where};";
            cmd.Parameters.AddWithValue("$b", (long)bot);
            cmd.Parameters.AddWithValue("$p", (long)player);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Folds a pair's notes beyond <paramref name="keep"/> (and, with <paramref name="olderThan"/>,
    /// every note older than that) into its summary counts, least important and oldest first,
    /// then deletes them. Folds a tenth more than needed, so a busy pair is not folded every batch.
    /// </summary>
    private int FoldPair(SqliteTransaction tx, uint bot, uint player, int keep, long olderThan = 0)
    {
        var ids = new List<long>();
        var folded = new SocialFolded();

        using (var cmd = _db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                SELECT id, kind, count, at, at < $old AS aged FROM notes WHERE player = $p AND bot = $b
                ORDER BY importance ASC, at ASC;
                """;
            cmd.Parameters.AddWithValue("$b", (long)bot);
            cmd.Parameters.AddWithValue("$p", (long)player);
            cmd.Parameters.AddWithValue("$old", olderThan);

            var rows = new List<(long Id, int Kind, int Count, long At, bool Aged)>();

            using (var r = cmd.ExecuteReader())
            {
                while (r.Read())
                {
                    rows.Add((r.GetInt64(0), r.GetInt32(1), r.GetInt32(2), r.GetInt64(3), r.GetInt64(4) == 1));
                }
            }

            var over = rows.Count - keep;
            var fold = over > 0 ? Math.Min(rows.Count, over + Math.Max(1, keep / 10)) : 0;

            for (var i = 0; i < rows.Count; i++)
            {
                if (i < fold || rows[i].Aged)
                {
                    ids.Add(rows[i].Id);
                    folded.Add((SocialNoteKind)rows[i].Kind, rows[i].Count, FromUnix(rows[i].At));
                }
            }
        }

        if (ids.Count == 0)
        {
            return 0;
        }

        using (var cmd = _db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                "SELECT f_met, f_traded, f_partied, f_fought, f_helped, f_attacked, f_since FROM pairs WHERE bot = $b AND player = $p;";
            cmd.Parameters.AddWithValue("$b", (long)bot);
            cmd.Parameters.AddWithValue("$p", (long)player);

            using var r = cmd.ExecuteReader();

            if (r.Read())
            {
                folded.Met += r.GetInt32(0);
                folded.Traded += r.GetInt32(1);
                folded.Partied += r.GetInt32(2);
                folded.FoughtBeside += r.GetInt32(3);
                folded.Helped += r.GetInt32(4);
                folded.AttackedBy += r.GetInt32(5);

                if (!r.IsDBNull(6) && FromUnix(r.GetInt64(6)) is var since && (folded.Since == null || since < folded.Since))
                {
                    folded.Since = since;
                }
            }
        }

        using (var cmd = _db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                UPDATE pairs SET f_met = $m, f_traded = $t, f_partied = $pa, f_fought = $f, f_helped = $h,
                    f_attacked = $a, f_since = $s, summary = $sum
                WHERE bot = $b AND player = $p;
                """;
            cmd.Parameters.AddWithValue("$b", (long)bot);
            cmd.Parameters.AddWithValue("$p", (long)player);
            cmd.Parameters.AddWithValue("$m", folded.Met);
            cmd.Parameters.AddWithValue("$t", folded.Traded);
            cmd.Parameters.AddWithValue("$pa", folded.Partied);
            cmd.Parameters.AddWithValue("$f", folded.FoughtBeside);
            cmd.Parameters.AddWithValue("$h", folded.Helped);
            cmd.Parameters.AddWithValue("$a", folded.AttackedBy);
            cmd.Parameters.AddWithValue("$s", folded.Since is { } s ? Unix(s) : DBNull.Value);
            cmd.Parameters.AddWithValue("$sum", (object)SocialNotes.Summary(folded) ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        foreach (var id in ids)
        {
            using var cmd = _db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM notes WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }

        return ids.Count;
    }

    /// <summary>Past sqlitePlayersPerBot (or <paramref name="limit"/>), the bot forgets the least recently seen players.</summary>
    private int LimitPairs(SqliteTransaction tx, uint bot, int limit = 0)
    {
        limit = limit > 0 ? limit : SocialConfig.SqlitePlayersPerBot;
        var players = new List<long>();

        using (var cmd = _db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                SELECT player FROM pairs WHERE bot = $b ORDER BY last_seen DESC LIMIT -1 OFFSET $keep;
                """;
            cmd.Parameters.AddWithValue("$b", (long)bot);
            cmd.Parameters.AddWithValue("$keep", limit);

            using var r = cmd.ExecuteReader();

            while (r.Read())
            {
                players.Add(r.GetInt64(0));
            }
        }

        foreach (var p in players)
        {
            Delete(tx, "bot = $b AND player = $p", bot, (uint)p);
        }

        return players.Count;
    }

    /// <summary>The player's pairs, each with its best notes, for the hot cache.</summary>
    private List<SocialPair> Load(uint player)
    {
        var pairs = new Dictionary<uint, SocialPair>();

        using (var cmd = _db.CreateCommand())
        {
            cmd.CommandText =
                """
                SELECT bot, bot_name, player_name, first_met, first_place, last_seen, talks,
                       f_met, f_traded, f_partied, f_fought, f_helped, f_attacked, f_since
                FROM pairs WHERE player = $p;
                """;
            cmd.Parameters.AddWithValue("$p", (long)player);

            using var r = cmd.ExecuteReader();

            while (r.Read())
            {
                var pair = new SocialPair
                {
                    Bot = (uint)r.GetInt64(0),
                    Player = player,
                    BotName = r.IsDBNull(1) ? null : r.GetString(1),
                    PlayerName = r.IsDBNull(2) ? null : r.GetString(2),
                    FirstMet = FromUnix(r.GetInt64(3)),
                    FirstPlace = r.IsDBNull(4) ? null : r.GetString(4),
                    LastSeen = FromUnix(r.GetInt64(5)),
                    Talks = r.GetInt32(6)
                };

                var f = new SocialFolded
                {
                    Met = r.GetInt32(7), Traded = r.GetInt32(8), Partied = r.GetInt32(9), FoughtBeside = r.GetInt32(10),
                    Helped = r.GetInt32(11), AttackedBy = r.GetInt32(12), Since = r.IsDBNull(13) ? null : FromUnix(r.GetInt64(13))
                };

                pair.Folded = f.IsEmpty ? null : f;
                pairs[pair.Bot] = pair;
            }
        }

        if (pairs.Count == 0)
        {
            return new List<SocialPair>();
        }

        using (var cmd = _db.CreateCommand())
        {
            cmd.CommandText =
                """
                SELECT bot, at, kind, text, place, count FROM (
                    SELECT bot, at, kind, text, place, count,
                           ROW_NUMBER() OVER (PARTITION BY bot ORDER BY importance DESC, at DESC) AS rn
                    FROM notes WHERE player = $p)
                WHERE rn <= $n ORDER BY at;
                """;
            cmd.Parameters.AddWithValue("$p", (long)player);
            cmd.Parameters.AddWithValue("$n", _cacheNotes);

            using var r = cmd.ExecuteReader();

            while (r.Read())
            {
                if (pairs.TryGetValue((uint)r.GetInt64(0), out var pair))
                {
                    pair.Notes.Add(
                        new SocialNote
                        {
                            At = FromUnix(r.GetInt64(1)), Kind = (SocialNoteKind)r.GetInt32(2), Text = r.GetString(3),
                            Place = r.IsDBNull(4) ? null : r.GetString(4), Count = r.GetInt32(5)
                        }
                    );
                }
            }
        }

        return new List<SocialPair>(pairs.Values);
    }

    /// <summary>Hourly: notes past sqliteMaxDays folded; past sqliteMaxMB, pruned harder; weekly VACUUM.</summary>
    private void Maintain()
    {
        var start = Stopwatch.GetTimestamp();
        var cutoff = Unix(DateTime.UtcNow.AddDays(-SocialConfig.SqliteMaxDays));
        var aged = FoldWhere("at < $old", cutoff, SocialConfig.SqliteNotesPerPlayer, cutoff);

        var maxBytes = SocialConfig.SqliteMaxMB * 1024L * 1024L;
        var used = UsedBytes();
        var hard = 0;

        if (used > maxBytes)
        {
            // Harder: every pair down to a quarter of its notes, every bot down to nine tenths of its players.
            hard = FoldWhere("1 = 1", 0, Math.Max(6, SocialConfig.SqliteNotesPerPlayer / 4), 0);

            using (var tx = _db.BeginTransaction())
            {
                foreach (var bot in Bots())
                {
                    hard += LimitPairs(tx, bot, Math.Max(10, SocialConfig.SqlitePlayersPerBot * 9 / 10));
                }

                tx.Commit();
            }

            if (DateTime.UtcNow - _lastSizeWarning > TimeSpan.FromHours(6))
            {
                _lastSizeWarning = DateTime.UtcNow;
                logger.Warning(
                    "Shardfolk.Social: social.db holds {Used} MB of data, over shardfolk.social.sqliteMaxMB ({Max} MB); pruned {Count} notes and pairs. Lower the limits or raise sqliteMaxMB",
                    used / (1024 * 1024), SocialConfig.SqliteMaxMB, hard
                );
            }

            VacuumNow();
        }
        else if (VacuumDue())
        {
            VacuumNow();
        }

        if (aged + hard > 0)
        {
            logger.Information(
                "Shardfolk.Social: social.db maintenance folded {Aged} old notes, pruned {Hard} in {Ms:F0} ms",
                aged, hard, Stopwatch.GetElapsedTime(start).TotalMilliseconds
            );
        }

        Count();
    }

    /// <summary>Folds, pair by pair, every pair with a note matching <paramref name="where"/>.</summary>
    private int FoldWhere(string where, long old, int keep, long olderThan)
    {
        var targets = new List<(uint, uint)>();

        using (var cmd = _db.CreateCommand())
        {
            cmd.CommandText = $"SELECT DISTINCT bot, player FROM notes WHERE {where};";
            cmd.Parameters.AddWithValue("$old", old);

            using var r = cmd.ExecuteReader();

            while (r.Read())
            {
                targets.Add(((uint)r.GetInt64(0), (uint)r.GetInt64(1)));
            }
        }

        var n = 0;

        // Batches, so the queue gets its turn in a long fold.
        for (var i = 0; i < targets.Count; i += 500)
        {
            using var tx = _db.BeginTransaction();

            for (var j = i; j < Math.Min(i + 500, targets.Count); j++)
            {
                n += FoldPair(tx, targets[j].Item1, targets[j].Item2, keep, olderThan);
            }

            tx.Commit();

            if (_stopping)
            {
                break;
            }
        }

        return n;
    }

    private List<uint> Bots()
    {
        var bots = new List<uint>();
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT bot FROM pairs;";
        using var r = cmd.ExecuteReader();

        while (r.Read())
        {
            bots.Add((uint)r.GetInt64(0));
        }

        return bots;
    }

    private (uint[] Bots, uint[] Players) AllSerials()
    {
        var players = new List<uint>();
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT player FROM pairs;";

        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                players.Add((uint)r.GetInt64(0));
            }
        }

        return (Bots().ToArray(), players.ToArray());
    }

    /// <summary>Bytes the data takes (pages in use, without free pages) plus the -wal file.</summary>
    private long UsedBytes()
    {
        long Scalar(string sql)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = sql;
            return cmd.ExecuteScalar() is long v ? v : 0;
        }

        var pageSize = Scalar("PRAGMA page_size;");
        var pages = Scalar("PRAGMA page_count;") - Scalar("PRAGMA freelist_count;");
        long wal;

        try
        {
            wal = File.Exists(_path + "-wal") ? new FileInfo(_path + "-wal").Length : 0;
        }
        catch
        {
            wal = 0;
        }

        return pages * pageSize + wal;
    }

    private bool VacuumDue()
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE key = 'last_vacuum';";
        var value = cmd.ExecuteScalar() as string;

        if (value == null || !long.TryParse(value, out var last))
        {
            SetMeta("last_vacuum", Unix(DateTime.UtcNow).ToString());
            return false;
        }

        return DateTime.UtcNow - FromUnix(last) >= TimeSpan.FromDays(VacuumDays);
    }

    private void SetMeta(string key, string value)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "INSERT INTO meta (key, value) VALUES ($k, $v) ON CONFLICT (key) DO UPDATE SET value = excluded.value;";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.ExecuteNonQuery();
    }

    private string VacuumNow()
    {
        try
        {
            var before = FileBytes();
            var start = Stopwatch.GetTimestamp();
            Drain();
            Exec("PRAGMA wal_checkpoint(TRUNCATE);");
            Exec("VACUUM;");
            Exec("PRAGMA wal_checkpoint(TRUNCATE);");
            SetMeta("last_vacuum", Unix(DateTime.UtcNow).ToString());
            var after = FileBytes();
            var text = $"social.db vacuumed in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms: {before / 1024} KB -> {after / 1024} KB";
            logger.Information("Shardfolk.Social: {Text}", text);
            return text;
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk.Social: VACUUM of social.db failed");
            return $"VACUUM failed: {ex.Message}";
        }
    }

    /// <summary>[BotSocial migrate: social.json into an empty social.db, then social.json renamed.</summary>
    private string MigrateNow(string jsonPath)
    {
        try
        {
            using (var cmd = _db.CreateCommand())
            {
                cmd.CommandText = "SELECT (SELECT COUNT(*) FROM pairs) + (SELECT COUNT(*) FROM notes);";

                if (cmd.ExecuteScalar() is long rows && rows > 0)
                {
                    return $"refused: social.db already holds {rows} rows (migration only fills an empty database)";
                }
            }

            if (!File.Exists(jsonPath))
            {
                return "refused: there is no social.json to migrate";
            }

            var data = JsonSocialStore.Read(jsonPath);

            if (data == null)
            {
                return "refused: social.json could not be read (see the log)";
            }

            var start = Stopwatch.GetTimestamp();
            var notes = 0;

            using (var tx = _db.BeginTransaction())
            {
                foreach (var pair in data.Pairs)
                {
                    if (pair == null || pair.Bot == 0 || pair.Player == 0)
                    {
                        continue;
                    }

                    using (var cmd = _db.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText =
                            """
                            INSERT OR REPLACE INTO pairs (bot, player, bot_name, player_name, first_met, first_place, last_seen, talks)
                            VALUES ($b, $p, $bn, $pn, $fm, $fp, $ls, $t);
                            """;
                        cmd.Parameters.AddWithValue("$b", (long)pair.Bot);
                        cmd.Parameters.AddWithValue("$p", (long)pair.Player);
                        cmd.Parameters.AddWithValue("$bn", (object)pair.BotName ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("$pn", (object)pair.PlayerName ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("$fm", Unix(pair.FirstMet));
                        cmd.Parameters.AddWithValue("$fp", (object)pair.FirstPlace ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("$ls", Unix(pair.LastSeen));
                        cmd.Parameters.AddWithValue("$t", pair.Talks);
                        cmd.ExecuteNonQuery();
                    }

                    foreach (var n in pair.Notes ?? new List<SocialNote>())
                    {
                        InsertNote(tx, pair.Bot, pair.Player, n.At, n.Kind, n.Text ?? "", n.Place, Math.Max(1, n.Count));
                        notes++;
                    }
                }

                tx.Commit();
            }

            File.Move(jsonPath, jsonPath + ".migrated", true);
            Count();

            return $"migrated {data.Pairs.Count} pairs and {notes} notes in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms; social.json renamed to social.json.migrated";
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk.Social: migration of social.json failed");
            return $"migration failed: {ex.Message} (social.json is unchanged)";
        }
    }

    private void Count()
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT (SELECT COUNT(*) FROM pairs), (SELECT COUNT(*) FROM notes);";
        using var r = cmd.ExecuteReader();

        if (r.Read())
        {
            _pairsCount = r.GetInt64(0);
            _notesCount = r.GetInt64(1);
        }

        _lastCountAt = Stopwatch.GetTimestamp();
        Publish();
    }

    private void Publish(DateTime? lastWrite = null, double? lastWriteMs = null, string error = null)
    {
        var old = _info;
        _info = new WriterInfo(lastWrite ?? old.LastWrite, lastWriteMs ?? old.LastWriteMs, _pairsCount, _notesCount, error ?? old.LastError);
    }
}
#endif
