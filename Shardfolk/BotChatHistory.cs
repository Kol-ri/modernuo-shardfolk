// =====================================================================================
//  BotChatHistory.cs
// -------------------------------------------------------------------------------------
//  The last few exchanges between a bot and one speaker (shardfolk.llmHistoryLines), sent
//  with the next LLM request as user/assistant messages so a follow-up question makes sense.
//  Memory only (never bots.json), dropped after 10 minutes of silence. A small core buffer:
//  an add-on that wants a longer memory keeps its own.
// =====================================================================================

using System;
using System.Collections.Generic;

namespace Server.Shardfolk;

public static class BotChatHistory
{
    public readonly record struct Exchange(string Heard, string Said);

    private sealed class Log
    {
        public readonly List<Exchange> Lines = new();
        public long LastAt;
    }

    internal const long SilenceMs = 10 * 60 * 1000L;
    private const int PruneAbove = 500;

    private static readonly Dictionary<(uint Bot, uint Speaker), Log> _logs = new();

    /// <summary>A copy of the exchanges (oldest first), safe to hand to a background request; empty after silence.</summary>
    public static Exchange[] Get(uint bot, uint speaker, long now)
    {
        if (BotConfig.LlmHistoryLines <= 0 || !_logs.TryGetValue((bot, speaker), out var log))
        {
            return Array.Empty<Exchange>();
        }

        if (now - log.LastAt >= SilenceMs)
        {
            _logs.Remove((bot, speaker));
            return Array.Empty<Exchange>();
        }

        return log.Lines.ToArray();
    }

    /// <summary>Adds what the speaker said and what the bot answered (LLM, canned or where-answer).</summary>
    public static void Add(uint bot, uint speaker, string heard, string said, long now)
    {
        var keep = BotConfig.LlmHistoryLines;

        if (keep <= 0 || string.IsNullOrEmpty(said))
        {
            return;
        }

        if (!_logs.TryGetValue((bot, speaker), out var log) || now - log.LastAt >= SilenceMs)
        {
            if (_logs.Count >= PruneAbove)
            {
                Prune(now);
            }

            _logs[(bot, speaker)] = log = new Log();
        }

        log.Lines.Add(new Exchange(heard, said));
        log.LastAt = now;

        while (log.Lines.Count > keep)
        {
            log.Lines.RemoveAt(0);
        }
    }

    private static void Prune(long now)
    {
        List<(uint, uint)> old = null;

        foreach (var (key, log) in _logs)
        {
            if (now - log.LastAt >= SilenceMs)
            {
                (old ??= new List<(uint, uint)>()).Add(key);
            }
        }

        if (old != null)
        {
            foreach (var key in old)
            {
                _logs.Remove(key);
            }
        }
    }

    internal static void ClearForTests() => _logs.Clear();
}
