// =====================================================================================
//  Shardfolk.PvP / PvpShopping.cs
//
//  A killer buys the pieces of its set with its own gold, one trip and one piece at a time, at
//  the point where it plans its next job (IBotAddon.PlanGoal). Around its home first, then
//  further away by road up to gearSearchTiles; at each distance bots' shops before NPCs (gearFrom).
//
//    - It begins its first set only when it can pay for all of it. Later it buys what it lacks as
//      it can afford it.
//    - A bot's shop may ask anything below the NPC price: bots otherwise never pay a shop's asking
//      price (BotEconomy.BuyListing is the one way past that). Never from a player's vendor.
//    - A trip that fails, or finds no shop, waits 10 minutes, then twice as long each time, up to
//      2 hours. After every third it settles for the next best piece for that place.
//    - With nothing missing it buys upgrades (PvpGear.Upgrades) the same way, but on their own clock:
//      a failed one never holds up a piece it has lost, and it settles only for a step up.
//    - Criminals wait until the flag is gone; a murderer goes only where guards let it live.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Logging;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class PvpShopping
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(PvpShopping));

    internal const int RetryMs = 10 * 60 * 1000;
    internal const int MaxRetryMs = 2 * 60 * 60 * 1000;
    private const int FailsPerStep = 3;

    // Between its home's surroundings and the farthest it goes.
    private const int MiddleFactor = 4;

    /// <summary>
    /// One piece at one shop. <paramref name="Listing"/>: what a bot's shop has on offer, null at an NPC.
    /// <paramref name="Upgrade"/>: better than what it has, not missing.
    /// </summary>
    internal readonly record struct Offer(GearNeed Need, Type Type, Mobile Vendor, Item Listing, int Price, bool Upgrade = false);

    /// <summary>How far from home a killer goes for gear.</summary>
    internal static int SearchTiles => PvpConfig.GearSearchTiles > 0 ? PvpConfig.GearSearchTiles : BotConfig.MaxWorkDistance;

    /// <summary>What it may spend on gear: all but its reserve. What it saves for the set itself does not count against the set.</summary>
    internal static long Budget(PvpState state, PlayerMobile bot) => PvpGear.Gold(bot) - state.Profile.GoldReserve;

    /// <summary>The piece it wants for this place now: the best, or a lesser one after trips for that one that failed.</summary>
    internal static Type TypeFor(GearTrips trips, GearNeed need) => need.Types[Math.Min(StepsDown(trips, need), need.Types.Length - 1)];

    // Another level asks for another piece: it starts with the best again.
    private static int StepsDown(GearTrips trips, GearNeed need) =>
        trips.SettleFor != null && trips.SettleFor.TryGetValue(PvpGear.PlaceOf(need), out var settled) && settled.Aim == need.Best ? settled.Steps : 0;

    private static GearTrips TripsFor(PvpState state, bool upgrade) => upgrade ? state.Upgrade : state.Gear;

    /// <summary>From PlanGoal: a trip for one missing piece, or for a better one, if there is one to make now.</summary>
    internal static bool Plan(PvpState state, BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        if (BotDeathRobe.IsRobed(bot))
        {
            return false;
        }

        // What it took back from its corpse, whether or not it is time to buy.
        PvpGear.PutOn(state, bot);

        var level = PvpGear.LevelOf(state, bot);

        if (level != state.UpgradeLevel)
        {
            state.UpgradeLevel = level;
            state.Upgrade = new GearTrips();
        }

        var trips = TripsFor(state, PvpGear.Missing(state, bot).Count == 0);

        if (Core.TickCount - trips.NextAt < 0 || bot.Criminal)
        {
            return false;
        }

        if (Choose(state, brain, bot, out var why) is not { } offer)
        {
            trips.Why = why;
            return false;
        }

        trips.Why = null;
        PlanTrip(state, brain, bot, offer, plan);
        return true;
    }

    /// <summary>The way to the shop and the purchase.</summary>
    internal static void PlanTrip(PvpState state, BotBrain brain, PlayerMobile bot, Offer offer, Queue<BotStep> plan)
    {
        var vendor = offer.Vendor;
        var walk = BotStep.WalkTo($"heading to {vendor.Name} for {PvpGear.NameOf(offer.Type)}", bot.Map, vendor, BotConfig.ShopRange).Spread(SpotKind.Npc);

        walk.OnDropped = _ =>
        {
            if (brain.IsTargetBlocked(vendor))
            {
                (state.UnreachedShops ??= new HashSet<Mobile>()).Add(vendor);
                Failed(TripsFor(state, offer.Upgrade), offer.Need, $"could not get to {vendor.Name}");
            }
            else
            {
                // A fight or a player came between: that says nothing about the shop.
                TripsFor(state, offer.Upgrade).NextAt = Core.TickCount + 60_000;
            }

            PvpScene.Of(brain)?.TripOver($"{bot.Name} gave up the way to {vendor.Name}");
        };

        plan.Enqueue(walk);
        plan.Enqueue(
            BotStep.Do(
                $"buying {PvpGear.NameOf(offer.Type)}",
                b =>
                {
                    Buy(state, brain, b, offer);
                    PvpScene.Of(brain)?.TripOver(null);
                }
            )
        );
        plan.Enqueue(BotStep.Wait("trying it on", Utility.RandomMinMax(2, 5) * 1000));
    }

    /// <summary>The next piece to buy and where, or null with the reason; a search that finds no shop counts as a failed trip.</summary>
    internal static Offer? Choose(PvpState state, BotBrain brain, PlayerMobile bot, out string why)
    {
        why = null;
        var missing = PvpGear.Missing(state, bot);
        var upgrade = missing.Count == 0;

        if (upgrade)
        {
            missing = PvpGear.Upgrades(state, bot);
        }

        if (missing.Count == 0)
        {
            return null;
        }

        var trips = TripsFor(state, upgrade);
        var budget = Budget(state, bot);
        var wanted = new List<GearNeed>();
        var types = new List<Type>();
        var cheapest = int.MaxValue;

        foreach (var need in missing)
        {
            var type = TypeFor(trips, need);

            if (BotPrices.TryGetNpcPrice(type, out var price))
            {
                cheapest = Math.Min(cheapest, price);

                if (price <= budget)
                {
                    wanted.Add(need);
                    types.Add(type);
                }
            }
        }

        var all = PvpGear.PriceOf(missing);

        if (wanted.Count == 0 || budget < all && !upgrade && !PvpGear.HasBegun(state, bot))
        {
            why = wanted.Count == 0
                ? $"it saves for a piece of {cheapest} gold: it has {PvpGear.Gold(bot)} and keeps {state.Profile.GoldReserve}"
                : $"it saves for its first set of {all} gold: it has {PvpGear.Gold(bot)} and keeps {state.Profile.GoldReserve}";
            trips.NextAt = Core.TickCount + RetryMs;
            return null;
        }

        // The brain's own skip of a shopkeeper it could not get to may end just when the next trip is due: any other
        // shop first, and those again only when no other sells it.
        if (FindOffer(brain, bot, brain.Home, wanted, types, state.UnreachedShops) is { } offer)
        {
            return offer with { Upgrade = upgrade };
        }

        if (state.UnreachedShops != null)
        {
            state.UnreachedShops = null;

            if (FindOffer(brain, bot, brain.Home, wanted, types) is { } again)
            {
                return again with { Upgrade = upgrade };
            }
        }

        why = $"no shop within {SearchTiles} tiles of its home that it can go to sells {PvpGear.NameOf(types[0])}";
        Failed(trips, wanted[0], why);
        return null;
    }

    internal static Offer? FindOffer(
        BotBrain brain, PlayerMobile bot, Point3D from, List<GearNeed> wanted, List<Type> types, HashSet<Mobile> not = null
    )
    {
        var most = SearchTiles;
        var last = 0;

        foreach (var ring in (ReadOnlySpan<int>)[BotConfig.VendorSearchRange, BotConfig.VendorSearchRange * MiddleFactor, most])
        {
            var range = Math.Min(ring, most);

            if (range <= last)
            {
                continue;
            }

            last = range;

            if (PvpConfig.GearFrom != "npc" && FindListing(brain, bot, from, wanted, types, range, not) is { } listing)
            {
                return listing;
            }

            if (PvpConfig.GearFrom == "bots")
            {
                continue;
            }

            var i = BotEconomy.FindVendorSellingFirst(bot, from, range, types, out var vendor, v => not?.Contains(v) == true || !MayGo(brain, bot, v, from));

            if (i >= 0)
            {
                return new Offer(wanted[i], types[i], vendor, null, BotEconomy.NpcPriceAt(vendor, types[i]));
            }
        }

        return null;
    }

    // The most wanted piece a bot's shop has below the NPC price; of several shops the nearest to its home.
    private static Offer? FindListing(
        BotBrain brain, PlayerMobile bot, Point3D from, List<GearNeed> wanted, List<Type> types, int range, HashSet<Mobile> not
    )
    {
        Offer? best = null;
        var bestIndex = int.MaxValue;
        var bestDistance = int.MaxValue;

        foreach (var vendor in bot.Map.GetMobilesInRange<PlayerVendor>(from, range))
        {
            if (vendor.Deleted || vendor.Backpack is not { } pack || vendor.Owner == null || vendor.IsOwner(bot) ||
                BotManager.ProfileOf(vendor.Owner.Serial.Value) == null || vendor.House?.IsBanned(bot) == true ||
                not?.Contains(vendor) == true || !MayGo(brain, bot, vendor, from))
            {
                continue;
            }

            var distance = BotEconomy.Distance(from, vendor.Location);

            foreach (var item in pack.Items)
            {
                var index = types.IndexOf(item.GetType());

                if (index < 0 || index > bestIndex || index == bestIndex && distance >= bestDistance)
                {
                    continue;
                }

                var price = BotEconomy.ListingPrice(vendor, item);

                if (price > 0 && price <= MostAtBots(types[index]))
                {
                    best = new Offer(wanted[index], types[index], vendor, item, price);
                    bestIndex = index;
                    bestDistance = distance;
                }
            }
        }

        return best;
    }

    /// <summary>The most it pays at a bot's shop: one gold less than the cheapest NPC asks.</summary>
    internal static int MostAtBots(Type type) => BotPrices.TryGetNpcPrice(type, out var npc) ? npc - 1 : 0;

    internal static bool MayGo(BotBrain brain, PlayerMobile bot, Mobile vendor, Point3D from) =>
        !brain.IsTargetBlocked(vendor) && PvpGuards.MayGo(bot, vendor.Map, vendor.Location) && BotRoads.Joined(vendor.Map, from, vendor.Location);

    /// <summary>At the shop: pays, and puts it on. True if it bought the piece.</summary>
    internal static bool Buy(PvpState state, BotBrain brain, PlayerMobile bot, Offer offer)
    {
        // It may have lost its role, found the piece, or lost another, on the way.
        if (!PvpGear.Applies(state))
        {
            return false;
        }

        var old = PvpGear.Find(state, bot, offer.Need);

        if (offer.Upgrade ? !PvpGear.IsBetter(bot, offer.Type, old) || PvpGear.Missing(state, bot).Count > 0 : old != null)
        {
            return false;
        }

        var trips = TripsFor(state, offer.Upgrade);
        var name = PvpGear.NameOf(offer.Type);
        var reserve = state.Profile.GoldReserve;
        var item = offer.Listing;
        int price;

        if (offer.Vendor is PlayerVendor shop)
        {
            price = BotEconomy.BuyListing(bot, shop, item, MostAtBots(offer.Type), reserve);
        }
        else
        {
            item = BotEconomy.BuyOneFromNpcVendor(bot, offer.Vendor as BaseVendor, offer.Type, reserve, out price);
        }

        var scene = PvpScene.Of(brain);

        if (price <= 0 || item == null)
        {
            Failed(trips, offer.Need, $"{offer.Vendor.Name} did not sell it {name} (gone, or too dear now)");
            scene?.Note($"{bot.Name} could not buy {name} from {offer.Vendor.Name}: it is gone, or too dear now");
            return false;
        }

        var atBot = offer.Vendor is PlayerVendor;
        PvpStats.Bought(atBot, price);
        scene?.Bought(bot, item, price, offer.Vendor);

        var place = PvpGear.PlaceOf(offer.Need);
        var worn = BotOutfits.WearOwn(bot, state.Profile, item, scene?.TakenOff(bot));

        // Until its next level it looks for nothing better there: it gave up on the best, or cannot wear this.
        if (offer.Type != offer.Need.Best || offer.Upgrade && !worn)
        {
            state.GoodEnough[place] = (offer.Need.Best.Name, PvpGear.LevelOf(state, bot));
        }
        else
        {
            state.GoodEnough.Remove(place);
        }

        // An upgrade it cannot wear is goods like any other: it keeps the old piece.
        if (worn || !offer.Upgrade)
        {
            PvpGear.NoteBought(state, item);
        }
        else
        {
            state.Keep();
        }

        PvpGear.PutOn(state, bot, scene?.TakenOff(bot));
        PvpGear.ForgetDemand();

        trips.Fails = 0;
        trips.SettleFor?.Remove(place);
        trips.NextAt = Core.TickCount;
        trips.Why = null;

        var oldName = offer.Upgrade && old != null ? PvpGear.NameOf(old.GetType()) : null;
        var outcome = !worn ? $"cannot wear it{(oldName == null ? "" : $" and keeps its {oldName}")}" : oldName == null ? "wears it" : $"wears it; its old {oldName} is gone";
        brain.Watch?.Add($"pvp: bought {name} from {offer.Vendor.Name} for {price} gold, {outcome}");
        scene?.Note($"{bot.Name} bought {name} from {offer.Vendor.Name} ({(atBot ? "a bot's shop" : "an NPC")}) for {price} gold{(worn ? " and" : ", but")} {outcome}");
        logger.Information(
            "Shardfolk.PvP: {Name} bought {Item} from {Vendor} ({Kind}) for {Price} gold{Old}",
            bot.Name, name, offer.Vendor.Name, atBot ? "bot shop" : "NPC", price, worn && oldName != null ? $", in place of its {oldName}" : ""
        );
        return true;
    }

    /// <summary>Waits longer each time; after every third failure it settles for less in that place, while there is less.</summary>
    internal static void Failed(GearTrips trips, GearNeed need, string why)
    {
        trips.Fails++;
        trips.Why = why;

        long wait = RetryMs;

        for (var i = 1; i < trips.Fails && wait < MaxRetryMs; i++)
        {
            wait *= 2;
        }

        trips.NextAt = Core.TickCount + Math.Min(wait, MaxRetryMs);

        if (trips.Fails % FailsPerStep != 0)
        {
            return;
        }

        var step = StepsDown(trips, need);

        if (step + 1 < need.Types.Length)
        {
            (trips.SettleFor ??= new Dictionary<Layer, (Type, int)>())[PvpGear.PlaceOf(need)] = (need.Best, step + 1);
        }
    }
}
