// =====================================================================================
//  BotNames.cs
// -------------------------------------------------------------------------------------
//  Bot names: a first and a last name, unique among bots and real player characters,
//  never with digits, and never a job as the last name ("Arron Blacksmith"). Every name
//  passes ModernUO's own player-name check (NameVerification.ValidatePlayerName: at most
//  16 characters including the space, letters only, and its word filter).
//
//  Also the start-up clean-up plan (BotManager.FixBotNames applies it): which existing
//  bots need a new name and why.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Accounting;
using Server.Misc;

namespace Server.Shardfolk;

public static class BotNames
{
    /// <summary>NameVerification.ValidatePlayerName's maximum, the space included.</summary>
    public const int MaxLength = 16;

    // First names of 7 letters or fewer where possible. Ordinary English words among them
    // (Willow, Fern, ...) must also be in BotChat's PlainWordNames.
    internal static readonly string[] MaleFirst =
    {
        "Aldric", "Brant", "Corin", "Dunstan", "Edmund", "Faolan", "Gareth", "Hadrian", "Ivor", "Jarek",
        "Kellan", "Lothar", "Marcus", "Nolan", "Osric", "Percival", "Quinn", "Roderick", "Silas", "Tobias",
        "Ulric", "Varian", "Wystan", "Xander", "Yorick", "Zane", "Alaric", "Bram", "Cedric", "Doran",
        "Elias", "Finn", "Gideon", "Harlan", "Iain", "Joren", "Kieran", "Leif", "Magnus", "Neville",
        "Aric", "Bennet", "Calder", "Dain", "Emeric", "Fergus", "Gavin", "Hugo", "Ingram", "Jasper",
        "Kendric", "Lucan", "Merrick", "Niall", "Oswin", "Piers", "Rafe", "Soren", "Tristan", "Uther",
        "Vaughn", "Walden", "Aidan", "Bertram", "Caspian", "Darian", "Egan", "Florian", "Garrick", "Henrik",
        "Ansel", "Brom", "Cyrus", "Dorian", "Emrys", "Falk", "Godric", "Halvar", "Idris", "Jory",
        "Kaspar", "Lorne", "Mathis", "Nils", "Orin", "Perrin", "Rurik", "Stellan", "Torvin", "Wendel",
        "Anselm", "Baird", "Conall", "Desmond", "Evander", "Fenwick", "Gunnar", "Hollis", "Ivan", "Jarvis",
        "Kenric", "Leopold", "Milo", "Nevin", "Oskar", "Quentin", "Ronan", "Sigurd", "Teodor", "Ulf"
    };

    internal static readonly string[] FemaleFirst =
    {
        "Adela", "Brenna", "Cora", "Daria", "Elara", "Freya", "Gwen", "Helena", "Isolde", "Jessa",
        "Kira", "Lyra", "Mira", "Nessa", "Ophelia", "Petra", "Rhea", "Sable", "Thea", "Una",
        "Vera", "Willow", "Ysolde", "Zara", "Annika", "Bryn", "Cassia", "Dara", "Eira", "Fiona",
        "Greta", "Hilde", "Ingrid", "Jora", "Kaia", "Lena", "Maeve", "Nora", "Orla", "Rowan",
        "Alys", "Briar", "Celia", "Delia", "Edda", "Fenna", "Gisela", "Hester", "Ilse", "Juno",
        "Kestra", "Liesel", "Marit", "Nell", "Odette", "Pippa", "Rosa", "Sanna", "Talia", "Ulla",
        "Vanya", "Wilda", "Yara", "Zelda", "Astrid", "Berit", "Clara", "Dagny", "Elsa", "Fern",
        "Gilda", "Hazel", "Ida", "Jorun", "Katla", "Linnea", "Merle", "Nadia", "Oda", "Perla",
        "Ragna", "Signe", "Tamsin", "Ursa", "Vela", "Wynne", "Ylva", "Zora", "Aveline", "Bryony",
        "Carys", "Dilys", "Elin", "Freda", "Ginny", "Hanne", "Inga", "Jutta", "Kerra", "Liv",
        "Maren", "Nesta", "Olwen", "Rosalie", "Saffi", "Tilda", "Wenna", "Yvaine", "Zinnia", "Ottilie"
    };

    // Descriptive last names, 9 letters or fewer where possible. Fletcher, Cooper and
    // Wainwright are old trade names the shard keeps (AllowedTradeNames).
    internal static readonly string[] Surnames =
    {
        "Ironhand", "Blackwood", "Stormwind", "Greaves", "Thorne", "Ashford", "Hollow", "Marsh",
        "Fletcher", "Cooper", "Wainwright", "Holt", "Draycott", "Merrow", "Kettle", "Rook",
        "Fleetfoot", "Oakheart", "Stonebrow", "Redmane", "Greycloak", "Swiftwind", "Fairwind", "Longbeard",
        "Wolfsbane", "Ravenwood", "Highmoor", "Deepdale", "Coldbrook", "Briarwood", "Thornby", "Underhill",
        "Westbrook", "Hartley", "Ashdown", "Fenmore", "Goldleaf", "Silverton", "Mossbank", "Hawkridge",
        "Wildmere", "Stillmere", "Dunmore", "Kingsley", "Ashgrove", "Bramble", "Crowley", "Duskwood",
        "Emberly", "Frostmane", "Glenhaven", "Hearth", "Ivywood", "Lightfoot", "Moonbrook", "Nighthill",
        "Pinehurst", "Rivers", "Sandford", "Tallow", "Umber", "Vale", "Whitlock", "Yarrow",
        "Ambrose", "Barrow", "Calloway", "Elmsworth", "Foxglove", "Grimsby", "Hollins", "Ingleby",
        "Jessop", "Kestrel", "Lark", "Mallory", "Northcott", "Orchard", "Penrose", "Redfern",
        "Saltmarsh", "Thistle", "Underwood", "Wexford", "Whitmore", "Wyndham", "Ashcombe", "Blackmoor",
        "Cragmore", "Dawnbreak", "Eastwick", "Farrow", "Gale", "Hightower", "Ironwood", "Juniper",
        "Keenblade", "Lockwood", "Marlowe", "Brackley", "Corbett", "Dale", "Fairley", "Garrow",
        "Halloran", "Kingsford", "Langley", "Merriman", "Oakley", "Pembrook", "Quill", "Rowe"
    };

    // Fallback last names, made one word (no dash: ValidatePlayerName allows one exception
    // character, and the space between first and last name uses it): Iron + hand = Ironhand.
    internal static readonly string[] CompoundPrefixes =
    {
        "Iron", "Fleet", "Storm", "Black", "Oak", "Stone", "Red", "Grey", "Swift", "Wolf",
        "Raven", "High", "Deep", "Cold", "Bright", "Gold", "Silver", "Moss", "Hawk", "Wild",
        "Frost", "Moon", "Night", "Dawn", "Ash", "Thorn", "Elm", "Fox", "Keen", "Long"
    };

    internal static readonly string[] CompoundSuffixes =
    {
        "hand", "foot", "heart", "brow", "mane", "cloak", "wind", "beard", "bane", "wood",
        "moor", "dale", "brook", "field", "hill", "ridge", "mere", "vale", "ford", "leaf",
        "shield", "crest", "fell", "water", "helm", "wick", "gate", "stone", "thorn", "song"
    };

    // Old trade surnames the shard keeps: checked before every job rule.
    private static readonly HashSet<string> AllowedTradeNames =
        new(StringComparer.OrdinalIgnoreCase) { "Fletcher", "Cooper", "Wainwright" };

    // Jobs, crafter specialities and trades. BotPopulator's job names and BotCrafting's
    // speciality names are checked too (IsJobWord), so a new job is covered without a list edit.
    private static readonly HashSet<string> JobWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "socialite", "crafter", "miner", "adventurer", "mage", "merchant", "builder",
        "blacksmith", "tailor", "carpenter", "tinker", "bowyer", "fletcher", "cooper", "wainwright",
        "smith", "fisher", "fisherman", "hunter", "huntsman", "weaver", "baker", "butcher", "mason",
        "miller", "farmer", "tanner", "cobbler", "chandler", "brewer", "potter", "carter", "thatcher",
        "shepherd", "scribe", "alchemist", "herbalist", "healer", "cook", "chef", "trader", "banker",
        "jeweler", "armorer", "provisioner", "innkeeper", "barkeep", "ranger", "warrior", "paladin",
        "wizard", "sorcerer", "necromancer", "bard", "minstrel", "thief", "rogue", "beggar", "scholar",
        "sailor", "shipwright", "woodcutter", "lumberjack", "logger", "forester", "tamer", "fighter",
        "knight", "squire", "guard", "soldier", "archer", "mercenary", "smelter", "prospector",
        "carver", "joiner", "turner", "dyer", "fuller", "glover", "hatter", "saddler", "tiler",
        "roofer", "sawyer", "collier", "drover", "ostler", "falconer", "trapper", "fowler", "vendor",
        "shopkeeper", "peddler", "monk", "priest", "cleric", "druid", "warlock", "witch", "tracker"
    };

    // A last name ending in one of these is a trade (Goldsmith, Arrowsmith, Bowmaker, Fishmonger).
    private static readonly string[] JobEndings = { "smith", "maker", "monger" };

    /// <summary>
    /// True if <paramref name="word"/> is a job, speciality or trade: an exact job word, or one
    /// ending in smith, maker or monger. Fletcher, Cooper and Wainwright are allowed.
    /// </summary>
    public static bool IsJobWord(string word)
    {
        if (string.IsNullOrWhiteSpace(word))
        {
            return false;
        }

        word = word.Trim();

        if (AllowedTradeNames.Contains(word))
        {
            return false;
        }

        if (JobWords.Contains(word) || BotPopulator.FindJob(word) != null || BotCrafting.Find(word) != null)
        {
            return true;
        }

        foreach (var ending in JobEndings)
        {
            if (word.EndsWith(ending, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The last word of a name of two or more words, or null for a one-word name.</summary>
    public static string LastName(string name)
    {
        var trimmed = name?.Trim() ?? "";
        var space = trimmed.LastIndexOf(' ');
        return space > 0 ? trimmed[(space + 1)..] : null;
    }

    /// <summary>True if the name's last word (of two or more) is a job word.</summary>
    public static bool HasJobSurname(string name) => LastName(name) is { } last && IsJobWord(last);

    public static bool HasDigit(string name) => name.AsSpan().IndexOfAnyInRange('0', '9') >= 0;

    /// <summary>ModernUO's own character-creation rule: length, letters, and its word filter.</summary>
    public static bool IsValidPlayerName(string name) => NameVerification.ValidatePlayerName(name ?? "");

    public enum NameProblem
    {
        None,
        Empty,
        NotTwoWords,
        Digits,
        Invalid,
        JobSurname,
        BotName,
        PlayerName
    }

    /// <summary>
    /// What is wrong with <paramref name="name"/> as a new bot's name ([BotCreate, the [Bots
    /// panel), or None. A new bot has exactly a first and a last name.
    /// </summary>
    public static NameProblem CheckNewName(string name, HashSet<string> playerNames)
    {
        name = name?.Trim() ?? "";

        if (name.Length == 0)
        {
            return NameProblem.Empty;
        }

        if (HasDigit(name))
        {
            return NameProblem.Digits;
        }

        var space = name.IndexOf(' ');

        if (space <= 0 || name.IndexOf(' ', space + 1) >= 0)
        {
            return NameProblem.NotTwoWords;
        }

        if (HasJobSurname(name))
        {
            return NameProblem.JobSurname;
        }

        if (!IsValidPlayerName(name))
        {
            return NameProblem.Invalid;
        }

        if (BotManager.NameInUse(name))
        {
            return NameProblem.BotName;
        }

        return playerNames?.Contains(name) == true ? NameProblem.PlayerName : NameProblem.None;
    }

    public static string Explain(NameProblem problem, string name) => problem switch
    {
        NameProblem.Empty       => "Enter a first and a last name.",
        NameProblem.NotTwoWords => $"'{name}': a bot needs a first and a last name, in quotes: [BotCreate \"Hank Ironhand\" crafter.",
        NameProblem.Digits      => $"'{name}': no digits in bot names.",
        NameProblem.Invalid     => $"'{name}': not a valid character name (at most {MaxLength} characters with the space, letters only, no filtered words).",
        NameProblem.JobSurname  => $"'{name}': the last name may not be a job or trade.",
        NameProblem.BotName     => $"'{name}' is already a bot's name.",
        NameProblem.PlayerName  => $"'{name}' is a player character's name.",
        _                       => ""
    };

    /// <summary>
    /// Every real player character's name (characters of accounts; bots have none),
    /// case-insensitive. Built once per populate batch or command, never per tick.
    /// </summary>
    public static HashSet<string> PlayerCharacterNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var account in Accounts.GetAccounts())
        {
            for (var i = 0; i < account.Length; i++)
            {
                if (account[i] is { Deleted: false, Name: { Length: > 0 } n })
                {
                    names.Add(n);
                }
            }
        }

        return names;
    }

    // Valid list combinations per gender, as first index << 16 | surname index.
    private static int[] _maleCombos;
    private static int[] _femaleCombos;

    internal static int[] Combos(bool female) =>
        female ? _femaleCombos ??= BuildCombos(FemaleFirst) : _maleCombos ??= BuildCombos(MaleFirst);

    private static int[] BuildCombos(string[] first)
    {
        var list = new List<int>(first.Length * Surnames.Length);

        for (var f = 0; f < first.Length; f++)
        {
            for (var s = 0; s < Surnames.Length; s++)
            {
                if (first[f].Length + 1 + Surnames[s].Length <= MaxLength &&
                    !IsJobWord(Surnames[s]) &&
                    IsValidPlayerName($"{first[f]} {Surnames[s]}"))
                {
                    list.Add(f << 16 | s);
                }
            }
        }

        return list.ToArray();
    }

    private static string Compose(string[] first, int combo) => $"{first[combo >> 16]} {Surnames[combo & 0xFFFF]}";

    /// <summary>
    /// A new first and last name not in use: random tries over the list combinations, then all
    /// of them in a shuffled order, then compound last names (Iron + hand). Null when every
    /// one is taken. <paramref name="taken"/> says whether a name is in use (bots, players).
    /// </summary>
    public static string Make(bool female, Predicate<string> taken)
    {
        var first = female ? FemaleFirst : MaleFirst;
        var combos = Combos(female);

        for (var i = 0; i < 40; i++)
        {
            var name = Compose(first, combos[Utility.Random(combos.Length)]);

            if (!taken(name))
            {
                return name;
            }
        }

        // Every combination once, in an order that differs per call: a random start and a
        // random step that shares no factor with the count.
        var start = Utility.Random(combos.Length);
        var step = CoprimeStep(combos.Length);

        for (long k = 0; k < combos.Length; k++)
        {
            var name = Compose(first, combos[(int)((start + k * step) % combos.Length)]);

            if (!taken(name))
            {
                return name;
            }
        }

        return MakeCompound(first, taken);
    }

    private static string MakeCompound(string[] first, Predicate<string> taken)
    {
        var perFirst = CompoundPrefixes.Length * CompoundSuffixes.Length;
        var total = first.Length * perFirst;
        var start = Utility.Random(total);
        var step = CoprimeStep(total);

        for (long k = 0; k < total; k++)
        {
            var index = (int)((start + k * step) % total);
            var f = first[index / perFirst];
            var prefix = CompoundPrefixes[index % perFirst / CompoundSuffixes.Length];
            var suffix = CompoundSuffixes[index % CompoundSuffixes.Length];

            // "Ashhand": a doubled letter at the join reads badly.
            if (char.ToLowerInvariant(prefix[^1]) == suffix[0] ||
                f.Length + 1 + prefix.Length + suffix.Length > MaxLength)
            {
                continue;
            }

            var surname = prefix + suffix;
            var name = $"{f} {surname}";

            if (!IsJobWord(surname) && IsValidPlayerName(name) && !taken(name))
            {
                return name;
            }
        }

        return null;
    }

    private static int CoprimeStep(int n)
    {
        if (n <= 2)
        {
            return 1;
        }

        while (true)
        {
            var step = Utility.RandomMinMax(1, n - 1);

            if (Gcd(step, n) == 1)
            {
                return step;
            }
        }
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return a;
    }

    // ---- Start-up clean-up plan ------------------------------------------------------

    public enum RenameReason
    {
        Digits,
        JobSurname,
        Invalid,
        PlayerName,
        Duplicate
    }

    public readonly record struct BotName(uint Serial, string Name, bool Female);

    public readonly record struct Rename(uint Serial, string OldName, string NewName, RenameReason Reason);

    /// <summary>
    /// Which bots need a new name: a digit, a job last name, a name ModernUO would refuse at
    /// character creation (too long, filtered word), a real player character's name, or the
    /// same full name as a bot with a lower serial (which keeps it). One-word names that are
    /// otherwise fine stay. A bot no new name can be found for is left out. Pure: changes nothing.
    /// </summary>
    public static List<Rename> PlanRenames(IReadOnlyList<BotName> bots, HashSet<string> playerNames)
    {
        var sorted = new List<BotName>(bots);
        sorted.Sort((a, b) => a.Serial.CompareTo(b.Serial));

        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new List<(BotName Bot, RenameReason Reason)>();

        foreach (var bot in sorted)
        {
            var name = bot.Name?.Trim() ?? "";
            RenameReason? reason =
                HasDigit(name) ? RenameReason.Digits :
                HasJobSurname(name) ? RenameReason.JobSurname :
                !IsValidPlayerName(name) ? RenameReason.Invalid :
                playerNames?.Contains(name) == true ? RenameReason.PlayerName :
                !kept.Add(name) ? RenameReason.Duplicate : null;

            if (reason is { } r)
            {
                pending.Add((bot, r));
            }
        }

        var result = new List<Rename>(pending.Count);
        bool Taken(string n) => kept.Contains(n) || playerNames?.Contains(n) == true;

        foreach (var (bot, reason) in pending)
        {
            var keep = KeepableFirstName(bot.Name, reason);
            var newName = (keep != null ? WithFirstName(keep, Taken) : null) ?? Make(bot.Female, Taken);

            if (newName != null)
            {
                kept.Add(newName);
                result.Add(new Rename(bot.Serial, bot.Name, newName, reason));
            }
        }

        return result;
    }

    /// <summary>
    /// The first name a renamed bot keeps, so players still know it ("Freya Fleetfoot" becomes
    /// "Freya Holt"), or null. A numbered name keeps its letters only when they are a listed first
    /// name ("Nolan27" keeps Nolan, "test1" does not).
    /// </summary>
    private static string KeepableFirstName(string name, RenameReason reason)
    {
        var trimmed = name?.Trim() ?? "";
        var space = trimmed.IndexOf(' ');
        var first = space > 0 ? trimmed[..space] : trimmed;

        if (reason == RenameReason.Digits)
        {
            first = first.TrimEnd("0123456789".ToCharArray());

            return Listed(first) ? first : null;
        }

        return first.Length >= 2 && !HasDigit(first) && !IsJobWord(first) && IsValidPlayerName(first) ? first : null;
    }

    private static bool Listed(string first) =>
        Array.FindIndex(MaleFirst, n => n.Equals(first, StringComparison.OrdinalIgnoreCase)) >= 0 ||
        Array.FindIndex(FemaleFirst, n => n.Equals(first, StringComparison.OrdinalIgnoreCase)) >= 0;

    /// <summary><paramref name="first"/> with a free listed last name, in a shuffled order, or null.</summary>
    private static string WithFirstName(string first, Predicate<string> taken)
    {
        var start = Utility.Random(Surnames.Length);
        var step = CoprimeStep(Surnames.Length);

        for (long k = 0; k < Surnames.Length; k++)
        {
            var surname = Surnames[(int)((start + k * step) % Surnames.Length)];

            if (first.Length + 1 + surname.Length > MaxLength || IsJobWord(surname))
            {
                continue;
            }

            var name = $"{first} {surname}";

            if (IsValidPlayerName(name) && !taken(name))
            {
                return name;
            }
        }

        return null;
    }
}
