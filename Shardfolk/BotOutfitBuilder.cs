// =====================================================================================
//  Shardfolk / BotOutfitBuilder.cs
//
//  Decides what a bot wears: a pure function of its job, gender, skills, Str and a per-bot
//  seed. It never touches the world, so it can be tested without one; BotOutfits puts the
//  result on a body with ModernUO's own EquipItem, which checks every rule again.
//
//  Fighters (adventurers) and mages are dressed by level, from the four skill bands in
//  BotLevels (below 55, 55-69, 70-84, 85 and up). A fighter's level is the lower of its best
//  weapon skill and Tactics; a mage's is its Magery.
//
//    level        fighter armour                                     mage (meditation All only)
//    novice       leather                                            none
//    journeyman   studded, leather cap                               leather gloves, gorget
//    veteran      chain chest/legs/coif, ringmail arms/gloves,       + leather arms, legs
//                 plate gorget
//    master       plate, plate helm or close helm                    + leather cap, chest
//
//  Each piece must pass the item's real Str requirement and gender rule; one that does not
//  falls back one material at a time (plate, chain, ringmail, studded, leather). Weapons
//  follow the best weapon skill and level; a shield needs Parry 30 and a one-handed weapon.
//
//  The other jobs wear job clothes (BuildClothes). Hues come from the seed, so a bot keeps
//  its colours across restarts: dye-tub hues for clothes, neutral hues for work clothes and
//  footwear, natural (0) for armour, weapons and tools.
// =====================================================================================

using System;
using System.Collections.Generic;

namespace Server.Shardfolk;

/// <summary>How a bot is dressed: by level as a fighter or a mage, or in its job's clothes.</summary>
public enum OutfitRole
{
    Clothes,
    Fighter,
    Mage,
}

/// <summary>What wearing one item type takes, as ModernUO's CanEquip checks it.</summary>
public readonly record struct OutfitPieceRule(Layer Layer, int Str, bool AllowMale, bool AllowFemale, bool MeditationAll);

/// <summary>
/// One piece of an outfit: the item type's class name, its layer and hue, and the types to
/// try in order if EquipItem refuses it (each already passed the rules).
/// </summary>
public readonly record struct OutfitPiece(string Type, Layer Layer, int Hue, string[] Fallbacks);

/// <summary>What to build an outfit for.</summary>
public sealed class OutfitRequest
{
    public OutfitRole Role;
    public string Job = "";

    /// <summary>A crafter's speciality (BotCrafting), or null.</summary>
    public string Speciality;
    public bool Female;
    public int Str;
    public uint Seed;
    public Func<SkillName, double> Skill = _ => 0;

    /// <summary>Tools in hand for workers (shardfolk.outfitTools).</summary>
    public bool Tools = true;

    /// <summary>Armour for fighters and mages (the Parties kit can turn it off).</summary>
    public bool Armor = true;

    /// <summary>Clothes as well; false = only the combat kit (weapon, shield, armour, spellbook).</summary>
    public bool Clothes = true;

    /// <summary>Dress at this level instead of the one the skills give (0-3), or -1.</summary>
    public int ForceLevel = -1;
}

public sealed class OutfitResult
{
    /// <summary>The level dressed for (0-3), or -1 for job clothes.</summary>
    public int Level = -1;

    public readonly List<OutfitPiece> Pieces = new();

    public bool Has(string type) => Pieces.Exists(p => p.Type == type);
}

/// <summary>
/// The rules of every item type an outfit can use. <see cref="Default"/> holds ModernUO's AOS
/// values (layers from the client's tiledata); BotOutfits overwrites Str, gender and
/// meditation with what the shard's own items say when the server starts.
/// </summary>
public sealed class OutfitRules
{
    private readonly Dictionary<string, OutfitPieceRule> _rules = new();

    public IEnumerable<string> Types => _rules.Keys;

    public bool TryGet(string type, out OutfitPieceRule rule) => _rules.TryGetValue(type, out rule);

    public OutfitPieceRule this[string type]
    {
        get => _rules[type];
        set => _rules[type] = value;
    }

    public OutfitRules Copy()
    {
        var copy = new OutfitRules();

        foreach (var (k, v) in _rules)
        {
            copy._rules[k] = v;
        }

        return copy;
    }

    private void Add(string type, Layer layer, int str, bool med = false, bool male = true, bool female = true) =>
        _rules[type] = new OutfitPieceRule(layer, str, male, female, med);

    /// <summary>A fresh table with the AOS values.</summary>
    public static OutfitRules Default()
    {
        var r = new OutfitRules();

        // Leather: meditation All.
        r.Add("LeatherCap", Layer.Helm, 20, true);
        r.Add("LeatherGorget", Layer.Neck, 20, true);
        r.Add("LeatherArms", Layer.Arms, 20, true);
        r.Add("LeatherGloves", Layer.Gloves, 20, true);
        r.Add("LeatherChest", Layer.InnerTorso, 25, true);
        r.Add("LeatherLegs", Layer.Pants, 20, true);
        r.Add("FemaleLeatherChest", Layer.InnerTorso, 25, true, male: false);

        // Studded: meditation Half.
        r.Add("StuddedGorget", Layer.Neck, 25);
        r.Add("StuddedArms", Layer.Arms, 25);
        r.Add("StuddedGloves", Layer.Gloves, 25);
        r.Add("StuddedChest", Layer.InnerTorso, 35);
        r.Add("StuddedLegs", Layer.Pants, 30);
        r.Add("FemaleStuddedChest", Layer.InnerTorso, 35, male: false);

        r.Add("RingmailArms", Layer.Arms, 40);
        r.Add("RingmailGloves", Layer.Gloves, 40);
        r.Add("RingmailChest", Layer.InnerTorso, 40);
        r.Add("RingmailLegs", Layer.Pants, 40);

        r.Add("ChainCoif", Layer.Helm, 60);
        r.Add("ChainChest", Layer.InnerTorso, 60);
        r.Add("ChainLegs", Layer.Pants, 60);

        r.Add("PlateHelm", Layer.Helm, 80);
        r.Add("CloseHelm", Layer.Helm, 55);
        r.Add("PlateGorget", Layer.Neck, 45);
        r.Add("PlateArms", Layer.Arms, 80);
        r.Add("PlateGloves", Layer.Gloves, 70);
        r.Add("PlateChest", Layer.InnerTorso, 95);
        r.Add("PlateLegs", Layer.Pants, 90);
        r.Add("FemalePlateChest", Layer.InnerTorso, 95, male: false);

        // Shields sit on the TwoHanded layer.
        r.Add("Buckler", Layer.TwoHanded, 20);
        r.Add("BronzeShield", Layer.TwoHanded, 35);
        r.Add("MetalKiteShield", Layer.TwoHanded, 45);
        r.Add("HeaterShield", Layer.TwoHanded, 90);

        r.Add("Cutlass", Layer.OneHanded, 25);
        r.Add("Katana", Layer.OneHanded, 25);
        r.Add("Longsword", Layer.OneHanded, 35);
        r.Add("VikingSword", Layer.OneHanded, 40);
        r.Add("Club", Layer.OneHanded, 40);
        r.Add("Mace", Layer.OneHanded, 45);
        r.Add("HammerPick", Layer.OneHanded, 45);
        r.Add("WarMace", Layer.OneHanded, 80);
        r.Add("Kryss", Layer.OneHanded, 10);
        r.Add("WarFork", Layer.OneHanded, 45);
        r.Add("Bow", Layer.TwoHanded, 30);
        r.Add("Crossbow", Layer.TwoHanded, 35);
        r.Add("HeavyCrossbow", Layer.TwoHanded, 80);

        r.Add("Spellbook", Layer.OneHanded, 0);
        r.Add("Pickaxe", Layer.OneHanded, 50);
        r.Add("SmithHammer", Layer.OneHanded, 0);
        r.Add("Hatchet", Layer.TwoHanded, 20);
        r.Add("SewingKit", Layer.OneHanded, 0);
        r.Add("Saw", Layer.OneHanded, 0);
        r.Add("TinkerTools", Layer.OneHanded, 0);
        r.Add("FletcherTools", Layer.OneHanded, 0);

        r.Add("Shirt", Layer.Shirt, 0);
        r.Add("FancyShirt", Layer.Shirt, 0);
        r.Add("LongPants", Layer.Pants, 0);
        r.Add("Kilt", Layer.OuterLegs, 0);
        r.Add("Doublet", Layer.MiddleTorso, 0);
        r.Add("Surcoat", Layer.MiddleTorso, 0);
        r.Add("FullApron", Layer.MiddleTorso, 0);
        r.Add("HalfApron", Layer.Waist, 0);
        r.Add("Tunic", Layer.MiddleTorso, 0);
        r.Add("Robe", Layer.OuterTorso, 0);
        r.Add("FancyDress", Layer.OuterTorso, 0);
        r.Add("PlainDress", Layer.OuterTorso, 0);
        r.Add("Cloak", Layer.Cloak, 0);
        r.Add("Shoes", Layer.Shoes, 0);
        r.Add("Boots", Layer.Shoes, 0);
        r.Add("ThighBoots", Layer.Shoes, 0);
        r.Add("Sandals", Layer.Shoes, 0);
        r.Add("FeatheredHat", Layer.Helm, 0);
        r.Add("TricorneHat", Layer.Helm, 0);
        r.Add("Bonnet", Layer.Helm, 0);
        r.Add("WideBrimHat", Layer.Helm, 0);
        r.Add("Bandana", Layer.Helm, 0);
        r.Add("StrawHat", Layer.Helm, 0);

        return r;
    }
}

public static class BotOutfitBuilder
{
    private static readonly string[] LevelNames = { "novice", "journeyman", "veteran", "master" };

    public static string LevelName(int level) => level is >= 0 and < 4 ? LevelNames[level] : "none";

    /// <summary>Which of the four skill bands a skill value is in: 0 below 55, then 55, 70, 85.</summary>
    public static int LevelOf(double value) => value >= 85 ? 3 : value >= 70 ? 2 : value >= 55 ? 1 : 0;

    private static readonly SkillName[] WeaponSkills = { SkillName.Swords, SkillName.Macing, SkillName.Fencing, SkillName.Archery };

    /// <summary>The highest of Swords, Macing, Fencing and Archery (ties go to that order); 0 if none.</summary>
    public static double BestWeaponSkill(Func<SkillName, double> skill, out SkillName which)
    {
        which = SkillName.Wrestling;
        var best = 0.0;

        foreach (var s in WeaponSkills)
        {
            var v = skill(s);

            if (v > best)
            {
                best = v;
                which = s;
            }
        }

        return best;
    }

    /// <summary>"Swords", "Macing", "Fencing", "Archery", or "no weapon skill".</summary>
    public static string BestWeaponSkillName(Func<SkillName, double> skill) =>
        BestWeaponSkill(skill, out var which) > 0 ? which.ToString() : "no weapon skill";

    /// <summary>The weapon skill whose ladder holds this outfit weapon type, or null if none does.</summary>
    public static SkillName? WeaponSkillOf(string type)
    {
        foreach (var s in WeaponSkills)
        {
            if (Array.IndexOf(WeaponLadder(s), type) >= 0)
            {
                return s;
            }
        }

        return null;
    }

    /// <summary>A fighter's level: the lower of its best weapon skill and Tactics.</summary>
    public static int FighterLevel(Func<SkillName, double> skill) =>
        LevelOf(Math.Min(BestWeaponSkill(skill, out _), skill(SkillName.Tactics)));

    public static int MageLevel(Func<SkillName, double> skill) => LevelOf(skill(SkillName.Magery));

    /// <summary>The role a job is dressed in.</summary>
    public static OutfitRole RoleOf(string job) =>
        job?.ToLowerInvariant() switch
        {
            "adventurer" => OutfitRole.Fighter,
            "mage"       => OutfitRole.Mage,
            _            => OutfitRole.Clothes
        };

    /// <summary>The level the request's role and skills give, or -1 for job clothes.</summary>
    public static int LevelFor(OutfitRequest req) =>
        req.ForceLevel >= 0 ? Math.Min(req.ForceLevel, 3) : req.Role switch
        {
            OutfitRole.Fighter => FighterLevel(req.Skill),
            OutfitRole.Mage    => MageLevel(req.Skill),
            _                  => -1
        };

    // ---- Ladders: best first, the start chosen by level ------------------------------

    private static readonly string[] Chest = { "PlateChest", "ChainChest", "RingmailChest", "StuddedChest", "LeatherChest" };
    private static readonly string[] Legs = { "PlateLegs", "ChainLegs", "RingmailLegs", "StuddedLegs", "LeatherLegs" };
    private static readonly string[] Arms = { "PlateArms", "RingmailArms", "StuddedArms", "LeatherArms" };
    private static readonly string[] Gloves = { "PlateGloves", "RingmailGloves", "StuddedGloves", "LeatherGloves" };
    private static readonly string[] Neck = { "PlateGorget", "StuddedGorget", "LeatherGorget" };
    private static readonly string[] HelmPlate = { "PlateHelm", "CloseHelm", "ChainCoif", "LeatherCap" };
    private static readonly string[] HelmClose = { "CloseHelm", "ChainCoif", "LeatherCap" };

    // Ladder index each level starts at (novice, journeyman, veteran, master).
    private static readonly int[] ChestStart = { 4, 3, 1, 0 };
    private static readonly int[] ArmsStart = { 3, 2, 1, 0 };
    private static readonly int[] NeckStart = { 2, 1, 0, 0 };
    private static readonly int[] HelmStart = { 3, 3, 2, 0 }; // Into HelmPlate; master may use HelmClose

    private static readonly string[] Shields = { "HeaterShield", "MetalKiteShield", "BronzeShield", "Buckler" };

    // Weapons by level, best first: the master weapon, then veteran, journeyman, novice.
    private static readonly string[] SwordsLadder = { "VikingSword", "Longsword", "Katana", "Cutlass" };
    private static readonly string[] MacingLadder = { "WarMace", "HammerPick", "Mace", "Club" };
    private static readonly string[] FencingLadder = { "WarFork", "WarFork", "Kryss", "Kryss" };
    private static readonly string[] ArcheryLadder = { "HeavyCrossbow", "Crossbow", "Bow", "Bow" };

    private static string[] WeaponLadder(SkillName skill) =>
        skill switch
        {
            SkillName.Swords  => SwordsLadder,
            SkillName.Macing  => MacingLadder,
            SkillName.Fencing => FencingLadder,
            SkillName.Archery => ArcheryLadder,
            _                 => null
        };

    // Every ladder a piece can stand on. HelmPlate holds the pieces of HelmClose too, in the same order.
    private static readonly string[][] Ladders =
        { Chest, Legs, Arms, Gloves, Neck, HelmPlate, Shields, SwordsLadder, MacingLadder, FencingLadder, ArcheryLadder };

    /// <summary>
    /// How far below the best of its ladder an armour, shield or weapon type stands: 0 is the best, and pieces for the same
    /// place (weapons: of the same skill) compare by it. A female chest stands where the male one does. -1: on no ladder.
    /// </summary>
    public static int RungOf(string type)
    {
        foreach (var ladder in Ladders)
        {
            for (var i = 0; i < ladder.Length; i++)
            {
                if (ladder[i] == type || FemaleVariant(ladder[i]) == type)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    // The female chest of each material, where ModernUO has one (same Str and meditation).
    private static string FemaleVariant(string type) =>
        type switch
        {
            "LeatherChest" => "FemaleLeatherChest",
            "StuddedChest" => "FemaleStuddedChest",
            "PlateChest"   => "FemalePlateChest",
            _              => type
        };

    // ---- Building ------------------------------------------------------------------

    public static OutfitResult Build(OutfitRequest req, OutfitRules rules)
    {
        var result = new OutfitResult { Level = LevelFor(req) };

        switch (req.Role)
        {
            case OutfitRole.Fighter:
                {
                    BuildFighter(req, rules, result);
                    break;
                }
            case OutfitRole.Mage:
                {
                    BuildMage(req, rules, result);
                    break;
                }
            default:
                {
                    if (req.Clothes)
                    {
                        BuildClothes(req, rules, result);
                    }

                    break;
                }
        }

        return result;
    }

    /// <summary>Plain clothes: shirt, long pants and shoes in neutral hues (shardfolk.outfits off).</summary>
    public static OutfitResult BuildPlain(uint seed, OutfitRules rules)
    {
        var result = new OutfitResult();
        Wear(result, rules, "Shirt", Neutral(seed, 1));
        Wear(result, rules, "LongPants", Neutral(seed, 2));
        Wear(result, rules, "Shoes", Neutral(seed, 3));
        return result;
    }

    private static void BuildFighter(OutfitRequest req, OutfitRules rules, OutfitResult result)
    {
        var level = Math.Max(0, result.Level);
        var weaponSkill = BestWeaponSkill(req.Skill, out var skill);
        string weapon = null;

        if (weaponSkill > 0 && WeaponLadder(skill) is { } ladder)
        {
            weapon = Pick(result, rules, req, ladder, 3 - level, 0);
        }

        // A shield needs Parry and a free off hand: one-handed weapons only, so never archers.
        if (req.Skill(SkillName.Parry) >= 30 && weapon != null && rules[weapon].Layer == Layer.OneHanded)
        {
            Pick(result, rules, req, Shields, 3 - level, 0);
        }

        if (req.Armor)
        {
            Pick(result, rules, req, Chest, ChestStart[level], 0, true);
            Pick(result, rules, req, Legs, ChestStart[level], 0);
            Pick(result, rules, req, Arms, ArmsStart[level], 0);
            Pick(result, rules, req, Gloves, ArmsStart[level], 0);
            Pick(result, rules, req, Neck, NeckStart[level], 0);

            var helm = level == 3 && Roll(req.Seed, 20) % 2 == 1 ? HelmClose : HelmPlate;
            Pick(result, rules, req, helm, helm == HelmClose ? 0 : HelmStart[level], 0);
        }

        if (req.Clothes)
        {
            Wear(result, rules, "Shirt", Dyed(req.Seed, 1));
            Wear(result, rules, "Boots", Neutral(req.Seed, 2));

            if (level >= 2)
            {
                Wear(result, rules, "Cloak", Dyed(req.Seed, 3));
            }
        }
    }

    private static void BuildMage(OutfitRequest req, OutfitRules rules, OutfitResult result)
    {
        var level = Math.Max(0, result.Level);

        Wear(result, rules, "Spellbook", 0);

        if (req.Armor)
        {
            // Only armour that allows full meditation; studded halves mana regeneration.
            if (level >= 1)
            {
                MageArmor(req, rules, result, "LeatherGloves");
                MageArmor(req, rules, result, "LeatherGorget");
            }

            if (level >= 2)
            {
                MageArmor(req, rules, result, "LeatherArms");
                MageArmor(req, rules, result, "LeatherLegs");
            }

            if (level >= 3)
            {
                MageArmor(req, rules, result, "LeatherCap");
                MageArmor(req, rules, result, req.Female ? "FemaleLeatherChest" : "LeatherChest");
            }
        }

        if (req.Clothes)
        {
            Wear(result, rules, "Robe", Dyed(req.Seed, 1));
            Wear(result, rules, "Sandals", Neutral(req.Seed, 2));
        }
    }

    private static void MageArmor(OutfitRequest req, OutfitRules rules, OutfitResult result, string type)
    {
        if (rules.TryGet(type, out var rule) && rule.MeditationAll && Fits(rule, req))
        {
            result.Pieces.Add(new OutfitPiece(type, rule.Layer, 0, Array.Empty<string>()));
        }
    }

    /// <summary>Job clothes for everyone who is not dressed by level.</summary>
    private static void BuildClothes(OutfitRequest req, OutfitRules rules, OutfitResult result)
    {
        var s = req.Seed;

        switch (req.Job?.ToLowerInvariant())
        {
            case "socialite" when req.Female:
                {
                    Wear(result, rules, "FancyDress", Dyed(s, 1));
                    Wear(result, rules, "Shoes", Neutral(s, 2));
                    Wear(result, rules, Roll(s, 21) % 2 == 0 ? "FeatheredHat" : "Bonnet", Dyed(s, 3));
                    Wear(result, rules, "Cloak", Dyed(s, 4));
                    break;
                }
            case "socialite":
                {
                    Wear(result, rules, "FancyShirt", Dyed(s, 1));
                    Wear(result, rules, "LongPants", Dyed(s, 2));
                    Wear(result, rules, Roll(s, 22) % 2 == 0 ? "Doublet" : "Surcoat", Dyed(s, 5));
                    Wear(result, rules, "Boots", Neutral(s, 6));
                    Wear(result, rules, Roll(s, 21) % 2 == 0 ? "FeatheredHat" : "TricorneHat", Dyed(s, 3));
                    Wear(result, rules, "Cloak", Dyed(s, 4));
                    break;
                }
            case "merchant":
                {
                    Wear(result, rules, "FancyShirt", Dyed(s, 1));
                    Wear(result, rules, "LongPants", Dyed(s, 2));

                    if (req.Female)
                    {
                        Wear(result, rules, "PlainDress", Dyed(s, 5));
                    }
                    else
                    {
                        Wear(result, rules, "Surcoat", Dyed(s, 5));
                    }

                    Wear(result, rules, "Shoes", Neutral(s, 6));
                    Wear(result, rules, "WideBrimHat", Dyed(s, 3));
                    break;
                }
            case "crafter":
                {
                    CrafterClothes(req, rules, result);
                    break;
                }
            case "miner":
                {
                    Wear(result, rules, "Shirt", Neutral(s, 1));
                    Wear(result, rules, "LongPants", Neutral(s, 2));
                    Wear(result, rules, "ThighBoots", Neutral(s, 6));
                    Wear(result, rules, "Bandana", Neutral(s, 3));
                    Wear(result, rules, "FullApron", Neutral(s, 5));
                    Tool(req, result, rules, JobTool("miner"));
                    break;
                }
            case "builder":
                {
                    Wear(result, rules, "Shirt", Neutral(s, 1));
                    Wear(result, rules, Roll(s, 23) % 2 == 0 ? "Kilt" : "LongPants", Neutral(s, 2));
                    Wear(result, rules, "Boots", Neutral(s, 6));
                    Wear(result, rules, "StrawHat", Neutral(s, 3));
                    Tool(req, result, rules, JobTool("builder"));
                    break;
                }
            default:
                {
                    Wear(result, rules, "Shirt", Neutral(s, 1));
                    Wear(result, rules, "LongPants", Neutral(s, 2));
                    Wear(result, rules, "Shoes", Neutral(s, 3));
                    break;
                }
        }
    }

    /// <summary>The tool a worker holds for its own job's work, or null (shardfolk.outfitTools).</summary>
    public static string JobTool(string job, string speciality = null) =>
        job?.ToLowerInvariant() switch
        {
            "crafter" => BotCrafting.Find(speciality)?.OutfitTool ?? "SmithHammer",
            "miner"   => "Pickaxe",
            "builder" => "Hatchet",
            _         => null
        };

    /// <summary>A crafter's work clothes, by speciality (a crafter without one dresses as a smith).</summary>
    private static void CrafterClothes(OutfitRequest req, OutfitRules rules, OutfitResult result)
    {
        var s = req.Seed;

        switch (BotCrafting.Find(req.Speciality)?.Id ?? CrafterSpeciality.Blacksmith)
        {
            case CrafterSpeciality.Tailor:
                {
                    // A tailor shows off its own work: dyed.
                    Wear(result, rules, "FancyShirt", Dyed(s, 1));
                    Wear(result, rules, "LongPants", Dyed(s, 2));
                    Wear(result, rules, "Doublet", Dyed(s, 5));
                    Wear(result, rules, "Shoes", Neutral(s, 6));
                    break;
                }
            case CrafterSpeciality.Carpenter:
                {
                    Wear(result, rules, "Shirt", Neutral(s, 1));
                    Wear(result, rules, "LongPants", Neutral(s, 2));
                    Wear(result, rules, "FullApron", Neutral(s, 5));
                    Wear(result, rules, "Boots", Neutral(s, 6));
                    break;
                }
            case CrafterSpeciality.Tinker:
                {
                    Wear(result, rules, "Shirt", Neutral(s, 1));
                    Wear(result, rules, "LongPants", Neutral(s, 2));
                    Wear(result, rules, "HalfApron", Neutral(s, 5));
                    Wear(result, rules, "Shoes", Neutral(s, 6));
                    break;
                }
            case CrafterSpeciality.Bowyer:
                {
                    Wear(result, rules, "Shirt", Neutral(s, 1));
                    Wear(result, rules, "LongPants", Neutral(s, 2));
                    Wear(result, rules, "Tunic", Neutral(s, 5));
                    Wear(result, rules, "Boots", Neutral(s, 6));
                    break;
                }
            default:
                {
                    Wear(result, rules, "FullApron", Neutral(s, 5));
                    Wear(result, rules, "Shirt", Neutral(s, 1));
                    Wear(result, rules, "LongPants", Neutral(s, 2));
                    Wear(result, rules, "Boots", Neutral(s, 6));
                    break;
                }
        }

        Tool(req, result, rules, JobTool("crafter", req.Speciality));
    }

    private static void Tool(OutfitRequest req, OutfitResult result, OutfitRules rules, string type)
    {
        if (req.Tools && rules.TryGet(type, out var rule) && Fits(rule, req))
        {
            result.Pieces.Add(new OutfitPiece(type, rule.Layer, 0, Array.Empty<string>()));
        }
    }

    /// <summary>Clothing: no Str or gender rule in ModernUO, but checked anyway.</summary>
    private static void Wear(OutfitResult result, OutfitRules rules, string type, int hue)
    {
        if (rules.TryGet(type, out var rule) && !result.Pieces.Exists(p => p.Layer == rule.Layer))
        {
            result.Pieces.Add(new OutfitPiece(type, rule.Layer, hue, Array.Empty<string>()));
        }
    }

    /// <summary>
    /// The first type from <paramref name="start"/> down the ladder that the bot may wear
    /// (Str and gender), with the rest that fit as fallbacks. Adds it and returns it, or null.
    /// </summary>
    private static string Pick(OutfitResult result, OutfitRules rules, OutfitRequest req, string[] ladder, int start, int hue, bool femaleVariant = false)
    {
        var fits = new List<string>(ladder.Length);

        for (var i = Math.Clamp(start, 0, ladder.Length - 1); i < ladder.Length; i++)
        {
            var type = femaleVariant && req.Female ? FemaleVariant(ladder[i]) : ladder[i];

            if (!fits.Contains(type) && rules.TryGet(type, out var rule) && Fits(rule, req))
            {
                fits.Add(type);
            }
        }

        if (fits.Count == 0)
        {
            return null;
        }

        result.Pieces.Add(new OutfitPiece(fits[0], rules[fits[0]].Layer, hue, fits.GetRange(1, fits.Count - 1).ToArray()));
        return fits[0];
    }

    public static bool Fits(OutfitPieceRule rule, OutfitRequest req) =>
        rule.Str <= req.Str && (req.Female ? rule.AllowFemale : rule.AllowMale);

    // ---- Seeded choices -------------------------------------------------------------

    /// <summary>A bot's seed: from its serial, so its colours and choices survive restarts.</summary>
    public static uint SeedOf(uint serial) => (uint)Mix(serial ^ 0x5F0A7C1Du);

    /// <summary>A repeatable random number for one choice (<paramref name="salt"/>) of one bot.</summary>
    public static ulong Roll(uint seed, int salt) => Mix(((ulong)seed << 16) ^ (ulong)(uint)salt * 0x9E3779B97F4A7C15UL);

    /// <summary>Dye-tub hue, 2-1001 (Utility.RandomDyedHue's range).</summary>
    public static int Dyed(uint seed, int salt) => 2 + (int)(Roll(seed, salt) % 1000);

    /// <summary>Neutral hue, 1801-1908 (Utility.RandomNeutralHue's range).</summary>
    public static int Neutral(uint seed, int salt) => 1801 + (int)(Roll(seed, salt + 100) % 108);

    // SplitMix64 finaliser.
    private static ulong Mix(ulong x)
    {
        x += 0x9E3779B97F4A7C15UL;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
        return x ^ (x >> 31);
    }
}
