# Chat and LLM

## Chat

At most one bot answers each line a player says aloud, chosen among the bots in `hearingRange` that are alive and off their `replyCooldownSeconds`:

1. A bot named in the line, by full or first name as a whole word ("Bob" names Bob Ironhand; "thanks" does not name Hank). If several are named, the nearest answers.
   A first name that is also a common word (a built-in list of about 65: Will, Rose, Mark, Grace, Willow, Rowan, Sable, Finn, ...) names a bot only when the line speaks to it: the line is just the name, or the name is followed by `,` `:` `!` or `?`, or comes after a greeting (hi, hai, hiya, hello, hail, ...), thanks or farewell word or `@` ("Will", "hail Will", "Will, ore?", "thanks Will"; not "I will go", "Will you sell" or "I know what I will."). The full name ("Will Cooper") names it anywhere.
   If the line names only someone in range who can't answer (a player, a dormant bot, a bot on its reply cooldown), no bot answers it.
2. Otherwise the bot this player is talking with: the one that answered them within `chatFollowUpSeconds`.
3. Otherwise, unless a bot answered such a line from this player within `chatAmbientCooldownSeconds`, the first bot in random order that passes its Chattiness roll.

LLM replies are cleaned before a bot says them: only the first line; no "Name:" prefix, *actions*, (asides), quotes, markdown or emojis; cut at the end of a sentence or word to fit 120 characters. A reply that talks like an AI, contains a blocked word (built-in list plus `llmBlockedWords`), a link or brackets, or repeats the player's line is dropped. Whenever there is no usable reply, the bot says a canned line that fits the line it heard (a greeting, thanks, a farewell, trade talk or a question). Rejected replies are logged at Debug level. Party chat (the Parties add-on) keeps its own rules: a companion answers when named or whispered to.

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
on the `rhythmTimeZone` clock, region and nearest named waypoint, what it is doing, one thing it
sells and one it wants, its latest death) and its memory notes ("Talked with X." notes merged into
one list; `bots.json` is unchanged), then any add-on's line about the speaker (`Shardfolk.Social`).
The whole prompt stays under about 350 tokens (1,400 characters), dropping the add-on lines first
(piece by piece), then the oldest memory notes. The last `llmHistoryLines` exchanges with the
same speaker go along as chat messages, where-answers included. `[BotStats` shows the average
reply time and prompt length.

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

