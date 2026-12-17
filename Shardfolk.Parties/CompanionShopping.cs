// =====================================================================================
//  Shardfolk.Parties / CompanionShopping.cs
//
//  Shopping in town (shardfolk.parties.companionUpgrades). A companion with an outfit
//  upgrade waiting (core OutfitWanted, noted when it reaches a new level) buys it while its
//  master stands still in a town: after upgradeIdleSeconds within 2 tiles of one spot, out of
//  combat, if the shop selling its next wanted piece is within upgradeShopRange of the master
//  and it can pay. It says so, walks to the vendor, buys through core BotOutfits (NPC price,
//  pack then bank, gold reserve, old free piece deleted) and walks back. One companion of a
//  party at a time; a fight, an order, or the master leaving the spot cancels the trip.
// =====================================================================================

using Server.Engines.PartySystem;
using Server.Items;
using Server.Mobiles;
using Server.Regions;

namespace Server.Shardfolk;

/// <summary>
/// Has the master stood still long enough? Still means within <see cref="SpotRadius"/> tiles of
/// the spot where they stopped, on the same map, and eligible (in town, out of combat) all along.
/// </summary>
internal sealed class CompanionIdleWatch
{
    internal const int SpotRadius = 2;

    private bool _watching;
    private Map _map;
    private Point3D _spot;
    private long _since;

    /// <summary>
    /// Call every think with where the master is. Returns true once they have stayed put for
    /// <paramref name="idleMs"/>, and keeps returning true until they move off the spot or stop
    /// being eligible (which starts the wait again).
    /// </summary>
    internal bool Update(Map map, Point3D location, bool eligible, long now, long idleMs)
    {
        if (!eligible)
        {
            _watching = false;
            return false;
        }

        if (!_watching || map != _map || !Utility.InRange(_spot, location, SpotRadius))
        {
            _watching = true;
            _map = map;
            _spot = location;
            _since = now;
            return idleMs <= 0;
        }

        // Subtraction only: tick counts can wrap.
        return now - _since >= idleMs;
    }

    internal void Reset() => _watching = false;
}

public sealed partial class BotCompanion
{
    private readonly CompanionIdleWatch _idle = new();
    private BaseVendor _shopVendor;
    private string _shopType;
    private long _shopBy;
    private long _nextShopCheckAt;

    // Time allowed to reach the shop: a base plus a little per tile (companions run ~5 tiles/s).
    private const int ShopReachBaseMs = 5000;
    private const int ShopReachPerTileMs = 500;

    internal bool IsShopping => _shopVendor != null;

    /// <summary>
    /// The shopping part of a think with no fight on. Returns true if it moved the bot (a trip is
    /// under way), false to let it follow its master as usual.
    /// </summary>
    private bool TickShopping(PlayerMobile bot, Mobile master, Party party)
    {
        var now = Core.TickCount;
        var eligible = PartyConfig.CompanionUpgrades && !_staying && !_regrouping && master.Alive &&
                       master.Combatant == null && master.Map == bot.Map && InTown(master);
        var ready = _idle.Update(master.Map, master.Location, eligible, now, PartyConfig.UpgradeIdleSeconds * 1000L);

        if (IsShopping)
        {
            if (!ready)
            {
                CancelShopping("Never mind the shop, I'm coming.");
                return false;
            }

            return ContinueTrip(bot, now);
        }

        if (!ready || now - _nextShopCheckAt < 0 || AnotherIsShopping(party))
        {
            return false;
        }

        _nextShopCheckAt = now + PartyConfig.UpgradeIdleSeconds * 1000L;

        if (!BotOutfits.TryFindUpgradeNear(_brain, bot, master.Location, PartyConfig.UpgradeShopRange, out var offer) ||
            _unreachable.Contains(offer.Vendor.Serial, now))
        {
            return false;
        }

        _shopVendor = offer.Vendor;
        _shopType = offer.Type;
        _shopBy = now + ShopReachBaseMs + ShopReachPerTileMs * (long)bot.GetDistanceToSqrt(offer.Vendor);
        _path = null;

        var weapon = AssemblyHandler.FindTypeByName(offer.Type) is { } t && typeof(BaseWeapon).IsAssignableFrom(t);
        Reply(weapon ? "Back in a moment, I need a better weapon." : "Back in a moment, I need better armour.");
        return ContinueTrip(bot, now);
    }

    private bool ContinueTrip(PlayerMobile bot, long now)
    {
        var vendor = _shopVendor;

        if (vendor.Deleted || !vendor.Alive || vendor.Map != bot.Map)
        {
            CancelShopping(null);
            return false;
        }

        if (bot.InRange(vendor, BotConfig.ShopRange))
        {
            var bought = BotOutfits.BuyUpgrade(_brain, bot, vendor, _shopType);
            CancelShopping(bought ? null : "No luck at the shop. Never mind.");
            return false;
        }

        if (now - _shopBy >= 0)
        {
            _unreachable.Add(vendor.Serial, now, PartyConfig.UnreachableSeconds * 1000L);
            CancelShopping("I can't get to the shop from here.");
            return false;
        }

        MoveToward(bot, vendor, BotConfig.ShopRange);
        return true;
    }

    /// <summary>Ends a shopping trip, if one is under way; says <paramref name="line"/> if given.</summary>
    private void CancelShopping(string line)
    {
        if (!IsShopping)
        {
            return;
        }

        _shopVendor = null;
        _shopType = null;
        _path = null;

        if (line != null)
        {
            Reply(line);
        }
    }

    private bool AnotherIsShopping(Party party)
    {
        for (var i = 0; i < party.Members.Count; i++)
        {
            if (BotParties.GetCompanion(BotManager.GetBrain(party.Members[i].Mobile)) is { } c && c != this && c.IsShopping)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>In a town region, or a guarded region whose guards are on.</summary>
    private static bool InTown(Mobile m)
    {
        var region = Region.Find(m.Location, m.Map);
        return region.IsPartOf<TownRegion>() || region.GetRegion<GuardedRegion>() is { } g && !g.IsDisabled();
    }
}
