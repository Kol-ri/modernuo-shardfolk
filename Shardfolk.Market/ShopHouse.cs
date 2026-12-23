// =====================================================================================
//  Shardfolk.Market / ShopHouse.cs
//
//  The sizes of house a bot may buy for its shop, and which one it goes for. A small 7x7 house
//  costs shopHouseCost; a bigger one costs as many times that as its deed costs more than a
//  small house's at ModernUO's architect.
// =====================================================================================

using System;
using Server.Multis;
using Server.Multis.Deeds;

namespace Server.Shardfolk;

/// <param name="Name">For the lines staff see.</param>
/// <param name="DeedPrice">What ModernUO's architect asks for the deed (SBHouseDeed).</param>
/// <param name="NewDeed">A new deed for the bot with this serial; always the same kind for a serial.</param>
internal sealed record ShopHouse(string Name, int DeedPrice, Func<uint, HouseDeed> NewDeed)
{
    // The architect's price for a small house: the workshops cost it more, a bot pays the same for any 7x7 house.
    private const int SmallDeedPrice = 43800;

    // Percent of bots with all the gold a size costs that go for it; fewer with less, none below half of it.
    private const int MostGoBigger = 75;

    // Its own rolls, not ones an outfit or the kind of small house uses. One more per size.
    private const int StyleSalt = 91;
    private const int SizeSalt = 92;

    public static readonly ShopHouse Small = new("small house", SmallDeedPrice, BotEconomy.NewSmallHouseDeed);

    /// <summary>Every size, cheapest first.</summary>
    public static readonly ShopHouse[] Sizes =
    [
        Small,
        new("small tower", 88500, _ => new SmallTowerDeed()),
        new("two-story villa", 136500, _ => new VillaDeed()),
        new("two-story house", 192400, NewTwoStoryDeed)
    ];

    public int Cost => CostAt(MarketConfig.ShopHouseCost);

    /// <summary>The next size up, or null for the biggest.</summary>
    public ShopHouse Next => Array.IndexOf(Sizes, this) is var i && i + 1 < Sizes.Length ? Sizes[i + 1] : null;

    /// <summary>The size of a standing house, or null if bots buy none like it.</summary>
    public static ShopHouse Of(BaseHouse house) =>
        house?.ItemID switch
        {
            0x64 or 0x66 or 0x68 or 0x6A or 0x6C or 0x6E or 0xA0 or 0xA2 => Small,
            0x98                                                         => Sizes[1],
            0x9E                                                         => Sizes[2],
            0x76 or 0x78                                                 => Sizes[3],
            _                                                            => null
        };

    internal int CostAt(int smallCost) => (int)((long)smallCost * DeedPrice / SmallDeedPrice);

    /// <summary>
    /// The size a bot with enough for a small house goes for: the more of a bigger one's price it has,
    /// the likelier it holds out for that. The same for a bot with the same gold, also after a restart.
    /// </summary>
    public static ShopHouse Choose(uint serial, long gold) => Choose(serial, gold, MarketConfig.ShopHouseCost);

    internal static ShopHouse Choose(uint serial, long gold, int smallCost)
    {
        var seed = BotOutfitBuilder.SeedOf(serial);

        for (var i = Sizes.Length - 1; i > 0; i--)
        {
            var cost = Sizes[i].CostAt(smallCost);
            var share = cost <= 0 ? 1.0 : Math.Min(1.0, (double)gold / cost);

            if (share >= 0.5 && BotOutfitBuilder.Roll(seed, SizeSalt + i) % 1000 < MostGoBigger * 10 * share * share)
            {
                return Sizes[i];
            }
        }

        return Small;
    }

    /// <summary>What a standing house is called in the lists staff see.</summary>
    public static string NameOf(BaseHouse house) =>
        house.ItemID switch
        {
            0x64 => "stone and plaster house",
            0x66 => "fieldstone house",
            0x68 => "small brick house",
            0x6A => "wooden house",
            0x6C => "wood and plaster house",
            0x6E => "thatched cottage",
            0xA0 => "stone workshop",
            0xA2 => "marble workshop",
            0x98 => "small tower",
            0x9E => "two-story villa",
            0x76 => "two-story wood and plaster house",
            0x78 => "two-story stone and plaster house",
            _    => house.GetType().Name
        };

    private static HouseDeed NewTwoStoryDeed(uint serial) =>
        BotOutfitBuilder.Roll(BotOutfitBuilder.SeedOf(serial), StyleSalt) % 2 == 0
            ? new TwoStoryWoodPlasterHouseDeed()
            : new TwoStoryStonePlasterHouseDeed();
}
