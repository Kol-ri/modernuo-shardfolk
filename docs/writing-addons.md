# Writing add-ons

The core never references an add-on. An add-on implements `IBotAddon`
(`Shardfolk/BotAddons.cs`) and registers itself from its `Configure()`. That interface
lets it take a bot's think tick, see player speech first, drive a bot with
`BotBrain.TakeControl`/`ReleaseControl`, react to a bot being removed, add text to
`[BotList` and `[BotStats`, add a line about the speaker to the LLM prompt (`PromptExtra`,
inside the prompt's size cap and trimmed first), hear each answer (`OnAnswered`), supply a
greeting, and take over per-player notes (`KeepsPlayerNotes`: the core then stops writing
"Talked with X." into a bot's memory). `BotEvents` tells add-ons about purchases, party
changes (raised by the add-on that runs parties), fights and deaths, so add-ons never name
each other. Deleting an add-on's folder removes it completely.

The add-ons that ship with the module are listed in the [Parts](../README.md#parts) table.
