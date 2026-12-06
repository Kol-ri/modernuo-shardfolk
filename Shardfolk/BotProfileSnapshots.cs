// =====================================================================================
//  Shardfolk / BotProfileSnapshots.cs
//
//  Saves the bot profiles with every world save and at shutdown. That is the only time
//  bots.json is written: profiles change all the time (memory notes, homes, new and deleted
//  bots), and writing them in step with the world file that holds the bodies keeps the two
//  matching after a crash.
//
//  With each world save, bots.json is rewritten and, if shardfolk.profileBackups (default
//  20) is above 0, a copy goes to Backups/Shardfolk/bots-<save time>.json, the newest that
//  many kept, so profiles and bodies can be restored from the same point in time.
//
//  Two halves, split by thread:
//    - EventSink.WorldSave runs on the game loop right after the world is serialized: each
//      profile is copied there (fields and lists, no JSON; game state is only read on the
//      loop) and the copies are handed over.
//    - EventSink.WorldSavePostSnapshot runs on ModernUO's world-save writer thread once the
//      save files are written (where AutoArchive makes its backups): the copies are turned
//      into JSON and bots.json and the snapshot are written there, off the loop. JSON for
//      10,000 profiles takes about 90 ms and writes to a network or pooled-disk share
//      100-300 ms, too long for the loop. Only the copies and files are touched there.
//
//  EventSink.Shutdown writes bots.json once more on the game loop, after Core has waited
//  for any world-save write.
//
//  Read-only mode (see BotProfileStore) writes nothing: an empty or partial list would
//  replace the profiles that could not be read and push the good snapshots out of the set.
// =====================================================================================

using System;
using System.Diagnostics;
using System.Threading;
using Server.Logging;

namespace Server.Shardfolk;

public static class BotProfileSnapshots
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotProfileSnapshots));

    // Copying the profiles on the loop should stay well under this; above it, a warning.
    private const double LoopWarnMs = 10;

    private sealed class Pending
    {
        public BotProfile[] Profiles;
        public int Count;
        public bool Pooled;
        public DateTime At;
        public double LoopMs;
    }

    // The only hand-off between the two threads: set on the loop, taken by the writer thread.
    private static Pending _pending;

    // Profile copies reused from save to save, so once they exist a world save allocates
    // nothing on the loop. Only the loop touches _pool; _poolInUse is 1 from the copy until
    // the writer thread has written them (or the loop drops a write the writer never took).
    // A save that finds them in use copies into a new array instead.
    private static BotProfile[] _pool;
    private static int _poolInUse;

    public static void Configure()
    {
        if (BotConfig.Enabled)
        {
            EventSink.WorldSave += OnWorldSave;
            EventSink.WorldSavePostSnapshot += OnWorldSavePostSnapshot;
            EventSink.Shutdown += OnShutdown;
        }
    }

    // Game loop.
    private static void OnWorldSave()
    {
        if (BotProfileStore.ReadOnly || !BotManager.ProfilesLoaded)
        {
            return;
        }

        // A write the writer thread never took is replaced by this one; its copies are free.
        if (Interlocked.Exchange(ref _pending, null) is { Pooled: true })
        {
            Volatile.Write(ref _poolInUse, 0);
        }

        var pooled = Interlocked.CompareExchange(ref _poolInUse, 1, 0) == 0;
        var copies = pooled ? _pool : null;

        var start = Stopwatch.GetTimestamp();
        var count = BotManager.CopyProfilesForSave(ref copies);
        var loopMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

        if (pooled)
        {
            _pool = copies;
        }

        if (loopMs >= LoopWarnMs)
        {
            logger.Warning(
                "Shardfolk: copying {Count} profiles for the world save took {Ms:F1} ms on the game loop",
                count,
                loopMs
            );
        }

        Volatile.Write(
            ref _pending,
            new Pending { Profiles = copies, Count = count, Pooled = pooled, At = DateTime.Now, LoopMs = loopMs }
        );
    }

    // World-save writer thread.
    private static void OnWorldSavePostSnapshot(WorldSavePostSnapshotEventArgs args)
    {
        var pending = Interlocked.Exchange(ref _pending, null);

        if (pending == null)
        {
            return;
        }

        var start = Stopwatch.GetTimestamp();
        var written = false;

        try
        {
            var json = BotProfileStore.Serialize(new ArraySegment<BotProfile>(pending.Profiles, 0, pending.Count));
            written = BotProfileStore.WriteFile(json);

            if (BotConfig.ProfileBackups > 0)
            {
                BotProfileStore.WriteSnapshot(json, pending.At, BotConfig.ProfileBackups);
            }
        }
        catch (Exception ex)
        {
            // Must not escape onto the writer thread; the next world save tries again.
            logger.Error(ex, "Shardfolk: could not serialize the bot profiles for the world save");
        }
        finally
        {
            if (pending.Pooled)
            {
                Volatile.Write(ref _poolInUse, 0);
            }
        }

        var writerMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

        logger.Information(
            "Shardfolk: bots.json for the world save: {Count} profiles, copy {LoopMs:F1} ms on the loop, serialize+write {WriterMs:F1} ms on the writer thread",
            pending.Count,
            pending.LoopMs,
            writerMs
        );

        BotStats.RecordSave(new BotStats.SaveTime(pending.At, pending.Count, pending.LoopMs, writerMs, written));
    }

    private static void OnShutdown()
    {
        if (BotProfileStore.ReadOnly || !BotManager.ProfilesLoaded)
        {
            return;
        }

        // A shutdown that starts off the loop (an external process exit) may run while the
        // loop still changes profiles; they are only read on the loop.
        if (Thread.CurrentThread != Core.Thread)
        {
            logger.Warning("Shardfolk: shutdown off the game loop; bots.json not written (it holds the last world save)");
            return;
        }

        BotManager.SaveProfilesAtShutdown();
    }
}
