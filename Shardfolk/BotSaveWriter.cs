// =====================================================================================
//  Shardfolk / BotSaveWriter.cs
//
//  Writes module files in step with ModernUO's world saves, off the game loop. Each file
//  (bots.json, an add-on's own file) is a BotSaveJob, registered from a Configure().
//
//  Two halves, split by thread:
//    - EventSink.WorldSave runs on the game loop right after the world is serialized: each
//      job copies what it writes (Capture; game state is only read on the loop) and the
//      copy is handed over.
//    - EventSink.WorldSavePostSnapshot runs on ModernUO's world-save writer thread once the
//      save files are written: each job turns its copy into text (ToText), once. The text
//      goes into the new save's own Shardfolk/ folder first (BotSaveManifest; off with
//      shardfolk.copyIntoWorldSave), then to the file in Data/Shardfolk.
//      Only the copy and files are touched there.
//  EventSink.Shutdown writes each job once more on the game loop (WriteAtShutdown), after
//  Core has waited for any world-save write.
//
//  WriteAtomic is the crash-safe write: tmp file, flushed to disk, then swapped in with
//  File.Replace, which keeps the previous file as .bak. A crash, kill or full disk mid-write
//  cannot leave a truncated file, as long as the file system renames atomically.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Server.Logging;

namespace Server.Shardfolk;

/// <summary>One file written with every world save and at shutdown (see <see cref="BotSaveWriter"/>).</summary>
public abstract class BotSaveJob
{
    // The only hand-off between the two threads: set on the loop, taken by the writer thread.
    internal object Pending;

    // Set on the loop before the save's hand-over: what is on disk is older than the world.
    internal bool CaptureFailed;

    /// <summary>File name for log lines, e.g. "bots.json".</summary>
    public abstract string Name { get; }

    /// <summary>
    /// The file this job writes, in ShardfolkPaths.DataDir. Each world save then carries a copy of it
    /// (shardfolk.copyIntoWorldSave), also when <see cref="Capture"/> had nothing new. Null: no copy. Any thread.
    /// </summary>
    public virtual string FilePath => null;

    /// <summary>Game loop, at a world save: a copy of what to write, or null to skip this save (the file is up to date).</summary>
    public abstract object Capture();

    /// <summary>Game loop: a copy the writer thread never took is replaced by a newer one.</summary>
    public virtual void Discard(object state)
    {
    }

    /// <summary>
    /// World-save writer thread: the file's text for <paramref name="state"/>, never game state. Called once; the same
    /// text goes into the save and to <see cref="FilePath"/>. Null: the job writes its file itself, in <see cref="Write"/>.
    /// </summary>
    public virtual string ToText(object state) => null;

    /// <summary>
    /// World-save writer thread, after a file with <see cref="FilePath"/> was written: <paramref name="text"/> is null if
    /// <see cref="ToText"/> failed, <paramref name="ms"/> what making and writing it took.
    /// </summary>
    public virtual void Written(object state, string text, bool ok, double ms)
    {
    }

    /// <summary>
    /// World-save writer thread, for a job without <see cref="ToText"/>: writes <paramref name="state"/>. Files only,
    /// never game state.
    /// </summary>
    public virtual void Write(object state)
    {
    }

    /// <summary>Game loop, at shutdown, after Core waited for the world-save writer.</summary>
    public abstract void WriteAtShutdown();
}

public static class BotSaveWriter
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotSaveWriter));

    // Filled from Configure() only, before any save can run; read-only afterwards.
    private static readonly List<BotSaveJob> _jobs = new();
    private static bool _hooked;

    /// <summary>What the loop hands over with the jobs' copies. Copy: put the files into the save too.</summary>
    private sealed record SaveInfo(DateTime At, int Profiles, bool Copy);

    private static SaveInfo _save;

    /// <summary>One job's file on the writer thread. Bytes null and not Failed: what is on disk is up to date.</summary>
    private sealed class Output
    {
        public BotSaveJob Job;
        public object State;
        public string Text;
        public byte[] Bytes;
        public double Ms;
        public bool Failed;
    }

    /// <summary>Call from a Configure().</summary>
    public static void Register(BotSaveJob job)
    {
        if (_jobs.Contains(job))
        {
            return;
        }

        _jobs.Add(job);

        if (!_hooked)
        {
            _hooked = true;
            EventSink.WorldSave += OnWorldSave;
            EventSink.WorldSavePostSnapshot += OnWorldSavePostSnapshot;
            EventSink.Shutdown += OnShutdown;
        }
    }

    internal static void UnregisterForTests(BotSaveJob job) => _jobs.Remove(job);

    // Game loop.
    private static void OnWorldSave()
    {
        foreach (var job in _jobs)
        {
            job.CaptureFailed = false;

            try
            {
                if (Interlocked.Exchange(ref job.Pending, null) is { } old)
                {
                    job.Discard(old);
                }

                Volatile.Write(ref job.Pending, job.Capture());
            }
            catch (Exception ex)
            {
                job.CaptureFailed = true;
                logger.Error(ex, "Shardfolk: could not copy {Name} for the world save", job.Name);
            }
        }

        // Without trusted profiles the files on disk may not belong to this world.
        var copy = BotConfig.CopyIntoWorldSave && BotManager.ProfilesLoaded && !BotProfileStore.ReadOnly;
        Volatile.Write(ref _save, new SaveInfo(DateTime.UtcNow, BotManager.ProfileCount, copy));
    }

    // World-save writer thread. The copies in the save and their manifest come before the files in
    // Data/Shardfolk: a crash in between is then found at the next start-up (BotSaveCheck).
    // Nothing may escape: ModernUO would not publish the world save.
    private static void OnWorldSavePostSnapshot(WorldSavePostSnapshotEventArgs args)
    {
        var save = Interlocked.Exchange(ref _save, null);
        var outputs = new List<Output>(_jobs.Count);

        foreach (var job in _jobs)
        {
            outputs.Add(MakeOutput(job));
        }

        string copied = null;
        var allCopied = true;

        if (save is { Copy: true } && !string.IsNullOrEmpty(args?.NewSavePath))
        {
            try
            {
                copied = CopyIntoSave(args.NewSavePath, save, outputs, out allCopied);
            }
            catch (Exception ex)
            {
                allCopied = false;
                logger.Error(ex, "Shardfolk: could not copy the bots' files into the world save");
            }
        }

        foreach (var output in outputs)
        {
            if (output.State == null || output.Text == null && !output.Failed)
            {
                continue;
            }

            var start = Stopwatch.GetTimestamp();
            var ok = output.Bytes != null && WriteAtomic(output.Job.FilePath, output.Bytes);

            try
            {
                output.Job.Written(output.State, output.Text, ok, output.Ms + Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Shardfolk: {Name} failed after the world save", output.Job.Name);
            }

            if (ok && output.Job == BotProfileSnapshots.Instance)
            {
                BotSaveCheck.SavedTogether(
                    copied != null ? $"World save and bots.json: saved together at {save?.At.ToLocalTime():HH:mm:ss}, {copied}"
                    : allCopied ? "World save and bots.json: saved together, no copy in the save (shardfolk.copyIntoWorldSave off)"
                    : "World save and bots.json: saved together, but the copy in the save FAILED (see the log)",
                    !allCopied
                );
            }
        }
    }

    private static Output MakeOutput(BotSaveJob job)
    {
        var output = new Output { Job = job, State = Interlocked.Exchange(ref job.Pending, null), Failed = job.CaptureFailed };

        if (output.State == null)
        {
            return output;
        }

        var start = Stopwatch.GetTimestamp();

        try
        {
            output.Text = job.FilePath == null ? null : job.ToText(output.State);

            if (output.Text == null)
            {
                job.Write(output.State);
            }
            else
            {
                output.Bytes = System.Text.Encoding.UTF8.GetBytes(output.Text);
            }
        }
        catch (Exception ex)
        {
            // The next world save tries again.
            output.Failed = true;
            output.Text = null;
            logger.Error(ex, "Shardfolk: could not write {Name} for the world save", job.Name);
        }

        output.Ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return output;
    }

    /// <summary>
    /// Fills the save's Shardfolk/ folder. ModernUO has already flushed the save and marked it complete, so each file is
    /// written whole or not at all, and the manifest, which lists only what is there, last. Returns what was copied, for staff.
    /// </summary>
    private static string CopyIntoSave(string savePath, SaveInfo save, List<Output> outputs, out bool all)
    {
        var start = Stopwatch.GetTimestamp();
        var folder = Path.Combine(savePath, BotSaveManifest.FolderName);
        Directory.CreateDirectory(folder);
        var manifest = new BotSaveManifest { ModuleVersion = BotVersion.Version, SavedAt = save.At, Profiles = save.Profiles };
        var total = 0L;
        all = true;

        foreach (var output in outputs)
        {
            var path = output.Job.FilePath;

            if (path == null)
            {
                continue;
            }

            if (output.Failed)
            {
                all = false;
                continue;
            }

            try
            {
                var bytes = output.Bytes ?? (File.Exists(path) ? File.ReadAllBytes(path) : null);

                if (bytes == null)
                {
                    continue;
                }

                var name = Path.GetFileName(path);
                BotSaveManifest.WriteWhole(Path.Combine(folder, name), bytes);
                manifest.Files[name] = BotSaveManifest.Hash(bytes);
                total += bytes.Length;
            }
            catch (Exception ex)
            {
                all = false;
                logger.Error(ex, "Shardfolk: could not copy {Name} into the world save", output.Job.Name);
            }
        }

        BotSaveManifest.WriteWhole(Path.Combine(folder, BotSaveManifest.FileName), manifest.ToBytes());
        var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

        logger.Information(
            "Shardfolk: {Count} files ({Kb} KB) copied into the world save, {Ms:F1} ms on the writer thread",
            manifest.Files.Count, total / 1024, ms
        );

        return all ? $"{manifest.Files.Count} files copied into the save" : null;
    }

    private static void OnShutdown()
    {
        // A shutdown that starts off the loop (an external process exit) may run while the
        // loop still changes what the jobs copy; that is only read on the loop.
        if (Thread.CurrentThread != Core.Thread)
        {
            foreach (var job in _jobs)
            {
                logger.Warning("Shardfolk: shutdown off the game loop; {Name} not written (it holds the last world save)", job.Name);
            }

            return;
        }

        foreach (var job in _jobs)
        {
            try
            {
                job.WriteAtShutdown();
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Shardfolk: could not write {Name} at shutdown", job.Name);
            }
        }
    }

    /// <summary>A world save's two halves run back to back on this thread (tests). Without a save folder nothing is copied.</summary>
    internal static void RunWorldSaveForTests(string newSavePath = null)
    {
        OnWorldSave();
        OnWorldSavePostSnapshot(newSavePath == null ? null : new WorldSavePostSnapshotEventArgs(null, newSavePath));
    }

    /// <summary>
    /// Writes <paramref name="text"/> to <paramref name="path"/>: path.tmp, flushed to disk, then
    /// swapped in, the previous file kept as path.bak. Files only, any thread. False (logged) if
    /// nothing was written.
    /// </summary>
    public static bool WriteAtomic(string path, string text) => WriteAtomic(path, System.Text.Encoding.UTF8.GetBytes(text));

    private static bool WriteAtomic(string path, byte[] bytes)
    {
        var tmp = path + ".tmp";

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            WriteDurably(tmp, bytes, null);

            if (File.Exists(path))
            {
                File.Replace(tmp, path, path + ".bak");
            }
            else
            {
                File.Move(tmp, path);
            }

            return true;
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Could not write {Path}", path);
            TryDelete(tmp);
            return false;
        }
    }

    /// <summary>Writes and flushes to disk before the caller renames the file into place.</summary>
    public static void WriteDurably(string path, string text) =>
        WriteDurably(path, System.Text.Encoding.UTF8.GetBytes(text), null);

    /// <summary>As above, giving the file <paramref name="mode"/> (null: the system's default) before anything is in it.</summary>
    internal static void WriteDurably(string path, byte[] bytes, UnixFileMode? mode)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);

        if (mode != null && !OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, mode.Value);
        }

        fs.Write(bytes, 0, bytes.Length);
        fs.Flush(true);
    }

    internal static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // Best effort: a stale .tmp is overwritten by the next save.
        }
    }
}
