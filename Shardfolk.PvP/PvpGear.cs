// =====================================================================================
//  Shardfolk.PvP / PvpGear.cs
//
//  A killer's armour, shield and weapon are ordinary items it paid for: they drop when it dies
//  and whoever kills it may keep them. It attacks nobody until it wears a whole set of its own.
//  Until then it keeps the free outfit every bot has; a free piece goes when the bought one for
//  that place is put on, and it never gets another (PvpAddon.BuysOwnKit, which the core asks on
//  every path that dresses a bot). Clothes and a mage's spellbook stay free.
//
//  What it needs is what the outfit rules give its level. A piece NPCs buy for as much as they
//  sell it for is left out, asked of the shops' prices at run time: buying such a piece and
//  handing it to a player would make gold.
//
//  When a bot stops being a killer, what it wears becomes its outfit like any other bot's
//  (Release); becoming one again starts with buying.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Items;
using Server.Mobiles;

namespace Server.Shardfolk;

/// <summary>One place in a killer's set and what may go there, best first.</summary>
public readonly record struct GearNeed(Layer Layer, Type[] Types)
{
    public Type Best => Types[0];
}

public static class PvpGear
{
    /// <summary>A killer on a facet that is on: only such a bot buys its own.</summary>
    internal static bool Applies(PvpState state) => state is { Role: PvpRole.Killer, Active: true };

    /// <summary>
    /// NPCs sell it, and for more than any NPC pays for it. False too while what NPCs pay is not known.
    /// </summary>
    internal static bool IsUsable(Type type, out int price)
    {
        price = 0;

        return type != null && BotPrices.NpcBuyPricesKnown && BotPrices.TryGetNpcPrice(type, out price) && price > 0 &&
               (!BotPrices.TryGetNpcBuyPrice(type, out var paid) || paid < price);
    }

    /// <summary>The set the bot needs at its level, most important first; places no shop sells anything for are left out.</summary>
    internal static List<GearNeed> Needs(PvpState state, PlayerMobile bot)
    {
        var profile = state.Profile;
        Func<SkillName, double> skill = s => bot.Skills[s].Base;
        var level = BotOutfitBuilder.RoleOf(profile.Job) == OutfitRole.Mage ? BotOutfitBuilder.MageLevel(skill) : BotOutfitBuilder.FighterLevel(skill);
        var needs = new List<GearNeed>();

        foreach (var piece in BotOutfits.GearFor(bot, profile, Math.Max(level, profile.OutfitTier)))
        {
            var types = new List<Type>(1 + piece.Fallbacks.Length);
            Add(types, piece.Type);

            foreach (var other in piece.Fallbacks)
            {
                Add(types, other);
            }

            if (types.Count > 0)
            {
                needs.Add(new GearNeed(piece.Layer, types.ToArray()));
            }
        }

        return needs;
    }

    private static void Add(List<Type> types, string piece)
    {
        if (BotOutfits.TypeOf(piece) is { } type && IsUsable(type, out _) && !types.Contains(type))
        {
            types.Add(type);
        }
    }

    /// <summary>The pieces of its set it does not have, worn or in its pack.</summary>
    internal static List<GearNeed> Missing(PvpState state, PlayerMobile bot)
    {
        var missing = Needs(state, bot);
        missing.RemoveAll(need => Find(state, bot, need) != null);
        return missing;
    }

    /// <summary>The bot's own ordinary piece for this place: worn, else in the pack (a spell knocks a weapon there), or null.</summary>
    internal static Item Find(PvpState state, PlayerMobile bot, GearNeed need)
    {
        foreach (var item in bot.Items)
        {
            if (IsOwn(state, item) && Fills(item, need))
            {
                return item;
            }
        }

        if (bot.Backpack is { } pack)
        {
            foreach (var item in pack.Items)
            {
                if (IsOwn(state, item) && Fills(item, need))
                {
                    return item;
                }
            }
        }

        return null;
    }

    /// <summary>A piece it paid for: what it finds on a monster or is handed by a player is goods like any other.</summary>
    internal static bool IsOwn(PvpState state, Item item) =>
        item is { Deleted: false, Movable: true, LootType: LootType.Regular } && state.Bought.Contains(item.Serial.Value) && BotOutfits.IsGear(item);

    /// <summary>It has paid for this one. Pieces that are gone from the world are forgotten.</summary>
    internal static void NoteBought(PvpState state, Item item)
    {
        state.Bought.RemoveWhere(serial => World.FindItem((Serial)serial) is null or { Deleted: true });
        state.Bought.Add(item.Serial.Value);
        state.Keep();
    }

    // A weapon has to be for the skill it fights with. Any armour for that place will do.
    private static bool Fills(Item item, GearNeed need) =>
        item is BaseWeapon
            ? need.Best.IsSubclassOf(typeof(BaseWeapon)) &&
              BotOutfitBuilder.WeaponSkillOf(item.GetType().Name) == BotOutfitBuilder.WeaponSkillOf(need.Best.Name)
            : need.Best.IsSubclassOf(typeof(BaseArmor)) && item.Layer == need.Layer;

    /// <summary>What these pieces cost at the cheapest NPC.</summary>
    internal static int PriceOf(List<GearNeed> needs)
    {
        long price = 0;

        foreach (var need in needs)
        {
            price += BotPrices.TryGetNpcPrice(need.Best, out var one) ? one : 0;
        }

        return (int)Math.Min(price, int.MaxValue);
    }

    internal static long Gold(PlayerMobile bot) => (long)BotEconomy.PackGold(bot) + Banker.GetBalance(bot);

    /// <summary>It has bought something already: its first set is under way or done.</summary>
    internal static bool HasBegun(PvpState state, PlayerMobile bot)
    {
        foreach (var item in bot.Items)
        {
            if (IsOwn(state, item))
            {
                return true;
            }
        }

        return bot.Backpack is { } pack && pack.Items.Exists(i => IsOwn(state, i));
    }

    /// <summary>Why a killer may not attack for want of gear, or null: it has a whole set of its own.</summary>
    internal static string WhyNotReady(PvpState state, PlayerMobile bot)
    {
        var needs = Needs(state, bot);

        if (needs.Count == 0)
        {
            return "no shop sells armour or a weapon it could use";
        }

        needs.RemoveAll(need => Find(state, bot, need) != null);
        return needs.Count == 0 ? null : $"it still has to buy {NamesOf(needs)} ({PriceOf(needs)} gold; it has {Gold(bot)})";
    }

    internal static string NamesOf(List<GearNeed> needs)
    {
        var names = new List<string>(needs.Count);

        foreach (var need in needs)
        {
            names.Add(NameOf(need.Best));
        }

        return string.Join(", ", names);
    }

    internal static string NameOf(Type type) => BotPrompt.Words(type.Name).ToLowerInvariant();

    /// <summary>
    /// Puts on what it carries: its own pieces, and free ones put in its pack earlier (never in place of its own). With a
    /// whole set of its own the free gear that is left goes to <paramref name="takenOff"/>, or is deleted without one.
    /// </summary>
    internal static void PutOn(PvpState state, PlayerMobile bot, Action<Item> takenOff = null)
    {
        if (bot.Backpack is not { } pack || !bot.Alive)
        {
            return;
        }

        var needs = Needs(state, bot);
        var whole = needs.Count > 0;

        foreach (var need in needs)
        {
            var item = Find(state, bot, need);
            whole &= item != null;

            if (item != null && item.Parent == pack && !(bot.FindItemOnLayer(item.Layer) is { } worn && IsOwn(state, worn)))
            {
                BotOutfits.WearOwn(bot, state.Profile, item, takenOff);
            }
        }

        List<Item> free = null;

        foreach (var item in pack.Items)
        {
            if (BotOutfits.IsStowedOutfit(item) && BotOutfits.IsGear(item))
            {
                (free ??= []).Add(item);
            }
        }

        if (whole)
        {
            foreach (var item in bot.Items)
            {
                if (BotOutfits.IsOutfit(item) && BotOutfits.IsGear(item))
                {
                    (free ??= []).Add(item);
                }
            }
        }

        if (free == null)
        {
            return;
        }

        foreach (var item in free)
        {
            if (!whole)
            {
                bot.EquipItem(item);
            }
            else if (takenOff != null)
            {
                takenOff(item);
            }
            else
            {
                item.Delete();
            }
        }
    }

    /// <summary>It is no killer any more: what it wears is its outfit now, blessed and fixed like any other bot's.</summary>
    internal static void Release(PvpState state)
    {
        if (World.FindMobile((Serial)state.Profile.Serial) is PlayerMobile { Deleted: false } bot)
        {
            BotOutfits.Adopt(bot);
        }

        state.SettleFor = null;
        state.GearFails = 0;
        state.GearWhy = null;
        state.SavingKnown = false;
        ForgetDemand();

        if (state.Bought.Count > 0)
        {
            state.Bought.Clear();
            state.Keep();
        }
    }

    // ---- What it saves for ---------------------------------------------------------------

    private const long SavingMs = 10 * 60 * 1000;

    /// <summary>The gold it wants to have left after anything else it buys: its reserve and a whole new set. Worked out every ten minutes.</summary>
    internal static int SavingFor(PvpState state, PlayerMobile bot)
    {
        var now = Core.TickCount;

        if (!state.SavingKnown || now - state.SavingAt >= SavingMs)
        {
            state.SavingKnown = true;
            state.SavingAt = now;
            state.Saving = PriceOf(Needs(state, bot));
        }

        return (int)Math.Min(int.MaxValue, (long)state.Saving + state.Profile.GoldReserve);
    }

    /// <summary>How far the killers are with their sets, for [BotPvp and the log: a whole set, able to pay for one, saving, and what the savers lack.</summary>
    internal static string Overview()
    {
        int whole = 0, able = 0, saving = 0;
        long lacking = 0;
        var most = 0L;

        foreach (var state in PvpRoles.All)
        {
            if (!Applies(state) || World.FindMobile((Serial)state.Profile.Serial) is not PlayerMobile { Deleted: false } bot)
            {
                continue;
            }

            var missing = Missing(state, bot);
            var lacks = PriceOf(missing) - PvpShopping.Budget(state, bot);

            if (missing.Count == 0)
            {
                whole++;
            }
            else if (lacks <= 0)
            {
                able++;
            }
            else
            {
                saving++;
                lacking += lacks;
                most = Math.Max(most, lacks);
            }
        }

        return $"Killers' gear: {whole} have a whole set of their own, {able} can pay for what they lack, {saving} still save" +
               (saving > 0 ? $" ({lacking / saving} gold short on average, {most} at most)" : "");
    }

    // ---- What shops could stock --------------------------------------------------------

    private const long DemandMs = 5 * 60 * 1000;

    private static readonly List<(Map Map, Point3D Home, Type Type)> _demand = new();
    private static bool _demandKnown;
    private static long _demandAt;

    /// <summary>How many killers that live within reach of a shop lack this piece and could pay for it. Looked up every five minutes.</summary>
    internal static int Demand(Map map, Point3D shop, Type type)
    {
        if (!PvpFacets.IsOn(map) || PvpConfig.GearFrom == "npc")
        {
            return 0;
        }

        var now = Core.TickCount;

        if (!_demandKnown || now - _demandAt >= DemandMs)
        {
            _demandKnown = true;
            _demandAt = now;
            LookUpDemand();
        }

        var range = PvpShopping.SearchTiles;
        var n = 0;

        foreach (var (on, home, lacks) in _demand)
        {
            if (lacks == type && on == map && BotEconomy.Distance(home, shop) <= range)
            {
                n++;
            }
        }

        return n;
    }

    private static void LookUpDemand()
    {
        _demand.Clear();

        foreach (var state in PvpRoles.All)
        {
            if (!Applies(state) || World.FindMobile((Serial)state.Profile.Serial) is not PlayerMobile { Deleted: false } bot ||
                PvpFacets.Find(state.Profile.HomeMap) is not { } map)
            {
                continue;
            }

            var missing = Missing(state, bot);
            var budget = PvpShopping.Budget(state, bot);

            // It does not begin a first set before it can pay for all of it.
            if (missing.Count == 0 || !HasBegun(state, bot) && budget < PriceOf(missing))
            {
                continue;
            }

            var home = new Point3D(state.Profile.HomeX, state.Profile.HomeY, state.Profile.HomeZ);

            foreach (var need in missing)
            {
                var type = PvpShopping.TypeFor(state, need);

                if (BotPrices.TryGetNpcPrice(type, out var price) && price <= budget)
                {
                    budget -= price;
                    _demand.Add((map, home, type));
                }
            }
        }
    }

    internal static void ForgetDemand() => _demandKnown = false;
}
