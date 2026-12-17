// =====================================================================================
//  Shardfolk.Parties / CompanionUnreachable.cs
//
//  What one companion gave up on (a foe or a shop it could not reach), each for a while.
//  Keyed by serial, so a deleted mobile needs no clean-up; entries expire by tick count.
//  Small by design: a companion gives up on a few things a minute at most.
// =====================================================================================

using System.Collections.Generic;

namespace Server.Shardfolk;

internal sealed class CompanionUnreachable
{
    /// <summary>Most entries kept; adding past it drops the oldest.</summary>
    internal const int MaxEntries = 16;

    private readonly List<(Serial Serial, long Until)> _entries = new();

    internal int Count => _entries.Count;

    /// <summary>Gives up on <paramref name="serial"/> until <paramref name="durationMs"/> after <paramref name="now"/> (a tick count).</summary>
    internal void Add(Serial serial, long now, long durationMs)
    {
        Remove(serial);

        if (_entries.Count >= MaxEntries)
        {
            _entries.RemoveAt(0);
        }

        _entries.Add((serial, now + durationMs));
    }

    /// <summary>Is <paramref name="serial"/> still given up on at <paramref name="now"/>? Drops expired entries.</summary>
    internal bool Contains(Serial serial, long now)
    {
        var found = false;

        for (var i = _entries.Count - 1; i >= 0; i--)
        {
            var (s, until) = _entries[i];

            // Subtraction only: tick counts can wrap.
            if (now - until >= 0)
            {
                _entries.RemoveAt(i);
            }
            else if (s == serial)
            {
                found = true;
            }
        }

        return found;
    }

    internal void Remove(Serial serial)
    {
        for (var i = _entries.Count - 1; i >= 0; i--)
        {
            if (_entries[i].Serial == serial)
            {
                _entries.RemoveAt(i);
            }
        }
    }

    internal void Clear() => _entries.Clear();
}
