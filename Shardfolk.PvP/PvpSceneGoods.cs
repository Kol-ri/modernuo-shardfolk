// =====================================================================================
//  Shardfolk.PvP / PvpSceneGoods.cs
//
//  What a bot of a test scene (PvpScene) owned before it, so that everything goes back at the end:
//  gold in pack and bank, every ordinary thing it wore or carried, and supplies by amount. While
//  the scene runs it also notes what was bought, what the bot took from whom, and what gold a
//  player took from it.
//
//  Putting back (PutBack) undoes that in order: what the bots took goes back to its owners; the
//  bot's own things are fetched from the ground, from bodies and from the player; purchases are
//  undone, the piece to its shop and the gold to the bot; gold and supplies are set to what they
//  were. Nothing is made up for what cannot be fetched (sold, used up, spent): that is told.
//
//  Kept with the profile, so that a restart in the middle of a scene finds it again.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using Server.Items;
using Server.Mobiles;

namespace Server.Shardfolk;

internal sealed class PvpSceneGoods
{
    /// <summary>Its key in BotProfile.GetAddonData.</summary>
    internal const string DataName = "pvp-scene-goods";

    private static readonly Type[] SupplyTypes =
    [
        typeof(Bandage), typeof(BlackPearl), typeof(Bloodmoss), typeof(Garlic), typeof(Ginseng), typeof(MandrakeRoot),
        typeof(Nightshade), typeof(SpidersSilk), typeof(SulfurousAsh), typeof(Arrow), typeof(Bolt)
    ];

    private readonly record struct Thing(uint Serial, int Amount, bool Worn, string Name);

    private readonly record struct Purchase(uint Serial, int Price, uint Vendor, string Name);

    private readonly record struct Taken(uint From, int Type, int Amount);

    private readonly BotProfile _profile;
    private readonly int[] _supplies = new int[SupplyTypes.Length];

    // Supplies that lay on its body when it died: what is gone from there a player took.
    private readonly int[] _onBody = new int[SupplyTypes.Length];
    private readonly int[] _suppliesLost = new int[SupplyTypes.Length];

    private readonly List<Thing> _things = new();
    private readonly List<Purchase> _bought = new();
    private readonly List<Taken> _taken = new();

    // Pieces the scene made for the bot to wear: they go at the end, wherever they are.
    private readonly List<(uint Serial, string Name)> _lent = new();
    private int _pack;
    private int _bank;

    // Holds the free pieces it took off, in its bank box; and a piece a scene put aside "as if looted".
    private uint _bag;

    // What a player took: gold, and who.
    private int _goldLost;
    private uint _lostTo;

    private PvpSceneGoods(BotProfile profile) => _profile = profile;

    private PlayerMobile Bot => World.FindMobile((Serial)_profile.Serial) as PlayerMobile;

    /// <summary>Notes what the bot has now.</summary>
    internal static PvpSceneGoods Note(BotProfile profile, PlayerMobile bot)
    {
        var goods = new PvpSceneGoods(profile) { _pack = BotEconomy.PackGold(bot), _bank = Banker.GetBalance(bot) };

        foreach (var item in bot.Items)
        {
            if (item.Movable && item.LootType == LootType.Regular && item.Layer is not (Layer.Backpack or Layer.Bank or Layer.Hair or Layer.FacialHair or Layer.Mount))
            {
                goods._things.Add(new Thing(item.Serial.Value, item.Amount, true, item.GetType().Name));
            }
        }

        if (bot.Backpack is { } pack)
        {
            foreach (var item in pack.Items)
            {
                if (item is not Gold && item.Movable && item.LootType == LootType.Regular && Array.IndexOf(SupplyTypes, item.GetType()) < 0)
                {
                    goods._things.Add(new Thing(item.Serial.Value, item.Amount, false, item.GetType().Name));
                }
            }

            for (var i = 0; i < SupplyTypes.Length; i++)
            {
                goods._supplies[i] = pack.GetAmount(SupplyTypes[i]);
            }
        }

        goods.Keep();
        return goods;
    }

    // ---- While the scene runs ----------------------------------------------------------------

    internal void Bought(Item item, int price, Mobile vendor)
    {
        _bought.Add(new Purchase(item.Serial.Value, price, vendor?.Serial.Value ?? 0, item.GetType().Name));
        Keep();
    }

    internal void Took(PlayerMobile victim, Type type, int amount)
    {
        // -1: gold.
        _taken.Add(new Taken(victim.Serial.Value, type == typeof(Gold) ? -1 : Array.IndexOf(SupplyTypes, type), amount));
        Keep();
    }

    internal void LostTo(Mobile player, int gold)
    {
        _goldLost += gold;
        _lostTo = player.Serial.Value;
        Keep();
    }

    internal void NoteBody(Corpse corpse)
    {
        for (var i = 0; i < SupplyTypes.Length; i++)
        {
            _onBody[i] += corpse?.GetAmount(SupplyTypes[i]) ?? 0;
        }

        Keep();
    }

    /// <summary>The scene made this piece, and the bot is to wear it as one of its own.</summary>
    internal void Lend(Item item)
    {
        _lent.Add((item.Serial.Value, item.GetType().Name));
        Keep();
    }

    /// <summary>
    /// Puts a piece where nobody gets at it until the end: one it took off, or one a player is supposed to have looted.
    /// What the scene lent is deleted, as nobody gets that back.
    /// </summary>
    internal void PutAside(PlayerMobile bot, Item item)
    {
        if (_lent.Exists(lent => lent.Serial == item.Serial.Value))
        {
            item.Delete();
            return;
        }

        if (World.FindItem((Serial)_bag) is not Container { Deleted: false } bag)
        {
            bag = new Bag { Name = "put aside for a PvP test", Movable = false, LootType = LootType.Blessed };
            bot.BankBox.AddItem(bag);
            _bag = bag.Serial.Value;
        }

        bag.AddItem(item);
        Keep();
    }

    // ---- Putting back --------------------------------------------------------------------------

    /// <summary>
    /// Everything back for these bots; they are alive, unless the shard was stopped in between. <paramref name="missing"/>
    /// gets a line for each thing that could not be.
    /// </summary>
    internal static void PutBack(List<PvpSceneGoods> all, List<string> missing)
    {
        // First what lies about: bodies are emptied before anybody's things are counted.
        foreach (var goods in all)
        {
            goods.DeleteLent();
            goods.EmptyBody();
        }

        foreach (var goods in all)
        {
            goods.ReturnTaken(missing);
        }

        foreach (var goods in all)
        {
            if (goods.Bot is { Deleted: false } bot)
            {
                goods.PutBack(bot, missing);
            }

            goods.Forget();
        }
    }

    private void DeleteLent()
    {
        foreach (var (serial, name) in _lent)
        {
            if (World.FindItem((Serial)serial) is { Deleted: false } item && item.GetType().Name == name)
            {
                item.Delete();
            }
        }
    }

    private void EmptyBody()
    {
        if (Bot is not { Deleted: false, Backpack: { } pack } bot || bot.Corpse is not Corpse { Deleted: false } corpse || corpse.Owner != bot)
        {
            return;
        }

        for (var i = 0; i < SupplyTypes.Length; i++)
        {
            _suppliesLost[i] = Math.Max(0, _onBody[i] - corpse.GetAmount(SupplyTypes[i]));
        }

        for (var i = corpse.Items.Count - 1; i >= 0; i--)
        {
            // On its own stacks first; a pack that refuses it takes it all the same, it was in there.
            if (i < corpse.Items.Count && corpse.Items[i] is { Movable: true } item && !pack.TryDropItem(bot, item, false))
            {
                pack.DropItem(item);
            }
        }
    }

    private void ReturnTaken(List<string> missing)
    {
        if (Bot is not { Deleted: false } bot)
        {
            return;
        }

        foreach (var (from, type, amount) in _taken)
        {
            if (World.FindMobile((Serial)from) is not PlayerMobile { Deleted: false, Backpack: { } pack } owner)
            {
                continue;
            }

            var isGold = type < 0;
            var back = isGold ? (int)Math.Min(amount, PvpGear.Gold(bot)) : Math.Min(amount, bot.Backpack?.GetAmount(SupplyTypes[type]) ?? 0);

            if (back <= 0 || !(isGold ? BotEconomy.TryPay(bot, back) : bot.Backpack!.ConsumeTotal(SupplyTypes[type], back)))
            {
                back = 0;
            }
            else if (isGold)
            {
                BotEconomy.GiveGold(owner, back);
            }
            else
            {
                var item = SupplyTypes[type].CreateInstance<Item>();
                item.Amount = back;
                pack.DropItem(item);
            }

            if (back < amount)
            {
                missing.Add($"{amount - back} {(isGold ? "gold" : PvpGear.NameOf(SupplyTypes[type]))} of what {bot.Name} took from {(BotManager.IsBot(owner) ? owner.Name : "the player")}");
            }
        }
    }

    private void PutBack(PlayerMobile bot, List<string> missing)
    {
        // On the cursor it is nowhere in the world.
        if (World.FindMobile((Serial)_lostTo) is PlayerMobile { Holding: not null } player)
        {
            player.DropHolding();
        }

        FetchGold(bot, missing);

        foreach (var purchase in _bought)
        {
            Undo(bot, purchase, missing);
        }

        var bag = World.FindItem((Serial)_bag) as Container;

        foreach (var thing in _things)
        {
            var item = World.FindItem((Serial)thing.Serial);

            if (!Fetch(bot, item))
            {
                missing.Add($"{bot.Name}'s {Name(thing.Name)}{(item is { Deleted: false } ? $" ({Where(item)})" : " (gone from the world)")}");
                continue;
            }

            if (item.Amount < thing.Amount)
            {
                missing.Add($"{thing.Amount - item.Amount} of {bot.Name}'s {Name(thing.Name)}");
            }

            if (thing.Worn && item.Parent != bot)
            {
                Wear(bot, item);
            }
        }

        if (bag is { Deleted: false })
        {
            for (var i = bag.Items.Count - 1; i >= 0; i--)
            {
                Wear(bot, bag.Items[i]);
            }

            bag.Delete();
        }

        SetSupplies(bot, missing);
        SetGold(bot, missing);
    }

    // A free piece in its place was given meanwhile (trousers when it was revived, or gear, if the facet was switched off): that goes.
    private static void Wear(PlayerMobile bot, Item item)
    {
        if (bot.Alive)
        {
            Clear(bot, item.Layer);

            if (bot.EquipItem(item))
            {
                return;
            }

            if (item is BaseWeapon or BaseShield)
            {
                Clear(bot, Layer.OneHanded);
                Clear(bot, Layer.TwoHanded);

                if (bot.EquipItem(item))
                {
                    return;
                }
            }
        }

        if (item.Parent != bot.Backpack)
        {
            bot.Backpack?.AddItem(item);
        }
    }

    private static void Clear(PlayerMobile bot, Layer layer)
    {
        if (bot.FindItemOnLayer(layer) is { } worn && BotOutfits.IsOutfit(worn) && worn is not Spellbook)
        {
            worn.Delete();
        }
    }

    // From the pack of the player who took it, and no more than they took.
    private void FetchGold(PlayerMobile bot, List<string> missing)
    {
        if (_goldLost <= 0)
        {
            return;
        }

        var pack = (World.FindMobile((Serial)_lostTo) as PlayerMobile)?.Backpack;
        var gold = Math.Min(_goldLost, pack?.GetAmount(typeof(Gold)) ?? 0);

        if (gold > 0 && pack!.ConsumeTotal(typeof(Gold), gold))
        {
            BotEconomy.Refund(bot, gold);
        }
        else
        {
            gold = 0;
        }

        if (gold < _goldLost)
        {
            missing.Add($"{_goldLost - gold} gold the player took from {bot.Name} and has no longer in the pack");
        }
    }

    private static void Undo(PlayerMobile bot, Purchase purchase, List<string> missing)
    {
        var item = World.FindItem((Serial)purchase.Serial);

        if (!Fetch(bot, item))
        {
            missing.Add($"the {Name(purchase.Name)} {bot.Name} bought for {purchase.Price} gold{(item is { Deleted: false } ? $" ({Where(item)})" : " (gone from the world)")}");
            return;
        }

        var vendor = World.FindMobile((Serial)purchase.Vendor);

        if (vendor is PlayerVendor { Deleted: false, Backpack: { } shelf } shop)
        {
            // The takings may have been collected already.
            if (shop.HoldGold >= purchase.Price)
            {
                shop.HoldGold -= purchase.Price;
            }
            else if (shop.Owner == null || !Banker.Withdraw(shop.Owner, purchase.Price))
            {
                missing.Add($"the {purchase.Price} gold {bot.Name} paid at {shop.Name}'s shop for a {Name(purchase.Name)}, which it keeps");
                return;
            }

            shelf.DropItem(item);

            // Dropping it in lists it at a placeholder price.
            if (shop.GetVendorItem(item) is { } listing)
            {
                listing.Price = purchase.Price;
            }
        }
        else
        {
            if (vendor is BaseVendor { Deleted: false } npc)
            {
                foreach (var info in npc.GetBuyInfo())
                {
                    if (info is GenericBuyInfo stock && stock.Type == item.GetType())
                    {
                        stock.Amount++;
                        break;
                    }
                }
            }

            item.Delete();
        }

        BotEconomy.Refund(bot, purchase.Price);
    }

    // On the bot already, or on the ground, in a body or with a player: then into its pack. Not from a shop or another bot.
    private static bool Fetch(PlayerMobile bot, Item item)
    {
        if (item is not { Deleted: false } || bot.Backpack is not { } pack)
        {
            return false;
        }

        var root = item.RootParent;

        if (root == bot)
        {
            // A scene's own bag is in the bank box.
            if (item.Parent != bot && item.Parent != pack)
            {
                pack.DropItem(item);
            }

            return true;
        }

        if (root is Mobile m)
        {
            if (m is not PlayerMobile || BotManager.IsBot(m))
            {
                return false;
            }
        }
        else if (root == null && (item.Map == null || item.Map == Map.Internal))
        {
            return false;
        }

        pack.AddItem(item);
        return true;
    }

    private static string Where(Item item) =>
        item.RootParent switch
        {
            BaseVendor              => "sold to an NPC",
            Mobile m when m.Player  => "with a player",
            Mobile m                => $"with {m.Name}",
            _                       => "out of reach"
        };

    private static string Name(string type) => BotPrompt.Words(type).ToLowerInvariant();

    // The scene topped them up: what is over goes, what is left makes up for what was used.
    private void SetSupplies(PlayerMobile bot, List<string> missing)
    {
        if (bot.Backpack is not { } pack)
        {
            return;
        }

        for (var i = 0; i < SupplyTypes.Length; i++)
        {
            // What a player looted comes back first, whatever is left of what the scene lent: else the player keeps
            // supplies that came from nowhere.
            var theirs = _suppliesLost[i] > 0 ? (World.FindMobile((Serial)_lostTo) as PlayerMobile)?.Backpack : null;
            var back = Math.Min(_suppliesLost[i], theirs?.GetAmount(SupplyTypes[i]) ?? 0);

            if (back > 0 && theirs!.ConsumeTotal(SupplyTypes[i], back))
            {
                var item = SupplyTypes[i].CreateInstance<Item>();
                item.Amount = back;

                if (!pack.TryDropItem(bot, item, false))
                {
                    pack.DropItem(item);
                }
            }

            var have = pack.GetAmount(SupplyTypes[i]);

            if (have > _supplies[i])
            {
                pack.ConsumeTotal(SupplyTypes[i], have - _supplies[i]);
            }
            else if (have < _supplies[i])
            {
                missing.Add($"{_supplies[i] - have} {PvpGear.NameOf(SupplyTypes[i])} of {bot.Name}'s, used up or looted");
            }

            foreach (var item in pack.Items)
            {
                if (item.GetType() == SupplyTypes[i] && item.LootType == LootType.Blessed)
                {
                    item.LootType = LootType.Regular;
                }
            }
        }
    }

    private void SetGold(PlayerMobile bot, List<string> missing)
    {
        var all = PvpGear.Gold(bot);
        var before = (long)_pack + _bank;

        if (all < before)
        {
            missing.Add($"{before - all} of {bot.Name}'s {before} gold");
        }

        var pack = BotEconomy.PackGold(bot);
        var want = (int)Math.Min(_pack, all);

        if (pack > want)
        {
            if (bot.Backpack!.ConsumeTotal(typeof(Gold), pack - want))
            {
                BotEconomy.Refund(bot, pack - want);
            }
        }
        else if (pack < want && Banker.Withdraw(bot, want - pack))
        {
            BotEconomy.GiveGold(bot, want - pack);
        }
    }

    // ---- Kept with the profile -------------------------------------------------------------------

    private void Forget()
    {
        _profile.SetAddonData(DataName, null);
        BotManager.SaveProfiles();
    }

    private void Keep()
    {
        _profile.SetAddonData(DataName, Write());
        BotManager.SaveProfiles();
    }

    // "pack;bank;bag;gold lost;lost to|supplies|things|bought|taken|supplies on its body|lent", the lists as "a:b:c,a:b:c".
    // v2.19.0 wrote no last part.
    private string Write() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{_pack};{_bank};{_bag};{_goldLost};{_lostTo}|{string.Join(',', _supplies)}|" +
            $"{string.Join(',', _things.ConvertAll(t => $"{t.Serial}:{t.Amount}:{(t.Worn ? 1 : 0)}:{t.Name}"))}|" +
            $"{string.Join(',', _bought.ConvertAll(b => $"{b.Serial}:{b.Price}:{b.Vendor}:{b.Name}"))}|" +
            $"{string.Join(',', _taken.ConvertAll(t => $"{t.From}:{t.Type}:{t.Amount}"))}|{string.Join(',', _onBody)}|" +
            $"{string.Join(',', _lent.ConvertAll(l => $"{l.Serial}:{l.Name}"))}"
        );

    /// <summary>What a run that was stopped kept, or null.</summary>
    internal static PvpSceneGoods Read(BotProfile profile)
    {
        var parts = profile.GetAddonData(DataName)?.Split('|');

        if (parts is not { Length: 6 or 7 } || parts[0].Split(';') is not { Length: 5 } head)
        {
            return null;
        }

        var goods = new PvpSceneGoods(profile)
        {
            _pack = (int)Number(head, 0), _bank = (int)Number(head, 1), _bag = (uint)Number(head, 2),
            _goldLost = (int)Number(head, 3), _lostTo = (uint)Number(head, 4)
        };

        var supplies = parts[1].Split(',');
        var onBody = parts[5].Split(',');

        for (var i = 0; i < goods._supplies.Length; i++)
        {
            goods._supplies[i] = (int)Number(supplies, i);
            goods._onBody[i] = (int)Number(onBody, i);
        }

        foreach (var f in Entries(parts[2], 4))
        {
            goods._things.Add(new Thing((uint)Number(f, 0), (int)Number(f, 1), f[2] == "1", f[3]));
        }

        foreach (var f in Entries(parts[3], 4))
        {
            goods._bought.Add(new Purchase((uint)Number(f, 0), (int)Number(f, 1), (uint)Number(f, 2), f[3]));
        }

        foreach (var f in Entries(parts[4], 3))
        {
            if (Number(f, 1) < SupplyTypes.Length)
            {
                goods._taken.Add(new Taken((uint)Number(f, 0), (int)Number(f, 1), (int)Number(f, 2)));
            }
        }

        foreach (var f in Entries(parts.Length > 6 ? parts[6] : "", 2))
        {
            goods._lent.Add(((uint)Number(f, 0), f[1]));
        }

        return goods;
    }

    private static long Number(string[] parts, int i) =>
        i < parts.Length && long.TryParse(parts[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static IEnumerable<string[]> Entries(string list, int fields)
    {
        foreach (var entry in list.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (entry.Split(':') is var f && f.Length == fields)
            {
                yield return f;
            }
        }
    }
}
