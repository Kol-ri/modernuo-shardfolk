// =====================================================================================
//  Shardfolk / BotHouseNames.cs
//
//  Names for bots' houses, from canned patterns: the owner's first name ("Briar's Rest"), the
//  last name ("Halloran Lodge"), a made-up one ("The Oak Hearth"), or, for the jobs that keep a
//  shop, mostly one of the trade ("Elin's Forge"). The choice is rolled from the bot's serial,
//  so it is the same every time; once on the sign it is saved with the house.
// =====================================================================================

using System;
using Server.Multis;

namespace Server.Shardfolk;

public static class BotHouseNames
{
    /// <summary>
    /// The house gump shows a name as 6 lines of 10 letters (HouseGump, Wrap(10, 6)) and cuts longer
    /// words in two. At this length, with no word over <see cref="MaxWord"/>, any name fits.
    /// </summary>
    public const int MaxLength = 30;

    public const int MaxWord = 10;

    // {0} is the first name, {1} the last name.
    private static readonly string[] FirstNamePatterns =
    [
        "{0}'s House", "{0}'s Home", "{0}'s Place", "{0}'s Rest", "{0}'s Hearth", "{0}'s Haven", "{0}'s Corner", "{0}'s Nook"
    ];

    private static readonly string[] LastNamePatterns =
        ["{1} Lodge", "{1} House", "{1} Hall", "{1} Manor", "House {1}", "The {1} Home"];

    private static readonly string[] MadeUpFirst =
    [
        "Oak", "Willow", "Copper", "Amber", "Quiet", "Crooked", "Mossy", "Old Stone", "Silver", "Hollow", "Sunny", "Ivy",
        "Lantern", "Wandering", "Winter", "Merry"
    ];

    private static readonly string[] MadeUpLast = ["Hearth", "Rest", "Gate", "Nook", "Haven", "Roof", "Lodge", "Threshold", "Chimney", "Door"];

    private static readonly string[] SmithPatterns =
        ["{0}'s Forge", "{0}'s Smithy", "{0}'s Anvil", "{1} Forge", "{1} Ironworks", "The Iron Anvil", "The Red Forge", "Hammer and Tongs"];

    private static readonly string[] TailorPatterns =
        ["{0}'s Needle", "{0}'s Threads", "{0}'s Tailory", "{1} Clothiers", "{1} Tailors", "The Silver Needle", "The Golden Thimble", "Needle and Thread"];

    private static readonly string[] CarpenterPatterns =
        ["{0}'s Workshop", "{0}'s Woodshop", "{0}'s Sawmill", "{1} Joinery", "{1} Woodworks", "The Oaken Bench", "The Busy Saw", "Hammer and Peg"];

    private static readonly string[] TinkerPatterns =
        ["{0}'s Gears", "{0}'s Workshop", "{0}'s Tinkery", "{1} Tinkers", "{1} Clockworks", "The Brass Gear", "The Ticking Clock", "Cogs and Springs"];

    private static readonly string[] BowyerPatterns =
        ["{0}'s Bows", "{0}'s Quiver", "{0}'s Fletchery", "{1} Bowyers", "{1} Fletchers", "The Bent Bow", "The Straight Arrow", "Bow and Feather"];

    private static readonly string[] MerchantPatterns =
        ["{0}'s Goods", "{0}'s Wares", "{0}'s Emporium", "{1} Trading", "{1} and Company", "The Full Purse", "The Fair Bargain", "The Honest Scale"];

    /// <summary>Gives the house its name if its sign has none; a name someone gave it is never touched.</summary>
    internal static bool NameIfUnnamed(BaseHouse house, Mobile bot, BotProfile profile)
    {
        if (house.Sign is not { Deleted: false, Name: null } sign)
        {
            return false;
        }

        sign.Name = Make(bot.Serial.Value, bot.Name, TradePatterns(profile));
        return true;
    }

    /// <summary>The name patterns of the bot's trade, or null for a job that keeps no shop.</summary>
    internal static string[] TradePatterns(BotProfile profile)
    {
        if (BotCrafting.IsCrafter(profile))
        {
            return BotCrafting.SpecOf(profile).Id switch
            {
                CrafterSpeciality.Tailor    => TailorPatterns,
                CrafterSpeciality.Carpenter => CarpenterPatterns,
                CrafterSpeciality.Tinker    => TinkerPatterns,
                CrafterSpeciality.Bowyer    => BowyerPatterns,
                _                           => SmithPatterns
            };
        }

        return string.Equals(profile?.Job, "merchant", StringComparison.OrdinalIgnoreCase) ? MerchantPatterns : null;
    }

    /// <summary>The house name of the bot with this serial and name; always the same for the same three.</summary>
    internal static string Make(uint serial, string botName, string[] trade)
    {
        var seed = BotOutfitBuilder.SeedOf(serial);
        var last = BotNames.LastName(botName);
        var name = botName?.Trim() ?? "";
        var space = name.IndexOf(' ');
        var first = space > 0 ? name[..space] : name;

        // Two in three shop keepers name the house after their trade.
        var patterns = trade != null && Pick(seed, 9130, 3) < 2
            ? trade
            : Pick(seed, 9131, 3) switch
            {
                0 => FirstNamePatterns,
                1 => LastNamePatterns,
                _ => null
            };

        if (patterns != null)
        {
            var start = Pick(seed, 9132, patterns.Length);

            for (var i = 0; i < patterns.Length; i++)
            {
                var pattern = patterns[(start + i) % patterns.Length];

                if (first.Length == 0 && pattern.Contains("{0}") || last == null && pattern.Contains("{1}"))
                {
                    continue;
                }

                var made = string.Format(pattern, first, last);

                if (Fits(made))
                {
                    return made;
                }
            }
        }

        return $"The {MadeUpFirst[Pick(seed, 9133, MadeUpFirst.Length)]} {MadeUpLast[Pick(seed, 9134, MadeUpLast.Length)]}";
    }

    internal static bool Fits(string name)
    {
        if (name.Length > MaxLength)
        {
            return false;
        }

        foreach (var word in name.Split(' '))
        {
            if (word.Length > MaxWord)
            {
                return false;
            }
        }

        return true;
    }

    private static int Pick(uint seed, int salt, int count) => (int)(BotOutfitBuilder.Roll(seed, salt) % (ulong)count);
}
