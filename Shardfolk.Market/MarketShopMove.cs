// =====================================================================================
//  Shardfolk.Market / MarketShopMove.cs
//
//  Moves a bot's shop to a bigger house. ModernUO cannot enlarge a house, so the bot builds the
//  new one while the old one stands, moves its vendor over and pulls the old one down. All of it
//  is one call on the game loop, so no world save sees it halfway: whatever fails, the bot has its
//  old house, its vendor and its gold as before.
//
//  The order matters: check, build, find the vendor's spot, pay, and only then move the vendor.
//  Until the payment nothing has changed but the new house, which is simply taken down again.
//
//  Pulling a house down destroys what is locked down or secured in it, its add-ons and its
//  vendors, so a house with anything of a player's in it is never touched (Holds, Watched).
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Collections;
using Server.Mobiles;
using Server.Multis;

namespace Server.Shardfolk;

internal enum ShopMoveResult
{
    Moved,

    /// <summary>The old house may not come down now.</summary>
    PutOff,

    /// <summary>Too little gold for the difference, or the payment failed.</summary>
    Unpaid,

    /// <summary>The new house could not be built here, or had no room for the vendor.</summary>
    NoPlace
}

internal static class MarketShopMove
{
    /// <summary>Tests only: stands in for the search for the vendor's spot, which needs the client's house tiles.</summary>
    internal static Func<BaseHouse, Point3D?> SpotForTests;

    /// <summary>What in the bot's house must not be lost, or null. These last: the bot does not start saving with one.</summary>
    internal static string Holds(PlayerMobile bot, BaseHouse house, PlayerVendor vendor)
    {
        if (house.LockDowns?.Count > 0)
        {
            return "something is locked down in its house";
        }

        if (house.Secures?.Count > 0)
        {
            return "something is secured in its house";
        }

        if (house.Addons?.Count > 0)
        {
            return "its house has an add-on in it";
        }

        if (house.VendorRentalContracts?.Count > 0)
        {
            return "its house has a vendor rental contract in it";
        }

        if (house.VendorInventories.Count > 0)
        {
            return "a vendor's inventory is kept in its house";
        }

        if (house.PlayerBarkeepers.Count > 0)
        {
            return "its house has a barkeeper";
        }

        if (house.RelocatedEntities.Count > 0 || house.InternalizedVendors?.Count > 0)
        {
            return "things of its house are stored away";
        }

        foreach (var other in house.PlayerVendors)
        {
            if (other != vendor)
            {
                return other.Owner == bot ? "it has a second vendor in its house" : "someone else has a vendor in its house";
            }
        }

        foreach (var item in house.Map.GetItemsInBounds(Footprint(house)))
        {
            if (item.Movable && item.Parent == null)
            {
                return $"something lies on the floor of its house ({item.GetType().Name} at {item.Location})";
            }
        }

        return null;
    }

    /// <summary>Who keeps the bot's house standing for now: a player in it or in sight of it, or someone's pet; or null.</summary>
    internal static string Watched(BaseHouse house)
    {
        var area = Footprint(house);

        foreach (var m in house.Map.GetMobilesInBounds(area))
        {
            if (m is PlayerMobile)
            {
                if (!BotManager.IsBot(m))
                {
                    return "a player is in its house";
                }
            }
            else if (m is BaseCreature { Controlled: true } or BaseCreature { Summoned: true })
            {
                return "someone's creature is in its house";
            }
        }

        var range = BotConfig.PlayerSightRange;

        foreach (var player in BotManager.OnlinePlayers)
        {
            if (player.NetState != null && !player.Deleted && player.Map == house.Map &&
                player.X >= area.X - range && player.X < area.X + area.Width + range &&
                player.Y >= area.Y - range && player.Y < area.Y + area.Height + range)
            {
                return "a player could see its house";
            }
        }

        return null;
    }

    /// <summary>
    /// Why the old house may not come down now, or null. What is left in its moving crate goes back to the bot
    /// first; what does not fit keeps the house standing, since the crate goes with it.
    /// </summary>
    internal static string Blocked(PlayerMobile bot, BaseHouse house, PlayerVendor vendor)
    {
        if ((Holds(bot, house, vendor) ?? Watched(house)) is { } why)
        {
            return why;
        }

        if (BotHouses.HasCrateGoods(house))
        {
            BotHouses.RecoverFromCrate(bot, house);
        }

        return BotHouses.HasCrateGoods(house) ? "goods are left in its house's moving crate" : null;
    }

    /// <summary>
    /// Moves the shop to a new house of <paramref name="size"/> at <paramref name="site"/> for
    /// <paramref name="price"/> gold. All or nothing; <paramref name="why"/> says what stopped it.
    /// </summary>
    internal static ShopMoveResult TryMove(
        PlayerMobile bot, BaseHouse old, PlayerVendor vendor, ShopHouse size, int price, Point3D site, out BaseHouse made, out string why
    )
    {
        made = null;

        if ((long)BotEconomy.PackGold(bot) + Banker.GetBalance(bot) < price)
        {
            why = "it has too little gold";
            return ShopMoveResult.Unpaid;
        }

        if ((why = Blocked(bot, old, vendor)) != null)
        {
            return ShopMoveResult.PutOff;
        }

        var house = BotEconomy.TryPlaceNextHouse(bot, size.NewDeed(bot.Serial.Value), site);

        if (house == null)
        {
            why = "the new house could not be placed";
            return ShopMoveResult.NoPlace;
        }

        if (!house.CanPlaceNewVendor() || !TryFindSpot(house, out var spot))
        {
            TakeDown(house, bot);
            why = "the new house has no spot for its vendor";
            return ShopMoveResult.NoPlace;
        }

        if (!BotEconomy.TryPay(bot, price))
        {
            TakeDown(house, bot);
            why = "it could not pay";
            return ShopMoveResult.Unpaid;
        }

        BotStats.Add(BotStat.GoldDeeds, price);

        // Stock, prices, takings and wages stay on the vendor.
        vendor.House = house;
        vendor.MoveToWorld(spot, house.Map);
        vendor.Direction = vendor.GetDirectionTo(house.Sign?.Location ?? house.BanLocation);

        house.Public = old.Public;
        house.RestrictDecay = true;

        if (house.Sign != null && old.Sign?.Name is { } name)
        {
            house.Sign.Name = name;
        }

        foreach (var banned in old.Bans ?? [])
        {
            if (banned is { Deleted: false } && house.Bans?.Contains(banned) == false)
            {
                house.Bans.Add(banned);
            }
        }

        ClearOut(old);
        TakeDown(old, bot);
        made = house;
        return ShopMoveResult.Moved;
    }

    private static bool TryFindSpot(BaseHouse house, out Point3D spot)
    {
        if (SpotForTests == null)
        {
            return MarketShops.TryFindSpot(house, out spot);
        }

        var found = SpotForTests(house);
        spot = found ?? Point3D.Zero;
        return found != null;
    }

    // Before AOS the bot got keys with the house.
    private static void TakeDown(BaseHouse house, PlayerMobile bot)
    {
        house.RemoveKeys(bot);
        house.Delete();
    }

    // Bots, and wild creatures that strayed in: out by the sign, or they would hang where the floor was.
    private static void ClearOut(BaseHouse house)
    {
        using var inside = PooledRefList<Mobile>.Create();

        foreach (var m in house.Map.GetMobilesInBounds(Footprint(house)))
        {
            inside.Add(m);
        }

        for (var i = 0; i < inside.Count; i++)
        {
            inside[i].MoveToWorld(house.BanLocation, house.Map);
        }
    }

    /// <summary>The smallest rectangle around the whole house, steps included.</summary>
    internal static Rectangle2D Footprint(BaseHouse house)
    {
        int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;

        foreach (var r in house.Area)
        {
            left = Math.Min(left, r.X);
            top = Math.Min(top, r.Y);
            right = Math.Max(right, r.X + r.Width);
            bottom = Math.Max(bottom, r.Y + r.Height);
        }

        return new Rectangle2D(house.X + left, house.Y + top, right - left, bottom - top);
    }
}
