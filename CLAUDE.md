# modernuo-shardfolk

Shardfolk: a player-bot module for ModernUO. It has no project file of its own: it is compiled as part
of `UOContent.dll` from inside a ModernUO checkout, usually as the git submodule at
`Projects/UOContent/Custom/Shardfolk`. Build, run and test it from that checkout, and
follow ModernUO's own `CLAUDE.md` and `dev-docs/` (code standards, threading model) for
everything in it. A shard's `CLAUDE.md` may add its own rules on how it runs and publishes.

## Structure rules

- `Shardfolk/` is the core and must build and run with no add-on present. It never names
  an add-on type; add-ons reach it only through `IBotAddon` / `BotAddons` and the public
  members of `BotBrain` and `BotManager`.
- Each add-on lives in its own `Shardfolk.<Name>/` folder, depends only on the core,
  registers from its own `Configure()`, and has a `shardfolk.<name>.enabled` setting.
- No shard-specific values in code: every tunable is read from `modernuo.json`
  (`shardfolk.*`, `shardfolk.<addon>.*`) with a generic default, and is listed in
  `docs/settings.md` (add-on settings in the add-on's own `README.md`). Read settings
  with `ServerConfiguration.GetSetting` (never `GetOrUpdateSetting`, which writes defaults
  into the shard's config). Where a facet is needed and none is known, use
  `BotConfig.DefaultFacet`, never a hard-coded map.
- Changes to ModernUO's own files ship as `patches/*.patch`, with a section in
  `patches/README.md` saying what each one changes and how to reverse it.
- Keep the docs in step: new settings go in `docs/settings.md` or the add-on README,
  commands in `docs/commands.md`, add-ons in `README.md`'s Parts table, `IBotAddon` members,
  events and core hooks in `docs/writing-addons.md`.

## Never commit runtime data

Nothing a running shard writes belongs in this repository: `bots.json` and its copies
(`bots.json.bak`, `bots.json.tmp`, `bots.json.broken-*`, `bots.json.mismatch-*`), a world save's
`manifest.json`, profile snapshots, `mismatch-*` folders and the
`modernuo.json` copies the panel makes (`Backups/Shardfolk/`), `spawnpoints.json`, `waypoints.json`, road graphs (`roads-<facet>.bin`), the social memory (`social.json`, `social.db` and their copies), the market history (`market.json` and its copies), the rumours (`rumours.json` and its copies: they hold players' names), rename lists (`renames-<date>.txt`), world saves, logs and
`modernuo.json`. They describe one shard's world, and the defaults in code must work without
them.

## Branch workflow

- `main` = stable (what shards run). `dev` = tested work. `feature/<name>` = one branch
  per new feature, created from `dev`.
- **Never force-push, and never delete `main` or `dev`**, locally or on `origin`. Shards
  point at commits on these branches; rewriting them strands those pointers. If a force
  push ever seems necessary, stop and ask first.
- Work on a `feature/<name>` branch. Test it on a dev shard by checking that branch out in
  the shard's submodule, then merge it into `dev` (`--no-ff`) and delete the branch. Every
  merged feature branch adds a line under `## Unreleased` in `CHANGELOG.md` as part of its
  merge.
- `main` only moves at a release, and only as a fast-forward to `dev`
  (`git push origin origin/dev:main`), so `main` always names a released commit.

## Committing from a shard

The module is committed and pushed **first**, the shard second:

1. In the submodule (`Projects/UOContent/Custom/Shardfolk`): commit on the module branch
   and `git push origin <branch>`.
2. In the shard: `git add Projects/UOContent/Custom/Shardfolk` (the submodule pointer)
   and commit.

A shard commit must never point at a module commit that has not been pushed, or other
checkouts of that shard cannot fetch it.

## Versions and releases

Versions are `vMAJOR.MINOR.PATCH`:

- **PATCH**: fixes only.
- **MINOR**: new features, settings or commands; existing shards keep working unchanged.
- **MAJOR**: existing shards must change their config, or something was removed or renamed.

The version lives in `Shardfolk/BotVersion.cs` (`BotVersion.Version`), in the newest
version heading of `CHANGELOG.md`, and in the annotated tag `vX.Y.Z` on `main`. The server
logs `Shardfolk X.Y.Z loaded` at start-up and `[BotList` shows it.

A release:

1. **Version.** Propose the next number from the `## Unreleased` entries, with the reason
   (fixes only / new features / breaking), and wait for the maintainer to confirm it.
2. **Release commit on `dev`.** Set `BotVersion.Version`, rename `## Unreleased` to
   `## vX.Y.Z (YYYY-MM-DD)`, add a fresh empty `## Unreleased` above it, commit as
   `Release vX.Y.Z`, and push `dev`.
3. **Check it runs**: rebuild a shard on that commit and check its log shows
   `Shardfolk X.Y.Z loaded`.
4. **Move `main`**: `git push origin origin/dev:main`. If it is rejected, stop and ask:
   never force it.
5. **Tag**, once the release is confirmed running: an annotated tag `vX.Y.Z` on `main`
   whose message is `Shardfolk X.Y.Z` followed by that version's `CHANGELOG.md` entries;
   push it (`git push origin vX.Y.Z`).

Never move, delete or re-push an existing tag. A mistake in a release gets a new PATCH
version, not a changed tag.

## Legacy names

Shards set up before 2.0.0 used an older module name, setting prefix and data folder. The
upgrade path that still reads them (old setting keys when the `shardfolk.*` key is missing,
and a one-time copy of the old data folder to `Data/Shardfolk/`) lives only in
`Shardfolk/ShardfolkLegacy.cs`; the old name otherwise appears only in `CHANGELOG.md` entries
for v2.0.0 and earlier and in `docs/upgrading-from-1.x.md`.
Keep all three until a MAJOR release drops the upgrade path, and test it
(`ShardfolkLegacyTests` in the shard). New code, comments, log lines and CHANGELOG entries
use the name Shardfolk only.
