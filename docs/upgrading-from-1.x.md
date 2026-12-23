# Upgrading from versions before 2.0.0

Up to v1.7.0 this module was called PlayerBots (`Kol-ri/modernuo-playerbots`, which now
redirects here); v2.0.0 renamed it. **Nothing has to be done**: an existing shard keeps its bots,
profiles, waypoints, spawn points and settings.

- **World save**: the module adds no types to it, so the save loads unchanged.
- **Data**: on the first start, if `Distribution/Data/Shardfolk/` does not exist and
  `Distribution/Data/PlayerBots/` does, the whole folder is copied across and the log says
  so. `Data/PlayerBots/` is left untouched, as a backup, and is not read again. Profile
  snapshots are written to `Distribution/Backups/Shardfolk/` from now on; older ones stay in
  `Distribution/Backups/PlayerBots/`.
- **Settings**: every `shardfolk.*` key falls back to the matching `playerBots.*` key, so an
  old `modernuo.json` keeps working. While any old key is set, start-up logs one warning
  listing them. A `shardfolk.*` key wins over its old one, which is then reported as ignored.
- **Commands** are unchanged (`[BotList`, `[BotCreate`, ...).
- **Code**: the namespace is now `Server.Shardfolk` and the folders are `Shardfolk/` and
  `Shardfolk.Parties/`. Code of your own that uses the module needs `using Server.Shardfolk;`,
  and the two ModernUO patches change in the same way (the commands below). Later versions add a
  third patch and extend the bot death patch; see "The patches" below.

To upgrade a shard that has the module as a submodule at
`Projects/UOContent/Custom/PlayerBots`, with the server stopped and after backing up
`Distribution/Saves` and `Distribution/Data/PlayerBots`:

```sh
git submodule set-url Projects/UOContent/Custom/PlayerBots https://github.com/Kol-ri/modernuo-shardfolk.git
git -C Projects/UOContent/Custom/PlayerBots fetch origin
git -C Projects/UOContent/Custom/PlayerBots checkout origin/main
git mv Projects/UOContent/Custom/PlayerBots Projects/UOContent/Custom/Shardfolk
git submodule sync
sed -i 's/Server\.PlayerBots/Server.Shardfolk/; s/PlayerBots\.BotManager/Shardfolk.BotManager/; s/installed PlayerBots add-on/installed Shardfolk add-on/' \
  Projects/UOContent/Mobiles/PlayerMobile.cs Projects/UOContent/Engines/Party/AddPartyTarget.cs "Projects/UOContent/Context Menus/AddToParty.cs"
dotnet build Projects/Application/Application.csproj -c Release
```

**The patches.** The `sed` line only renames what the old patches put in. It leaves the old bot death
patch, with which bots do not notice being healed, and no bot resurrection patch (new in 2.12.1),
without which players cannot resurrect bots. For both, revert the old patches with `git apply -R`
before the update instead, skip the `sed` line, and apply all three new ones before the build (see
[ModernUO patches](../patches/README.md)).

If you copied the module in instead, delete the old folder and copy the new one
to `Projects/UOContent/Custom/Shardfolk`: two copies would both compile and both run.
Other checkouts of your shard that pull this change keep the old folder (git says
`unable to rmdir`) after `git submodule update --init`: delete it there too.
Update your shard's `.gitignore` from `Data/PlayerBots` to `Data/Shardfolk` (see [Data files](data-files.md)).

The log then shows `Shardfolk X.Y.Z loaded`, plus the warnings described above.

**Optional clean-up**, all of it with the server stopped (a running ModernUO can write
`modernuo.json` back over your edit, and reads it only at start-up anyway):

- Rename the `playerBots.*` keys in `modernuo.json` to `shardfolk.*`, same values (the
  start-up warning lists them).
- Keep `Distribution/Data/PlayerBots/` until the new version has run cleanly through several world
  saves (each one writes a snapshot to `Distribution/Backups/Shardfolk/`); then delete it.
  Delete `Distribution/Backups/PlayerBots/` when you no longer need its older snapshots.
