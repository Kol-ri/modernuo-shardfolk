// =====================================================================================
//  Shardfolk / BotIdentity.cs
//
//  Serials are reused: after a restart ModernUO hands out numbers from the highest one still
//  in the save, so a new bot can get the serial of a deleted one. Files that key records by
//  serial (market.json, the social memory) ask here whether a record is older than the bot
//  that has the serial now. In doubt the answer is no, and the record is kept.
// =====================================================================================

using System;

namespace Server.Shardfolk;

public static class BotIdentity
{
    // Records keep their time in whole seconds (social.db), and a record can be made in the same
    // moment as its bot. A reused serial needs a restart in between, so a minute is safe.
    private static readonly TimeSpan Slack = TimeSpan.FromMinutes(1);

    // Set before the world loads. ModernUO gives a mobile whose save holds no creation time the
    // time of the load, which would make every record look older than its bot.
    private static DateTime _worldLoadedAfter;

    public static void Configure() => _worldLoadedAfter = DateTime.UtcNow;

    /// <summary>
    /// When the mobile with this serial was created (UTC). False if there is none, or if the time
    /// is not known for certain: missing, or not from before this start of the server.
    /// </summary>
    public static bool TryGetCreated(uint serial, out DateTime created)
    {
        created = World.FindMobile((Serial)serial)?.Created ?? default;
        return created != default && created < _worldLoadedAfter;
    }

    /// <summary>A record made before this belongs to an earlier owner of the serial.</summary>
    public static DateTime OldestOwnRecord(DateTime created) => created - Slack;

    /// <summary>True only if both times are known and the record is older than the mobile.</summary>
    public static bool IsFromEarlierOwner(DateTime recordAt, DateTime created) =>
        recordAt != default && created != default && recordAt < OldestOwnRecord(created);

    internal static DateTime SetWorldLoadedAfterForTests(DateTime value)
    {
        var old = _worldLoadedAfter;
        _worldLoadedAfter = value;
        return old;
    }
}
