// =====================================================================================
//  Shardfolk.Market / MarketVoice.cs
//
//  Every line a bot says about a deal. The market decides what it says (item, count, gold);
//  with the LLM on, the bot's own voice phrases it, and that phrasing is used only if it keeps
//  exactly the plain line's numbers, else the plain line. LLM off, failed or slower than
//  llmWaitSeconds: the plain line. Offers always end with "(say deal)".
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class MarketVoice
{
    public const string DealHint = "(say deal)";

    /// <summary>Tests: the last line a bot said for the market.</summary>
    internal static string LastSaid { get; private set; }

    /// <summary>The LLM request; tests replace it.</summary>
    internal static Action<BotBrain, Mobile, string, string, Action<string>> Ask =
        (brain, listener, situation, meaning, onReply) => brain.RequestPhrasing(listener, situation, meaning, onReply);

    /// <summary>
    /// Says <paramref name="plain"/> (or the LLM's phrasing of it) to <paramref name="player"/>.
    /// <paramref name="situation"/> null = the plain line, no LLM. <paramref name="mustName"/>, when
    /// given, must also appear in the phrasing (the item). <paramref name="stillWanted"/> false when
    /// the answer comes = nothing is said. <paramref name="onSaid"/> runs once the line is said.
    /// </summary>
    public static void Say(
        BotBrain brain, PlayerMobile player, string situation, string plain, bool dealHint = false, string mustName = null,
        Func<bool> stillWanted = null, Action onSaid = null
    )
    {
        var pending = new Pending(brain, player, plain, dealHint, mustName, stillWanted, onSaid);

        if (situation == null || MarketConfig.LlmWaitSeconds <= 0)
        {
            pending.Finish(null);
            return;
        }

        Ask(brain, player, situation, plain, pending.Finish);

        if (!pending.Done)
        {
            Timer.StartTimer(TimeSpan.FromSeconds(MarketConfig.LlmWaitSeconds), pending.TimeOut);
        }
    }

    /// <summary>
    /// True if <paramref name="phrased"/> may stand for <paramref name="plain"/>: the same numbers
    /// (none missing, none added) and, if given, the item's word.
    /// </summary>
    public static bool Keeps(string plain, string phrased, string mustName)
    {
        if (string.IsNullOrWhiteSpace(phrased) || phrased.Length > 160)
        {
            return false;
        }

        var want = Numbers(plain);
        var got = Numbers(phrased);

        if (want.Count != got.Count)
        {
            return false;
        }

        want.Sort();
        got.Sort();

        for (var i = 0; i < want.Count; i++)
        {
            if (want[i] != got[i])
            {
                return false;
            }
        }

        return mustName == null || phrased.Contains(mustName, StringComparison.OrdinalIgnoreCase);
    }

    // Every run of digits ("1,200" is one number).
    private static List<long> Numbers(string text)
    {
        var list = new List<long>();
        long value = 0;
        var inNumber = false;

        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : ' ';

            if (char.IsAsciiDigit(c))
            {
                value = Math.Min(value * 10 + (c - '0'), long.MaxValue / 10);
                inNumber = true;
            }
            else if (inNumber && c == ',' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]))
            {
                // thousands separator
            }
            else if (inNumber)
            {
                list.Add(value);
                value = 0;
                inNumber = false;
            }
        }

        return list;
    }

    /// <summary>"board" for "iron ingot"'s last word: what a phrasing of an offer must name.</summary>
    public static string ItemWord(Type type)
    {
        var name = MarketGoods.NameOf(type);
        var space = name.LastIndexOf(' ');
        var word = space >= 0 ? name[(space + 1)..] : name;
        return word.Length > 3 && word.EndsWith('s') ? word[..^1] : word;
    }

    private static string WithHint(string line, bool hint) => hint ? $"{line.TrimEnd()} {DealHint}" : line;

    /// <summary>A plain line straight to the player (trade window notices, the end of an offer or trade).</summary>
    public static void Tell(Mobile bot, Mobile player, string line)
    {
        LastSaid = line;
        bot.SayTo(player, line);
    }

    internal static void ClearForTests()
    {
        LastSaid = null;
        Ask = (brain, listener, situation, meaning, onReply) => brain.RequestPhrasing(listener, situation, meaning, onReply);
    }

    internal sealed class Pending
    {
        private readonly BotBrain _brain;
        private readonly PlayerMobile _player;
        private readonly string _plain;
        private readonly bool _hint;
        private readonly string _mustName;
        private readonly Func<bool> _stillWanted;
        private readonly Action _onSaid;

        public Pending(BotBrain brain, PlayerMobile player, string plain, bool hint, string mustName, Func<bool> stillWanted, Action onSaid)
        {
            _brain = brain;
            _player = player;
            _plain = plain;
            _hint = hint;
            _mustName = mustName;
            _stillWanted = stillWanted;
            _onSaid = onSaid;
        }

        public bool Done { get; private set; }

        public void TimeOut() => Finish(null);

        public void Finish(string phrased)
        {
            if (Done)
            {
                return;
            }

            Done = true;

            if (_stillWanted?.Invoke() == false || _brain.Body is not { Deleted: false, Alive: true })
            {
                return;
            }

            var line = WithHint(Keeps(_plain, phrased, _mustName) ? phrased.Trim() : _plain, _hint);
            LastSaid = line;
            BotManager.Say(_brain, line, _player, holdReplies: false);
            _onSaid?.Invoke();
        }
    }
}
