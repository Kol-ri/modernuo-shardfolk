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
//  Two lists come out of that. Missing: places of its set with nothing of its own in them; it attacks
//  nobody until they are filled. Upgrades: what a killer with a whole set would wear instead now
//  that its level is higher or it is stronger, also in places its set did not have; it attacks all
//  the same. So the places its set has are kept (PvpState.Places) from when it is first complete.
//  Only ever a step up (IsBetter), and a piece it settled for is good enough until its next level
//  (PvpState.GoodEnough). What a better piece replaces goes at once (DropSpares).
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

    /// <summary>The level it dresses for: what its skills give, and never lower than before.</summary>
    internal static int LevelOf(PvpState state, PlayerMobile bot)
    {
        Func<SkillName, double> skill = s => bot.Skills[s].Base;
        var level = BotOutfitBuilder.RoleOf(state.Profile.Job) == OutfitRole.Mage ? BotOutfitBuilder.MageLevel(skill) : BotOutfitBuilder.FighterLevel(skill);
        return Math.Max(level, state.Profile.OutfitTier);
    }

    /// <summary>
    /// The set the bot needs at its level, most important first; places no shop sells anything for are left out, and a
    /// shield while its own weapon takes both hands.
    /// </summary>
    internal static List<GearNeed> Needs(PvpState state, PlayerMobile bot)
    {
        var needs = new List<GearNeed>();

        foreach (var piece in BotOutfits.GearFor(bot, state.Profile, LevelOf(state, bot)))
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

        if (needs.Exists(need => IsShield(need.Best)) && needs.Find(need => IsWeapon(need.Best)) is { Types: not null } weapon &&
            Find(state, bot, weapon) is { } own && TakesBothHands(own))
        {
            needs.RemoveAll(need => IsShield(need.Best));
        }

        return needs;
    }

    private static bool IsShield(Type type) => type.IsSubclassOf(typeof(BaseShield));

    private static bool IsWeapon(Type type) => type.IsSubclassOf(typeof(BaseWeapon));

    private static bool TakesBothHands(Item item) => item is BaseWeapon && LayerOf(item) == Layer.TwoHanded;

    // By the outfit rules: the item itself need not know its layer yet.
    private static Layer LayerOf(Item item) =>
        BotOutfits.Rules is { } rules && rules.TryGet(item.GetType().Name, out var rule) ? rule.Layer : item.Layer;

    /// <summary>The place in a set: a weapon's is always the same one, whichever hands it takes; the other hand's is the shield's.</summary>
    internal static Layer PlaceOf(GearNeed need) => IsWeapon(need.Best) ? Layer.OneHanded : need.Layer;

    private static Layer PlaceOf(Item item) => item is BaseWeapon ? Layer.OneHanded : LayerOf(item);

    private static void Add(List<Type> types, string piece)
    {
        if (BotOutfits.TypeOf(piece) is { } type && IsUsable(type, out _) && !types.Contains(type))
        {
            types.Add(type);
        }
    }

    /// <summary>The pieces of its set it does not have, worn or in its pack. Once it had a whole set, only the places that had.</summary>
    internal static List<GearNeed> Missing(PvpState state, PlayerMobile bot)
    {
        var missing = Needs(state, bot);
        missing.RemoveAll(need => Find(state, bot, need) != null || !IsOfItsSet(state, need));
        return missing;
    }

    private static bool IsOfItsSet(PvpState state, GearNeed need) => state.Places.Count == 0 || state.Places.Contains(PlaceOf(need));

    /// <summary>
    /// What it would wear instead of what it has, or in a place its set does not have yet; each with only the types that are
    /// a step up. Pieces it lacks are not in it: those come first (<see cref="Missing"/>).
    /// </summary>
    internal static List<GearNeed> Upgrades(PvpState state, PlayerMobile bot)
    {
        var level = LevelOf(state, bot);
        var upgrades = new List<GearNeed>();

        foreach (var need in Needs(state, bot))
        {
            var own = Find(state, bot, need);

            if (own == null && IsOfItsSet(state, need))
            {
                continue;
            }

            // By its own strength: a blessing wears off, and the piece would come off with it.
            var types = Array.FindAll(
                need.Types,
                type => IsBetter(bot, type, own) && (!BotOutfits.Rules.TryGet(type.Name, out var rule) || rule.Str <= bot.RawStr)
            );

            if (types.Length > 0 && !(state.GoodEnough.TryGetValue(PlaceOf(need), out var settled) && settled == (types[0].Name, level)))
            {
                upgrades.Add(new GearNeed(need.Layer, types));
            }
        }

        return upgrades;
    }

    /// <summary>A step up from <paramref name="own"/> (null: nothing there).</summary>
    internal static bool IsBetter(PlayerMobile bot, Type type, Item own) => own == null || Below(bot, type) < Below(bot, own.GetType());

    // How far below the best it is, to compare pieces for one place. A weapon counts first by the level of its skill, so
    // that one of another skill is a step up only when the bot is a level better with it, or it is a better make.
    private static int Below(PlayerMobile bot, Type type)
    {
        const int levels = 4;
        const int rungs = 100;

        var rung = BotOutfitBuilder.RungOf(type.Name);

        if (rung < 0)
        {
            return int.MaxValue;
        }

        return BotOutfitBuilder.WeaponSkillOf(type.Name) is { } skill ? (levels - BotOutfitBuilder.LevelOf(bot.Skills[skill].Base)) * rungs + rung : rung;
    }

    /// <summary>Its set is complete: from now on what is missing is judged by the places it has filled.</summary>
    internal static void NoteWhole(PvpState state, PlayerMobile bot)
    {
        var needs = Needs(state, bot);

        if (needs.Count == 0 || needs.Exists(need => Find(state, bot, need) == null && IsOfItsSet(state, need)))
        {
            return;
        }

        var more = false;

        foreach (var need in needs)
        {
            more |= Find(state, bot, need) != null && state.Places.Add(PlaceOf(need));
        }

        if (more)
        {
            state.Keep();
        }
    }

    /// <summary>
    /// The bot's own ordinary piece for this place, or null: the best it has, and of equals the one it wears. It may be in
    /// the pack (a spell knocks a weapon there).
    /// </summary>
    internal static Item Find(PvpState state, PlayerMobile bot, GearNeed need)
    {
        var place = PlaceOf(need);
        return Better(state, bot, bot.Backpack?.Items, place, Better(state, bot, bot.Items, place, null));
    }

    private static Item Better(PvpState state, PlayerMobile bot, List<Item> items, Layer place, Item than)
    {
        foreach (var item in items ?? [])
        {
            if (IsOwn(state, item) && PlaceOf(item) == place && IsBetter(bot, item.GetType(), than))
            {
                than = item;
            }
        }

        return than;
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
        if (Needs(state, bot).Count == 0)
        {
            return "no shop sells armour or a weapon it could use";
        }

        var missing = Missing(state, bot);
        return missing.Count == 0 ? null : $"it still has to buy {NamesOf(missing)} ({PriceOf(missing)} gold; it has {Gold(bot)})";
    }

    /// <summary>"plate chest for its chain chest, plate helm where it has none".</summary>
    internal static string DescribeUpgrades(PvpState state, PlayerMobile bot, List<GearNeed> upgrades)
    {
        var names = new List<string>(upgrades.Count);

        foreach (var need in upgrades)
        {
            names.Add($"{NameOf(need.Best)} {(Find(state, bot, need) is { } own ? $"for its {NameOf(own.GetType())}" : "where it has none")}");
        }

        return string.Join(", ", names);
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
    /// Puts on what it carries: its own pieces, the best for each place, and free ones put in its pack earlier (never in
    /// place of its own). Its own pieces that are of no more use go, and with a whole set of its own the free gear that is
    /// left: to <paramref name="takenOff"/>, or deleted without one.
    /// </summary>
    internal static void PutOn(PvpState state, PlayerMobile bot, Action<Item> takenOff = null)
    {
        if (bot.Backpack is not { } pack || !bot.Alive)
        {
            return;
        }

        var needs = Needs(state, bot);

        foreach (var need in needs)
        {
            // In the pack it is better than what the bot wears of its own there, if anything.
            if (Find(state, bot, need) is { } item && item.Parent == pack)
            {
                BotOutfits.WearOwn(bot, state.Profile, item, takenOff);
            }
        }

        DropSpares(state, bot, pack, takenOff);
        NoteWhole(state, bot);

        var whole = needs.Count > 0 && Missing(state, bot).Count == 0;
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

    // Its own pieces in the pack that what it wears of its own is as good as, and a shield beside a weapon for both hands.
    private static void DropSpares(PvpState state, PlayerMobile bot, Container pack, Action<Item> takenOff)
    {
        var bothHands = bot.Items.Exists(item => IsOwn(state, item) && TakesBothHands(item));
        List<Item> spares = null;

        foreach (var item in pack.Items)
        {
            if (IsOwn(state, item) &&
                (bothHands && item is BaseShield ||
                    Better(state, bot, bot.Items, PlaceOf(item), null) is { } worn && !IsBetter(bot, item.GetType(), worn)))
            {
                (spares ??= []).Add(item);
            }
        }

        if (spares == null)
        {
            return;
        }

        foreach (var item in spares)
        {
            if (bothHands && item is BaseShield)
            {
                state.Places.Remove(Layer.TwoHanded);
                state.GoodEnough.Remove(Layer.TwoHanded);
            }

            state.Bought.Remove(item.Serial.Value);

            if (takenOff != null)
            {
                takenOff(item);
            }
            else
            {
                item.Delete();
            }
        }

        state.Keep();
    }

    /// <summary>It is no killer any more: what it wears is its outfit now, blessed and fixed like any other bot's.</summary>
    internal static void Release(PvpState state)
    {
        if (World.FindMobile((Serial)state.Profile.Serial) is PlayerMobile { Deleted: false } bot)
        {
            BotOutfits.Adopt(bot);
        }

        state.Gear = new GearTrips();
        state.Upgrade = new GearTrips();
        state.SavingKnown = false;
        ForgetDemand();

        if (state.Bought.Count > 0 || state.Places.Count > 0 || state.GoodEnough.Count > 0)
        {
            state.Bought.Clear();
            state.Places.Clear();
            state.GoodEnough.Clear();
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

    /// <summary>
    /// How far the killers are with their sets, for [BotPvp and the log: a whole set, able to pay for one, saving, and what
    /// the savers lack; and apart from that, which of those with a whole set want better pieces.
    /// </summary>
    internal static string Overview()
    {
        int whole = 0, able = 0, saving = 0, upgrading = 0, upgrades = 0, canUpgrade = 0;
        long lacking = 0;
        var most = 0L;

        foreach (var state in PvpRoles.All)
        {
            if (!Applies(state) || World.FindMobile((Serial)state.Profile.Serial) is not PlayerMobile { Deleted: false } bot)
            {
                continue;
            }

            var missing = Missing(state, bot);
            var budget = PvpShopping.Budget(state, bot);
            var lacks = PriceOf(missing) - budget;

            if (missing.Count == 0)
            {
                whole++;
                var better = Upgrades(state, bot);
                upgrades += better.Count;
                upgrading += better.Count > 0 ? 1 : 0;
                canUpgrade += better.Exists(need => BotPrices.TryGetNpcPrice(PvpShopping.TypeFor(state.Upgrade, need), out var price) && price <= budget) ? 1 : 0;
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
               (saving > 0 ? $" ({lacking / saving} gold short on average, {most} at most)" : "") +
               $". Upgrades: {upgrading} with a whole set want better pieces for their level" +
               (upgrading > 0 ? $" ({upgrades} in all), {canUpgrade} can pay for one now" : "");
    }

    // ---- What shops could stock --------------------------------------------------------

    private const long DemandMs = 5 * 60 * 1000;

    private static readonly List<(Map Map, Point3D Home, Type Type)> _demand = new();
    private static bool _demandKnown;
    private static long _demandAt;

    /// <summary>How many killers that live within reach of a shop want this piece, missing or better than theirs, and could pay for it. Looked up every five minutes.</summary>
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

            var wanted = Missing(state, bot);
            var trips = state.Gear;
            var budget = PvpShopping.Budget(state, bot);

            // It does not begin a first set before it can pay for all of it.
            if (wanted.Count > 0 && !HasBegun(state, bot) && budget < PriceOf(wanted))
            {
                continue;
            }

            if (wanted.Count == 0)
            {
                wanted = Upgrades(state, bot);
                trips = state.Upgrade;
            }

            var home = new Point3D(state.Profile.HomeX, state.Profile.HomeY, state.Profile.HomeZ);

            foreach (var need in wanted)
            {
                var type = PvpShopping.TypeFor(trips, need);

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
