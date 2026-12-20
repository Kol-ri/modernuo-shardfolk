// =====================================================================================
//  Shardfolk.Market / MarketVoice.cs
//
//  Every line a bot says about a deal. The market decides what it says (item, count, gold);
//  with the LLM on, the bot's own voice phrases it, and that phrasing is used only if it keeps
//  exactly the plain line's numbers (digits or words; "112gp", "112 coins" and "fifty" count)
//  and the item, else the plain line. All LLM slots busy, LLM off, failed or slower than
//  llmWaitSeconds: the plain line. Offers always end with "(say deal)".
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Logging;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class MarketVoice
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(MarketVoice));

    public const string DealHint = "(say deal)";

    /// <summary>Tests: the last line a bot said for the market, and where it came from.</summary>
    internal static string LastSaid { get; private set; }

    /// <inheritdoc cref="LastSaid"/>
    internal static string LastSource { get; private set; }

    /// <summary>Tests: when set, every market line said is added to it, in order.</summary>
    internal static List<string> SaidLog;

    /// <summary>The LLM request: (brain, listener, situation, meaning, onReply(line, outcome, raw)). Tests replace it.</summary>
    internal static Action<BotBrain, Mobile, string, string, Action<string, string, string>> Ask = DefaultAsk;

    /// <summary>Whether the LLM can take a request now; tests replace it.</summary>
    internal static Func<bool> LlmBusy = () => BotLlm.ForegroundFull;

    private static void DefaultAsk(BotBrain brain, Mobile listener, string situation, string meaning, Action<string, string, string> onReply) =>
        brain.RequestPhrasing(listener, situation, meaning, onReply);

    /// <summary>
    /// Says <paramref name="plain"/> (or the LLM's phrasing of it) to <paramref name="player"/>.
    /// <paramref name="situation"/> null = the plain line, no LLM. <paramref name="mustName"/>, when
    /// given, must also appear in the phrasing (the item); <paramref name="count"/> and
    /// <paramref name="gold"/> only name the reason when one is missing. <paramref name="stillWanted"/>
    /// false when the answer comes = nothing is said. <paramref name="onSaid"/> runs once it is said.
    /// </summary>
    public static void Say(
        BotBrain brain, PlayerMobile player, string situation, string plain, bool dealHint = false, string mustName = null,
        Func<bool> stillWanted = null, Action onSaid = null, long count = -1, long gold = -1
    )
    {
        var pending = new Pending(brain, player, plain, dealHint, mustName, stillWanted, onSaid, count, gold);

        if (situation == null)
        {
            pending.Finish(null, "not an llm line", null);
            return;
        }

        if (MarketConfig.LlmWaitSeconds <= 0)
        {
            pending.Finish(null, "llm wait 0", null);
            return;
        }

        if (BotConfig.LlmEnabled && LlmBusy())
        {
            pending.Finish(null, "busy", null);
            return;
        }

        Ask(brain, player, situation, plain, pending.Finish);

        if (!pending.Done)
        {
            Timer.StartTimer(TimeSpan.FromSeconds(MarketConfig.LlmWaitSeconds), pending.TimeOut);
        }
    }

    /// <summary>
    /// Null if <paramref name="phrased"/> may stand for <paramref name="plain"/>: the same numbers,
    /// none missing and none added, and, if given, the item's word. Else why not: "missing count",
    /// "missing gold", "missing number N", "extra number N", "missing item", "empty", "too long", "meta text", "question" (ends in one; the plain line does not), "asks price".
    /// </summary>
    public static string Check(string plain, string phrased, string mustName, long count = -1, long gold = -1)
    {
        if (string.IsNullOrWhiteSpace(phrased))
        {
            return "empty";
        }

        if (phrased.Length > 160)
        {
            return "too long";
        }

        if (BotLlm.IsMetaText(phrased))
        {
            return "meta text";
        }

        // The market names the price: a phrasing that asks the player for theirs, or turns the line
        // into a question, invites haggling the bot cannot follow through on.
        if (!plain.TrimEnd().EndsWith('?') && phrased.TrimEnd().TrimEnd('"', '\'', ')').EndsWith('?'))
        {
            return "question";
        }

        if (BotChat.ContainsAnyWord(phrased.Replace('\u2019', '\''), AsksPrice))
        {
            return "asks price";
        }

        var got = Numbers(phrased);

        foreach (var n in Numbers(plain))
        {
            if (!got.Remove(n))
            {
                return n == count ? "missing count" : n == gold ? "missing gold" : $"missing number {n}";
            }
        }

        if (got.Count > 0)
        {
            return $"extra number {got[0]}";
        }

        return mustName == null || phrased.Contains(mustName, StringComparison.OrdinalIgnoreCase) ? null : "missing item";
    }

    private static readonly string[] AsksPrice =
    {
        "your price", "name your", "name a price", "make me an offer", "make an offer", "what would you pay",
        "what will you pay", "what do you offer", "how much would you", "how much will you", "what's it worth to you",
        "what do you say"
    };

    /// <summary>True if <see cref="Check"/> finds nothing wrong.</summary>
    public static bool Keeps(string plain, string phrased, string mustName) => Check(plain, phrased, mustName) == null;

    private static readonly Dictionary<string, int> _numberWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zero"] = 0, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7,
        ["eight"] = 8, ["nine"] = 9, ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12, ["thirteen"] = 13,
        ["fourteen"] = 14, ["fifteen"] = 15, ["sixteen"] = 16, ["seventeen"] = 17, ["eighteen"] = 18,
        ["nineteen"] = 19, ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40, ["fifty"] = 50, ["sixty"] = 60,
        ["seventy"] = 70, ["eighty"] = 80, ["ninety"] = 90, ["dozen"] = 12
    };

    /// <summary>
    /// Every number in the text, in order: runs of digits ("1,200" is one; "112gp" is 112) and
    /// numbers in words ("fifty", "two hundred and five", "a hundred").
    /// </summary>
    internal static List<long> Numbers(string text)
    {
        var list = new List<long>();
        long total = 0, current = 0;
        var inWords = false;
        var i = 0;

        void EndWords()
        {
            if (inWords)
            {
                list.Add(total + current);
            }

            total = current = 0;
            inWords = false;
        }

        while (i < text.Length)
        {
            var c = text[i];

            if (char.IsAsciiDigit(c))
            {
                EndWords();
                long value = 0;

                while (i < text.Length && (char.IsAsciiDigit(text[i]) ||
                                           text[i] == ',' && value > 0 && IsThousandsGroup(text, i + 1)))
                {
                    if (text[i] != ',')
                    {
                        value = Math.Min(value * 10 + (text[i] - '0'), long.MaxValue / 10);
                    }

                    i++;
                }

                list.Add(value);
                continue;
            }

            if (!char.IsLetter(c))
            {
                // Spaces and hyphens can sit inside a number in words ("fifty-five"); anything else ends it.
                if (c is not (' ' or '-'))
                {
                    EndWords();
                }

                i++;
                continue;
            }

            var start = i;

            while (i < text.Length && (char.IsLetter(text[i]) || text[i] == '\''))
            {
                i++;
            }

            var word = text[start..i];

            if (_numberWords.TryGetValue(word, out var v))
            {
                current += v;
                inWords = true;
            }
            else if (word.Equals("hundred", StringComparison.OrdinalIgnoreCase))
            {
                current = (current == 0 ? 1 : current) * 100;
                inWords = true;
            }
            else if (word.Equals("thousand", StringComparison.OrdinalIgnoreCase))
            {
                total += (current == 0 ? 1 : current) * 1000;
                current = 0;
                inWords = true;
            }
            else if (word.Equals("and", StringComparison.OrdinalIgnoreCase) && inWords ||
                     word.Equals("a", StringComparison.OrdinalIgnoreCase) && NextWordIsScale(text, i))
            {
                // "two hundred and five", "a hundred"
            }
            else
            {
                EndWords();
            }
        }

        EndWords();
        return list;
    }

    // ",200" in "1,200": exactly three digits after the comma ("1,12" is two numbers).
    private static bool IsThousandsGroup(string text, int i) =>
        i + 3 <= text.Length && char.IsAsciiDigit(text[i]) && char.IsAsciiDigit(text[i + 1]) && char.IsAsciiDigit(text[i + 2]) &&
        (i + 3 == text.Length || !char.IsAsciiDigit(text[i + 3]));

    private static bool NextWordIsScale(string text, int i)
    {
        while (i < text.Length && text[i] == ' ')
        {
            i++;
        }

        return text.AsSpan(i).StartsWith("hundred", StringComparison.OrdinalIgnoreCase) ||
               text.AsSpan(i).StartsWith("thousand", StringComparison.OrdinalIgnoreCase);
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
        LastSource = "plain";
        SaidLog?.Add(line);

        if (MarketConfig.Log)
        {
            logger.Information("Shardfolk.Market line: {Bot} -> {Player}: told: \"{Line}\"", bot.Name, player.Name, line);
        }

        bot.SayTo(player, line);
    }

    internal static void ClearForTests()
    {
        LastSaid = null;
        LastSource = null;
        SaidLog = null;
        Ask = DefaultAsk;
        LlmBusy = () => BotLlm.ForegroundFull;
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
        private readonly long _count;
        private readonly long _gold;
        private readonly long _started = Core.TickCount;

        public Pending(
            BotBrain brain, PlayerMobile player, string plain, bool hint, string mustName, Func<bool> stillWanted, Action onSaid,
            long count, long gold
        )
        {
            _brain = brain;
            _player = player;
            _plain = plain;
            _hint = hint;
            _mustName = mustName;
            _stillWanted = stillWanted;
            _onSaid = onSaid;
            _count = count;
            _gold = gold;
        }

        public bool Done { get; private set; }

        public void TimeOut() => Finish(null, "timeout", null);

        public void Finish(string phrased, string outcome, string raw)
        {
            if (Done)
            {
                if (MarketConfig.Log && phrased != null)
                {
                    logger.Information(
                        "Shardfolk.Market line: {Bot}: LLM answered after {Ms} ms, too late: \"{Raw}\"",
                        _brain.Profile.Name, Core.TickCount - _started, raw ?? phrased
                    );
                }

                return;
            }

            Done = true;

            if (_stillWanted?.Invoke() == false || _brain.Body is not { Deleted: false, Alive: true })
            {
                return;
            }

            string reason;

            if (phrased != null)
            {
                reason = Check(_plain, phrased, _mustName, _count, _gold);
                outcome = reason ?? "ok";
            }
            else
            {
                reason = outcome ?? "failed";
            }

            var used = reason == null ? phrased.Trim() : _plain;
            var line = WithHint(used, _hint);
            var source = reason == null
                ? BotChat.SameLine(phrased, _plain) ? "llm (same words as the canned line)" : "llm"
                : $"canned (reason: {reason})";

            LastSaid = line;
            LastSource = source;
            SaidLog?.Add(line);

            if (MarketConfig.Log)
            {
                if (reason != null && (raw != null || phrased != null))
                {
                    logger.Information(
                        "Shardfolk.Market line: {Bot} -> {Player}: {Source}, {Ms} ms: \"{Line}\"; LLM said: \"{Raw}\"",
                        _brain.Profile.Name, _player.Name, source, Core.TickCount - _started, line, raw ?? phrased
                    );
                }
                else
                {
                    logger.Information(
                        "Shardfolk.Market line: {Bot} -> {Player}: {Source}, {Ms} ms: \"{Line}\"",
                        _brain.Profile.Name, _player.Name, source, Core.TickCount - _started, line
                    );
                }
            }

            BotManager.Say(_brain, line, _player, holdReplies: false);
            _onSaid?.Invoke();
        }
    }
}
