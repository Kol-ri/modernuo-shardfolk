# ModernUO patches

Apply each from the ModernUO root with `git apply <patch>`, reverse it with `git apply -R <patch>`,
and rebuild (see [Install](../docs/install.md)). Both call into the module, so reverse them before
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

## Party invite patch

Bot bodies do not carry the `Mobile.Player` flag, and ModernUO's party "Add" checks reject
any mobile without it as a creature ("The creature ignores your offer."). The patch in
`patches/modernuo-party-invite.patch` changes the two checks
(`Engines/Party/AddPartyTarget.cs`, `Context Menus/AddToParty.cs`) to also admit mobiles
for which `BotManager.AcceptsPartyInvites` is true. That is false unless an add-on that
answers invites is loaded (and for a ghost bot), so a core-only shard behaves exactly like
stock ModernUO even with the patch applied. Without the patch the add-on loads but bots
cannot be invited.
