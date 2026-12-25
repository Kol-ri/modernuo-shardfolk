# Walking and travel

Bots never appear, vanish or get moved where a player could see it (the exceptions are GM
commands such as `[BotUnstick`, and party companions recalling to their master). A player within
`playerSightRange` (24) of a bot or a spot sees it; `playerNearbyRange` (40) only decides how
often bots think.

## Walking

A bot walks with ModernUO's own NPC pathfinder. Walks longer than `walkLegTiles`
go in legs, each checked with the pathfinder first. A walk that gets no closer for
`walkStuckSeconds` gives up: the first time the bot sidesteps 3–6 tiles and tries again; the
second time the goal is blocked for that bot for `walkBlockMinutes` and it plans something
else. A walk that runs out of time (`walkTimeoutSeconds`) before the bot is 12 tiles from where it
started (or as far as the goal was, if that is nearer) says nothing about the goal: a shopkeeper it
was going to is not skipped. Three blocked or such walks in a row and it is rescued: moved home (or to a spawn point), once nobody
can see it.
A walk that gives up within a few tiles of its goal counts as arrived, but only if it got
closer on the way; a bot that never moved is stuck. A bot at a goal's X/Y but more than 10 Z
above or below it (another floor, a roof) has not arrived.

**Shopkeepers it cannot get to.** A shopkeeper behind a locked door, or with no free tile near it
that has a way out, is skipped by the bot that failed, and only that shopkeeper: the shop next door
stays open to it. The first time for `walkBlockMinutes`, then three times as long after each
further failure in a row, up to four hours; getting there once clears it, and a restart forgets it.
A walk that ended because of a fight, a flight, a player's request, a party, a pause or a player
watching blocks no shopkeeper. The log names each such shopkeeper once (`cannot get to ...`): move
it, or open the way, to have bots shop there.

**Dungeons it cannot get into.** A dungeon is a waypoint and, a few tiles on, a gate (the teleporter
that leads in). A bot that reaches the waypoint but not the gate (one on a ledge, behind a wall)
skips that dungeon by the same rule: longer after each failure, up to four hours, until it gets in
once or the shard restarts. The same things do not count, and neither does a walk that never got
clear of its start. Meanwhile it goes to the nearest other dungeon in range that suits it; with none
left it strolls and chats, as when every dungeon waypoint is blocked. To see which dungeon, turn
on `walkLog` and look for `blocked (walking into the dungeon)`: move the gate or open the way to it.

A bot leading a player (`Shardfolk.Mind`) walks the last `walkLegTiles` (at least 15) tiles by
rules of its own: straight to a tile within 2 of the goal and in sight of it, or, with no way
there, to the closed door nearest the goal, which it opens; if there is no way on from there, the
door is the end of the walk. Near the goal but behind its wall is not there. It also checks each
step of a road leg first, as the pathfinder cuts corners at items (a lamp post) where a player may not.

Walks to an NPC (vendor, banker, player vendor) aim at where the NPC stands. A walk that gives
up blocks the NPC itself, wherever it wanders, and the bot picks another one; if every
suitable NPC is blocked, it does something else for now.

## Fast travel

A trip longer than `farTravelTiles` (more than 6 tiles, when no player is within
`playerNearbyRange`) is fast travel if nobody sees the bot: it stands still for about as long
as walking would take (`farTravelMsPerTile`), then appears at the goal. Nobody may see either
end:

- A bot standing in for a fast trip checks every 2 s. When a player sees it, it starts walking.
- A bot that walks because it is seen fast-travels again as soon as nobody sees it.
- A seen bot on its way to a far goal that is stuck, or no closer to the goal after 3 legs,
  stops heading for the goal: its legs lead away from the nearest player until it is out of
  sight, and then it fast-travels. Of the legs that lead away, it takes one that ends out of
  everyone's sight if it can, then one that does not go back the way it came, then the one
  nearest the goal. On a road graph route, reaching the route's next nodes counts as getting
  closer.
- Leaving sight lasts at most 3 legs. A bot still seen after 2 legs with the same player
  nearest (the player followed it), after 3 legs, when an escape leg is stuck, or once
  within `farTravelTiles` of its goal, walks on toward the goal (direct path or road graph
  route, as on any watched walk). That player can't make it leave sight again on this walk
  while they still see it, and a walk leaves sight at most twice. Once nobody sees it, it
  fast-travels as usual.
- If players are near the goal, the bot fast-travels to an approach spot instead: about
  `playerSightRange` + 3 tiles from the goal on its side, out of everyone's sight, standable,
  and with a path to the goal that the pathfinder can find (for a shop behind closed doors, a
  path to the outside of one of its doors, which the bot opens on the way). From there it walks in. The
  pathfinder only searches 38 tiles, so with `playerSightRange` above about 35 there are no
  approach spots. With no approach spot, the bot stands still and tries again every 15 s; a
  goal still watched after `walkTimeoutSeconds` is blocked.

## Where bots are put

Every place a bot is put (spawning, `[BotCreate`, homes, rescues,
fast travel, approach spots, revival at a healer, a companion catching up with its master) must be a
spot the bot can stand on and walk away from: the movement rules real steps use must reach a
tile 12 tiles away from it, through doors the bot may open (see [Doors](#doors)). A tile inside a
building's wall, a sealed nook, or a room whose only ways out are locked doors fails, even
though a mobile fits there. Spots on a roof above the place asked for are not used.

- A bot that stays put where it can't walk away from is rescued (checked every 30 s; two
  failed checks in a row).
- At start-up, a bot whose home can't be walked away from gets a new home at a spawn point,
  and the log says so.
- `[BotPopulate` and `[BotCreate` look up to 8 tiles further for a usable spot, and create no
  bot if there is none.
- `[BotCheckWaypoints` reports waypoints a bot can't walk away from, and `fix` removes them.

## Doors

ModernUO's pathfinder treats a closed door as a wall for anyone who can't open it, so
bots open doors like players (`openDoors`): a step blocked by a closed door opens it and goes
through, and a bot that finds no path (also to a shop or house a few steps away) walks to
the closed door on its way that it may open (least walk to the door plus the door to the
goal, within 12 tiles of it or of either end), stands on the near side, opens it and goes on;
an upstairs shop gets its street door first, then its own. With no way to that door it tries the
next, up to four; a double door counts as one. In a closed room a bot soon runs out of legs, as it
does not walk back to where a leg started, and looks for a door; after its first give-up it forgets
the starts so far, once, so that it can back out of a dead end. Bots never open a locked door.
They open a house door in a house they own or co-own and, from AOS on, in a public house (a
shop) they are not banned from, if the door's access level lets them. Doors close again on
their own; when one shuts on a bot's path, the bot opens it again itself after a second or so.
Someone standing in or near an open doorway is a wall to the pathfinder too: with no path past
them, a bot walks into the doorway and out on the other side.

## Road graph

Legs alone head roughly at the goal, so they can't plan a way round a lake or
out of a walled town. With a road graph (`roadGraph`, built by `[BotRoads build`), a bot a player
sees, walking to a goal more than `walkLegTiles` away, gets a route once per walk: a chain of
graph nodes about `roadGridTiles` apart. Its legs then head for the route's next node instead of
the goal, by the same rules (legs, stuck check, sidestep, doors); leaving sight still comes first.
After the last node the goal's own legs take over. Bots nobody sees fast-travel as before.
A goal within 36 tiles (the pathfinder's reach) that the pathfinder can walk to gets no route:
the bot walks that path, as the graph's way round can be many times longer through a town's
streets. If that walk stalls, the route and the leg rules take over. A search that finds no
route (from inside a building with its doors shut, say) is made again after the bot has moved
8 tiles, at most twice a walk.

- **The graph.** One node per `roadGridTiles` cell, plus one per waypoint. Where a road crosses
  the cell, its node is on the road, so a route runs along it: on the standable road tile (no
  water, not inside a house or boat, not a floor built over the road) nearest the cell's centre
  that has road tiles on all 8 sides. Road edges and thin shorelines drawn with road edge tiles
  don't count. A cell without such a tile has its node at the first standable spot on a spiral of
  radius 4 round its centre. So has one whose road tile is cut off, say on the paved floor of a shut
  building: no walk joins it to the spiral's spot, and it reaches fewer of the neighbouring nodes
  than that spot, or none.
  Two neighbouring nodes are joined only when a bot can walk between them both ways, by
  ModernUO's pathfinder and movement rules, with closed doors as walls. Players, bots, NPCs and
  creatures standing about during the build are in nobody's way (only then: walking bots still go
  round them), so a crowd never leaves a waypoint unlinked and the graph is the same however busy
  the shard is. Each waypoint is joined to each of its 8 nearest nodes within 30 tiles that it can
  walk to and back from, through closed doors a bot may open (`openDoors`; never a locked or a
  house door), since smithies and banks are often behind one. An edge costs its
  path's steps, a step on a road tile costing `roadCostFactor`. Road tiles are the built-in list
  (dirt road 0x071-0x07C, 0x082-0x083 and its edges 0x085-0x0A7; cobblestones 0x3E9-0x3EC,
  0x685-0x688, 0x68D-0x694, 0x69D-0x6A0; flagstone 0x201-0x204, 0x4EB-0x4EE; stone paver
  0x563) plus `roadTileIds`. Nodes joined to each other form a *piece* (an island, a dungeon
  level); there is no route between pieces.
- **Routes.** The start node is the first of the 3 nodes nearest the bot that it can walk to, and
  the end node the first of the 3 nearest the goal from which the goal can be walked to; nodes in
  the other end's piece are tried first. Ends in different pieces: no route, legs only. The search
  stops after `roadMaxExpand` nodes, and at most `roadSearchesPerTick` searches run per tick.
- **Following.** A bot that reaches a node heads for the next; it skips one when the node after
  it is within a leg and the pathfinder reaches it. A bot more than two legs from its route
  replans. A walk with a route may take longer than `walkTimeoutSeconds`: its timeout is the time
  walked so far plus 30 s plus 0.6 s per route step, if that is more; the stuck check still ends
  a walk that gets nowhere.
- **Failures.** A give-up on a route leg makes that edge cost 4 times as much for every bot for
  `roadPenaltyMinutes` (doubling while it keeps failing), and the bot replans from where it
  stands. A second give-up in the same walk drops the route; the walk goes on with legs alone
  (sidestep, then blocked).
- **Building.** `[BotRoads build [facet]` (all facets in `facets` without one) runs on the world
  thread in slices of about 20 ms, so the shard keeps running, and reports progress and, at the
  end, nodes, edges, pieces, unlinked waypoints and time; the log lists each unlinked waypoint
  (one no node could be walked to, so walks there get no route). It writes `Data/Shardfolk/roads-<facet>.bin`, used at
  once; start-up loads the files of the facets in `facets`. Rebuild after changing the map,
  `roadGridTiles`, `roadCostFactor` or `roadTileIds`, or after adding many waypoints. A file from before
  nodes were put on roads still loads and works as it did until the next build. A file built
  for another map size or grid, or by another file version, is not loaded (the log says why). The file describes one shard's
  map: like `waypoints.json`, don't commit it.
- `[BotRoads route` draws the route from you to a target with markers that disappear after 60 s
  (and at the next start-up), `[BotRoads info` shows what is loaded, `[BotRoads tile` the land
  tile under you. `[BotRoads info` also counts each facet's unlinked waypoints.
- **Which places a home is joined to.** Crafters use only shops, forges and trees the road joins to
  their home, never one across the sea. A home is on the largest piece with a node within 24 tiles
  that the bot can walk to, through doors it may open; so a node alone in a shop or on a roof beside
  it does not cut it off, and an island close to the shore stays cut off. This is tried once per home
  and remembered until the road graph changes, one home at a time: after a restart a crafter may
  stand around for a few seconds first. `[BotRoads info` shows how many walks were tested and the
  time they took.

## Walk log

With `walkLog` on, each event is one line, with the step in brackets:
`Shardfolk walk: <name> <event> (<step>): <from> -> <goal>, <legs> legs, <seconds>s, now at <location>`.

| Event | Meaning |
|---|---|
| `arrived`, `arrived (fast travel)` | At the goal. |
| `arrived (close enough)` | Gave up within a few tiles of the goal, having got closer. |
| `arrived (fast travel, own spot)` | Fast travel put the bot on its own spot at the goal (see [Personal spots](daily-life.md#personal-spots)). |
| `tile shared, moving to <spot>` | At the goal, but another mobile stands on the same tile: it moves to a free one at most 2 steps away. |
| `arrived (moved to a free spot)`, `arrived (spot taken)` | It got to that tile, or it did not and stays where it is. |
| `no path to the goal, walking to the door at (x, y, z)` | The goal is within a leg but has no path, and a closed door the bot may open is on the way: it walks up to the door. |
| `no reachable leg, walking to the door at (x, y, z)` | No leg passed the pathfinder, but a closed door the bot may open is near: it walks up to the door. |
| `no reachable leg, walking straight` | No leg passed the pathfinder; the straight leg it is. |
| `opened a door` | The bot opened a closed door in its way (a step into it, or the end of a door leg). |
| `door leg: could not open the door` | The door leg ended, but the door could not be opened (it was locked meanwhile, or is out of reach). |
| `shut or crowded door in the way, choosing the leg anew` | No headway beside a door that is shut or has somebody in it, and no path on: the bot opens it if it is shut, and picks its next leg again. |
| `sidestep` | First give-up: stepping aside to try again. |
| `blocked` | Second give-up: the goal (or NPC) is skipped for `walkBlockMinutes`. |
| `arrived (fast travel, goal crowded)` | Other mobiles filled every tile in range of the goal: the bot stands up to 3 tiles further out. |
| `blocked (goal crowded)` | Not even that was free (but the goal is standable): the goal is skipped for `walkBlockMinutes`, with no "outdated waypoint" warning. |
| `blocked (no way to the shopkeeper)` | No tile a bot could stand on, and leave again, near the shopkeeper: skipped (see above). |
| `blocked (no way to the dungeon gate)` | Nowhere to stand near the gate: the dungeon is skipped (see above). |
| `dropped (dungeon gate watched too long)` | Players stayed by the gate for `walkTimeoutSeconds`; the bot plans anew, and the dungeon is not blocked. |
| `dropped (shop watched too long)` | Players stayed by the shop for `walkTimeoutSeconds`; the bot plans something else, and the shopkeeper is not blocked. |
| `blocked (goal recently unreachable)` | The plan went to a blocked goal; dropped. |
| `skipped (goal recently unreachable)`, `skipped (not where the step starts)` | A step that only counts close to where it starts (stepping off a dungeon's landing tile) had a blocked goal, or the bot was not there: only that step is left out, and the plan goes on. |
| `gave up (timeout)` | Walked for `walkTimeoutSeconds`; dropped. A shopkeeper or dungeon gate it was going to is skipped, unless a player was near either end. |
| `gave up (timeout, never got clear of its start)` | The same, but the bot stayed close to where it started: the shopkeeper or dungeon is not skipped, and the walk counts towards a rescue. |
| `fast-travel cancelled (bot watched)` | A player saw the bot standing in for a fast trip. |
| `out of sight, fast travelling` | A bot that walked because it was seen is now unseen. |
| `no headway while watched, leaving sight`, `stuck while watched, leaving sight` | Heading away from the nearest player instead of toward the goal. |
| `followed while leaving sight, walking on`, `still watched after <n> legs leaving sight, walking on`, `escape leg stuck, walking on`, `near the goal while leaving sight, walking on` | Leaving sight did not work (or is no longer needed): heading for the goal again. |
| `goal watched, travelling to <spot> to walk in` | Fast travel to an approach spot. |
| `out of sight of the goal, walking in`, `goal watched, walking in` | Walking the rest to a watched goal. |
| `waiting (goal watched)`, `goal clear, fast travelling`, `blocked (goal watched too long)` | No approach spot: waiting for the goal to be unwatched. |
| `rescue deferred (...)`, `rescue done (...)` | Moving a stuck bot, once nobody sees it. |
| `route: <n> nodes, <s> steps (cost <c>), <e> expanded, timeout <t> s` | The walk got a road graph route, and its walk timeout. |
| `replan: ...`, `route leg failed, replanning`, `off route, replanning` | A new route from where the bot stands. |
| `route dropped` | Second failed route leg in this walk: legs only from now on. |
| `no route (different pieces)`, `no route (<reason>, <e> expanded)` | No route for this walk: legs only. |
| `retry: ...` | A new route search after one that found nothing, once the bot has moved 8 tiles (at most twice per walk). |
| `direct path` | The goal is within 36 tiles and the pathfinder reaches it: the bot walks straight there, with no road graph route. |
| `direct path failed` | That straight walk stalled (a door shut, someone in the way): the route and legs take over. |
| `last stretch: to <tile>, beside the goal` / `by the door at <tile>` | A bot leading a player is near: it leaves the road and heads for that tile. |
| `last stretch: opened the door` / `the door stays shut` | It reached that door. |
| `last stretch stalled` | No headway on it: the ordinary rules finish the walk. |
| `no way to <node>, on to <node>` | A bot leading a player skips a road node it cannot reach. |
| `way to <node> refused, going round by <tile>` | The path there has a step the bot may not take. |
