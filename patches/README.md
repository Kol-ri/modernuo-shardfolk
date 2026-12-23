# ModernUO patches

Apply each from the ModernUO root with `git apply <patch>`, reverse it with `git apply -R <patch>`,
and rebuild (see [Install](../docs/install.md)). All of them call into the module, so reverse them before
removing it (see [Uninstall](../docs/install.md#uninstall)).

## Bot death patch

Bot bodies do not carry the `Mobile.Player` flag, and ModernUO deletes any mobile without
it when it dies. `patches/modernuo-bot-death.patch` changes `Mobiles/PlayerMobile.cs`: in
`OnDeath`, a mobile for which `BotManager.KeepsBodyOnDeath` is true becomes a ghost instead
of being deleted, and `Alive` treats its ghost body as dead, so `Resurrect` works.
`KeepsBodyOnDeath` is true only for bots, running or dormant; everything else dies as in
stock ModernUO. The patch adds nothing to the world save. Without it (or with
`shardfolk.enabled` off), a dying bot is deleted and its profile is dropped at the next
start-up, and a bot saved as a ghost loads as a living, ghost-bodied mobile until the patch
and module are back; nothing fails at load.

It also overrides `OnHeal`, which tells the module who healed a bot and by how much
(`BotManager.OnHealed`): `Shardfolk.Social` counts it for the player's
[standing](../Shardfolk.Social/README.md#standing). Healing itself is unchanged. With the older
patch, without `OnHeal`, the module builds and runs the same, but bots do not notice being healed.

## Party invite patch

Bot bodies do not carry the `Mobile.Player` flag, and ModernUO's party "Add" checks reject
any mobile without it as a creature ("The creature ignores your offer."). The patch in
`patches/modernuo-party-invite.patch` changes the two checks
(`Engines/Party/AddPartyTarget.cs`, `Context Menus/AddToParty.cs`) to also admit mobiles
for which `BotManager.AcceptsPartyInvites` is true. That is false unless an add-on that
answers invites is loaded (and for a ghost bot), so a core-only shard behaves exactly like
stock ModernUO even with the patch applied. Without the patch the add-on loads but bots
cannot be invited.

## Bot resurrection patch

A resurrection is offered as a gump the ghost clicks (`ResurrectGump`), and a bot has no client
to click it; the Resurrection spell also refuses any mobile without the `Mobile.Player` flag
("Target is not a being."). `patches/modernuo-bot-resurrect.patch` changes three files:
`Gumps/ResurrectGump.cs` moves what CONTINUE does from `OnResponse` into a public
`Accept(Mobile)` (no change in behaviour); `Gumps/Base/GumpSystem.cs` hands a `ResurrectGump`
sent to a mobile with no client to `BotManager.OfferResurrection`, which accepts it a second
later for a bot ghost and ignores it for anything else, as the gump would have been dropped;
and `Spells/Eighth/Resurrection.cs` admits bots as targets (`BotManager.IsBot`). Resurrection
from the spell, a bandage, a healer NPC or Noble Sacrifice then works on bots as on players
(a healer's fee comes out of the bot's bank). The patch adds nothing to the world save. It
needs the bot death patch (a bot that is deleted on death has no ghost to resurrect). Without
it, players cannot resurrect bots, which come back on their own as before.

`Accept` also tells the module which player brought the ghost back (`BotManager.OnResurrected`), so
the bot remembers them. With the older patch, without that call, bots are resurrected all the same
but do not remember by whom.

To go from an older version of either patch to this one, reverse the old one (`git apply -R` with
the old file) before applying the new one.
