// =====================================================================================
//  Shardfolk / BotLlm.cs
//
//  Talks to your local LLM (KoboldCpp) over HTTP.
//
//  THREADING (read this before editing!)
//  ModernUO runs ALL game logic on ONE thread. You must never touch a Mobile, Item,
//  Map, Timer or World from another thread. The rule used here:
//     1. On the game thread, copy everything the LLM needs into plain strings.
//     2. Send the HTTP request asynchronously (this runs off the game thread).
//     3. When the answer arrives, hop BACK onto the game thread with
//        Core.LoopContext.Post(...) and only then touch the bot.
//  Because of ConfigureAwait(false) on every await, the code between the request and
//  the Post() never touches game state. Keep it that way.
//
//  The endpoint used is OpenAI-compatible:  POST {LlmBaseUrl}/chat/completions
//  KoboldCpp supports this. Any other OpenAI-style server (llama.cpp server, Ollama's
//  /v1, LM Studio, ...) also works by changing BotConfig.LlmBaseUrl.
//
//  BACK-OFF: a failed request stops all requests for BotConfig.LlmBackoffSeconds, so a
//  shard without an LLM server (or with one that is down) gets canned lines and one
//  warning per back-off instead of a warning for every line a player says. The back-off
//  state is only read and written on the game thread: the async part just reports the
//  error back through the same Post() as the reply.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Server.Logging;

namespace Server.Shardfolk;

/// <summary>How the reply filter treats a reply that promises a deed (BotLlm.Clean).</summary>
public enum PromiseCheck
{
    /// <summary>Drop any reply that promises a deed: following, coming, waiting, meeting, selling, giving, leading the way.</summary>
    All,

    /// <summary>As All, but following, coming, leading and waiting may be said: the bot really is following this player (a party companion and its master).</summary>
    AllowFollow,

    /// <summary>As AllowFollow, and "I'll show you the way" too: the bot is leading this player somewhere right now.</summary>
    AllowLead,

    /// <summary>No promise check: the caller phrases an action it has already started (a Market offer).</summary>
    Off,
}

public static class BotLlm
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotLlm));

    /// <summary>
    /// One set of connection settings with its own HttpClient and request limit. Built on the game
    /// thread and never changed: a settings change builds a new one, and every request keeps the
    /// one it started with, so requests in flight finish on the old settings. A replaced endpoint
    /// is disposed once its last request is done (the counters are thread-boundary state, like
    /// the semaphore, not game state).
    /// </summary>
    private sealed class Endpoint
    {
        public readonly HttpClient Http;
        public readonly SemaphoreSlim Gate;
        public readonly string BaseUrl;
        public readonly string Model;
        public readonly int MaxTokens;

        private int _users;
        private int _retired;
        private int _disposed;

        public Endpoint(string baseUrl, string model, string apiKey, int maxTokens, int timeoutSeconds, int maxConcurrent)
        {
            BaseUrl = baseUrl.TrimEnd('/');
            Model = model;
            MaxTokens = maxTokens;
            Http = new HttpClient { Timeout = TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)) };

            if (!string.IsNullOrEmpty(apiKey))
            {
                try
                {
                    Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                }
                catch (FormatException)
                {
                    logger.Warning("Shardfolk: shardfolk.llmApiKey is not a valid header value; requests are sent without it");
                }
            }

            var slots = Math.Max(1, maxConcurrent);
            Gate = new SemaphoreSlim(slots, slots);
        }

        /// <summary>Game thread, before the request's first await.</summary>
        public void Acquire() => Interlocked.Increment(ref _users);

        /// <summary>Any thread, when the request is done.</summary>
        public void Release()
        {
            if (Interlocked.Decrement(ref _users) == 0 && Volatile.Read(ref _retired) == 1)
            {
                Dispose();
            }
        }

        /// <summary>Game thread, after a newer endpoint replaced this one.</summary>
        public void Retire()
        {
            Interlocked.Exchange(ref _retired, 1);

            if (Volatile.Read(ref _users) == 0)
            {
                Dispose();
            }
        }

        private void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Http.Dispose();
                Gate.Dispose();
            }
        }
    }

    private static Endpoint _endpoint = Build();

    private static Endpoint Build() => new(
        BotConfig.LlmBaseUrl, BotConfig.LlmModel, BotConfig.LlmApiKey,
        BotConfig.LlmMaxTokens, BotConfig.LlmTimeoutSeconds, BotConfig.LlmMaxConcurrent
    );

    /// <summary>
    /// Game thread. Starts using the current BotConfig LLM settings: a new HttpClient and limit
    /// for new requests (those in flight finish on the old ones) and no back-off.
    /// </summary>
    internal static void Rebuild()
    {
        var old = _endpoint;
        _endpoint = Build();
        old.Retire();
        _backingOff = false;
        _failedSinceLastReply = false;
    }

    private static bool _testing;

    internal static bool Testing => _testing;

    /// <summary>
    /// Game thread. Sends one tiny request, off the game thread, past the back-off and the request
    /// limit (an admin asked for it), and calls <paramref name="onResult"/> back on the game thread
    /// with "OK ..." or the error. With <paramref name="settings"/> it uses a throw-away client
    /// built from them (nothing is saved or applied); without, the current settings.
    /// False if a test is already running.
    /// </summary>
    internal static bool Test(LlmSettings settings, Action<bool, string> onResult)
    {
        if (_testing)
        {
            return false;
        }

        _testing = true;
        Endpoint ep;

        if (settings == null)
        {
            ep = _endpoint;
            ep.Acquire();
        }
        else
        {
            ep = new Endpoint(settings.BaseUrl, settings.Model, settings.ApiKey, settings.MaxTokens, settings.TimeoutSeconds, settings.MaxConcurrent);
            ep.Acquire();
            ep.Retire(); // Disposed when this one request is done.
        }

        _ = TestAsync(ep, onResult);
        return true;
    }

    private static async Task TestAsync(Endpoint ep, Action<bool, string> onResult)
    {
        var started = Stopwatch.GetTimestamp();
        bool ok;
        string text;

        try
        {
            var body = JsonSerializer.Serialize(new
            {
                model = ep.Model,
                max_tokens = 5,
                temperature = 0,
                messages = new object[] { new { role = "user", content = "Reply with the word OK." } }
            });

            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await ep.Http.PostAsync($"{ep.BaseUrl}/chat/completions", content).ConfigureAwait(false);
            var ms = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;

            if (!response.IsSuccessStatusCode)
            {
                ok = false;
                text = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase} after {ms} ms";
            }
            else
            {
                var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                var reply = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
                ok = true;
                text = $"OK in {ms} ms, reply: {Clip(reply)}";
            }
        }
        catch (Exception ex)
        {
            var ms = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            ok = false;
            text = ex is TaskCanceledException or TimeoutException
                ? $"timed out after {ms} ms"
                : $"{ex.GetType().Name} after {ms} ms: {Clip(ex.Message)}";
        }
        finally
        {
            ep.Release();
        }

        Core.LoopContext.Post(() =>
        {
            _testing = false;
            onResult(ok, text);
        });
    }

    private static string Clip(string s)
    {
        s = (s ?? "").ReplaceLineEndings(" ").Trim();
        return s.Length > 80 ? s[..80] : s;
    }

    // Game thread only. _backoffUntil is a Core.TickCount deadline, meaningful only while
    // _backingOff is set (compare by subtraction: tick counts can wrap).
    private static bool _backingOff;
    private static long _backoffUntil;
    private static bool _failedSinceLastReply;

    /// <summary>Seconds left in the current back-off; 0 when requests are being sent.</summary>
    public static int BackoffSecondsLeft =>
        _backingOff && Core.TickCount - _backoffUntil < 0 ? (int)((_backoffUntil - Core.TickCount + 999) / 1000) : 0;

    /// <summary>Ends a back-off now, e.g. after the LLM server has been started.</summary>
    public static void ResetBackoff() => _backingOff = false;

    /// <summary>
    /// Ask the LLM for one chat line. Call from the game thread.
    /// <paramref name="onReply"/> runs back on the game thread; it receives null if the
    /// request failed or timed out (so you can fall back to a canned line).
    /// </summary>
    public static void RequestReply(string systemPrompt, string userLine, Action<string> onReply) =>
        RequestReply(systemPrompt, Array.Empty<BotChatHistory.Exchange>(), userLine, null, null, onReply);

    /// <summary>
    /// As above; <paramref name="botName"/> and <paramref name="speakerName"/> (plain strings, read on
    /// the game thread) let the reply filter drop narration about either of them.
    /// </summary>
    public static void RequestReply(string systemPrompt, string userLine, string botName, string speakerName, Action<string> onReply) =>
        RequestReply(systemPrompt, Array.Empty<BotChatHistory.Exchange>(), userLine, botName, speakerName, onReply);

    /// <summary>As the overload with names, without them (the filter then checks narration by He/She only).</summary>
    public static void RequestReply(string systemPrompt, BotChatHistory.Exchange[] history, string userLine, Action<string> onReply) =>
        RequestReply(systemPrompt, history, userLine, null, null, onReply);

    /// <summary>
    /// As above, with the earlier exchanges with this speaker sent first as user/assistant
    /// messages. A background request in flight (<see cref="RequestBackground"/>) is cancelled
    /// for it: the LLM server is told to stop generating, and this request waits up to
    /// <see cref="PreemptWaitMs"/> for the slot (then null, as when busy). <paramref name="botName"/> and
    /// <paramref name="speakerName"/> (either may be null) let the reply filter drop narration about them.
    /// </summary>
    public static void RequestReply(
        string systemPrompt, BotChatHistory.Exchange[] history, string userLine, string botName, string speakerName, Action<string> onReply
    ) =>
        RequestReply(systemPrompt, history, userLine, botName, speakerName, PromiseCheck.All, onReply);

    /// <summary>
    /// As above, with the promise check to apply (<see cref="PromiseCheck"/>): a reply dropped as an empty
    /// promise reaches <paramref name="onReply"/> as null with <see cref="LastOutcome"/> = <see cref="PromiseOutcome"/>.
    /// </summary>
    public static void RequestReply(
        string systemPrompt, BotChatHistory.Exchange[] history, string userLine, string botName, string speakerName,
        PromiseCheck promises, Action<string> onReply
    )
    {
        if (!BotConfig.LlmEnabled)
        {
            onReply(null);
            return;
        }

        if (_backingOff)
        {
            if (Core.TickCount - _backoffUntil < 0)
            {
                BotStats.Add(BotStat.LlmBackoff);
                onReply(null);
                return;
            }

            _backingOff = false;
        }

        var preempted = PreemptBackground();

        // Fire and forget. Exceptions are handled inside, so nothing is left unobserved.
        _ = RunAsync(
            new Request(systemPrompt, history ?? Array.Empty<BotChatHistory.Exchange>(), userLine, botName, speakerName, 0, true, default, preempted, promises),
            (reply, _) => onReply(reply)
        );
    }

    /// <summary>How long a player's request waits for a slot that a cancelled background request still holds.</summary>
    public const int PreemptWaitMs = 3000;

    /// <summary>
    /// How the request whose reply callback is running now ended: "ok", "busy" (no free slot),
    /// "timeout", "failed", "filtered" (the reply filter dropped it) or "cancelled". Read it inside
    /// the callback only (game thread). <see cref="LastRaw"/> is the reply before the filter.
    /// </summary>
    public static string LastOutcome { get; private set; }

    /// <inheritdoc cref="LastOutcome"/>
    public static string LastRaw { get; private set; }

    /// <summary><see cref="LastOutcome"/> for a reply dropped because it promised a deed the bot is not doing.</summary>
    public const string PromiseOutcome = "promise";

    /// <summary>
    /// True when a player's request now would find every slot taken by other players' requests
    /// (a background one is cancelled for it, so it does not count). Game thread.
    /// </summary>
    public static bool ForegroundFull => InFlight - (_background != null ? 1 : 0) >= Math.Max(1, BotConfig.LlmMaxConcurrent);

    /// <summary>Requests sent and not yet answered (game thread).</summary>
    public static int InFlight { get; private set; }

    // The background request in flight, if any (game thread).
    private static CancellationTokenSource _background;

    /// <summary>True while a background request is in flight.</summary>
    public static bool BackgroundPending => _background != null;

    /// <summary>
    /// A request that must never hold up a player: sent only while no other request is in flight
    /// (else false and nothing is sent), and cancelled when a player's request arrives. The reply
    /// is the model's raw text, all lines (run each through <see cref="CleanLine"/>), null if it
    /// failed; <c>cancelled</c> is true if a player's request (or <see cref="CancelBackground"/>)
    /// cancelled it. <paramref name="onReply"/> runs on the game thread. Game thread.
    /// </summary>
    public static bool RequestBackground(string systemPrompt, string userLine, int maxTokens, Action<string, bool> onReply)
    {
        if (!BotConfig.LlmEnabled || InFlight > 0 || _backingOff && Core.TickCount - _backoffUntil < 0)
        {
            return false;
        }

        var cts = new CancellationTokenSource();
        _background = cts;

        _ = RunAsync(
            new Request(systemPrompt, Array.Empty<BotChatHistory.Exchange>(), userLine, null, null, maxTokens, false, cts.Token, null, PromiseCheck.All),
            (reply, cancelled) =>
            {
                if (_background == cts)
                {
                    _background = null;
                }

                cts.Dispose();
                onReply(cancelled ? null : reply, cancelled);
            }
        );

        return true;
    }

    /// <summary>Cancels the background request in flight, if any, and tells the LLM server to stop. Game thread.</summary>
    public static void CancelBackground() => _ = PreemptBackground();

    /// <summary>Cancels the background request in flight; the abort call to the server, or null if there was none.</summary>
    private static Task PreemptBackground()
    {
        var cts = _background;

        if (cts == null)
        {
            return null;
        }

        _background = null;
        cts.Cancel();
        return AbortAsync(_endpoint);
    }

    /// <summary>
    /// POST {base}/api/extra/abort: KoboldCpp stops the generation it is running. Other servers
    /// may not have it; any error is ignored (closing the cancelled connection is all they get).
    /// </summary>
    private static async Task AbortAsync(Endpoint ep)
    {
        ep.Acquire();

        try
        {
            var root = ep.BaseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? ep.BaseUrl[..^3] : ep.BaseUrl;
            using var content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var cts = new CancellationTokenSource(PreemptWaitMs);
            using var response = await ep.Http.PostAsync($"{root}/api/extra/abort", content, cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Not every server has it.
        }
        finally
        {
            ep.Release();
        }
    }

    private sealed record Request(
        string SystemPrompt,
        BotChatHistory.Exchange[] History,
        string UserLine,
        string BotName,
        string SpeakerName,
        int MaxTokens,
        bool Foreground,
        CancellationToken Cancel,
        Task Preempted,
        PromiseCheck Promises
    );

    private static async Task RunAsync(Request req, Action<string, bool> onReply)
    {
        InFlight++;
        var started = Stopwatch.GetTimestamp();
        var ep = _endpoint;
        ep.Acquire();
        string reply = null;
        string error = null;
        var timedOut = false;
        var cancelled = false;

        // A player's request that cancelled a background one lets the server's abort land
        // first (else it could stop this request's generation), then waits for the slot.
        if (req.Preempted != null)
        {
            await req.Preempted.ConfigureAwait(false);
        }

        // If every slot is busy, drop the request instead of queueing stale chatter.
        // (Players expect an answer within seconds, not minutes.)
        if (!await ep.Gate.WaitAsync(req.Preempted != null ? PreemptWaitMs : 0).ConfigureAwait(false))
        {
            ep.Release();
            Core.LoopContext.Post(() =>
            {
                InFlight--;
                BotStats.Add(BotStat.LlmBusy);
                LastOutcome = "busy";
                LastRaw = null;
                onReply(null, false);
            });
            return;
        }

        try
        {
            var body = JsonSerializer.Serialize(new
            {
                model = ep.Model,
                max_tokens = req.MaxTokens > 0 ? req.MaxTokens : ep.MaxTokens,
                temperature = BotConfig.LlmTemperature,
                stop = req.Foreground ? new[] { "\n" } : Array.Empty<string>(),
                messages = Messages(req.SystemPrompt, req.History, req.UserLine)
            });

            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await ep.Http.PostAsync($"{ep.BaseUrl}/chat/completions", content, req.Cancel)
                .ConfigureAwait(false);

            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync(req.Cancel).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);

            reply = doc.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString();
        }
        catch (OperationCanceledException) when (req.Cancel.IsCancellationRequested)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            error = ex.Message;

            // HttpClient reports its Timeout as a cancelled task.
            timedOut = ex is TaskCanceledException or TimeoutException;
        }
        finally
        {
            ep.Gate.Release();
            ep.Release();
        }

        var cleaned = req.Foreground ? Clean(reply, req.BotName, req.SpeakerName, req.Promises) : reply;

        // Dropped only for promising a deed (the same text passes without that check): the caller says no politely.
        var promise = req.Foreground && cleaned == null && reply != null && req.Promises != PromiseCheck.Off &&
                      Clean(reply, req.BotName, req.SpeakerName, PromiseCheck.Off) != null;

        // Back to the game thread. The callback MUST re-validate everything (is the bot
        // still alive? still near the speaker?) because the world moved on while we waited.
        var elapsedMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;

        Core.LoopContext.Post(() =>
        {
            InFlight--;
            LastOutcome = cancelled ? "cancelled" : error != null ? timedOut ? "timeout" : "failed" : cleaned == null ? promise ? PromiseOutcome : "filtered" : "ok";
            LastRaw = reply;

            if (cancelled)
            {
                onReply(null, true);
                return;
            }

            BotStats.Add(req.Foreground ? BotStat.LlmRequests : BotStat.LlmBackgroundRequests);
            BotStats.Add(req.Foreground ? BotStat.LlmReplyMs : BotStat.LlmBackgroundReplyMs, elapsedMs);

            if (req.Foreground)
            {
                BotStats.Add(BotStat.LlmPromptChars, req.SystemPrompt.Length);
                BotStats.Add(
                    error != null ? timedOut ? BotStat.LlmTimeout : BotStat.LlmFailed :
                    cleaned == null ? BotStat.LlmFiltered : BotStat.LlmOk
                );
            }

            if (error != null)
            {
                OnRequestFailed(error);
            }
            else if (_failedSinceLastReply)
            {
                _failedSinceLastReply = false;
                logger.Information("LLM chat is answering again");
            }

            onReply(error != null ? null : cleaned, false);
        });
    }


    /// <summary>system, then each earlier exchange as user and assistant, then the new line.</summary>
    internal static List<object> Messages(string systemPrompt, BotChatHistory.Exchange[] history, string userLine)
    {
        var messages = new List<object>(2 + history.Length * 2) { new { role = "system", content = systemPrompt } };

        foreach (var x in history)
        {
            messages.Add(new { role = "user", content = x.Heard });
            messages.Add(new { role = "assistant", content = x.Said });
        }

        messages.Add(new { role = "user", content = userLine });
        return messages;
    }

    /// <summary>Game thread. Starts a back-off, unless one is already running (requests that
    /// were in flight when it started fail too, and must not log again).</summary>
    private static void OnRequestFailed(string error)
    {
        _failedSinceLastReply = true;

        if (BotConfig.LlmBackoffSeconds <= 0)
        {
            logger.Warning("LLM request failed: {Message}", error);
            return;
        }

        if (_backingOff && Core.TickCount - _backoffUntil < 0)
        {
            return;
        }

        _backingOff = true;
        _backoffUntil = Core.TickCount + BotConfig.LlmBackoffSeconds * 1000L;

        logger.Warning(
            "LLM request failed: {Message}. Bots use canned lines for {Seconds} s, then try again.",
            error,
            BotConfig.LlmBackoffSeconds
        );
    }

    // UO overhead text is short; very long lines scroll off and look wrong.
    private const int MaxReplyLength = 120;

    // Replies the model writes this long or longer are not chat lines; not worth cleaning.
    private const int MaxRawLength = 2000;

    // Whole words or phrases that give the game away (or mean the model refused): a reply
    // containing one is dropped for a canned line. shardfolk.llmBlockedWords adds more.
    private static readonly string[] BlockedWords = BuildBlockedWords();

    private static string[] BuildBlockedWords()
    {
        string[] builtIn =
        {
            "ai", "a.i.", "language model", "assistant", "chatbot", "bot", "bots", "npc", "roleplay",
            "role-play", "ooc", "as an", "i cannot", "i can't help", "openai"
        };

        var extra = BotConfig.LlmBlockedWords.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var all = new string[builtIn.Length + extra.Length];
        builtIn.CopyTo(all, 0);
        extra.CopyTo(all, builtIn.Length);
        return all;
    }

    // Talk about the reply instead of a reply: the model narrating whose part it plays or
    // announcing its answer ("Let me play Lacey's role:", "Sure, here's my response:").
    private static readonly string[] MetaPhrases =
    {
        "respond as", "responding as", "reply as", "replying as", "as yourself", "my response", "my reply",
        "the role of", "your role", "in character", "out of character"
    };

    /// <summary>
    /// True if the line talks about the reply instead of being one: a meta phrase, "play X's role",
    /// or a line ending in ':' (an announcement of text that never came). Any thread.
    /// </summary>
    public static bool IsMetaText(ReadOnlySpan<char> line)
    {
        line = line.Trim();

        if (line.EndsWith(':'))
        {
            return true;
        }

        // "play Lacey's role", not "the guild's role in town".
        var role = line.IndexOf("'s role", StringComparison.OrdinalIgnoreCase);

        if (role > 0 && BotChat.ContainsWord(line[..role], "play"))
        {
            return true;
        }

        foreach (var phrase in MetaPhrases)
        {
            if (BotChat.ContainsWord(line, phrase))
            {
                return true;
            }
        }

        return false;
    }

    // Deeds a reply may only talk about while the bot really does them. Whole words or phrases,
    // case ignored; curly apostrophes are straightened before the check. "Nice to meet you" and
    // "I followed the road" are not promises; "I'll be at the bank later" names no meeting and stays.
    private static readonly string[] FollowPromises =
    {
        "i'll follow", "i will follow", "follow me", "follow you", "following you", "i'll come", "i will come",
        "come with me", "coming with you", "lead the way", "i'll lead", "i will lead", "wait for me", "wait for you",
        "i'll wait", "i will wait"
    };

    private static readonly string[] OtherPromises =
    {
        "meet you at", "meet you by", "meet you in", "meet you there", "meet me at", "meet me by", "meet me in",
        "meet me there", "i'll sell you", "i will sell you", "i'll give you", "i will give you", "on my way",
        "let's go", "lets go", "let's head", "lets head"
    };

    /// <summary>
    /// True if <paramref name="line"/> promises a deed that <paramref name="check"/> does not allow:
    /// following, coming or waiting (unless <see cref="PromiseCheck.AllowFollow"/>), leading the way (unless
    /// <see cref="PromiseCheck.AllowLead"/>), meeting somewhere, selling, giving or fetching, heading off
    /// together. The wordings of leading, following and fetching are read by <see cref="BotPromises"/>.
    /// Pure string work, any thread.
    /// </summary>
    public static bool IsPromise(ReadOnlySpan<char> line, PromiseCheck check = PromiseCheck.All)
    {
        if (check == PromiseCheck.Off || line.IsEmpty)
        {
            return false;
        }

        Span<char> buffer = line.Length <= 256 ? stackalloc char[line.Length] : new char[line.Length];

        for (var i = 0; i < line.Length; i++)
        {
            buffer[i] = line[i] is '\u2018' or '\u2019' ? '\'' : line[i];
        }

        return BotChat.ContainsAnyWord(buffer, OtherPromises) ||
               check == PromiseCheck.All && BotChat.ContainsAnyWord(buffer, FollowPromises) ||
               BotPromises.Agrees(buffer, check == PromiseCheck.AllowFollow, check == PromiseCheck.AllowLead);
    }

    /// <summary>One chat line from model text (see Clean), or null. Pure string work, any thread.</summary>
    public static string CleanLine(string text) => Clean(text, null, null);

    /// <summary>
    /// As <see cref="CleanLine(string)"/>, also dropping narration about <paramref name="botName"/> or
    /// <paramref name="otherName"/> (either may be null). Pure string work, any thread.
    /// </summary>
    public static string CleanLine(string text, string botName, string otherName) => Clean(text, botName, otherName);

    /// <summary>
    /// Turns a model reply into one short chat line a UO player could have typed, or null
    /// (use a canned line). Keeps the first line; drops a "Name:" / "Name says:" prefix,
    /// *actions*, (asides), quotes, markdown and anything outside printable Latin-1 (emojis);
    /// drops first-person stage directions it starts or ends with ("I nod.", see
    /// <see cref="StripFirstPersonActions"/>), keeping only "quoted" speech when nothing else is left;
    /// of a narrated line (see <see cref="IsNarration"/>) keeps only its "quoted" speech, or rejects
    /// it when nothing is quoted; rejects AI talk, meta text about the reply, blocked words, links
    /// and code-like text; cuts long lines at a sentence end or a space. Pure string work: runs
    /// off the game thread.
    /// </summary>
    internal static string Clean(string text, string botName, string otherName, PromiseCheck promises = PromiseCheck.All)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (text.Length > MaxRawLength)
        {
            return Reject("too long", text);
        }

        var line = text.AsSpan().TrimStart();
        var newline = line.IndexOfAny('\r', '\n');

        if (newline >= 0)
        {
            line = line[..newline];
        }

        Span<char> buffer = stackalloc char[MaxRawLength];
        var length = 0;

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];

            // *waves* and (smiles): actions and asides, not speech. An unclosed one is just dropped.
            if (c is '*' or '(')
            {
                var close = line[(i + 1)..].IndexOf(c == '*' ? '*' : ')');

                if (close >= 0)
                {
                    i += close + 1;
                }

                continue;
            }

            c = c switch
            {
                '‘' or '’' => '\'',
                '“' or '”' => '"',
                '\t' => ' ',
                _ => c
            };

            // Markdown, and anything a UO client can't show (emojis are surrogate pairs, above 0xFF).
            if (c is '_' or '#' or '`' or ')' || c < 0x20 || c is > '~' and < ' ' || c > 'ÿ')
            {
                continue;
            }

            if (c == ' ' && (length == 0 || buffer[length - 1] == ' '))
            {
                continue;
            }

            buffer[length++] = c;
        }

        var spoken = StripSpeakerPrefix(buffer[..length].Trim());

        // A line quoted as a whole is the speech itself, not narration around a quote.
        if (spoken.Length >= 2 && spoken[0] == '"' && spoken[^1] == '"' && !spoken[1..^1].Contains('"'))
        {
            spoken = spoken[1..^1];
        }

        Span<char> quoted = stackalloc char[MaxRawLength];

        // "I turn toward the sound of my name." before or after the speech is a stage direction.
        var kept = StripFirstPersonActions(spoken);

        if (kept.IsEmpty && !spoken.Trim().IsEmpty)
        {
            var quotedLength = QuotedSpeech(spoken, quoted);

            if (quotedLength == 0)
            {
                return Reject("first-person action", text);
            }

            spoken = quoted[..quotedLength];
        }
        else if (kept.Length < spoken.Trim().Length)
        {
            logger.Debug("LLM reply: first-person action dropped, kept the speech: {Text}", text);
            spoken = kept;
        }

        if (IsNarration(spoken, botName, otherName))
        {
            var quotedLength = QuotedSpeech(spoken, quoted);

            if (quotedLength == 0)
            {
                return Reject("narration", text);
            }

            spoken = quoted[..quotedLength];
        }

        var result = StripQuotes(spoken);

        var letters = 0;

        for (var i = 0; i < result.Length && letters < 2; i++)
        {
            if (char.IsLetter(result[i]))
            {
                letters++;
            }
        }

        if (letters < 2)
        {
            return Reject("no words left", text);
        }

        if (result.IndexOfAny("<>{}[]") >= 0)
        {
            return Reject("brackets", text);
        }

        if (IsMetaText(result))
        {
            return Reject("meta text", text);
        }

        if (IsPromise(result, promises))
        {
            return Reject("promise", text);
        }

        if (result.Contains("http", StringComparison.OrdinalIgnoreCase) || result.Contains("www.", StringComparison.OrdinalIgnoreCase))
        {
            return Reject("link", text);
        }

        for (var i = 0; i < BlockedWords.Length; i++)
        {
            if (BotChat.ContainsWord(result, BlockedWords[i]))
            {
                return Reject($"blocked word '{BlockedWords[i]}'", text);
            }
        }

        if (result.Length > MaxReplyLength)
        {
            var window = result[..MaxReplyLength];
            var end = window.LastIndexOfAny(".!?");

            if (end >= 0)
            {
                result = window[..(end + 1)];
            }
            else
            {
                var space = window.LastIndexOf(' ');

                if (space <= 0)
                {
                    return Reject("one long word", text);
                }

                result = window[..space].TrimEnd(",;:- ");
            }
        }

        return new string(result);
    }

    // Body language and movement in third-person form: "<Name|He|She> nods ..." or a bare "Nods and ...".
    private static readonly string[] NarrationVerbs =
    {
        "nods", "smiles", "grins", "smirks", "shrugs", "chuckles", "laughs", "sighs", "winks", "waves", "bows",
        "frowns", "gestures", "motions", "beckons", "glances", "leans", "turns", "walks", "starts", "heads",
        "points", "raises", "scratches", "pats", "taps"
    };

    // ", gesturing for you to follow": a participle clause tacked onto a line.
    private static readonly string[] NarrationParticiples =
    {
        "gesturing", "nodding", "motioning", "beckoning", "smiling", "grinning", "pointing", "shrugging"
    };

    // What may follow a verb with no subject for the line to read as a stage direction ("Nods and
    // turns away.", "Waves at you."), so speech such as "Heads up!" or "Turns out he lied." is kept.
    private static readonly string[] BareVerbFollowers =
    {
        "and", "away", "toward", "towards", "back", "over", "off", "around", "at", "to", "his", "her", "their",
        "slightly", "politely", "warmly", "softly", "slowly"
    };

    /// <summary>
    /// True if the line describes what someone does instead of saying something: it starts with
    /// <paramref name="botName"/> or <paramref name="otherName"/> (full name or first word), He or She,
    /// followed by a body-language or movement verb ("Kaelen nods", "She points"); or starts with such
    /// a verb and no subject ("Nods and turns away."); or has a comma followed by a narration participle
    /// (", gesturing"). Past tense is not narration ("He waved at me earlier?" is kept). Names may be
    /// null. Any thread.
    /// </summary>
    public static bool IsNarration(ReadOnlySpan<char> line, string botName, string otherName)
    {
        line = line.Trim().TrimStart('"');

        if (StartsWithSubject(line, botName, out var rest) || StartsWithSubject(line, otherName, out rest) ||
            StartsWithWord(line, "he", out rest) || StartsWithWord(line, "she", out rest))
        {
            if (IsOneOf(NextWord(rest, out _), NarrationVerbs))
            {
                return true;
            }
        }
        else if (IsOneOf(NextWord(line, out rest), NarrationVerbs))
        {
            var after = rest.TrimStart(' ');

            if (after.IsEmpty || after[0] is '.' or ',' or '!' || IsOneOf(NextWord(after, out _), BareVerbFollowers))
            {
                return true;
            }
        }

        for (var comma = line.IndexOf(','); comma >= 0; comma = line.IndexOf(','))
        {
            line = line[(comma + 1)..];

            if (IsOneOf(NextWord(line, out _), NarrationParticiples))
            {
                return true;
            }
        }

        return false;
    }

    // Body language and movement in the first person, present tense: "I nod", "I turn toward ...".
    private static readonly string[] FirstPersonVerbs =
    {
        "nod", "smile", "grin", "smirk", "shrug", "chuckle", "laugh", "sigh", "wink", "wave", "bow", "frown",
        "gesture", "motion", "beckon", "glance", "lean", "turn", "walk", "step", "point", "raise", "scratch", "pat",
        "tap", "look", "tilt", "peer"
    };

    // One of these may stand between "I" and the verb ("I slowly turn around.").
    private static readonly string[] FirstPersonAdverbs = { "slowly", "quickly", "just", "softly", "simply", "gently" };

    // What may follow the verb for the sentence to read as a stage direction, so "I walk to Minoc",
    // "I turn 30", "I turn ore into ingots" and "I look forward to it" stay speech.
    private static readonly string[] FirstPersonFollowers =
    {
        "toward", "towards", "at", "back", "away", "around", "over", "closer", "slightly", "politely", "warmly",
        "softly", "slowly", "and", "my", "his", "her", "their", "your"
    };

    // Talk about a habit is speech about one's life, not a stage direction: "I look at prices every day".
    private static readonly string[] HabitWords = { "every", "always", "usually", "often", "sometimes", "each", "daily", "most", "never" };

    /// <summary>
    /// True if <paramref name="sentence"/> is a stage direction in the first person: "I", maybe one
    /// adverb ("slowly"), a present-tense body-language or movement verb ("nod", "turn", "glance"),
    /// then the sentence's end, a comma or a word such as "toward", "at", "closer" or "and"; and no
    /// word of habit ("every", "usually"). Past tense ("I nodded off") and a sentence that starts
    /// with a quote are speech. Any thread.
    /// </summary>
    public static bool IsFirstPersonAction(ReadOnlySpan<char> sentence)
    {
        sentence = sentence.Trim();

        if (!StartsWithWord(sentence, "i", out var rest))
        {
            return false;
        }

        var verb = NextWord(rest, out rest);

        if (IsOneOf(verb, FirstPersonAdverbs))
        {
            verb = NextWord(rest, out rest);
        }

        if (!IsOneOf(verb, FirstPersonVerbs))
        {
            return false;
        }

        var after = rest.TrimStart(' ');

        if (!after.IsEmpty && after[0] is not ('.' or ',' or '!' or '?') && !IsOneOf(NextWord(after, out _), FirstPersonFollowers))
        {
            return false;
        }

        return !BotChat.ContainsAnyWord(sentence, HabitWords);
    }

    /// <summary>
    /// <paramref name="line"/> without the first-person stage directions (see
    /// <see cref="IsFirstPersonAction"/>) it starts or ends with, as many sentences as there are;
    /// empty if nothing else is left. One between two spoken sentences stays. Any thread.
    /// </summary>
    public static ReadOnlySpan<char> StripFirstPersonActions(ReadOnlySpan<char> line)
    {
        line = line.Trim();

        while (!line.IsEmpty)
        {
            var end = SentenceEnd(line, 0);

            if (!IsFirstPersonAction(line[..end]))
            {
                break;
            }

            line = line[end..].TrimStart();
        }

        while (!line.IsEmpty)
        {
            var start = 0;

            for (var end = SentenceEnd(line, 0); end < line.Length; end = SentenceEnd(line, end))
            {
                start = end;
            }

            if (!IsFirstPersonAction(line[start..]))
            {
                break;
            }

            line = line[..start].TrimEnd();
        }

        return line;
    }

    /// <summary>
    /// The end (exclusive) of the sentence that starts at <paramref name="from"/>: after a run of
    /// . ! ? outside "quotes" that a space or the line's end follows; the line's length if none.
    /// </summary>
    private static int SentenceEnd(ReadOnlySpan<char> line, int from)
    {
        var quoted = false;

        for (var i = from; i < line.Length; i++)
        {
            var c = line[i];

            if (c == '"')
            {
                quoted = !quoted;
                continue;
            }

            if (quoted || c is not ('.' or '!' or '?'))
            {
                continue;
            }

            while (i + 1 < line.Length && line[i + 1] is '.' or '!' or '?')
            {
                i++;
            }

            if (i + 1 == line.Length || line[i + 1] == ' ')
            {
                return i + 1;
            }
        }

        return line.Length;
    }

    /// <summary>
    /// The closed "quoted" parts of <paramref name="line"/> that have letters in them, joined by spaces,
    /// written to <paramref name="into"/> (at least as long as the line); returns their length.
    /// </summary>
    private static int QuotedSpeech(ReadOnlySpan<char> line, Span<char> into)
    {
        var length = 0;

        while (true)
        {
            var open = line.IndexOf('"');

            if (open < 0)
            {
                break;
            }

            line = line[(open + 1)..];
            var close = line.IndexOf('"');

            if (close < 0)
            {
                break;
            }

            var part = line[..close].Trim();
            line = line[(close + 1)..];

            if (part.IndexOfAnyInRange('A', 'Z') < 0 && part.IndexOfAnyInRange('a', 'z') < 0)
            {
                continue;
            }

            if (length > 0)
            {
                into[length++] = ' ';
            }

            part.CopyTo(into[length..]);
            length += part.Length;
        }

        return length;
    }

    /// <summary>True if <paramref name="line"/> starts with <paramref name="name"/> or its first word; <paramref name="rest"/> is what follows.</summary>
    private static bool StartsWithSubject(ReadOnlySpan<char> line, string name, out ReadOnlySpan<char> rest)
    {
        rest = default;

        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var full = name.AsSpan().Trim();

        if (StartsWithWord(line, full, out rest))
        {
            return true;
        }

        var space = full.IndexOf(' ');
        return space > 0 && StartsWithWord(line, full[..space], out rest);
    }

    /// <summary>True if <paramref name="line"/> starts with the whole word <paramref name="word"/> (any case).</summary>
    private static bool StartsWithWord(ReadOnlySpan<char> line, ReadOnlySpan<char> word, out ReadOnlySpan<char> rest)
    {
        if (line.StartsWith(word, StringComparison.OrdinalIgnoreCase) &&
            (line.Length == word.Length || !char.IsLetterOrDigit(line[word.Length])))
        {
            rest = line[word.Length..];
            return true;
        }

        rest = default;
        return false;
    }

    /// <summary>The first run of letters after leading spaces; <paramref name="rest"/> is what follows it.</summary>
    private static ReadOnlySpan<char> NextWord(ReadOnlySpan<char> text, out ReadOnlySpan<char> rest)
    {
        text = text.TrimStart(' ');
        var end = 0;

        while (end < text.Length && char.IsLetter(text[end]))
        {
            end++;
        }

        rest = text[end..];
        return text[..end];
    }

    private static bool IsOneOf(ReadOnlySpan<char> word, string[] words)
    {
        if (word.IsEmpty)
        {
            return false;
        }

        foreach (var w in words)
        {
            if (word.Equals(w, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Drops "Name:", "Name says:" and the like (at most 3 words, no digits, so "at 10:30" stays).</summary>
    private static ReadOnlySpan<char> StripSpeakerPrefix(ReadOnlySpan<char> line)
    {
        var colon = line.IndexOf(':');

        if (colon <= 0 || (colon + 1 < line.Length && line[colon + 1] != ' '))
        {
            return line;
        }

        var prefix = line[..colon].Trim();
        var words = prefix.IsEmpty ? 0 : prefix.Count(' ') + 1;
        var maxWords = prefix.EndsWith(" says", StringComparison.OrdinalIgnoreCase) ? 4 : 3;

        if (words == 0 || words > maxWords || prefix.IndexOfAnyInRange('0', '9') >= 0)
        {
            return line;
        }

        return line[(colon + 1)..].Trim();
    }

    private static ReadOnlySpan<char> StripQuotes(ReadOnlySpan<char> line) => line.Trim().Trim('"').Trim();

    private static string Reject(string reason, string text)
    {
        logger.Debug("LLM reply rejected ({Reason}): {Text}", reason, text);
        return null;
    }
}
