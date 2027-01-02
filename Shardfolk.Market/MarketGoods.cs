// =====================================================================================
//  Shardfolk.Market / MarketGoods.cs
//
//  Which goods a bot trades: item names players type ("iron ingots"), the checks that make
//  an item plain enough to buy at the market price, what each bot wants to buy and what it
//  has spare to sell, and the goods a merchant bought (the only goods it may resell).
//
//  A bot buys only plain goods: the exact type (never a subclass), hue 0, ordinary material,
//  regular quality, no magic, full hit points, not blessed, insured, a quest item or a
//  container. It sells only what it made (crafters), ore and ingots it mined (miners) or goods
//  it bought and that carry no magic (merchants), straight from its backpack.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Items;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class MarketGoods
{
    // Most of one material a crafter keeps (pack and bank) before it stops buying.
    private const int MaterialKeep = 500;

    // Bandages an adventurer or mage keeps before it stops buying.
    private const int BandageKeep = 150;

    // The largest stack a merchant buys in one deal.
    private const int MerchantStack = 100;

    private static readonly Type[] Reagents =
    [
        typeof(BlackPearl), typeof(Bloodmoss), typeof(Garlic), typeof(Ginseng),
        typeof(MandrakeRoot), typeof(Nightshade), typeof(SpidersSilk), typeof(SulfurousAsh)
    ];

    private static readonly Type[] MinerGoods = [typeof(IronIngot), typeof(IronOre)];

    // ---- Names --------------------------------------------------------------------

    private static Dictionary<string, Type> _names;

    /// <summary>
    /// The traded item type a player means by <paramref name="text"/> ("iron ingots",
    /// "IronIngot", "bandage"). Only types with NPC bounds are known.
    /// </summary>
    public static bool TryFindType(string text, out Type type)
    {
        type = null;
        var key = Normalize(text);

        if (key.Length == 0)
        {
            return false;
        }

        var names = Names;

        if (names.TryGetValue(key, out type))
        {
            return true;
        }

        if (key.EndsWith("ies", StringComparison.Ordinal) && names.TryGetValue(key[..^3] + "y", out type))
        {
            return true;
        }

        if (key.EndsWith("es", StringComparison.Ordinal) && names.TryGetValue(key[..^2], out type))
        {
            return true;
        }

        return key.EndsWith('s') && names.TryGetValue(key[..^1], out type);
    }

    /// <summary>
    /// The first traded item type named anywhere in <paramref name="text"/> ("I have some iron ingots"
    /// -> iron ingot), trying three words, then two, then one at each position. Null if none.
    /// </summary>
    public static Type FindItemIn(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var words = text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);

        for (var i = 0; i < words.Length; i++)
        {
            for (var n = Math.Min(3, words.Length - i); n >= 1; n--)
            {
                if (TryFindType(string.Join(' ', words, i, n), out var type))
                {
                    return type;
                }
            }
        }

        return null;
    }

    /// <summary>"iron ingots" for more than one; a name already ending in s stays as it is.</summary>
    public static string Plural(string name, long count) =>
        count == 1 || name.EndsWith('s') ? name :
        name.EndsWith('y') && !name.EndsWith("ey", StringComparison.Ordinal) ? $"{name[..^1]}ies" : $"{name}s";

    /// <summary>"iron ingot": how bots say an item type.</summary>
    public static string NameOf(Type type) => BotPrompt.Words(type.Name).ToLowerInvariant();

    private static Dictionary<string, Type> Names
    {
        get
        {
            if (_names != null)
            {
                return _names;
            }

            var names = new Dictionary<string, Type>();

            foreach (var type in BotPrices.NpcSoldTypes)
            {
                if (!type.IsSubclassOf(typeof(Item)) || !MarketPrices.IsTraded(type))
                {
                    continue;
                }

                var key = Normalize(BotPrompt.Words(type.Name));

                // Two types with the same words: neither is guessed.
                if (!names.TryAdd(key, type) && names[key] != type)
                {
                    names[key] = null;
                }
            }

            foreach (var key in new List<string>(names.Keys))
            {
                if (names[key] == null)
                {
                    names.Remove(key);
                }
            }

            return _names = names;
        }
    }

    // Lower-case letters only, spaces removed: "Iron  Ingots!" -> "ironingots".
    private static string Normalize(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        Span<char> buffer = stackalloc char[Math.Min(text.Length, 64)];
        var length = 0;

        foreach (var c in text)
        {
            if (length == buffer.Length)
            {
                break;
            }

            if (char.IsAsciiLetter(c))
            {
                buffer[length++] = char.ToLowerInvariant(c);
            }
        }

        return new string(buffer[..length]);
    }

    // ---- Plain goods --------------------------------------------------------------

    /// <summary>Never traded in any direction: blessed, insured, quest, locked, or holding other items.</summary>
    public static bool IsTradeable(Item item) =>
        item is { Deleted: false, Movable: true, Nontransferable: false, QuestItem: false, Insured: false } &&
        item.LootType == LootType.Regular && item is not Container && item.Items.Count == 0 && item is not Gold &&
        item.Amount > 0;

    /// <summary>Plain enough for a bot to buy at the market price of its type.</summary>
    public static bool IsPlain(Item item) =>
        IsTradeable(item) && item.Hue == 0 && !IsMagic(item) && item switch
        {
            // The material is checked too: a dye can set the hue of a special one back to 0.
            BaseWeapon w => w.Quality == WeaponQuality.Regular && CraftResources.IsStandard(w.Resource) &&
                            w.HitPoints >= w.MaxHitPoints,
            BaseArmor a => a.Quality == ArmorQuality.Regular && CraftResources.IsStandard(a.Resource) &&
                           a.HitPoints >= a.MaxHitPoints,
            BaseClothing c => c.Quality == ClothingQuality.Regular && CraftResources.IsStandard(c.Resource) &&
                              c.HitPoints >= c.MaxHitPoints,
            BaseJewel j => CraftResources.IsStandard(j.Resource),
            _           => true
        };

    // The most resist points crafting alone gives an exceptional piece of armour (BaseArmor.OnCraft):
    // 15, and one for every 20 of Arms Lore, which ends at 120.
    private const int CraftedResists = 21;

    /// <summary>
    /// Does this item carry magic, which the market price of its type does not count? Properties, skill
    /// bonuses, resists, slayers and the old magic levels. What crafting alone gives an exceptional weapon
    /// (damage) or piece of armour (resists) is its quality, not magic.
    /// </summary>
    public static bool IsMagic(Item item) =>
        item switch
        {
            BaseWeapon w => w.DamageLevel != WeaponDamageLevel.Regular || w.AccuracyLevel != WeaponAccuracyLevel.Regular ||
                            w.DurabilityLevel != WeaponDurabilityLevel.Regular || HasSlayer(w) ||
                            !w.WeaponAttributes.IsEmpty || !w.SkillBonuses.IsEmpty || !w.AosElementDamages.IsEmpty ||
                            !w.Attributes.IsEmpty &&
                            (w.Quality != WeaponQuality.Exceptional || w.Attributes.Names != (uint)AosAttribute.WeaponDamage),
            BaseArmor a => a.ProtectionLevel != ArmorProtectionLevel.Regular || a.Durability != ArmorDurabilityLevel.Regular ||
                           !a.Attributes.IsEmpty || !a.ArmorAttributes.IsEmpty || !a.SkillBonuses.IsEmpty || HasMagicResists(a),
            BaseClothing c => !c.Attributes.IsEmpty || !c.ClothingAttributes.IsEmpty || !c.SkillBonuses.IsEmpty ||
                              !c.Resistances.IsEmpty,
            BaseJewel j => !j.Attributes.IsEmpty || !j.SkillBonuses.IsEmpty || !j.Resistances.IsEmpty,
            Spellbook b => !b.Attributes.IsEmpty || !b.SkillBonuses.IsEmpty || HasSlayer(b),
            ISlayer s   => HasSlayer(s), // instruments
            IAosItem o  => !o.Attributes.IsEmpty,
            _           => false
        };

    private static bool HasSlayer(ISlayer item) => item.Slayer != SlayerName.None || item.Slayer2 != SlayerName.None;

    private static bool HasMagicResists(BaseArmor a)
    {
        if (a.Quality != ArmorQuality.Exceptional)
        {
            return a.PhysicalBonus != 0 || a.FireBonus != 0 || a.ColdBonus != 0 || a.PoisonBonus != 0 || a.EnergyBonus != 0;
        }

        return a.PhysicalBonus + a.FireBonus + a.ColdBonus + a.PoisonBonus + a.EnergyBonus > CraftedResists;
    }

    /// <summary>Quality as a number for offers and checks; -1 for items without one.</summary>
    public static int QualityOf(Item item) =>
        item switch
        {
            BaseWeapon w   => (int)w.Quality,
            BaseArmor a    => (int)a.Quality,
            BaseClothing c => (int)c.Quality,
            _              => -1
        };

    // ---- What a bot buys ----------------------------------------------------------

    /// <summary>
    /// How many of <paramref name="type"/> this bot would buy now (0 = none): crafters their
    /// trade's materials, mages reagents, adventurers and mages bandages, merchants what is on
    /// their want list. Non-stacking goods one at a time.
    /// </summary>
    public static int WantedAmount(BotBrain brain, PlayerMobile bot, Type type)
    {
        var profile = brain?.Profile;

        if (profile == null || bot?.Backpack == null || !MarketPrices.IsTraded(type))
        {
            return 0;
        }

        var job = profile.Job?.ToLowerInvariant();
        var held = Held(bot, type);

        if (job == "crafter" && IsMaterialOf(BotCrafting.SpecOf(profile), type))
        {
            return Math.Max(0, MaterialKeep - held);
        }

        if (job == "mage" && Array.IndexOf(Reagents, type) >= 0)
        {
            return Math.Max(0, BotConfig.MageReagentsWanted * 3 - held);
        }

        if ((job == "mage" || job == "adventurer") && type == typeof(Bandage))
        {
            return Math.Max(0, BandageKeep - held);
        }

        if (job == "merchant" && profile.WantList is { Count: > 0 } wants)
        {
            foreach (var want in wants)
            {
                if (BotEconomy.MatchesWholeWords(type.Name, want))
                {
                    return Stacks(type) ? MerchantStack : 1;
                }
            }
        }

        return 0;
    }

    /// <summary>Why <see cref="WantedAmount"/> is 0 for this bot and type, for the market log.</summary>
    public static string WhyNotWanted(BotBrain brain, PlayerMobile bot, Type type)
    {
        var profile = brain?.Profile;

        if (profile == null || bot?.Backpack == null)
        {
            return "no pack";
        }

        if (!MarketPrices.IsTraded(type))
        {
            return "not a traded type";
        }

        var job = profile.Job?.ToLowerInvariant();
        var held = Held(bot, type);

        if (job == "crafter" && IsMaterialOf(BotCrafting.SpecOf(profile), type))
        {
            return $"demand met (holds {held} in pack and bank, keeps {MaterialKeep})";
        }

        if (job == "mage" && Array.IndexOf(Reagents, type) >= 0)
        {
            return $"demand met (holds {held} in pack and bank, keeps {BotConfig.MageReagentsWanted * 3})";
        }

        if ((job == "mage" || job == "adventurer") && type == typeof(Bandage))
        {
            return $"demand met (holds {held} in pack and bank, keeps {BandageKeep})";
        }

        if (job == "merchant")
        {
            return "not on its want list";
        }

        var what = job == "crafter" ? BotCrafting.SpecOf(profile).Label : job ?? "no job";
        return $"does not use it ({what})";
    }

    private static bool IsMaterialOf(CraftSpec spec, Type type)
    {
        foreach (var group in spec.Materials)
        {
            if (Array.IndexOf(group, type) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    private static int Held(PlayerMobile bot, Type type)
    {
        var held = (long)(bot.Backpack?.GetAmount(type) ?? 0) + (bot.FindBankNoCreate()?.GetAmount(type) ?? 0);
        return (int)Math.Min(held, int.MaxValue);
    }

    private static readonly Dictionary<Type, bool> _stacks = new();

    /// <summary>True if items of this type stack (read once from a new item, then cached).</summary>
    public static bool Stacks(Type type)
    {
        if (_stacks.TryGetValue(type, out var stacks))
        {
            return stacks;
        }

        stacks = false;

        try
        {
            if (type.CreateInstance<Item>() is { } probe)
            {
                stacks = probe.Stackable;
                probe.Delete();
            }
        }
        catch (Exception)
        {
            // No usable constructor: treat as one-at-a-time.
        }

        return _stacks[type] = stacks;
    }

    // ---- What a bot sells ---------------------------------------------------------

    /// <summary>
    /// Is this item one the bot may sell? In its backpack (top level), tradeable, a traded type,
    /// and its own: made by it (crafter), ore or ingots (miner), or bought by it and not magic (merchant).
    /// </summary>
    public static bool IsOwnGoods(BotBrain brain, PlayerMobile bot, Item item, Func<Item, bool> madeFilter = null)
    {
        if (brain?.Profile == null || bot?.Backpack == null || item?.Parent != bot.Backpack || !IsTradeable(item) ||
            !MarketPrices.IsTraded(item.GetType()))
        {
            return false;
        }

        return brain.Profile.Job?.ToLowerInvariant() switch
        {
            "crafter"  => (madeFilter ?? BotCrafting.MadeFilter(bot, BotCrafting.SpecOf(brain.Profile)))(item),
            "miner"    => Array.IndexOf(MinerGoods, item.GetType()) >= 0 && item.Hue == 0,
            "merchant" => IsBought(bot, item) && !IsMagic(item),
            _          => false
        };
    }

    /// <summary>The bot's own goods of <paramref name="type"/> in its backpack, top level.</summary>
    public static List<Item> OwnGoodsOf(BotBrain brain, PlayerMobile bot, Type type)
    {
        var list = new List<Item>();

        if (bot?.Backpack == null)
        {
            return list;
        }

        Func<Item, bool> made = null;

        if (BotCrafting.IsCrafter(brain.Profile))
        {
            made = BotCrafting.MadeFilter(bot, BotCrafting.SpecOf(brain.Profile));
        }

        foreach (var item in bot.Backpack.Items)
        {
            if (item.GetType() == type && IsOwnGoods(brain, bot, item, made))
            {
                list.Add(item);
            }
        }

        return list;
    }

    /// <summary>Every item the bot could sell now, top level of its backpack.</summary>
    public static List<Item> AllOwnGoods(BotBrain brain, PlayerMobile bot)
    {
        var list = new List<Item>();

        if (bot?.Backpack == null)
        {
            return list;
        }

        Func<Item, bool> made = null;

        if (BotCrafting.IsCrafter(brain.Profile))
        {
            made = BotCrafting.MadeFilter(bot, BotCrafting.SpecOf(brain.Profile));
        }

        foreach (var item in bot.Backpack.Items)
        {
            if (IsOwnGoods(brain, bot, item, made))
            {
                list.Add(item);
            }
        }

        return list;
    }

    // ---- Merchant purchases -------------------------------------------------------

    // Bot serial -> non-stacking items it bought, and units of stacking types it bought.
    private static readonly Dictionary<uint, HashSet<uint>> _boughtItems = new();
    private static readonly Dictionary<uint, Dictionary<Type, int>> _boughtUnits = new();

    /// <summary>A bot now holds <paramref name="amount"/> of goods it bought (a trade or a player vendor).</summary>
    public static void NoteBought(Mobile bot, Item item, Type type, int amount)
    {
        if (bot == null || type == null || amount <= 0)
        {
            return;
        }

        if (item != null && !item.Stackable)
        {
            if (!_boughtItems.TryGetValue(bot.Serial.Value, out var set))
            {
                _boughtItems[bot.Serial.Value] = set = new HashSet<uint>();
            }

            set.Add(item.Serial.Value);
        }
        else
        {
            if (!_boughtUnits.TryGetValue(bot.Serial.Value, out var units))
            {
                _boughtUnits[bot.Serial.Value] = units = new Dictionary<Type, int>();
            }

            units[type] = (int)Math.Min((long)units.GetValueOrDefault(type) + amount, int.MaxValue);
        }

        MarketPrices.Dirty = true;
    }

    /// <summary>Goods leave the bot (sold or listed): they no longer count as bought stock.</summary>
    public static void NoteGone(Mobile bot, Item item, int amount)
    {
        if (bot == null || item == null)
        {
            return;
        }

        if (!item.Stackable)
        {
            if (_boughtItems.TryGetValue(bot.Serial.Value, out var set) && set.Remove(item.Serial.Value))
            {
                MarketPrices.Dirty = true;
            }

            return;
        }

        if (_boughtUnits.TryGetValue(bot.Serial.Value, out var units) && units.TryGetValue(item.GetType(), out var have))
        {
            var left = have - amount;

            if (left > 0)
            {
                units[item.GetType()] = left;
            }
            else
            {
                units.Remove(item.GetType());
            }

            MarketPrices.Dirty = true;
        }
    }

    private static bool IsBought(PlayerMobile bot, Item item) =>
        item.Stackable
            ? _boughtUnits.TryGetValue(bot.Serial.Value, out var units) && units.GetValueOrDefault(item.GetType()) > 0
            : _boughtItems.TryGetValue(bot.Serial.Value, out var set) && set.Contains(item.Serial.Value);

    /// <summary>How many bought units of a stacking type the merchant may still sell.</summary>
    public static int BoughtUnits(Mobile bot, Type type) =>
        bot != null && _boughtUnits.TryGetValue(bot.Serial.Value, out var units) ? units.GetValueOrDefault(type) : 0;

    public static void Forget(uint bot)
    {
        if (_boughtItems.Remove(bot) | _boughtUnits.Remove(bot))
        {
            MarketPrices.Dirty = true;
        }
    }

    internal static Dictionary<uint, List<uint>> CopyBoughtItems()
    {
        var copy = new Dictionary<uint, List<uint>>(_boughtItems.Count);

        foreach (var (bot, set) in _boughtItems)
        {
            copy[bot] = new List<uint>(set);
        }

        return copy;
    }

    internal static Dictionary<uint, Dictionary<string, int>> CopyBoughtUnits()
    {
        var copy = new Dictionary<uint, Dictionary<string, int>>(_boughtUnits.Count);

        foreach (var (bot, units) in _boughtUnits)
        {
            var d = new Dictionary<string, int>(units.Count);

            foreach (var (type, n) in units)
            {
                d[type.FullName!] = n;
            }

            copy[bot] = d;
        }

        return copy;
    }

    // A bot that is gone, or was made after the file was written, did not buy these goods. A file
    // with no time in it (from before 2.11.0) cannot tell, so all of it is kept.
    private static bool IsOwnRecord(uint bot, DateTime? savedAt) =>
        savedAt is not { } at || World.FindMobile((Serial)bot) != null &&
        !(BotIdentity.TryGetCreated(bot, out var created) && BotIdentity.IsFromEarlierOwner(at, created));

    internal static void LoadBought(
        Dictionary<uint, List<uint>> items, Dictionary<uint, Dictionary<string, int>> units, DateTime? savedAt = null
    )
    {
        _boughtItems.Clear();
        _boughtUnits.Clear();

        if (items != null)
        {
            foreach (var (bot, list) in items)
            {
                if (list != null && IsOwnRecord(bot, savedAt))
                {
                    _boughtItems[bot] = new HashSet<uint>(list);
                }
            }
        }

        if (units != null)
        {
            foreach (var (bot, d) in units)
            {
                if (d == null || !IsOwnRecord(bot, savedAt))
                {
                    continue;
                }

                var map = new Dictionary<Type, int>();

                foreach (var (name, n) in d)
                {
                    if (n > 0 && AssemblyHandler.FindTypeByFullName(name, false) is { } type && type.IsSubclassOf(typeof(Item)))
                    {
                        map[type] = n;
                    }
                }

                _boughtUnits[bot] = map;
            }
        }
    }

    internal static void ClearForTests()
    {
        _boughtItems.Clear();
        _boughtUnits.Clear();
        _names = null;
    }
}
