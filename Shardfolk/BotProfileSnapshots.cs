// =====================================================================================
//  Shardfolk / BotProfileSnapshots.cs
//
//  Saves the bot profiles with every world save. That is the only time bots.json is written:
//  profiles change all the time (memory notes, homes, new and deleted bots), and writing them
//  in step with the world file that holds the bodies keeps the two matching after a crash or
//  a stop. Not at shutdown: ModernUO does not save the world then, so a profile deleted since
//  the last save would be gone from bots.json while its body came back with the world (an
//  orphan), and a stop that does save the world already wrote bots.json with that save.
//
//  With each world save, bots.json is rewritten and, if shardfolk.profileBackups (default
//  20) is above 0, a copy goes to Backups/Shardfolk/bots-<save time>.json, the newest that
//  many kept, so profiles and bodies can be restored from the same point in time.
//
//  A BotSaveJob (BotSaveWriter): each profile is copied on the game loop (fields and lists,
//  no JSON), and the copies are turned into JSON and written on the world-save writer
//  thread. JSON for 10,000 profiles takes about 90 ms and writes to a network or pooled-disk
//  share 100-300 ms, too long for the loop.
//
//  Read-only mode (see BotProfileStore) writes nothing: an empty or partial list would
//  replace the profiles that could not be read and push the good snapshots out of the set.
// =====================================================================================

using System;
using System.Diagnostics;
using System.Threading;
using Server.Logging;

namespace Server.Shardfolk;

public sealed class BotProfileSnapshots : BotSaveJob
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotProfileSnapshots));

    internal static readonly BotProfileSnapshots Instance = new();

    // Copying the profiles on the loop should stay well under this; above it, a warning.
    private const double LoopWarnMs = 10;

    private sealed class Copy
    {
        public BotProfile[] Profiles;
        public int Count;
        public bool Pooled;
        public DateTime At;
        public double LoopMs;
    }

    // Profile copies reused from save to save, so once they exist a world save allocates
    // nothing on the loop. Only the loop touches _pool; _poolInUse is 1 from the copy until
    // the writer thread has written them (or the loop drops a write the writer never took).
    // A save that finds them in use copies into a new array instead.
    private BotProfile[] _pool;
    private int _poolInUse;

    public static void Configure()
    {
        if (BotConfig.Enabled)
        {
            BotSaveWriter.Register(Instance);
        }
    }

    public override string Name => "bots.json";

    public override object Capture()
    {
        if (BotProfileStore.ReadOnly || !BotManager.ProfilesLoaded)
        {
            return null;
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

        return new Copy { Profiles = copies, Count = count, Pooled = pooled, At = DateTime.Now, LoopMs = loopMs };
    }

    public override void Discard(object state)
    {
        if (state is Copy { Pooled: true })
        {
            Volatile.Write(ref _poolInUse, 0);
        }
    }

    public override void Write(object state)
    {
        var pending = (Copy)state;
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

    /// <summary>Nothing: bots.json holds the profiles of the last world save, like the bodies (see the file header).</summary>
    public override void WriteAtShutdown()
    {
    }
}
