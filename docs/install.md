# Install

Everything goes under `Projects/UOContent/` so it compiles into `UOContent.dll`. The
usual place is `Projects/UOContent/Custom/Shardfolk`.

## Core only

```sh
# As a git submodule (recommended)
git submodule add -b main https://github.com/Kol-ri/modernuo-shardfolk Projects/UOContent/Custom/Shardfolk
# or copy the repository there, keeping only the Shardfolk/ folder
```

An add-on folder that is not there is not compiled. With a copy, leave out the
`Shardfolk.*` add-on folders you do not want. With a submodule, keep the folders and switch
the add-ons off instead (`shardfolk.parties.enabled` and `shardfolk.social.enabled` set to
`false`): deleting files inside a submodule leaves it modified in every `git status`.
Apply the bot death patch (see [Bot death patch](../patches/README.md#bot-death-patch); without it a bot that dies is deleted),
then build and start the server. From the ModernUO root:

```sh
git apply Projects/UOContent/Custom/Shardfolk/patches/modernuo-bot-death.patch
dotnet build Projects/Application/Application.csproj -c Release
cd Distribution && dotnet ModernUO.dll
```

The patches change ModernUO's own files, so they are part of the shard's code, not the
module: commit them with the shard and make sure every server that runs this module
(e.g. a live shard you publish to) gets the same patched files. Each patch calls into the
core, so a patched ModernUO needs the module present; to remove the module, reverse the
patches first (`git apply -R ...`).

## Core + add-ons

Keep the add-on folders next to `Shardfolk/`, apply any ModernUO patch the add-on's
README (in its folder) asks for, and rebuild. Each add-on has an `enabled` setting, so you can
turn it off without removing its files.

For core + `Shardfolk.Parties`, from the ModernUO root, apply both patches:

```sh
git apply Projects/UOContent/Custom/Shardfolk/patches/modernuo-bot-death.patch
git apply Projects/UOContent/Custom/Shardfolk/patches/modernuo-party-invite.patch
dotnet build Projects/Application/Application.csproj -c Release
```

The start-up log then shows `Shardfolk: add-on Shardfolk.Parties loaded`.

`Shardfolk.Social` needs no patch: keep its folder and rebuild. Its optional SQLite storage
needs one package in the shard's own project file (see [Shardfolk.Social, Storage](../Shardfolk.Social/README.md#storage)).

## First run

1. Log in with an Administrator (or higher) account: `[BotAutoWaypoints` needs it, the
   other commands here need GameMaster. On a new shard, generate the world first (see
   [Quick start](../README.md#quick-start), step 1; Developer access): `[BotAutoWaypoints` builds from the NPCs and
   forges in it.
2. `[BotAutoWaypoints` (Administrator) creates Hangout, Forge, Mine, Tree and Dungeon waypoints
   on each facet in `shardfolk.facets`, from that facet's own world. A shard set up before
   Tree waypoints existed runs `[BotAutoWaypoints trees` once to add only those.
3. On each facet, `[BotAddTownSpawns` adds a spawn point at every town.
4. `[BotPopulate 20` creates bots, or set `shardfolk.autoPopulateTarget` (one total) or
   `shardfolk.autoPopulateFacets` (a target per facet) to keep a population topped up at
   start-up.
5. `[BotCheckWaypoints` reports waypoints bots cannot use (and why); `[BotCheckWaypoints fix` removes
   or narrows them. It judges the place, not the moment: people standing there do not count.

## Uninstall

The module adds no types to the world save: bot bodies are ordinary `PlayerMobile`s and
everything they carry is standard ModernUO items, so the save still loads without the
module. Bodies left behind, though, stand still forever as characters with no account, so
remove them first.

1. **Delete the bots**, with the server running: on each facet in `shardfolk.facets`,
   `[BotDeleteFacet confirm` (it deletes every bot on the facet you stand on, active or
   idle). Then run `[BotOrphans`: it should list nothing. If it lists bodies, go to each
   location it gives and remove the body with ModernUO's `[Delete` command
   (`[BotOrphans delete` refuses once no bots are left, as a guard against a lost
   `bots.json`). Deleting a bot that owns a house (builders place them) leaves the house
   without an owner, so deal with those houses first if you want to keep them. Then
   `[save`.
2. **Stop the server.**
3. **Revert both patches** before removing the folder: the patched ModernUO files call
   into the module and do not build without it. From the ModernUO root:

   ```sh
   git apply -R Projects/UOContent/Custom/Shardfolk/patches/modernuo-party-invite.patch
   git apply -R Projects/UOContent/Custom/Shardfolk/patches/modernuo-bot-death.patch
   ```

   If a patch no longer reverses cleanly (ModernUO changed those lines since), undo the
   changes by hand: the [Bot death patch](../patches/README.md#bot-death-patch) and [Party invite patch](../patches/README.md#party-invite-patch) sections list them.
4. **Remove the module**: `git submodule deinit -f Projects/UOContent/Custom/Shardfolk`
   and `git rm -f Projects/UOContent/Custom/Shardfolk` (or delete the folder if you
   copied it in).
5. **Remove its data**, if you do not want to keep it: `Distribution/Data/Shardfolk/`,
   `Distribution/Backups/Shardfolk/`, and the `shardfolk.*` keys in
   `Distribution/Configuration/modernuo.json`.
6. Rebuild and start the server.

If you skipped step 1, the bodies are still in the save. With the module gone they are
plain characters with no account that never move; delete them with `[Delete`, or put the
module back (with its `bots.json`), do step 1, and uninstall again.
