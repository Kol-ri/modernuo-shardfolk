// =====================================================================================
//  Shardfolk / BotCrafting.cs
//
//  Crafter specialities: blacksmith, tailor, carpenter, tinker and bowyer. A crafter makes
//  items with ModernUO's own craft systems, as a player does, minus the gump:
//
//    - What it can make comes from the craft system's own item list (skills, materials,
//      expansion), read once. Left out: items that need a recipe, a later expansion than the
//      shard's, a target (trap kits), heat, an oven or a mill, materials outside its
//      speciality, or that use up a whole stack (UseAllRes: boards, shafts, arrows).
//    - Each craft rolls quality as the craft timer does, then calls CraftItem.CompleteCraft:
//      the real station and tool checks, success chance, material use (a failure loses them),
//      tool wear, the item itself, and skill and stat gain.
//    - It works with a real tool it bought (normal, lootable), held in its hand; the free
//      outfit tool goes into its pack meanwhile and is never used to craft or sold.
//
//  What to make: the expected gold from an NPC sale (success and exceptional chance times what
//  the NPCs in reach pay, BotTrade) less what its materials cost there. Gathered material counts
//  as what an NPC would give for it. A weighted pick among the profitable items, with
//  crafterTrainPercent of picks on a profitable item it can still gain skill on; with nothing
//  profitable it practises on the item that loses least (crafterPractiseGold a day for materials).
//  An item no NPC in reach buys is never made.
//
//  Settings: shardfolk.crafterSpecialities, crafterMix, crafterPractiseGold and
//  crafterTrainPercent (BotConfig).
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Engines.Craft;
using Server.Items;
using Server.Logging;
using Server.Mobiles;

namespace Server.Shardfolk;

public enum CrafterSpeciality
{
    Blacksmith,
    Tailor,
    Carpenter,
    Tinker,
    Bowyer,
}

/// <summary>Everything a speciality needs: craft system, skills, stats, materials, tools, shops, talk.</summary>
public sealed class CraftSpec
{
    public CrafterSpeciality Id;
    public string Name = "";

    private string _label;

    /// <summary>"crafter (tailor)": built once, as the [Bots list shows it on every row.</summary>
    public string Label => _label ??= $"crafter ({Name})";

    public Func<CraftSystem> System;
    public SkillName Main;
    public SkillName[] Sides = Array.Empty<SkillName>();
    public (int Min, int Max) Str, Dex, Int;

    /// <summary>Material groups: the types a craft accepts as one material (Log or Board), the
    /// first ones in the order the bot prefers to buy them.</summary>
    public Type[][] Materials = Array.Empty<Type[]>();

    /// <summary>Tool types the bot buys, cheapest first; any tool of the craft system works.</summary>
    public Type[] Tools = Array.Empty<Type>();

    /// <summary>The outfit tool type name it holds when not crafting (BotOutfits).</summary>
    public string OutfitTool;

    /// <summary>Mines and smelts its own ingots when it cannot buy them.</summary>
    public bool Mines;

    /// <summary>Chops its own logs when it cannot buy boards.</summary>
    public bool Chops;

    /// <summary>The NPCs of its trade; it works near one of them (smiths work at a forge).</summary>
    public Type[] TradeVendors = Array.Empty<Type>();

    public string[] Personas = Array.Empty<string>();
    public string[] Wants = Array.Empty<string>();

    /// <summary>"sewing", for the step description and the LLM prompt.</summary>
    public string Working = "";
}

/// <summary>A crafter's state between plans: not saved, a restart starts fresh.</summary>
public sealed class BotCrafterState
{
    /// <summary>Types that went unsold on a sell trip: not made until the prices are looked up again.</summary>
    public readonly HashSet<Type> Unsold = new();

    /// <summary>What the NPCs in reach pay and ask; null = not looked up yet: every NPC's list counts.</summary>
    public LocalPrices Market;

    /// <summary>Tick count at which <see cref="Market"/> is looked up again.</summary>
    public long MarketUntil = Core.TickCount;

    /// <summary>It can gather its own material (a Mine or Tree waypoint it can use).</summary>
    public bool CanGather;

    /// <summary>What it paid for a unit of each material group it bought to earn with; 0 = gathered, or for practice.</summary>
    public readonly int[] Paid = new int[BotCrafting.MaxGroups];

    /// <summary>Per material group: what a unit bought makes in goods, and the fewest units that make any.</summary>
    public readonly double[] Worth = new double[BotCrafting.MaxGroups];

    public readonly int[] Fewest = new int[BotCrafting.MaxGroups];

    /// <summary>Bit g set: material group g goes into something it would make now, bought or gathered.</summary>
    public int UsedGroups;

    /// <summary>Bit g set: material group g goes into something it can make that an NPC in reach buys, at a loss or not.</summary>
    public int PractiseGroups;

    /// <summary>Nobody in reach buys anything it can make.</summary>
    public bool NoBuyer;

    /// <summary>Tick count from which it may take goods past vendorSearchRange again.</summary>
    public long FarSaleAfter = Core.TickCount;

    /// <summary>Tick count until which the bot does not try to buy materials (shop empty, too poor).</summary>
    public long MaterialShortageUntil = Core.TickCount;

    /// <summary>Tick count until which the bot does not search for a tool to buy (none sold in reach).</summary>
    public long ToolSearchUntil = Core.TickCount;

    /// <summary>What it made last, made again while <see cref="Repeats"/> lasts ("make last").</summary>
    public BotCrafting.Entry Last;

    public int Repeats;

    /// <summary>Whether anything pays at its skill (materials aside), and when that was last worked out.</summary>
    public bool NothingPays;

    public bool PaysKnown;

    public long PaysCheckedAt = Core.TickCount;

    /// <summary>Bit g set: material group g goes into an item that pays at its skill even with the
    /// materials bought (<see cref="BotCrafting.GroupPays"/>); worked out with <see cref="NothingPays"/>.</summary>
    public int PaysGroups;
}

public static class BotCrafting
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotCrafting));

    /// <summary>The most material groups a speciality has (<see cref="CraftSpec.Materials"/>).</summary>
    internal const int MaxGroups = 4;

    /// <summary>The bot buys a material group when it holds less than this share of crafterIngotsWanted.</summary>
    public const int RebuyPercent = 25;

    /// <summary>How many of one item a crafter makes in a row before it chooses again, as a player
    /// uses "make last"; choosing values the whole list, so this keeps it off most work steps.</summary>
    public const int MakeLastRuns = 5;

    // Skill rises slowly: whether anything pays is worked out again only this often.
    private const long PaysCheckMs = 10 * 60 * 1000L;

    private const long DayMs = 24 * 60 * 60 * 1000L;

    /// <summary>A training item (crafterTrainPercent) succeeds at least this often, raw.</summary>
    public const double TrainMinChance = 0.5;

    private const double ExceptionalPriceFactor = 1.25; // GenericSellInfo.GetSellPriceFor, weapons and armour

    // Every skill a crafter's speciality can use; on a speciality change the ones it does not use go to 0.
    internal static readonly SkillName[] CrafterSkills =
    {
        SkillName.Blacksmith, SkillName.Tailoring, SkillName.Carpentry, SkillName.Tinkering, SkillName.Fletching,
        SkillName.Mining, SkillName.Lumberjacking, SkillName.ArmsLore, SkillName.Archery
    };

    public static readonly CraftSpec[] Specs =
    {
        new()
        {
            Id = CrafterSpeciality.Blacksmith, Name = "blacksmith", System = () => DefBlacksmithy.CraftSystem,
            Main = SkillName.Blacksmith, Sides = new[] { SkillName.Mining, SkillName.ArmsLore },
            Str = (60, 80), Dex = (30, 45), Int = (30, 45), // Blacksmithy: Str, then Dex
            Materials = new[] { new[] { typeof(IronIngot) } },
            Tools = new[] { typeof(Tongs), typeof(SmithHammer) },
            OutfitTool = "SmithHammer", Mines = true,
            TradeVendors = new[] { typeof(Blacksmith), typeof(Weaponsmith) },
            Personas = new[]
            {
                "A blacksmith who takes pride in their work and complains about the price of ingots.",
                "A gruff smith who judges people by the state of their armour."
            },
            Wants = new[] { "Ingot" },
            Working = "smithing at the forge"
        },
        new()
        {
            Id = CrafterSpeciality.Tailor, Name = "tailor", System = () => DefTailoring.CraftSystem,
            Main = SkillName.Tailoring, Sides = new[] { SkillName.ArmsLore },
            Str = (35, 50), Dex = (55, 75), Int = (40, 55), // Tailoring: Dex, then Int
            Materials = new[] { new[] { typeof(Cloth), typeof(UncutCloth) }, new[] { typeof(Hides), typeof(Leather) } },
            Tools = new[] { typeof(SewingKit) },
            OutfitTool = "SewingKit",
            TradeVendors = new[] { typeof(Tailor), typeof(Weaver) },
            Personas = new[]
            {
                "A tailor who notices what everyone is wearing and has opinions about it.",
                "A leatherworker who swears good gloves matter more than a good sword."
            },
            Wants = new[] { "Cloth", "Hides", "Leather" },
            Working = "sewing"
        },
        new()
        {
            Id = CrafterSpeciality.Carpenter, Name = "carpenter", System = () => DefCarpentry.CraftSystem,
            Main = SkillName.Carpentry, Sides = new[] { SkillName.Lumberjacking },
            Str = (60, 80), Dex = (40, 55), Int = (25, 40), // Carpentry: Str, then Dex
            Materials = new[] { new[] { typeof(Board), typeof(Log) } },
            Tools = new[] { typeof(DovetailSaw), typeof(Saw), typeof(Hammer) },
            OutfitTool = "Saw", Chops = true,
            TradeVendors = new[] { typeof(Carpenter) },
            Personas = new[]
            {
                "A carpenter who dreams of building a big house.",
                "A woodworker who can tell oak from yew by the smell and likes to prove it."
            },
            Wants = new[] { "Board", "Log" },
            Working = "woodworking"
        },
        new()
        {
            Id = CrafterSpeciality.Tinker, Name = "tinker", System = () => DefTinkering.CraftSystem,
            Main = SkillName.Tinkering, Sides = new[] { SkillName.Mining },
            Str = (35, 50), Dex = (55, 70), Int = (45, 60), // Tinkering: Dex, then Int
            Materials = new[] { new[] { typeof(IronIngot) }, new[] { typeof(Board), typeof(Log) } },
            Tools = new[] { typeof(TinkerTools), typeof(TinkersTools) },
            OutfitTool = "TinkerTools", Mines = true,
            TradeVendors = new[] { typeof(Tinker) },
            Personas = new[]
            {
                "A tinker who is always fiddling with gears and springs and loses track of the conversation.",
                "A tinker who sells tools to everyone and thinks they hold the town together."
            },
            Wants = new[] { "Ingot", "Board" },
            Working = "tinkering"
        },
        new()
        {
            Id = CrafterSpeciality.Bowyer, Name = "bowyer", System = () => DefBowFletching.CraftSystem,
            Main = SkillName.Fletching, Sides = new[] { SkillName.Lumberjacking, SkillName.Archery },
            Str = (45, 60), Dex = (55, 75), Int = (25, 40), // Bowcraft: Dex, then Str
            Materials = new[] { new[] { typeof(Board), typeof(Log) } },
            Tools = new[] { typeof(FletcherTools) },
            OutfitTool = "FletcherTools", Chops = true,
            TradeVendors = new[] { typeof(Bowyer) },
            Personas = new[]
            {
                "A bowyer who tests every bow they make and talks about wood grain.",
                "A fletcher who used to hunt and still prefers the forest to the town."
            },
            Wants = new[] { "Board", "Log" },
            Working = "fletching bows"
        },
    };

    public static CraftSpec Get(CrafterSpeciality id) => Specs[(int)id];

    /// <summary>A speciality by name ("tailor", any case), or null.</summary>
    public static CraftSpec Find(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        foreach (var s in Specs)
        {
            if (s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return s;
            }
        }

        return null;
    }

    public static bool IsCrafter(BotProfile p) => p?.Job?.Equals("crafter", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>A crafter's speciality: its profile's, or blacksmith for crafters from before specialities.</summary>
    public static CraftSpec SpecOf(BotProfile p) => Find(p?.Speciality) ?? Specs[0];

    /// <summary>"crafter (tailor)" for a crafter with a speciality, the job name for everyone else.</summary>
    public static string JobLabel(BotProfile p) =>
        IsCrafter(p) && Find(p.Speciality) is { } s ? s.Label : p?.Job ?? "";

    /// <summary>"tailor" for a crafter with a speciality, the job name for everyone else: for narrow columns.</summary>
    public static string ShortJobLabel(BotProfile p) =>
        IsCrafter(p) && Find(p.Speciality) is { } s ? s.Name : p?.Job ?? "";

    /// <summary>The speciality names, for messages: "blacksmith, tailor, ...".</summary>
    public static string Names => string.Join(", ", Array.ConvertAll(Specs, s => s.Name));

    /// <summary>A crafter from before specialities that should roll one now (crafterSpecialities on).</summary>
    public static bool NeedsSpeciality(BotProfile p) =>
        BotConfig.CrafterSpecialities && IsCrafter(p) && Find(p.Speciality) == null;

    // ---- Speciality roll -----------------------------------------------------------

    private static int[] _mix;

    /// <summary>shardfolk.crafterMix as weights in Specs order; a bad or empty value is the default mix.</summary>
    public static int[] Mix => _mix ??= ParseMix(BotConfig.CrafterMix);

    public static readonly int[] DefaultMix = { 35, 25, 20, 12, 8 };

    /// <summary>"blacksmith:35,tailor:25,..." as weights in Specs order. Missing names weigh 0; an
    /// unknown name, a bad number or an all-zero mix gives the default (and a log line).</summary>
    public static int[] ParseMix(string text)
    {
        var weights = new int[Specs.Length];
        var total = 0;

        foreach (var part in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = part.IndexOf(':');
            var spec = colon > 0 ? Find(part[..colon].Trim()) : null;

            if (spec == null || !int.TryParse(part[(colon + 1)..].Trim(), out var w) || w < 0)
            {
                logger.Warning("Shardfolk: shardfolk.crafterMix '{Mix}' is not valid ('{Part}'); using the default mix", text, part);
                return (int[])DefaultMix.Clone();
            }

            weights[(int)spec.Id] = w;
            total += w;
        }

        return total > 0 ? weights : (int[])DefaultMix.Clone();
    }

    /// <summary>
    /// The speciality of a new crafter living at <paramref name="home"/>: by crafterMix among the
    /// trades it can buy a tool for (<see cref="MixFor"/>), or blacksmith with crafterSpecialities off.
    /// </summary>
    public static CraftSpec RollNew(Map map, Point3D home) =>
        BotConfig.CrafterSpecialities
            ? Specs[BotLevels.PickWeighted(MixFor(map, home), (ulong)Utility.Random(int.MaxValue))]
            : Specs[0];

    /// <summary>
    /// The one-time speciality of an existing crafter: fixed per serial (so the preview matches it),
    /// among the trades it can buy a tool for from its home (<see cref="MixFor"/>).
    /// </summary>
    public static CraftSpec RollFor(BotProfile p) =>
        Specs[BotLevels.PickWeighted(MixFor(HomeMapOf(p), HomeOf(p)), BotOutfitBuilder.Roll(BotOutfitBuilder.SeedOf(p.Serial), 9101))];

    /// <summary>The speciality crafterMix alone gives this serial, wherever it lives.</summary>
    public static CraftSpec RollFor(uint serial) =>
        Specs[BotLevels.PickWeighted(Mix, BotOutfitBuilder.Roll(BotOutfitBuilder.SeedOf(serial), 9101))];

    /// <summary>
    /// crafterMix with a weight of 0 for every trade a crafter living at <paramref name="home"/>
    /// could never work at (<see cref="TradeOpen"/>). Blacksmith takes the whole weight when nothing
    /// is open: the trade every crafter from before specialities has, and the one a forge placed
    /// later brings to work.
    /// </summary>
    public static int[] MixFor(Map map, Point3D home)
    {
        var mix = Mix;
        int[] weights = null;

        foreach (var spec in Specs)
        {
            if (mix[(int)spec.Id] > 0 && !TradeOpen(spec, map, home))
            {
                weights ??= (int[])mix.Clone();
                weights[(int)spec.Id] = 0;
            }
        }

        if (weights == null)
        {
            return mix;
        }

        var total = 0;

        foreach (var w in weights)
        {
            total += w;
        }

        if (total == 0)
        {
            weights[(int)CrafterSpeciality.Blacksmith] = 1;
        }

        return weights;
    }

    /// <summary>
    /// Could a crafter of <paramref name="spec"/> living at <paramref name="home"/> work? A smith
    /// needs a smith forge it can reach (<see cref="BotForges.ReachFrom"/>), the others an NPC
    /// selling their tool (<see cref="ToolSellerInReach"/>). True where the facet is unknown.
    /// </summary>
    public static bool TradeOpen(CraftSpec spec, Map map, Point3D home) =>
        spec.Id != CrafterSpeciality.Blacksmith || map == null || map == Map.Internal
            ? ToolSellerInReach(spec, map, home)
            : BotForges.ReachFrom(map, home) != ForgeReach.None;

    /// <summary>Whether any trade of crafterMix is open at <paramref name="home"/> (<see cref="TradeOpen"/>).</summary>
    public static bool AnyTradeOpen(Map map, Point3D home)
    {
        var mix = Mix;

        foreach (var spec in Specs)
        {
            if (mix[(int)spec.Id] > 0 && TradeOpen(spec, map, home))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The facet a profile lives on (BotConfig.DefaultFacet when its name is unknown).</summary>
    public static Map HomeMapOf(BotProfile p) => Map.Parse(p.HomeMap) ?? BotConfig.DefaultFacet;

    public static Point3D HomeOf(BotProfile p) => new(p.HomeX, p.HomeY, p.HomeZ);

    // ---- Tool sellers ------------------------------------------------------------------

    // NPC vendors come and go with their spawners: the index is rebuilt after this long.
    private const long SellerIndexMs = 10 * 60 * 1000L;

    private static readonly Dictionary<Map, (long Built, List<Point3D>[] BySpec)> _toolSellers = new();

    /// <summary>
    /// Does an NPC within maxWorkDistance of <paramref name="home"/>, and on its road network
    /// (BotRoads.Joined, as BotJobs picks a supplier), sell a tool of <paramref name="spec"/>
    /// (the furthest a crafter goes for one, BotJobs.PlanBuyFirst)? Always true for blacksmiths,
    /// and where the facet is unknown.
    /// </summary>
    public static bool ToolSellerInReach(CraftSpec spec, Map map, Point3D home)
    {
        if (spec.Id == CrafterSpeciality.Blacksmith || map == null || map == Map.Internal)
        {
            return true;
        }

        var range = BotConfig.MaxWorkDistance;

        // The square GetMobilesInRange searches, as the purchase does.
        foreach (var p in SellersOn(map)[(int)spec.Id])
        {
            if (Math.Abs(p.X - home.X) <= range && Math.Abs(p.Y - home.Y) <= range && BotRoads.Joined(map, home, p))
            {
                return true;
            }
        }

        return false;
    }

    // Where each speciality's tools are sold on a facet: one spatial pass over the facet's vendors,
    // reused for SellerIndexMs (the upgrade pass and populator ask once per crafter).
    private static List<Point3D>[] SellersOn(Map map)
    {
        if (_toolSellers.TryGetValue(map, out var known) && Core.TickCount - known.Built < SellerIndexMs)
        {
            return known.BySpec;
        }

        var bySpec = new List<Point3D>[Specs.Length];

        for (var i = 0; i < bySpec.Length; i++)
        {
            bySpec[i] = new List<Point3D>();
        }

        foreach (var v in map.GetMobilesInBounds<BaseVendor>(new Rectangle2D(0, 0, map.Width, map.Height)))
        {
            if (v.Deleted || !v.IsActiveSeller)
            {
                continue;
            }

            foreach (var bii in v.GetBuyInfo())
            {
                if (bii is not GenericBuyInfo { Type: { } type })
                {
                    continue;
                }

                foreach (var spec in Specs)
                {
                    if (Array.IndexOf(spec.Tools, type) >= 0)
                    {
                        bySpec[(int)spec.Id].Add(v.Location);
                    }
                }
            }
        }

        _toolSellers[map] = (Core.TickCount, bySpec);
        return bySpec;
    }

    /// <summary>Forgets the tool seller index (tests that place vendors).</summary>
    internal static void ResetToolSellers()
    {
        _toolSellers.Clear();
        BotTrade.Reset();
    }

    /// <summary>
    /// The level roll that moves an existing crafter to <paramref name="spec"/> without a new
    /// level: its <paramref name="from"/> value (Blacksmith before specialities) becomes the new
    /// main skill, sides about 15 lower.
    /// </summary>
    public static LevelRoll MoveRoll(BotProfile p, PlayerMobile body, CraftSpec spec, SkillName from = SkillName.Blacksmith)
    {
        var value = body.Skills[from].Base;
        var seed = BotOutfitBuilder.SeedOf(p.Serial);
        var sides = new (SkillName, double)[spec.Sides.Length];

        for (var i = 0; i < sides.Length; i++)
        {
            sides[i] = (spec.Sides[i], BotLevels.Side(value, BotOutfitBuilder.Roll(seed, 9110 + i)));
        }

        return new LevelRoll
        {
            Level = p.OutfitLevel, MainSkill = spec.Main, MainValue = value, Sides = sides
        };
    }

    /// <summary>
    /// The one-time upgrade of a crafter from before specialities: rolls its speciality (by serial),
    /// and moves its main skill there (a crafter that never rolled a level rolls one now, if the
    /// re-roll is on). Unused crafting skills go to 0, stats into the speciality's ranges.
    /// </summary>
    public static void Upgrade(BotProfile p, PlayerMobile body, bool reroll)
    {
        var spec = RollFor(p);
        p.Speciality = spec.Name;
        p.LeftoversCleared = false;
        p.SpecialityChecked = true;

        var roll = p.OutfitLevel < 0
            ? reroll ? BotLevels.Roll("crafter", BotLevels.RerollSeed(p.Serial), spec.Id) : null
            : MoveRoll(p, body, spec);

        if (roll != null)
        {
            BotPopulator.ApplyLevel(roll, p, body);
        }
        else
        {
            // No level to move: keep the skills, only into the speciality's ranges.
            BotPopulator.FitStats(p, body);
        }

        TakeUpTrade(p, spec);
    }

    /// <summary>A crafter with a speciality not yet checked for a tool seller in reach (once, <see cref="CheckToolSeller"/>).</summary>
    public static bool NeedsToolSellerCheck(BotProfile p) =>
        BotConfig.CrafterSpecialities && IsCrafter(p) && Find(p.Speciality) != null && !p.SpecialityChecked;

    /// <summary>
    /// Once per crafter: if no NPC within maxWorkDistance of its home sells its trade's tool, it
    /// re-rolls among the trades it can buy one for, and its main skill value moves to the new
    /// trade (level kept, as <see cref="Upgrade"/>). True if the speciality changed.
    /// </summary>
    public static bool CheckToolSeller(BotProfile p, PlayerMobile body)
    {
        p.SpecialityChecked = true;
        var old = Find(p.Speciality);

        if (old == null || ToolSellerInReach(old, HomeMapOf(p), HomeOf(p)))
        {
            return false;
        }

        var spec = RollFor(p);

        if (spec == old)
        {
            return false;
        }

        var value = body.Skills[old.Main].Base;
        p.Speciality = spec.Name;
        p.LeftoversCleared = false;
        BotPopulator.ApplyLevel(MoveRoll(p, body, spec, old.Main), p, body);

        TakeUpTrade(p, spec);

        logger.Information(
            "Shardfolk: {Name} was a {Old} with no NPC selling its tool within {Range} tiles of home; now a {New} ({OldSkill} {Value:F1} -> {NewSkill})",
            body.Name, old.Name, BotConfig.MaxWorkDistance, spec.Name, old.Main, value, spec.Main
        );

        return true;
    }

    // ---- Smiths with no forge in reach ---------------------------------------------------

    public enum SmithCheck
    {
        /// <summary>Not a smith, or a smith forge is in reach (BotForges.ReachFrom).</summary>
        Works,

        /// <summary>Its facet has no Forge waypoint a smith can use at all: the waypoints are missing, not the forge.</summary>
        FacetHasNoForge,

        /// <summary>No forge in reach and no other trade open at home: stays a smith until a forge is placed.</summary>
        NoOtherTrade,

        /// <summary>No forge in reach; <see cref="SmithTradeChange"/> gives the trade it changes to.</summary>
        Changes
    }

    /// <summary>
    /// Whether the smith <paramref name="p"/> can work and, if not, what [BotOutfit smiths apply
    /// would do: <paramref name="to"/> is the trade it rolls (fixed per serial, by crafterMix among the
    /// trades open at home, <see cref="RollFor(BotProfile)"/>), set only for <see cref="SmithCheck.Changes"/>.
    /// </summary>
    public static SmithCheck SmithTradeChange(BotProfile p, out CraftSpec to)
    {
        to = null;

        if (!IsCrafter(p) || Find(p.Speciality)?.Id != CrafterSpeciality.Blacksmith)
        {
            return SmithCheck.Works;
        }

        var map = HomeMapOf(p);

        if (BotForges.ReachFrom(map, HomeOf(p), World.FindMobile((Serial)p.Serial)) != ForgeReach.None)
        {
            return SmithCheck.Works;
        }

        if (BotForges.SmithForges(map).Count == 0)
        {
            return SmithCheck.FacetHasNoForge;
        }

        var spec = RollFor(p);

        if (spec.Id == CrafterSpeciality.Blacksmith)
        {
            return SmithCheck.NoOtherTrade;
        }

        to = spec;
        return SmithCheck.Changes;
    }

    /// <summary>
    /// Moves a smith with no forge in reach to <paramref name="spec"/>, once, by staff command
    /// ([BotOutfit smiths apply): its Blacksmith value becomes the new main skill (level kept, as
    /// <see cref="CheckToolSeller"/>), and the smith's goods, ingots, ore and tools go from its pack to
    /// its bank box, so nothing it owned is sold or lost; its gold stays where it is. Returns how many
    /// items were banked.
    /// </summary>
    public static int ChangeSmithTrade(BotProfile p, PlayerMobile body, CraftSpec spec)
    {
        var old = Get(CrafterSpeciality.Blacksmith);
        var value = body.Skills[old.Main].Base;

        p.Speciality = spec.Name;
        p.SpecialityChecked = true;
        BotPopulator.ApplyLevel(MoveRoll(p, body, spec, old.Main), p, body);
        TakeUpTrade(p, spec);

        var banked = BankOldTrade(body, old, spec);

        // What did not fit in the bank stays in the pack; the leftovers trip would sell it.
        p.LeftoversCleared = true;

        logger.Information(
            "Shardfolk: {Name} was a blacksmith with no forge in reach; now a {New} ({OldSkill} {Value:F1} -> {NewSkill}), {Banked} items banked",
            body.Name, spec.Name, old.Main, value, spec.Main, banked
        );

        return banked;
    }

    // The old trade's leftovers (IsLeftover against the new trade) and its tools, from the top
    // level of the pack into the bank box; what the bank refuses stays in the pack.
    private static int BankOldTrade(PlayerMobile body, CraftSpec old, CraftSpec spec)
    {
        var pack = body.Backpack;
        var bank = body.BankBox;

        if (pack == null || bank == null)
        {
            return 0;
        }

        var tool = FindTool(body, spec);
        var name = body.RawName;
        var oldSystem = old.System();
        var moving = new List<Item>();

        foreach (var item in pack.Items)
        {
            if (IsLeftover(item, spec, tool, name) ||
                item is BaseTool t && t.CraftSystem == oldSystem && !BotOutfits.IsOutfitItem(t))
            {
                moving.Add(item);
            }
        }

        var banked = 0;

        foreach (var item in moving)
        {
            if (bank.TryDropItem(body, item, false))
            {
                banked++;
            }
        }

        return banked;
    }

    // The persona of the trade (fixed per serial), with the quirk of the old one, and its wants.
    private static void TakeUpTrade(BotProfile p, CraftSpec spec)
    {
        p.Persona = spec.Personas[(int)(BotOutfitBuilder.Roll(BotOutfitBuilder.SeedOf(p.Serial), 9120) % (ulong)spec.Personas.Length)] +
                    PersonaQuirk(p.Persona);
        p.WantList = new List<string>(spec.Wants);
    }

    // The quirk BotPopulator appended to the old persona: the text after its first sentence.
    private static string PersonaQuirk(string persona)
    {
        var dot = persona?.IndexOf(". ", StringComparison.Ordinal) ?? -1;
        return dot >= 0 ? persona![(dot + 1)..] : "";
    }

    // ---- Catalogue -----------------------------------------------------------------

    /// <summary>One craftable item: the craft entry, its materials (group index, amount), and NPC prices.</summary>
    public sealed class Entry
    {
        public CraftItem Item;
        public Type Type;
        public (int Group, int Amount)[] Needs;

        /// <summary>The most any NPC pays for a normal one; 0 = no NPC buys it.</summary>
        public int Price;

        /// <summary>Weapons and armour sell for more when exceptional.</summary>
        public bool ExceptionalPays;

        /// <summary>What its materials cost at an NPC, cheapest kind of each.</summary>
        public int Cost;
    }

    private static Entry[][] _catalogue;
    private static Dictionary<Type, int> _npcPays;
    private static Dictionary<Type, int> _npcAsks;

    /// <summary>The items a speciality can make, built on first use (the craft systems exist by then).</summary>
    public static Entry[] Catalogue(CraftSpec spec)
    {
        _catalogue ??= new Entry[Specs.Length][];
        return _catalogue[(int)spec.Id] ??= Build(spec);
    }

    private static HashSet<Type>[] _madeTypes;

    /// <summary>Is <paramref name="t"/> a type this speciality makes (IsMadeBy)?</summary>
    public static bool IsCraftedType(CraftSpec spec, Type t)
    {
        Catalogue(spec);
        return _madeTypes[(int)spec.Id].Contains(t);
    }

    private static Entry[] Build(CraftSpec spec)
    {
        BuildPrices();

        var system = spec.System();
        var list = new List<Entry>();

        foreach (var ci in system.CraftItems)
        {
            if (ci.Recipe != null || ci.UseAllRes || ci.NeedHeat || ci.NeedOven || ci.NeedMill ||
                ci.RequiredExpansion > Core.Expansion || typeof(CustomCraft).IsAssignableFrom(ci.ItemType) ||
                ci.ItemType.IsAbstract)
            {
                continue;
            }

            var needs = new (int, int)[ci.Resources.Count];
            var cost = 0;
            var ok = true;

            for (var i = 0; ok && i < needs.Length; i++)
            {
                var res = ci.Resources[i];
                var group = GroupOf(spec, res.ItemType);

                if (group < 0)
                {
                    ok = false;
                    break;
                }

                needs[i] = (group, res.Amount);
                cost += res.Amount * GroupCost(spec, group);
            }

            if (!ok)
            {
                continue;
            }

            list.Add(
                new Entry
                {
                    Item = ci, Type = ci.ItemType, Needs = needs, Cost = cost,
                    Price = _npcPays.GetValueOrDefault(ci.ItemType),
                    ExceptionalPays = typeof(BaseWeapon).IsAssignableFrom(ci.ItemType) || typeof(BaseArmor).IsAssignableFrom(ci.ItemType)
                }
            );
        }

        _madeTypes ??= new HashSet<Type>[Specs.Length];
        var types = _madeTypes[(int)spec.Id] = new HashSet<Type>();

        foreach (var e in list)
        {
            types.Add(e.Type);
        }

        logger.Information("Shardfolk: {Spec} can make {Count} of the {Total} items in {System}", spec.Name, list.Count, system.CraftItems.Count, system.GetType().Name);
        return list.ToArray();
    }

    /// <summary>The material group of <paramref name="spec"/> that <paramref name="type"/> belongs to, or -1.</summary>
    public static int GroupOf(CraftSpec spec, Type type)
    {
        for (var g = 0; g < spec.Materials.Length; g++)
        {
            if (Array.IndexOf(spec.Materials[g], type) >= 0)
            {
                return g;
            }
        }

        return -1;
    }

    /// <summary>The cheapest NPC price of any type in the group (a gathered kind with no seller counts as the bought one).</summary>
    public static int GroupCost(CraftSpec spec, int group)
    {
        BuildPrices();
        var best = 0;

        foreach (var t in spec.Materials[group])
        {
            if (_npcAsks.TryGetValue(t, out var p) && (best == 0 || p < best))
            {
                best = p;
            }
        }

        return best;
    }

    /// <summary>What the most generous NPC pays for <paramref name="type"/>, 0 if none buys it.</summary>
    public static int NpcPays(Type type)
    {
        BuildPrices();
        return _npcPays.GetValueOrDefault(type);
    }

    // From every vendor list ModernUO has (SBInfo): what NPCs pay (sell lists) and ask (buy lists).
    // A sell list prices an item, not a type, so each listed type is made once to ask it.
    private static void BuildPrices()
    {
        if (_npcPays != null)
        {
            return;
        }

        // Filled locally and published at the end, so a failure part way never leaves half a table.
        var pays = new Dictionary<Type, int>();
        var asks = new Dictionary<Type, int>();

        foreach (var t in typeof(SBInfo).Assembly.GetTypes())
        {
            if (t.IsAbstract || !typeof(SBInfo).IsAssignableFrom(t) || t.GetConstructor(Type.EmptyTypes) == null)
            {
                continue;
            }

            SBInfo sb;

            try
            {
                sb = (SBInfo)Activator.CreateInstance(t);
            }
            catch
            {
                continue;
            }

            if (sb?.BuyInfo != null)
            {
                foreach (var bii in sb.BuyInfo)
                {
                    // Some entries (pets, named items) carry no type.
                    if (bii is { Price: > 0, Type: { } bt } && (!asks.TryGetValue(bt, out var old) || bii.Price < old))
                    {
                        asks[bt] = bii.Price;
                    }
                }
            }

            if (sb?.SellInfo is not { } sell)
            {
                continue;
            }

            foreach (var type in sell.Types)
            {
                if (type == null || type.IsAbstract || !MadeWithoutArguments(type))
                {
                    continue;
                }

                Item item = null;

                try
                {
                    item = type.CreateInstance<Item>();
                    var price = sell.GetSellPriceFor(item);

                    if (price > pays.GetValueOrDefault(type))
                    {
                        pays[type] = price;
                    }
                }
                catch
                {
                    // An item that cannot be made without arguments is not one a crafter makes.
                }
                finally
                {
                    item?.Delete();
                }
            }
        }

        _npcAsks = asks;
        _npcPays = pays;
    }


    /// <summary>Has <paramref name="type"/> a public constructor whose parameters are all optional (Shirt(int hue = 0))?</summary>
    private static bool MadeWithoutArguments(Type type)
    {
        foreach (var ctor in type.GetConstructors())
        {
            var all = true;

            foreach (var p in ctor.GetParameters())
            {
                if (!p.IsOptional)
                {
                    all = false;
                    break;
                }
            }

            if (all)
            {
                return true;
            }
        }

        return false;
    }
    // ---- Materials and tools ---------------------------------------------------------

    /// <summary>How much of a material group the bot carries.</summary>
    public static int Have(PlayerMobile bot, CraftSpec spec, int group) => bot.Backpack?.GetAmount(spec.Materials[group]) ?? 0;

    /// <summary>A real tool of the speciality the bot owns and can use: in its hands first, then its pack.
    /// Never a free outfit tool (blessed, cannot be moved).</summary>
    public static BaseTool FindTool(PlayerMobile bot, CraftSpec spec)
    {
        var system = spec.System();
        BaseTool best = null;

        // The most worn first (in hand on a tie), as a player uses up the old tool before the new.
        foreach (var layer in Hands)
        {
            if (bot.FindItemOnLayer(layer) is BaseTool t && IsRealTool(t, system) &&
                (best == null || t.UsesRemaining < best.UsesRemaining))
            {
                best = t;
            }
        }

        if (bot.Backpack == null)
        {
            return best;
        }

        foreach (var item in bot.Backpack.Items)
        {
            if (item is BaseTool t && IsRealTool(t, system) && (best == null || t.UsesRemaining < best.UsesRemaining))
            {
                best = t;
            }
        }

        return best;
    }

    /// <summary>
    /// Tools of its trade beyond the one in use (<see cref="FindTool"/>) and one spare (the least
    /// worn of the rest): sold or banked with its goods.
    /// </summary>
    public static Func<Item, bool> ExtraToolFilter(PlayerMobile bot, CraftSpec spec)
    {
        var system = spec.System();
        var inUse = FindTool(bot, spec);
        BaseTool spare = null;
        var count = 0;

        if (bot.Backpack is { } pack)
        {
            foreach (var item in pack.Items)
            {
                if (item is BaseTool t && IsRealTool(t, system))
                {
                    count++;

                    if (t != inUse && (spare == null || t.UsesRemaining > spare.UsesRemaining))
                    {
                        spare = t;
                    }
                }
            }
        }

        return item => count > 2 && item is BaseTool t && t != inUse && t != spare && t.Parent == bot.Backpack &&
                       IsRealTool(t, system);
    }

    private static bool IsRealTool(BaseTool t, CraftSystem system) =>
        !t.Deleted && t.Movable && t.LootType != LootType.Blessed && t.UsesRemaining > 0 && t.CraftSystem == system;

    /// <summary>A real lumberjacking axe the bot owns (hands, then pack), as for a player: never an outfit item.</summary>
    public static BaseAxe FindAxe(PlayerMobile bot)
    {
        foreach (var layer in Hands)
        {
            if (bot.FindItemOnLayer(layer) is BaseAxe a && IsRealAxe(a))
            {
                return a;
            }
        }

        if (bot.Backpack == null)
        {
            return null;
        }

        foreach (var item in bot.Backpack.Items)
        {
            if (item is BaseAxe a && IsRealAxe(a))
            {
                return a;
            }
        }

        return null;
    }

    private static bool IsRealAxe(BaseAxe a) =>
        !a.Deleted && a.Movable && a.LootType != LootType.Blessed && a.HarvestSystem is Engines.Harvest.Lumberjacking &&
        (a is not IUsesRemaining u || u.UsesRemaining > 0);

    /// <summary>Axes a bot buys to chop with, cheapest first.</summary>
    public static readonly Type[] AxeTypes = { typeof(Hatchet), typeof(Axe) };

    private static readonly Layer[] Hands = { Layer.OneHanded, Layer.TwoHanded };

    /// <summary>
    /// Puts <paramref name="tool"/> (a real item the bot owns) in its hands, as a player does to
    /// use it. Whatever the hands hold that is in the way goes into the pack: the free outfit tool
    /// (kept there, never re-created) or another of its own tools. A tool with no hand layer
    /// (tongs) is used from the pack, with every tool put out of the hands. False if it cannot be
    /// used.
    /// </summary>
    public static bool Hold(PlayerMobile bot, Item tool)
    {
        if (tool == null || tool.Deleted || bot.Backpack == null)
        {
            return false;
        }

        if (tool.Parent == bot)
        {
            return true;
        }

        // Some tools cannot be held (tongs have no hand layer): a player uses them from the pack,
        // with no other tool in hand, since the craft system refuses while one is (BaseTool.CheckTool).
        if (tool.Layer is not (Layer.OneHanded or Layer.TwoHanded))
        {
            foreach (var layer in Hands)
            {
                if (bot.FindItemOnLayer(layer) is BaseTool held)
                {
                    bot.Backpack.DropItem(held);
                }
            }

            return tool.IsChildOf(bot.Backpack);
        }

        foreach (var layer in Hands)
        {
            var held = bot.FindItemOnLayer(layer);

            if (held == null || held == tool)
            {
                continue;
            }

            // Two-handed tools need both hands; a one-handed tool only its own.
            if (layer != tool.Layer && tool.Layer != Layer.TwoHanded && held.Layer != Layer.TwoHanded)
            {
                continue;
            }

            bot.Backpack.DropItem(held);
        }

        return bot.EquipItem(tool);
    }

    // ---- Goods ---------------------------------------------------------------------

    /// <summary>
    /// The filter for goods this crafter made, for a sell trip, a full pack or a count: an item of a
    /// type its speciality makes that a craft made (the real "player made" flag, or its maker's
    /// mark), in its pack. Never an outfit item, anything worn, or the tool it works with.
    /// </summary>
    /// <summary>
    /// Goods and materials of another trade in the pack, kept from before its speciality or a trade
    /// change: another trade's materials (and ore, unless its trade mines), and goods it made or
    /// marked that its own trade does not make. Never its own tool, gold or what it wears.
    /// </summary>
    public static Func<Item, bool> LeftoverFilter(PlayerMobile bot, CraftSpec spec)
    {
        var tool = FindTool(bot, spec);
        var name = bot.RawName;

        return item => IsLeftover(item, spec, tool, name);
    }

    public static bool IsLeftover(Item item, CraftSpec spec, Item workTool, string rawName)
    {
        if (item == null || item.Deleted || item == workTool || item.Parent is Mobile || item is Gold ||
            BotOutfits.IsOutfitItem(item))
        {
            return false;
        }

        var type = item.GetType();

        if (IsMaterialOf(spec, type))
        {
            return false;
        }

        if (type == typeof(IronOre) || AllMaterials.Contains(type))
        {
            return true;
        }

        var marked = item is BaseWeapon { Crafter: { } wc } && wc == rawName ||
                     item is BaseArmor { Crafter: { } ac } && ac == rawName;

        return (marked || item.PlayerConstructed) && !IsCraftedType(spec, type);
    }

    private static bool IsMaterialOf(CraftSpec spec, Type type)
    {
        if (type == typeof(IronOre))
        {
            return spec.Mines;
        }

        foreach (var group in spec.Materials)
        {
            if (Array.IndexOf(group, type) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    private static HashSet<Type> _allMaterials;

    // Every trade's materials.
    private static HashSet<Type> AllMaterials
    {
        get
        {
            if (_allMaterials == null)
            {
                _allMaterials = new HashSet<Type>();

                foreach (var s in Specs)
                {
                    foreach (var group in s.Materials)
                    {
                        _allMaterials.UnionWith(group);
                    }
                }
            }

            return _allMaterials;
        }
    }

    public static Func<Item, bool> MadeFilter(PlayerMobile bot, CraftSpec spec)
    {
        var tool = FindTool(bot, spec);
        var name = bot.RawName;

        return item => IsMadeBy(item, bot, spec, tool, name);
    }

    public static bool IsMadeBy(Item item, PlayerMobile bot, CraftSpec spec, Item workTool, string rawName)
    {
        if (item == null || item.Deleted || item == workTool || item.Parent is Mobile || BotOutfits.IsOutfitItem(item))
        {
            return false;
        }

        // The maker's mark: also the goods of crafters from before specialities, which marked everything.
        if (item is BaseWeapon { Crafter: { } wc } && wc == rawName || item is BaseArmor { Crafter: { } ac } && ac == rawName)
        {
            return true;
        }

        return item.PlayerConstructed && IsCraftedType(spec, item.GetType());
    }

    /// <summary>Made goods (and tools beyond one spare) that an NPC in reach buys and that did not go unsold last time: worth a sell trip.</summary>
    public static Func<Item, bool> SellableFilter(BotBrain brain, PlayerMobile bot, CraftSpec spec)
    {
        var made = MadeFilter(bot, spec);
        var state = brain.Crafter;
        var extra = ExtraToolFilter(bot, spec);

        return item => (made(item) || extra(item)) && PriceOf(item.GetType(), state) > 0;
    }

    /// <summary>
    /// After a sell trip: what is still in the pack went unsold, unless <paramref name="soldElsewhere"/>
    /// says another NPC in reach buys it; what sold may be made again.
    /// </summary>
    public static void NoteSellResult(
        BotBrain brain, PlayerMobile bot, CraftSpec spec, Func<Item, bool> made, HashSet<Type> offered, Predicate<Type> soldElsewhere = null
    )
    {
        var state = brain.Crafter ??= new BotCrafterState();
        var left = new HashSet<Type>();

        foreach (var item in bot.Backpack.Items)
        {
            if (made(item))
            {
                left.Add(item.GetType());
            }
        }

        foreach (var t in offered)
        {
            if (left.Contains(t))
            {
                if (soldElsewhere?.Invoke(t) != true)
                {
                    state.Unsold.Add(t);
                }
            }
            else
            {
                state.Unsold.Remove(t);
            }
        }

        // Which material groups pay depends on what went unsold (GroupPays).
        state.PaysKnown = false;
    }

    // ---- Choosing and crafting ---------------------------------------------------------

    /// <summary>What a craft is worth: expected NPC sale (success, exceptional) less material cost.</summary>
    public static double Value(Entry e, double chance, double exceptional) =>
        chance * e.Price * (e.ExceptionalPays ? 1 + Math.Clamp(exceptional, 0, 1) * (ExceptionalPriceFactor - 1) : 1) - e.Cost;

    /// <summary>What an NPC in reach pays for one <paramref name="type"/> (any NPC, before the bot has looked), 0 if none buys it or it went unsold.</summary>
    internal static int PriceOf(Type type, BotCrafterState state) =>
        state?.Unsold.Contains(type) == true ? 0 : state?.Market?.Pays(type) ?? NpcPays(type);

    private enum CostBasis
    {
        /// <summary>The material it holds: what it paid, or what an NPC would give for what it gathered.</summary>
        Held,

        /// <summary>All of it bought.</summary>
        Bought,

        /// <summary>As it would come by it next: gathered if it can, else bought.</summary>
        Next
    }

    // The group its own mining or chopping yields, or -1.
    internal static int GatheredGroup(CraftSpec spec) =>
        spec.Mines ? GroupOf(spec, typeof(IronIngot)) : spec.Chops ? GroupOf(spec, typeof(Log)) : -1;

    private static double UnitCost(CraftSpec spec, BotCrafterState state, int group, CostBasis basis)
    {
        if (state?.Market is not { } market)
        {
            return GroupCost(spec, group);
        }

        if (basis == CostBasis.Held && state.Paid[group] > 0)
        {
            return state.Paid[group];
        }

        if (basis == CostBasis.Held || basis == CostBasis.Next && state.CanGather && group == GatheredGroup(spec))
        {
            var resale = 0;

            foreach (var t in spec.Materials[group])
            {
                resale = Math.Max(resale, market.Pays(t));
            }

            return resale;
        }

        var ask = market.Asks(spec.Materials[group]);
        return ask > 0 ? ask : GroupCost(spec, group);
    }

    // Can the bot make it, and what does one craft bring in, less its materials? False without the
    // skill, or when nobody in reach buys it. rawChance: not capped at 1, as CheckSkills has it.
    private static bool TryValue(
        PlayerMobile bot, CraftSystem system, CraftSpec spec, Entry e, BotCrafterState state, CostBasis basis, out double value, out double rawChance,
        int shopPrice = 0
    )
    {
        value = 0;
        rawChance = 0;
        var price = shopPrice > 0 ? shopPrice : PriceOf(e.Type, state);

        if (price <= 0)
        {
            return false;
        }

        rawChance = e.Item.GetSuccessChance(bot, TypeRes(system, e.Item), system, false, out var allSkills);

        if (!allSkills || !(rawChance > 0))
        {
            return false;
        }

        var exceptional = e.ExceptionalPays ? Math.Clamp(e.Item.GetExceptionalChance(system, rawChance, bot), 0, 1) : 0;
        value = Math.Min(rawChance, 1.0) * price * (1 + exceptional * (ExceptionalPriceFactor - 1));

        foreach (var (g, amount) in e.Needs)
        {
            value -= amount * UnitCost(spec, state, g, basis);
        }

        return true;
    }

    // A loss is made only of what was gathered, or bought for practice: what it bought to earn with waits
    // for more of it.
    private static bool WorthMaking(Entry e, BotCrafterState state, double value)
    {
        if (value > 0 || state == null)
        {
            return true;
        }

        foreach (var (g, _) in e.Needs)
        {
            if (state.Paid[g] > 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// What the bot makes next, or null: an item it has the skills and materials for, never one
    /// nobody in reach buys. A random pick among the profitable ones (by value), else the one that
    /// loses least and can still teach it something.
    /// </summary>
    public static Entry Choose(PlayerMobile bot, CraftSpec spec, BotCrafterState state)
    {
        var percent = BotConfig.CrafterTrainPercent;
        var tuned = (int)Math.Clamp(Math.Round(BotAddons.Tune(BotManager.GetBrain(bot), BotKnob.CrafterTrainPercent, percent)), 0, 100);
        return Choose(bot, spec, state, tuned);
    }

    /// <summary>
    /// <see cref="Choose(PlayerMobile, CraftSpec, BotCrafterState)"/> with <paramref name="trainPercent"/>:
    /// the share of choices, while something pays, that go to the cheapest item that pays and that it can
    /// still gain skill on with a raw chance of at least <see cref="TrainMinChance"/>. Training never costs
    /// an earning crafter gold.
    /// </summary>
    internal static Entry Choose(PlayerMobile bot, CraftSpec spec, BotCrafterState state, int trainPercent)
    {
        var system = spec.System();
        var pack = bot.Backpack;

        if (pack == null)
        {
            return null;
        }

        Span<int> have = stackalloc int[spec.Materials.Length];

        for (var g = 0; g < have.Length; g++)
        {
            have[g] = pack.GetAmount(spec.Materials[g]);
        }

        if (ForShop(bot, system, spec, state, have) is { } ordered)
        {
            return ordered;
        }

        // One pass, no list: a weighted reservoir pick among the profitable items (each kept with
        // chance v / running total, which picks by value), and the least losses kept aside.
        Entry pick = null;
        var total = 0.0;
        Entry train = null;
        Entry practise = null, least = null;
        double practiseValue = double.MinValue, leastValue = double.MinValue;

        foreach (var e in Catalogue(spec))
        {
            if (!HasMaterials(e, have) || !TryValue(bot, system, spec, e, state, CostBasis.Held, out var v, out var rawChance))
            {
                continue;
            }

            if (v > 0)
            {
                total += v;

                if (Utility.RandomDouble() * total < v)
                {
                    pick = e;
                }

                // A raw chance below 1 means its skill is under the item's top skill, where CheckSkill
                // can still gain; from TrainMinChance up, most attempts succeed.
                if (rawChance is >= TrainMinChance and < 1.0 && (train == null || e.Cost < train.Cost))
                {
                    train = e;
                }
            }
            else if (pick == null && WorthMaking(e, state, v))
            {
                if (rawChance < 1.0 && v > practiseValue)
                {
                    (practise, practiseValue) = (e, v);
                }

                if (v > leastValue)
                {
                    (least, leastValue) = (e, v);
                }
            }
        }

        if (train != null && Utility.Random(100) < trainPercent)
        {
            return train;
        }

        return pick ?? practise ?? least;
    }

    // What bots near its own shop lack and it can make at a profit there: the best paid first. Its shop asks for few
    // of each (IBotAddon.ShopPrice), so this never takes over its work.
    private static Entry ForShop(PlayerMobile bot, CraftSystem system, CraftSpec spec, BotCrafterState state, Span<int> have)
    {
        if (BotManager.GetBrain(bot) is not { } brain)
        {
            return null;
        }

        Entry best = null;
        var bestValue = 0.0;

        foreach (var e in Catalogue(spec))
        {
            if (e.ExceptionalPays && HasMaterials(e, have) && BotAddons.ShopPrice(brain, e.Type) is var price and > 0 &&
                TryValue(bot, system, spec, e, state, CostBasis.Held, out var v, out var rawChance, price) &&
                rawChance >= TrainMinChance && v > bestValue)
            {
                best = e;
                bestValue = v;
            }
        }

        return best;
    }

    /// <summary>
    /// True if nothing in its trade pays at its skill, whatever materials it holds: it then only
    /// practises, buying materials from <see cref="PractiseGoldLeft"/>. Worked out every ten minutes.
    /// </summary>
    public static bool Practising(PlayerMobile bot, CraftSpec spec, BotCrafterState state)
    {
        if (!state.PaysKnown || Core.TickCount - state.PaysCheckedAt >= PaysCheckMs)
        {
            WorkOutPays(bot, spec, state);
            state.PaysKnown = true;
            state.PaysCheckedAt = Core.TickCount;
        }

        return state.NothingPays;
    }

    /// <summary>
    /// Does material group <paramref name="group"/>, bought, go into an item that pays at the bot's skill
    /// and that an NPC in reach buys? A group that does not (cloth, for a tailor at NPC prices) is
    /// bought only from the daily practise allowance (<see cref="PractiseGoldLeft"/>). Worked out with
    /// <see cref="Practising"/>.
    /// </summary>
    public static bool GroupPays(PlayerMobile bot, CraftSpec spec, BotCrafterState state, int group)
    {
        Practising(bot, spec, state);
        return (state.PaysGroups & (1 << group)) != 0;
    }

    /// <summary>
    /// Looks up what the NPCs in reach of its home pay and ask, every ten minutes (BotTrade): goods
    /// that went unsold are then tried again, as NPCs come back.
    /// </summary>
    internal static void Refresh(BotBrain brain, PlayerMobile bot, BotCrafterState state, Func<bool> canGather)
    {
        if (state.Market != null && Core.TickCount - state.MarketUntil < 0)
        {
            return;
        }

        state.Market = BotTrade.At(bot.Map, brain.Home, brain.BlockedShopkeepers());
        state.MarketUntil = Core.TickCount + BotTrade.KeepMs;
        state.CanGather = canGather();
        state.Unsold.Clear();
        state.PaysKnown = false;
    }

    // What the bot can earn at its skill: NothingPays, the groups worth buying and what a unit of each
    // is worth, and the groups it has a use for at all.
    private static void WorkOutPays(PlayerMobile bot, CraftSpec spec, BotCrafterState state)
    {
        var system = spec.System();
        var used = 0;
        var usedInPractice = 0;
        Span<double> weight = stackalloc double[spec.Materials.Length];
        weight.Clear();
        Array.Clear(state.Worth);
        Array.Clear(state.Fewest);
        state.PaysGroups = 0;

        foreach (var e in Catalogue(spec))
        {
            if (!TryValue(bot, system, spec, e, state, CostBasis.Next, out var next, out _))
            {
                continue;
            }

            foreach (var (g, _) in e.Needs)
            {
                usedInPractice |= 1 << g;
                used |= next > 0 ? 1 << g : 0;
            }

            if (!TryValue(bot, system, spec, e, state, CostBasis.Bought, out var bought, out _) || !(bought > 0))
            {
                continue;
            }

            foreach (var (g, amount) in e.Needs)
            {
                state.PaysGroups |= 1 << g;

                // An average by value, as Choose picks: what a unit brings in once the rest is paid for.
                state.Worth[g] += bought * (bought / amount + UnitCost(spec, state, g, CostBasis.Bought));
                weight[g] += bought;
                state.Fewest[g] = state.Fewest[g] == 0 ? amount : Math.Min(state.Fewest[g], amount);
            }
        }

        for (var g = 0; g < weight.Length; g++)
        {
            if (weight[g] > 0)
            {
                state.Worth[g] /= weight[g];
            }
        }

        state.NothingPays = used == 0;
        state.UsedGroups = used != 0 ? used : usedInPractice;
        state.PractiseGroups = usedInPractice;
        state.NoBuyer = usedInPractice == 0;
    }

    /// <summary>
    /// May the bot buy material group <paramref name="group"/> at a loss? Only when nothing pays, or no NPC in
    /// reach sells any material that would (a tailor with no leather seller works on cloth), and only for
    /// goods an NPC in reach buys.
    /// </summary>
    internal static bool MayPractiseOn(PlayerMobile bot, CraftSpec spec, BotCrafterState state, int group)
    {
        Practising(bot, spec, state);

        if ((state.PractiseGroups & (1 << group)) == 0)
        {
            return false;
        }

        for (var g = 0; g < spec.Materials.Length; g++)
        {
            if ((state.PaysGroups & (1 << g)) != 0 && state.Market?.Asks(spec.Materials[g]) > 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Has the bot a use for material group <paramref name="group"/>: something an NPC in reach buys, that pays if anything does?</summary>
    internal static bool UsesGroup(PlayerMobile bot, CraftSpec spec, BotCrafterState state, int group)
    {
        Practising(bot, spec, state);
        return (state.UsedGroups & (1 << group)) != 0;
    }

    /// <summary>
    /// Gold it may still spend today on materials it loses on: practise, or a group that does not pay
    /// (crafterPractiseGold a day, counted in the profile so a restart does not refill it).
    /// </summary>
    public static int PractiseGoldLeft(BotProfile profile)
    {
        var now = DateTime.UtcNow;

        if (now - profile.PractiseSince >= TimeSpan.FromMilliseconds(DayMs) || profile.PractiseSince > now)
        {
            profile.PractiseSince = now;
            profile.PractiseSpent = 0;
        }

        return Math.Max(0, BotConfig.CrafterPractiseGold - profile.PractiseSpent);
    }

    /// <summary>Counts <paramref name="gold"/> spent on materials it loses on against today's allowance.</summary>
    public static void SpendPractiseGold(BotProfile profile, int gold)
    {
        if (gold <= 0)
        {
            return;
        }

        PractiseGoldLeft(profile);
        profile.PractiseSpent += gold;
        BotManager.SaveProfiles();
    }

    /// <summary>True if the bot could make anything now (skills and materials).</summary>
    public static bool CanMakeAny(PlayerMobile bot, CraftSpec spec, BotCrafterState state)
    {
        var system = spec.System();
        var pack = bot.Backpack;

        if (pack == null)
        {
            return false;
        }

        Span<int> have = stackalloc int[spec.Materials.Length];

        for (var g = 0; g < have.Length; g++)
        {
            have[g] = pack.GetAmount(spec.Materials[g]);
        }

        foreach (var e in Catalogue(spec))
        {
            if (MakeableNow(bot, system, spec, e, have, state))
            {
                return true;
            }
        }

        return false;
    }

    // Materials, an NPC in reach that buys it, the skill to have a chance at all, and no waste of what
    // it bought to earn with (WorthMaking).
    private static bool MakeableNow(PlayerMobile bot, CraftSystem system, CraftSpec spec, Entry e, Span<int> have, BotCrafterState state) =>
        HasMaterials(e, have) && TryValue(bot, system, spec, e, state, CostBasis.Held, out var value, out _) && WorthMaking(e, state, value);

    private static bool HasMaterials(Entry e, Span<int> have)
    {
        foreach (var (g, amount) in e.Needs)
        {
            if (have[g] < amount)
            {
                return false;
            }
        }

        return true;
    }

    // The sub-resource the gump would pass (iron, plain leather, plain wood) when the item uses it.
    private static Type TypeRes(CraftSystem system, CraftItem item)
    {
        var sub = system.CraftSubRes;

        if (!sub.Init || item.Resources.Count == 0)
        {
            return null;
        }

        var first = item.Resources[0].ItemType;

        // GetEquivalentTypes is null for a material with no equivalent (iron ingots).
        return first == sub.ResType || CraftItem.GetEquivalentTypes(sub.ResType) is { } same && Array.IndexOf(same, first) >= 0
            ? sub.ResType
            : null;
    }

    /// <summary>What one craft did, for the caller and [BotStats.</summary>
    public enum CraftOutcome
    {
        Nothing,
        Made,
        Exceptional,
        Failed,
        NoTool,
        Refused,

        /// <summary>No room in the pack: not crafted, nothing used (the item would fall at its feet).</summary>
        PackFull,
    }

    /// <summary>
    /// One craft, as a player's: makes the last item again ("make last") or picks one
    /// (<see cref="Choose"/>), holds a real tool, rolls the quality as the craft timer does, then
    /// ModernUO's CompleteCraft does the rest. Game thread.
    /// </summary>
    public static CraftOutcome CraftOnce(PlayerMobile bot, BotBrain brain)
    {
        var spec = SpecOf(brain.Profile);
        var state = brain.Crafter ??= new BotCrafterState();
        var entry = NextEntry(bot, spec, state);

        if (entry == null)
        {
            return CraftOutcome.Nothing;
        }

        var outcome = Craft(bot, spec, entry, out var refusal);

        if (outcome == CraftOutcome.Refused)
        {
            brain.Watch?.Add($"the craft system refused {entry.Type.Name} (cliloc {refusal})");

            if (_refusalsLogged.Add((spec.Id, refusal)))
            {
                logger.Warning(
                    "Shardfolk: a {Spec} was refused by the craft system (cliloc {Cliloc}) making {Item} at {Location} on {Map}; logged once per reason",
                    spec.Name, refusal, entry.Type.Name, bot.Location, bot.Map
                );
            }
        }

        BotStats.AddCrafter(spec.Id, outcome);

        if (outcome is CraftOutcome.Made or CraftOutcome.Exceptional or CraftOutcome.Failed)
        {
            brain.Watch?.Add($"{(outcome == CraftOutcome.Failed ? "failed to make" : "made")} {entry.Type.Name}{(outcome == CraftOutcome.Exceptional ? " (exceptional)" : "")}");
        }

        return outcome;
    }

    /// <summary>The item made last while it can still be made and <see cref="MakeLastRuns"/> lasts, else a new choice.</summary>
    private static Entry NextEntry(PlayerMobile bot, CraftSpec spec, BotCrafterState state)
    {
        if (state.Last is { } last && state.Repeats > 0 && Array.IndexOf(Catalogue(spec), last) >= 0)
        {
            Span<int> have = stackalloc int[spec.Materials.Length];

            for (var g = 0; g < have.Length; g++)
            {
                have[g] = bot.Backpack?.GetAmount(spec.Materials[g]) ?? 0;
            }

            if (MakeableNow(bot, spec.System(), spec, last, have, state))
            {
                state.Repeats--;
                return last;
            }
        }

        var entry = Choose(bot, spec, state);
        state.Last = entry;
        // For its shop one at a time: that may have enough of them after this one.
        state.Repeats = entry != null && BotAddons.ShopPrice(BotManager.GetBrain(bot), entry.Type) > 0 ? 0 : MakeLastRuns - 1;
        return entry;
    }

    private static readonly HashSet<(CrafterSpeciality, int)> _refusalsLogged = new();

    /// <summary>Crafts <paramref name="entry"/> once with ModernUO's craft code (tests call this directly).</summary>
    public static CraftOutcome Craft(PlayerMobile bot, CraftSpec spec, Entry entry) => Craft(bot, spec, entry, out _);

    /// <summary>As above; <paramref name="refusal"/> is the craft system's message (cliloc) when it refuses.</summary>
    public static CraftOutcome Craft(PlayerMobile bot, CraftSpec spec, Entry entry, out int refusal)
    {
        refusal = 0;
        var tool = FindTool(bot, spec);

        if (tool == null)
        {
            return CraftOutcome.NoTool;
        }

        Hold(bot, tool);

        // CompleteCraft puts what it makes at the crafter's feet when the pack will not take it, and
        // a bot would leave it lying there: unload first (the brain's full-pack trip).
        if (BotJobs.PackFull(bot) || bot.Backpack.TotalItems >= bot.Backpack.MaxItems)
        {
            return CraftOutcome.PackFull;
        }

        var system = spec.System();
        var item = entry.Item;

        refusal = system.CanCraft(bot, tool, item.ItemType);

        if (refusal != 0)
        {
            return CraftOutcome.Refused;
        }

        var typeRes = TypeRes(system, item);

        // The craft timer's last tick (CraftItem.InternalTimer): roll the quality, then decide the mark.
        var quality = 1;
        item.CheckSkills(bot, typeRes, system, ref quality, out _, false);
        var mark = quality == 2 && bot.Skills[system.MainSkill].Base >= 100.0 && item.IsMarkable(item.ItemType);

        var pack = bot.Backpack;
        var before = pack.GetAmount(item.ItemType);

        item.CompleteCraft(quality, mark, bot, system, typeRes, tool, null);

        if (pack.GetAmount(item.ItemType) > before)
        {
            return quality == 2 ? CraftOutcome.Exceptional : CraftOutcome.Made;
        }

        return CraftOutcome.Failed;
    }
}
