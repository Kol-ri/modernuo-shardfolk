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
//      save files are written: each job turns its copy into text and writes it (Write).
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
using System.IO;
using System.Threading;
using Server.Logging;

namespace Server.Shardfolk;

/// <summary>One file written with every world save and at shutdown (see <see cref="BotSaveWriter"/>).</summary>
public abstract class BotSaveJob
{
    // The only hand-off between the two threads: set on the loop, taken by the writer thread.
    internal object Pending;

    /// <summary>File name for log lines, e.g. "bots.json".</summary>
    public abstract string Name { get; }

    /// <summary>Game loop, at a world save: a copy of what to write, or null to skip this save.</summary>
    public abstract object Capture();

    /// <summary>Game loop: a copy the writer thread never took is replaced by a newer one.</summary>
    public virtual void Discard(object state)
    {
    }

    /// <summary>World-save writer thread: writes <paramref name="state"/>. Files only, never game state.</summary>
    public abstract void Write(object state);

    /// <summary>Game loop, at shutdown, after Core waited for the world-save writer.</summary>
    public abstract void WriteAtShutdown();
}

public static class BotSaveWriter
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotSaveWriter));

    // Filled from Configure() only, before any save can run; read-only afterwards.
    private static readonly List<BotSaveJob> _jobs = new();
    private static bool _hooked;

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

    // Game loop.
    private static void OnWorldSave()
    {
        foreach (var job in _jobs)
        {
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
                logger.Error(ex, "Shardfolk: could not copy {Name} for the world save", job.Name);
            }
        }
    }

    // World-save writer thread.
    private static void OnWorldSavePostSnapshot(WorldSavePostSnapshotEventArgs args)
    {
        foreach (var job in _jobs)
        {
            var state = Interlocked.Exchange(ref job.Pending, null);

            if (state == null)
            {
                continue;
            }

            try
            {
                job.Write(state);
            }
            catch (Exception ex)
            {
                // Must not escape onto the writer thread; the next world save tries again.
                logger.Error(ex, "Shardfolk: could not write {Name} for the world save", job.Name);
            }
        }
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

    /// <summary>A world save's two halves run back to back on this thread (tests).</summary>
    internal static void RunWorldSaveForTests()
    {
        OnWorldSave();
        OnWorldSavePostSnapshot(null);
    }

    /// <summary>
    /// Writes <paramref name="text"/> to <paramref name="path"/>: path.tmp, flushed to disk, then
    /// swapped in, the previous file kept as path.bak. Files only, any thread. False (logged) if
    /// nothing was written.
    /// </summary>
    public static bool WriteAtomic(string path, string text)
    {
        var tmp = path + ".tmp";

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            WriteDurably(tmp, text);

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
