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
the add-ons off instead, on the `[Bots` panel's [Modules](staff-panel.md#modules) page or with
`[BotModules <name> off` (saved as `shardfolk.<name>.enabled`, used from the next restart):
deleting files inside a submodule leaves it modified in every `git status`.
Apply the bot death patch (see [Bot death patch](../patches/README.md#bot-death-patch); without it a bot that dies is deleted)
and the bot resurrection patch (see [Bot resurrection patch](../patches/README.md#bot-resurrection-patch); without it
players cannot resurrect bots), then build and start the server. From the ModernUO root:

```sh
git apply Projects/UOContent/Custom/Shardfolk/patches/modernuo-bot-death.patch
git apply Projects/UOContent/Custom/Shardfolk/patches/modernuo-bot-resurrect.patch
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
README (in its folder) asks for, and rebuild. Each add-on can be switched off, without removing
its files, on the `[Bots` panel's [Modules](staff-panel.md#modules) page (Administrator; takes
effect at the next restart).

For core + `Shardfolk.Parties`, from the ModernUO root, apply the core's patches and the party invite patch:

```sh
git apply Projects/UOContent/Custom/Shardfolk/patches/modernuo-bot-death.patch
git apply Projects/UOContent/Custom/Shardfolk/patches/modernuo-bot-resurrect.patch
git apply Projects/UOContent/Custom/Shardfolk/patches/modernuo-party-invite.patch
dotnet build Projects/Application/Application.csproj -c Release
```

The start-up log then shows `Shardfolk: add-on Shardfolk.Parties loaded`.

`Shardfolk.Social` needs no patch: keep its folder and rebuild. Its optional SQLite storage
needs one package in the shard's own project file (see [Shardfolk.Social, Storage](../Shardfolk.Social/README.md#storage)).

`Shardfolk.Market` and `Shardfolk.Mind` need no patch either: keep their folders and rebuild.

`Shardfolk.PvP` needs no patch, but is off by default: keep its folder and rebuild, then as an
Administrator run `[BotModules pvp on`, restart, and switch it on per facet with `[BotPvp <facet> on`
(see [Shardfolk.PvP, Switching it on](../Shardfolk.PvP/README.md#switching-it-on)).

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

## Bot houses

From AOS on, ModernUO condemns a house whose owner has no account, and bots have none. So
Shardfolk sets `RestrictDecay` on every house a bot owns, when the bot places it and at every
start-up, and the house never decays. Start-up logs how many:
`Shardfolk: protected N bot houses, rescued goods from M`. M counts houses that were already
due to fall when the server started: those still fall, but the stock and takings of the bot's
vendor and the contents of the moving crate go to the bot's bank first.

Bots name their houses, at the same two moments, if the sign has no name yet: after
themselves ("Briar's Rest", "Halloran Lodge"), a made-up name ("The Oak Hearth"), or, for
crafters and merchants, mostly after their trade ("Elin's Forge"). A bot's choice is always the
same, and a house that has a name, from whoever, is never renamed, also when its bot is.

Limits:

- A bot's house given to a player stays decay-proof until a Game Master sets `RestrictDecay`
  to `False` on the house sign (`[props`). The same goes for a house that outlives the module.
- `RestrictDecay` turned off on a house a bot still owns is turned on again at the next restart.
- A Game Master who deletes a bot's house deletes its moving crate with it, and the vendor's
  stock drops on the ground: only a decayed house's goods are rescued.

## Uninstall

Bot bodies are ordinary `PlayerMobile`s and everything they carry is standard ModernUO
items, so a save without the module still loads. Bodies left behind, though, stand still
forever as characters with no account, so remove them first.

1. **Run `[BotUninstall`** (Administrator), with the server running. It reports what it
   would delete: bots per facet (dormant, logged-out and dead bots included, a logged-out
   bot on the facet it left), orphan bodies (bot bodies with no profile), `[BotRoads route`
   markers, and every bot that owns a house (builders place them, and with `Shardfolk.Market`
   crafters and merchants buy one for their shop), with the house's location and facet. Check the report, then within 2 minutes run
   **`[BotUninstall confirm`**. It stops every bot, deletes every bot's body and profile,
   the orphan bodies and the markers, sets `shardfolk.enabled` to `false` in
   `modernuo.json` (copied to `Backups/Shardfolk/` first), stops any bot from being
   created for the rest of the run, and saves the world, so the bodies and `bots.json` are
   written together.

   Or use the **Uninstall** section on the `[Bots` panel's Admin page: **Survey** is the
   report and **Uninstall** (with **Yes**) the confirm, under the same rules (see
   [Staff panel](staff-panel.md#admin-administrators-only)).

   A bot that owns a house is kept, so its house keeps its owner: deal with those houses
   first (transfer or demolish them), then run `[BotUninstall` again. Or add `houses`
   (`[BotUninstall houses`, then `[BotUninstall confirm houses`) to delete them too, which
   leaves each of their houses without an owner. A kept bot stays in `bots.json` and, after
   a restart with the module disabled, stands still like any body left behind. It loses its
   [skill title](jobs.md#skill-titles); a title given by staff stays.
2. **Stop the server.**
3. **Reverse the patches** before removing the folder: the patched ModernUO files call
   into the module and do not build without it. From the ModernUO root (skip any you never applied):

   ```sh
   git apply -R Projects/UOContent/Custom/Shardfolk/patches/modernuo-party-invite.patch
   git apply -R Projects/UOContent/Custom/Shardfolk/patches/modernuo-bot-resurrect.patch
   git apply -R Projects/UOContent/Custom/Shardfolk/patches/modernuo-bot-death.patch
   ```

   If a patch no longer reverses cleanly (ModernUO changed those lines since), undo the
   changes by hand: the [Bot death patch](../patches/README.md#bot-death-patch), [Bot resurrection patch](../patches/README.md#bot-resurrection-patch) and [Party invite patch](../patches/README.md#party-invite-patch) sections list them.
4. **Remove the module**: `git submodule deinit -f Projects/UOContent/Custom/Shardfolk`
   and `git rm -f Projects/UOContent/Custom/Shardfolk` (or delete the folder if you
   copied it in).
5. **Remove your shard's own extras**, if it has any: a shard may have added things
   outside the module folder that refer to it, such as Shardfolk tests copied into its
   test project, or the `Shardfolk.Social` SQLite block (`SHARDFOLK_SQLITE`,
   `Microsoft.Data.Sqlite`) in `Projects/UOContent/UOContent.csproj`. Remove them too, or
   they fail the build or stay behind.
6. **Remove its data**, if you do not want to keep it: `Distribution/Data/Shardfolk/`,
   `Distribution/Backups/Shardfolk/`, and the `shardfolk.*` keys in
   `Distribution/Configuration/modernuo.json`.
7. Rebuild and start the server.

**The world save.** The only Shardfolk type that can reach a world save is the
`[BotRoads route` marker, which deletes itself after 60 seconds. `[BotUninstall confirm`
deletes any that exist. Otherwise, wait a minute after a route test before the last save;
if one is still in the save, ModernUO stops at load and asks on the console whether to
delete all `RoadMarker`s: answer `y`.

The `Shardfolk` folder in the save (copies of the bots' files, see
[In the world save](data-files.md#in-the-world-save)) is harmless: ModernUO does not read it, and it is
gone with the first world save made without the module. Older backups and archives keep theirs.

**Without `[BotUninstall`** (an older version, or a read-only `bots.json`, which it
refuses), delete the bots by hand before step 2: stand on each facet that has bots (not
only those in `shardfolk.facets`: bots can still stand on a facet since removed from the
list) and run `[BotDeleteFacet confirm`, which deletes
every bot on the facet you stand on, active or idle. Then run `[BotOrphans`: it should list
nothing. If it lists bodies, go to each location it gives and remove the body with
ModernUO's `[Delete` command (`[BotOrphans delete` refuses once no bots are left, as a
guard against a lost `bots.json`; from 2.9.0, `[BotOrphans delete force` deletes them). Deleting a bot that owns a house leaves the house
without an owner. Then `[save`, and set `shardfolk.enabled` to `false` by hand.

If no bots were deleted before the module was removed, the bodies are still in the save.
With the module gone they are plain characters with no account that never move; delete
them with `[Delete`, or put the module back (with its `bots.json`), run `[BotUninstall`,
and uninstall again.
