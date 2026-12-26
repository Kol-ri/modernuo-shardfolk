# Chat and LLM

## Chat

At most one bot answers each line a player says aloud, chosen among the bots in `hearingRange` that are alive and off their `replyCooldownSeconds`:

1. A bot named in the line, by full or first name as a whole word ("Bob" names Bob Ironhand; "thanks" does not name Hank). If several are named, the nearest answers.
   A first name that is also a common word (a built-in list of about 75: Will, Rose, Mark, Grace, Willow, Rowan, Sable, Finn, ...) names a bot only when the line speaks to it: the line is just the name, or the name is followed by `,` `:` `!` or `?`, or comes after a greeting (hi, hai, hiya, hello, hail, ...), thanks or farewell word or `@` ("Will", "hail Will", "Will, ore?", "thanks Will"; not "I will go", "Will you sell" or "I know what I will."). The full name ("Will Cooper") names it anywhere.
   If the line names only someone in range who can't answer (a player, a dormant bot, a bot on its reply cooldown), no bot answers it.
2. Otherwise the bot this player is talking with: the one that answered them within `chatFollowUpSeconds`. While that bot is in range and alive but still thinking up or typing its last answer, no other bot answers.
3. Otherwise, unless a bot answered such a line from this player within `chatAmbientCooldownSeconds`, the first bot in random order that passes its Chattiness roll.

The words of a dead player's ghost reach only the bots that can see it (a ghost in war mode shows itself). Orders to party companions are not chat and are not affected.

A bot a player talks to (by name, or as their conversation partner) stops its errand: it stops walking or working, faces the player and waits until `chatHoldSeconds` after their last line, or until they walk out of `hearingRange`, then carries on with its plan where it stopped. Any bot answering a line also waits until it has said its answer. Never while it fights or flees, is under an add-on's control (a party companion), or is following that player as their companion. `chatHoldSeconds` 0 turns this off.

LLM replies are cleaned before a bot says them: only the first line; no "Name:" prefix, *actions*, (asides), quotes, markdown or emojis; cut at the end of a sentence or word to fit 120 characters. A reply that narrates instead of speaking (it starts with the bot's or the other speaker's name, He or She, followed by a body-language or movement verb such as "nods", "smiles", "walks" or "points"; starts with such a verb and no subject, as in "Nods and turns away."; or has a clause like ", gesturing ...") keeps only its "quoted" speech, and is dropped if nothing is quoted; the prompt also asks for spoken words only. A stage direction in the first person at the start or end of a reply ("I turn toward the sound of my name.", "I nod.", "I lean closer.": "I" and a present-tense body-language or movement verb, then the sentence's end or a word such as "toward", "at", "closer" or "and") is cut and the rest said; a reply that is nothing else keeps only its "quoted" speech, or is dropped. Talk about a habit ("I look at prices every day"), past tense and other uses of those verbs ("I turn 30 next week", "I walk to Minoc", "I look forward to it") are speech and stay. A reply that talks like an AI, talks about the reply instead of giving one ("respond as", "my response", "play Lacey's role", a line ending in ":"), contains a blocked word (built-in list plus `llmBlockedWords`), a link or brackets, or repeats the player's line is dropped. So is a reply that promises a deed the bot will not do ("I'll follow you", "follow me", "meet you at the bank", "I'll sell you", "I'll give you", "on my way", "wait for me", "let's go"): bots only act on real commands (a Parties companion's orders, a Market trade), and for those the add-on phrases the line itself. Agreeing to lead, follow, wait or fetch is caught however it is worded ("yes, yes, I can show you the way", "happy to take you there", "shall I walk you over?"); a refusal ("I can't take you") or talk of someone else ("the guard can show you the way") is not. A party companion may still talk about following, coming and waiting to its own master, and a bot that is following, waiting for or leading a player on request may talk about that to them; this is checked again when the reply arrives. After a dropped promise, and for any request line ("follow me", "sell me ...") with no usable reply, the bot says a polite no ("not today", "maybe another time"), never a yes. An add-on may also drop a reply it knows to be false, for the same polite no (`Shardfolk.Market`: a claim to have goods the bot has none of to sell, such as "I have some boards for sale"). Whenever there is no usable reply, the bot says a canned line that fits the line it heard (a greeting, thanks, a farewell, trade talk or a question). Rejected replies are logged at Debug level. Party chat (the Parties add-on) keeps its own rules: a companion answers when named or whispered to.

With `Shardfolk.Mind`, a line that asks a bot to do something ("Bob, wait here", "take me to the
bank") is not chat: rules read it, the bot does it or refuses, and its answer is canned (see
[Requests](../Shardfolk.Mind/README.md#requests-words-become-deeds)). While a bot follows or leads
a player, its LLM replies to them may talk about that. A bot a player sent away does not greet them,
and answers them only when named, for 30 minutes.

With `Shardfolk.Mind`, questions about the world ("which dungeon suits me?", "who sells boards?", "any
news?") are answered from what the server knows, never by the LLM (see
[Questions](../Shardfolk.Mind/README.md#questions-about-the-world)), and a player's emote ("\*bows\*") is
answered with an emote or not at all (see
[Noticing players](../Shardfolk.Mind/README.md#noticing-players)). When a bot remarks on a player or asks
them something, that player is talking with it: their next line goes to it as chat, and its LLM reply knows
what it said ("Lacey is standing nearby." stands in for the line it was not answering).

A where-question ("where", "how do I get to", "how do I find", "way to", "directions to") naming a
place on the speaker's facet (a waypoint label, or a town or dungeon region name; the longest
match wins) gets an instant canned answer from the bot the rules above pick, without the LLM:
"Minoc bank? North-east, a fair walk, about 300 paces." (close by up to 15 tiles, a short walk up
to 60, a fair walk up to 400, a long walk up to 900, then "a very long way, better by moongate or
recall"; paces are tiles, rounded). A waypoint marked dangerous adds a warning. If no bot is
picked by those rules, the nearest bot within 8 tiles of the speaker answers it. An unknown place
falls through to the normal reply. Turn it off with `whereAnswers`.

The LLM's system prompt puts the stable parts first, so the LLM server can reuse its cached prefix:
`llmWorldNote`, the reply rules, the bot's persona and trade; then one line of context (time of day
on the `rhythmTimeZone` clock, town (else region) and nearest named waypoint, what it is doing, one thing it
sells and one it wants, its latest death) and its memory notes ("Talked with X." notes merged into
one list; `bots.json` is unchanged; a bot's memory keeps each note once, a repeat moving to the newest
place, and repeats saved by an earlier version are merged once at start-up), then any add-on's line about the
speaker (`Shardfolk.Social`). An add-on may also add stable lines right after the persona and trade
(`Shardfolk.Mind`: "Your manner: grumpy, curt, cautious.").
The whole prompt stays under about 350 tokens (1,400 characters), dropping the add-on lines about
the speaker first (piece by piece), then the oldest memory notes, and the stable add-on lines last.
The last `llmHistoryLines` exchanges with the same speaker go along as chat messages, where-answers
included. `[BotStats` shows the average reply time and prompt length.

## Rumours

What happens on the shard is news (`BotNews`): a bot died or was murdered, a player was murdered by a bot known
as a killer, a place became dangerous, a bot opened its first shop, a strong creature fell near a bot, a bot
reached a great goal. A bot does not know all of it: it knows what it saw and what other bots told it. All of
it is real, nothing is made up and no LLM is asked. It is talk only: a rumour never changes where a bot goes,
what it fights or buys, its prices, or what it thinks of a player.

**Who knows it first.** The bot it is about, and at most 10 living bots within 14 tiles that could see it. A
place marked dangerous is known to the bot whose death marked it. A bot that murdered somebody never tells of
it, and a murder nobody saw stays untold. A bot holds 8 rumours; the oldest goes.

**How it travels.** When a bot ends a walk where bots gather (a hangout, a banker or shop, a dungeon entrance,
a mine, a tree, a forge), it swaps news with one bot standing within 6 tiles: each tells the other at most one
thing it does not know, the newest first. At most one swap per bot a minute, and never in a fight, on the run, dead,
logged out or under an add-on's control. This goes on whether a player is near or not. A chat between two
bots in front of a player (`Shardfolk.Social`) passes news on too, once it is said. A piece of news
stops after `rumourTellings` tellings, or `rumourHours` hours after it happened. Time in which all bots are paused
(`pauseWhenEmpty`) does not count.

**How it sounds.** A bot that saw it, or heard it from one that did, tells it in full: "Bob Hale was killed by
an ogre at the old mine". From the second telling on the names and the killer are gone and the kind and the place are
left: "somebody was killed at the old mine". "Any news?" gets the nearest of the last 15 minutes, else the newest,
never about the bot itself, and the bot says how it knows ("i saw it myself: ...", "Ann told me ..."). "Take me
there" leads to the place, also after a vague rumour.

**Players' names.** A rumour told in full names the player in it: one a killer bot murdered, one who killed a
bot, one who brought down a strong creature, also with a pet. It is the name others saw at that moment, so
Incognito and disguises hold. Staff, and players who were hidden when it happened, are "a player". A player who asks and
is in the news hears "you", unless they go by another name now. `rumourPlayerNames` off: always "a player".

**Warnings are not rumours.** Every bot knows at once which waypoints are marked dangerous and where somebody was
murdered in the last hour: "is Shame safe?" and "where is Shame?" are answered as before.

News and rumours are saved with the world in `rumours.json` (see [Data files](data-files.md)). `[BotRumours`
shows what is going round and how far, `[BotRumours <bot>` what one bot knows, `[BotWatch` each telling, and
`[BotStats` how many news items, swaps and bots that know something. With `rumours` off every bot
knows all the news of its facet at once, no player is named and nothing is saved.

## Setting up an LLM

LLM replies are optional: without an LLM server, bots answer with canned lines.

- **Server.** [KoboldCpp](https://github.com/LostRuins/koboldcpp), or any server with an
  OpenAI-compatible `/v1/chat/completions` endpoint. KoboldCpp answers one request at a time.
- **Settings.** The `llm*` keys (address, model, API key, reply length, timeout, requests in
  flight, world note, history, blocked words) are listed under
  [Chat and LLM](settings.md#chat-and-llm) in the settings. From inside Docker, `llmBaseUrl`
  needs the host's LAN IP or the container name, not 127.0.0.1.
- **Switching it on and off.** `[BotLlm` shows the LLM chat state and any back-off;
  `[BotLlm on|off` overrides `llmEnabled` until restart, and `on` also ends a back-off (see
  [GM commands](commands.md)).
- **Back-off.** After a failed request (no server, timeout, HTTP error, bad reply), bots send
  none for `llmBackoffSeconds` and use canned lines. The log has one warning per back-off and
  one line when the server answers again.
- **Staff panel.** An Owner can change the LLM connection in the `[Bots` panel's Admin page,
  test it before saving, and save it to `modernuo.json`; Administrators see it read-only (see
  [Staff panel, Admin](staff-panel.md#admin-administrators-only)).


## LLM timing for add-on lines (Shardfolk.Market)

With `Shardfolk.Market`, a bot's trade offer waits `shardfolk.market.llmWaitSeconds` (default 4)
for the LLM to put the offer in the bot's own words, then says the canned line. The market
always decides the item, count and price; the LLM's wording is used only if it keeps exactly
those numbers. When every LLM slot is busy, the canned line is said at once, without waiting.

A slow or one-at-a-time LLM server (for example KoboldCpp on a CPU, about 5-10 s for a short
reply with a bot's full system prompt) almost never answers within 4 s, so offers stay canned.
Raise `llmWaitSeconds` to about 10-12 for it, at the cost of a pause before each offer. The
30 s in which a player can say "deal" start only once the offer is said, so the pause does not
shorten them.

To check:

- `[BotMarket test <bot name>` asks the LLM for a sample offer with no time limit and shows its
  line, how long it took, and whether a real offer would use it (or the canned line, and why).
- With `shardfolk.market.log` on (or `[BotMarket log on` until restart), the log has one
  `Shardfolk.Market line:` entry per line a bot says: `llm`, or `canned (reason: timeout)` when
  the wait is too short (followed by "LLM answered after N ms, too late"), or another reason
  (`busy`, `llm off`, `missing gold`, ...).

See [Shardfolk.Market](../Shardfolk.Market/README.md#trading-with-players).
