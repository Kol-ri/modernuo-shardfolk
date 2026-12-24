// =====================================================================================
//  Shardfolk / BotDeathRobe.cs
//
//  A revived bot comes back in its death robe, as a player does, and dresses again once it
//  reaches its corpse (shardfolk.deathRobe).
//
//  Its outfit (BotOutfits: clothes, armour, weapon, tools, all blessed and fixed, so they never
//  go on the corpse) is put away at the resurrection into a store: a fixed, blessed bag in the
//  bot's bank box. Nobody can loot it there, and it is saved with the world, so a save or a
//  restart mid-trip loses nothing. The bag and the robe are stock ModernUO items, so a save
//  never depends on a Shardfolk type: the bag is known by its name, the robe by being blessed
//  and fixed (a death robe the resurrection made is neither).
//
//  The outfit goes back on, and the robe goes:
//    - when the bot reaches its corpse, before it takes its belongings (BotCorpse.Recover);
//    - deathRobeSeconds after the resurrection when it is not going back for its corpse, or
//      after it gave up on the way;
//    - at the latest MaxRobeMinutes after the resurrection, wherever the trip has got to;
//    - at the first think of a brain whose bot is alive with a store (after a restart, the
//      trip it was on is not planned again).
//
//  A revived bot with fewer than reviveBandages bandages gets enough to have that many.
// =====================================================================================

using System.Collections.Generic;
using Server.Items;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class BotDeathRobe
{
    // The bank box bag that holds a robed bot's outfit.
    internal const string StoreName = "Shardfolk outfit store";

    // The robe comes off by then whatever the trip is doing: a corpse is gone 14 minutes after
    // the death.
    internal const int MaxRobeMinutes = 15;

    // Bots robed since start-up and not dressed yet: a brain checks this each think, cheaply. A
    // bot robed before a restart is found by its brain's first-think check instead.
    private static readonly HashSet<Serial> _robed = new();

    internal static bool WasRobed(Serial serial) => _robed.Contains(serial);

    /// <summary>The bag in the bot's bank box that holds its outfit while it wears its death robe, if any.</summary>
    internal static Container FindStore(Mobile bot)
    {
        if (bot.FindBankNoCreate() is not { } bank)
        {
            return null;
        }

        foreach (var item in bank.Items)
        {
            if (item is Container { Deleted: false, Movable: false, Name: StoreName } store)
            {
                return store;
            }
        }

        return null;
    }

    /// <summary>A robe this module put on a revived bot: blessed and fixed, unlike any other death robe.</summary>
    internal static bool IsRevivalRobe(Item item) => item is DeathRobe { Deleted: false, LootType: LootType.Blessed, Movable: false };

    /// <summary>True while the bot waits in its death robe for its outfit.</summary>
    public static bool IsRobed(Mobile bot) => FindStore(bot) is { Items.Count: > 0 };

    /// <summary>
    /// Just resurrected: puts its outfit away and keeps it in the death robe. False when
    /// deathRobe is off or there was nothing to put away; the caller then dresses it as before.
    /// </summary>
    internal static bool TryRobe(PlayerMobile bot)
    {
        if (!BotConfig.DeathRobe || !bot.Alive)
        {
            return false;
        }

        // Collected first: moving an item changes bot.Items.
        var outfit = new List<Item>();

        foreach (var item in bot.Items)
        {
            if (item is not DeathRobe && BotOutfits.IsOutfit(item))
            {
                outfit.Add(item);
            }
        }

        var store = FindStore(bot);

        if (outfit.Count == 0 && store is not { Items.Count: > 0 })
        {
            return false;
        }

        if (store == null)
        {
            store = new Bag { Name = StoreName, Movable = false, LootType = LootType.Blessed };
            bot.BankBox.DropItem(store);
        }

        foreach (var item in outfit)
        {
            store.DropItem(item);
        }

        _robed.Add(bot.Serial);

        // The resurrection's robe found OuterTorso taken by a robe of the outfit (a mage's) and
        // was not put on: one goes on now that the layer is free.
        if (bot.FindItemOnLayer(Layer.OuterTorso) is not DeathRobe)
        {
            var robe = new DeathRobe();

            if (!bot.EquipItem(robe))
            {
                robe.Delete();
            }
        }

        if (bot.FindItemOnLayer(Layer.OuterTorso) is DeathRobe worn)
        {
            worn.LootType = LootType.Blessed;
            worn.Movable = false;
        }

        return true;
    }

    /// <summary>
    /// Takes the robe off and puts the outfit back on. A piece whose layer something else now
    /// fills is deleted (outfits are free; BotOutfits.AfterResurrect fills what is still
    /// missing). Does nothing for a bot with no store and no revival robe.
    /// </summary>
    public static void Dress(PlayerMobile bot, BotProfile profile = null)
    {
        var store = FindStore(bot);
        var robes = new List<Item>();

        foreach (var item in bot.Items)
        {
            if (IsRevivalRobe(item))
            {
                robes.Add(item);
            }
        }

        _robed.Remove(bot.Serial);

        if (store == null && robes.Count == 0)
        {
            return;
        }

        foreach (var robe in robes)
        {
            robe.Delete();
        }

        if (store != null)
        {
            foreach (var item in new List<Item>(store.Items))
            {
                if (!bot.EquipItem(item))
                {
                    item.Delete();
                }
            }

            store.Delete();
        }

        BotOutfits.AfterResurrect(bot, profile);
    }

    /// <summary>
    /// Gives a revived bot enough bandages to have reviveBandages; returns how many were given. None for one that
    /// buys its own (<see cref="BotAddons.BuysOwnKit(PlayerMobile)"/>).
    /// </summary>
    internal static int TopUpBandages(PlayerMobile bot)
    {
        var wanted = BotConfig.ReviveBandages;

        if (wanted <= 0 || bot.Backpack is not { } pack || BotAddons.BuysOwnKit(bot))
        {
            return 0;
        }

        var missing = wanted - pack.GetAmount(typeof(Bandage));

        if (missing <= 0)
        {
            return 0;
        }

        pack.DropItem(new Bandage(missing));
        return missing;
    }
}
