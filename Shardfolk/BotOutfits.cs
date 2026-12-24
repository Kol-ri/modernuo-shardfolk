// =====================================================================================
//  Shardfolk / BotOutfits.cs
//
//  Puts the outfits BotOutfitBuilder decides on bot bodies, with real ModernUO items.
//
//  OUTFIT ITEMS
//    Everything given is LootType.Blessed and not Movable. That pair, on a worn layer an outfit
//    uses, is what marks an outfit item (no extra saved state): it stays on through death, no
//    sell, bank or pack-full path takes it (they skip items that cannot be moved, and only
//    look in the pack), and a re-dress replaces only outfit items, never what a bot bought or
//    made. Deleting a bot deletes what it wears.
//
//  WHEN
//    - At creation (BotManager.SpawnBot), free.
//    - Once per existing bot after an upgrade (profile OutfitVersion), free: a few bots a second,
//      only while no player can see the bot. With shardfolk.outfitRelevelExisting the bot first
//      re-rolls its level (BotLevels). Old plain clothes (worn, movable Shirt, LongPants, Shoes)
//      are deleted; any other worn movable item goes to the pack.
//    - After resurrection: only missing pieces.
//    - Refresh(bot): when skills reach a new level, a fighter or mage notes the better pieces
//      (OutfitWanted). BotJobs then sends it to an NPC shop to buy them one at a time with its
//      own gold (pack, then bank), never going below its gold reserve; the old piece is deleted
//      once the new one is on (it was free, so it is never sold).
//      An add-on that controls a bot can pick its own moment: TryFindUpgradeNear and BuyUpgrade
//      apply the same rules and purchase path.
//    - [BotOutfit <name|all|preview> (GameMaster) and the [Bots panel: re-dress, free.
//
//  shardfolk.outfits off: bots get plain blessed clothes, and [BotOutfit all puts every bot
//  back in them.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Server.Commands;
using Server.Items;
using Server.Logging;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class BotOutfits
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotOutfits));

    /// <summary>The outfit pass every bot should have had; raise it to dress every bot again once.</summary>
    public const int CurrentVersion = 1;

    private const int BatchSize = 25;          // Bots dressed per second by the one-time pass
    private const int UpgradeRetryMs = 10 * 60 * 1000;

    /// <summary>True when bots are dressed by job and level (shardfolk.outfits).</summary>
    public static bool Enabled => BotConfig.Outfits;

    private static readonly Dictionary<string, Func<Item>> Factories = new()
    {
        ["LeatherCap"] = () => new LeatherCap(),
        ["LeatherGorget"] = () => new LeatherGorget(),
        ["LeatherArms"] = () => new LeatherArms(),
        ["LeatherGloves"] = () => new LeatherGloves(),
        ["LeatherChest"] = () => new LeatherChest(),
        ["LeatherLegs"] = () => new LeatherLegs(),
        ["FemaleLeatherChest"] = () => new FemaleLeatherChest(),
        ["StuddedGorget"] = () => new StuddedGorget(),
        ["StuddedArms"] = () => new StuddedArms(),
        ["StuddedGloves"] = () => new StuddedGloves(),
        ["StuddedChest"] = () => new StuddedChest(),
        ["StuddedLegs"] = () => new StuddedLegs(),
        ["FemaleStuddedChest"] = () => new FemaleStuddedChest(),
        ["RingmailArms"] = () => new RingmailArms(),
        ["RingmailGloves"] = () => new RingmailGloves(),
        ["RingmailChest"] = () => new RingmailChest(),
        ["RingmailLegs"] = () => new RingmailLegs(),
        ["ChainCoif"] = () => new ChainCoif(),
        ["ChainChest"] = () => new ChainChest(),
        ["ChainLegs"] = () => new ChainLegs(),
        ["PlateHelm"] = () => new PlateHelm(),
        ["CloseHelm"] = () => new CloseHelm(),
        ["PlateGorget"] = () => new PlateGorget(),
        ["PlateArms"] = () => new PlateArms(),
        ["PlateGloves"] = () => new PlateGloves(),
        ["PlateChest"] = () => new PlateChest(),
        ["PlateLegs"] = () => new PlateLegs(),
        ["FemalePlateChest"] = () => new FemalePlateChest(),
        ["Buckler"] = () => new Buckler(),
        ["BronzeShield"] = () => new BronzeShield(),
        ["MetalKiteShield"] = () => new MetalKiteShield(),
        ["HeaterShield"] = () => new HeaterShield(),
        ["Cutlass"] = () => new Cutlass(),
        ["Katana"] = () => new Katana(),
        ["Longsword"] = () => new Longsword(),
        ["VikingSword"] = () => new VikingSword(),
        ["Club"] = () => new Club(),
        ["Mace"] = () => new Mace(),
        ["HammerPick"] = () => new HammerPick(),
        ["WarMace"] = () => new WarMace(),
        ["Kryss"] = () => new Kryss(),
        ["WarFork"] = () => new WarFork(),
        ["Bow"] = () => new Bow(),
        ["Crossbow"] = () => new Crossbow(),
        ["HeavyCrossbow"] = () => new HeavyCrossbow(),
        ["Spellbook"] = () => new Spellbook(ulong.MaxValue),
        ["Pickaxe"] = () => new Pickaxe(),
        ["SmithHammer"] = () => new SmithHammer(),
        ["Hatchet"] = () => new Hatchet(),
        ["SewingKit"] = () => new SewingKit(),
        ["Saw"] = () => new Saw(),
        ["TinkerTools"] = () => new TinkerTools(),
        ["FletcherTools"] = () => new FletcherTools(),
        ["Shirt"] = () => new Shirt(),
        ["FancyShirt"] = () => new FancyShirt(),
        ["LongPants"] = () => new LongPants(),
        ["Kilt"] = () => new Kilt(),
        ["Doublet"] = () => new Doublet(),
        ["Surcoat"] = () => new Surcoat(),
        ["FullApron"] = () => new FullApron(),
        ["HalfApron"] = () => new HalfApron(),
        ["Tunic"] = () => new Tunic(),
        ["Robe"] = () => new Robe(),
        ["FancyDress"] = () => new FancyDress(),
        ["PlainDress"] = () => new PlainDress(),
        ["Cloak"] = () => new Cloak(),
        ["Shoes"] = () => new Shoes(),
        ["Boots"] = () => new Boots(),
        ["ThighBoots"] = () => new ThighBoots(),
        ["Sandals"] = () => new Sandals(),
        ["FeatheredHat"] = () => new FeatheredHat(),
        ["TricorneHat"] = () => new TricorneHat(),
        ["Bonnet"] = () => new Bonnet(),
        ["WideBrimHat"] = () => new WideBrimHat(),
        ["Bandana"] = () => new Bandana(),
        ["StrawHat"] = () => new StrawHat(),
    };

    private static readonly Dictionary<string, Type> Types = new();
    private static OutfitRules _rules;

    /// <summary>The rules in use: the AOS table, with Str, gender and meditation read from the shard's items.</summary>
    public static OutfitRules Rules => _rules ??= BuildRules();

    private static readonly HashSet<Layer> OutfitLayers = new()
    {
        Layer.OneHanded, Layer.TwoHanded, Layer.Shoes, Layer.Pants, Layer.Shirt, Layer.Helm, Layer.Gloves,
        Layer.Neck, Layer.Waist, Layer.InnerTorso, Layer.MiddleTorso, Layer.Arms, Layer.Cloak,
        Layer.OuterTorso, Layer.OuterLegs
    };

    // The one-time pass and [BotOutfit all: serials waiting, and those queued by staff.
    private static readonly Queue<uint> _queue = new();
    private static readonly HashSet<uint> _queued = new();
    private static readonly HashSet<uint> _staff = new();
    private static Timer _timer;
    private static int _passDone;
    private static long _passTicks;      // Stopwatch ticks spent dressing, for the done line
    private static long _passWorstTicks;
    private static int _specialitiesDone; // Crafters upgraded to a speciality by this pass
    private static int _tradesChanged;    // Crafters that changed trade for want of a tool seller

    /// <summary>Bots waiting for the one-time pass or a staff re-dress.</summary>
    internal static int Pending => _queue.Count;

    public static void Configure()
    {
        CommandSystem.Register("BotOutfit", AccessLevel.GameMaster, BotOutfit_OnCommand);
    }

    // ---- Rules ----------------------------------------------------------------------

    /// <summary>
    /// Makes one of each item once to read what the shard's own classes require. A layer that
    /// differs from the table is taken from the item and logged (a custom tiledata), except
    /// when the item has none (no client data loaded).
    /// </summary>
    private static OutfitRules BuildRules()
    {
        var rules = OutfitRules.Default();

        foreach (var (name, create) in Factories)
        {
            var item = create();
            Types[name] = item.GetType();

            if (!rules.TryGet(name, out var rule))
            {
                item.Delete();
                continue;
            }

            rule = item switch
            {
                BaseArmor a => rule with
                {
                    Str = a.StrRequirement, AllowMale = a.AllowMaleWearer, AllowFemale = a.AllowFemaleWearer,
                    MeditationAll = a.MeditationAllowance == ArmorMeditationAllowance.All
                },
                BaseWeapon w   => rule with { Str = w.StrRequirement },
                BaseClothing c => rule with { Str = c.StrRequirement, AllowMale = c.AllowMaleWearer, AllowFemale = c.AllowFemaleWearer },
                _              => rule
            };

            if (item.Layer != Layer.Invalid && item.Layer != rule.Layer)
            {
                logger.Warning("Shardfolk: {Item} is worn on {Layer}, not {Expected}; outfits use {Layer}", name, item.Layer, rule.Layer, item.Layer);
                rule = rule with { Layer = item.Layer };
            }

            rules[name] = rule;
            item.Delete();
        }

        return rules;
    }

    // ---- Start-up -------------------------------------------------------------------

    /// <summary>Called by BotManager.Initialize once profiles are loaded and brains started.</summary>
    internal static void Start()
    {
        _ = Rules;

        foreach (var line in RerollPreviewLines())
        {
            logger.Information("Shardfolk: {Line}", line);
        }

        foreach (var line in SpecialityPreviewLines())
        {
            logger.Information("Shardfolk: {Line}", line);
        }

        foreach (var p in BotManager.AllProfiles)
        {
            if (NeedsPass(p))
            {
                Enqueue(p.Serial, false);
            }
        }

        if (_queue.Count > 0)
        {
            logger.Information("Shardfolk: {Count} bots wait for their outfit pass ({PerSecond} a second, none while a player can see it)", _queue.Count, BatchSize);
        }
    }

    /// <summary>Does this bot still need its free one-time outfit pass (and re-roll)?</summary>
    public static bool NeedsPass(BotProfile p) =>
        Enabled && (p.OutfitVersion < CurrentVersion || NeedsReroll(p)) || BotCrafting.NeedsSpeciality(p) ||
        BotCrafting.NeedsToolSellerCheck(p);

    private static bool NeedsReroll(BotProfile p) =>
        BotConfig.OutfitRelevelExisting && p.OutfitLevel < 0 && BotLevels.Rolls(p.Job);

    private static void Enqueue(uint serial, bool staff)
    {
        if (staff)
        {
            _staff.Add(serial);
        }

        if (_queued.Add(serial))
        {
            _queue.Enqueue(serial);
        }

        _timer ??= Timer.DelayCall(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), ProcessBatch);
    }

    private static void Dequeued(uint serial)
    {
        _queued.Remove(serial);
        _staff.Remove(serial);
    }

    /// <summary>Dresses up to BatchSize queued bots that no player can see; the rest wait.</summary>
    private static void ProcessBatch()
    {
        var started = Stopwatch.GetTimestamp();
        var done = 0;
        var checkedOnly = 0;

        for (var tries = _queue.Count; tries > 0 && done < BatchSize && _queue.Count > 0; tries--)
        {
            var serial = _queue.Dequeue();
            var profile = BotManager.ProfileOf(serial);
            var staff = _staff.Contains(serial);

            if (profile == null || World.FindMobile((Serial)serial) is not PlayerMobile { Deleted: false } body ||
                !staff && !NeedsPass(profile))
            {
                Dequeued(serial);
                continue;
            }

            // A ghost waits for its resurrection; a watched bot until nobody is looking.
            if (!body.Alive || !body.Hidden && BotBrain.PlayerSees(body.Map, body.Location))
            {
                _queue.Enqueue(serial);
                continue;
            }

            Dequeued(serial);

            // A crafter whose tool no NPC near home sells changes trade, once (BotCrafting.CheckToolSeller);
            // one that keeps its trade is not dressed again.
            if (!staff && BotCrafting.NeedsToolSellerCheck(profile))
            {
                if (BotCrafting.CheckToolSeller(profile, body))
                {
                    _tradesChanged++;
                    BotManager.GetBrain(body)?.ChangedTrade();
                }
                else if (!NeedsPass(profile))
                {
                    checkedOnly++;
                    continue;
                }
            }

            // A crafter from before specialities rolls one, and its level moves with it (BotCrafting.Upgrade).
            if (!staff && BotCrafting.NeedsSpeciality(profile))
            {
                var rerolled = NeedsReroll(profile);
                BotCrafting.Upgrade(profile, body, rerolled);
                BotManager.GetBrain(body)?.ChangedTrade();
                _specialitiesDone++;

                if (rerolled)
                {
                    BotStats.Add(BotStat.OutfitRerolled);
                }
            }
            else if (!staff && NeedsReroll(profile))
            {
                BotPopulator.ApplyLevel(
                    BotLevels.Roll(profile.Job, BotLevels.RerollSeed(serial), BotCrafting.SpecOf(profile).Id), profile, body
                );
                BotStats.Add(BotStat.OutfitRerolled);
            }

            Dress(body, profile);
            done++;
        }

        if (done == 0 && checkedOnly > 0)
        {
            BotManager.SaveProfiles();
        }

        if (done > 0)
        {
            _passDone += done;
            BotManager.SaveProfiles();

            var spent = Stopwatch.GetTimestamp() - started;
            _passTicks += spent;
            _passWorstTicks = Math.Max(_passWorstTicks, spent);
        }

        if (_queue.Count == 0)
        {
            _timer?.Stop();
            _timer = null;

            if (_passDone > 0)
            {
                logger.Information(
                    "Shardfolk: outfit pass done, {Count} bots dressed; {TotalMs:F1} ms on the loop in all, slowest second {WorstMs:F1} ms",
                    _passDone, _passTicks * 1000.0 / Stopwatch.Frequency, _passWorstTicks * 1000.0 / Stopwatch.Frequency
                );
                _passDone = 0;
                _passTicks = 0;
                _passWorstTicks = 0;

                if (_specialitiesDone > 0)
                {
                    logger.Information("Shardfolk: {Count} crafters now have a speciality", _specialitiesDone);
                    _specialitiesDone = 0;
                }
            }

            if (_tradesChanged > 0)
            {
                logger.Information(
                    "Shardfolk: {Count} crafters changed trade: no NPC within {Range} tiles of home sold their tool",
                    _tradesChanged, BotConfig.MaxWorkDistance
                );
                _tradesChanged = 0;
            }
        }
    }

    // ---- Dressing -------------------------------------------------------------------

    internal enum DressMode
    {
        /// <summary>The outfit replaces every outfit item; outfit items on unused layers go.</summary>
        Full,

        /// <summary>Outfit items on the outfit's layers are replaced; nothing else is removed.</summary>
        Replace,

        /// <summary>Only empty layers are filled.</summary>
        MissingOnly,
    }

    /// <summary>Blessed, cannot be moved, worn on a layer outfits use: given by BotOutfits.</summary>
    public static bool IsOutfit(Item item) =>
        item is { Deleted: false, LootType: LootType.Blessed, Movable: false, Parent: Mobile } && OutfitLayers.Contains(item.Layer);

    /// <summary>An outfit tool put away in the pack while the bot works with a real one (blessed, cannot be moved).</summary>
    public static bool IsStowedOutfit(Item item) =>
        item is { Deleted: false, LootType: LootType.Blessed, Movable: false, Parent: Container { Parent: Mobile } } &&
        Factories.ContainsKey(item.GetType().Name);

    /// <summary>Any free outfit item, worn or put away: never sold, banked, crafted with or counted as goods.</summary>
    public static bool IsOutfitItem(Item item) => IsOutfit(item) || IsStowedOutfit(item);

    /// <summary>Armour, a shield or a weapon: what a bot that buys its own kit (<see cref="BotAddons.BuysOwnKit(BotProfile)"/>) never gets free.</summary>
    public static bool IsGear(Item item) => item is BaseArmor or BaseWeapon and not Fists;

    // The class behind an outfit's type name; false for clothes, tools and spellbooks.
    private static bool IsGearType(string type) =>
        Rules != null && Types.TryGetValue(type, out var t) && (t.IsSubclassOf(typeof(BaseArmor)) || t.IsSubclassOf(typeof(BaseWeapon)));

    /// <summary>The class of an outfit piece, or null.</summary>
    public static Type TypeOf(string piece) => Rules == null ? null : Types.GetValueOrDefault(piece);

    /// <summary>
    /// What <paramref name="body"/> would wear at <paramref name="level"/> (-1: what its skills give), as a fighter or a mage
    /// whatever its job; only armour, shield and weapon. For an add-on whose bots buy these themselves.
    /// </summary>
    public static List<OutfitPiece> GearFor(PlayerMobile body, BotProfile p, int level)
    {
        var req = RequestFor(body, p, level);
        req.Role = req.Role == OutfitRole.Mage ? OutfitRole.Mage : OutfitRole.Fighter;
        req.Clothes = false;
        req.Tools = false;

        var pieces = BotOutfitBuilder.Build(req, Rules).Pieces;
        pieces.RemoveAll(piece => !IsGearType(piece.Type));
        pieces.Sort((a, b) => Priority(a.Layer).CompareTo(Priority(b.Layer)));
        return pieces;
    }

    /// <summary>
    /// What a bot that bought its own armour and weapon wears becomes its outfit, like any other bot's: blessed and
    /// fixed. Call when it stops buying its own kit. Returns how many pieces.
    /// </summary>
    public static int Adopt(PlayerMobile bot)
    {
        var adopted = 0;

        foreach (var item in bot.Items)
        {
            if (IsGear(item) && item.Movable && item.LootType == LootType.Regular)
            {
                MakeOutfit(item, item.Layer, 0);
                adopted++;
            }
        }

        return adopted;
    }

    internal static OutfitRequest RequestFor(PlayerMobile body, BotProfile p, int forceLevel = -1) =>
        new()
        {
            Role = BotOutfitBuilder.RoleOf(p?.Job),
            Job = p?.Job ?? "",
            Female = body.Female,
            Str = body.Str,
            Speciality = p?.Speciality,
            Seed = BotOutfitBuilder.SeedOf(body.Serial.Value),
            Skill = s => body.Skills[s].Base,
            Tools = BotConfig.OutfitTools,
            ForceLevel = forceLevel
        };

    /// <summary>
    /// The free full dress (creation, the one-time pass, staff): old plain clothes go, then the
    /// outfit for the bot's job and level, or plain blessed clothes when outfits are off.
    /// </summary>
    internal static void Dress(PlayerMobile body, BotProfile p)
    {
        ClearOldClothes(body);
        p.OutfitWanted.Clear();

        if (!Enabled)
        {
            Apply(body, BotOutfitBuilder.BuildPlain(BotOutfitBuilder.SeedOf(body.Serial.Value), Rules), DressMode.Full);
            p.OutfitTier = -1;
            p.OutfitVersion = 0; // Turning outfits on again dresses it once more.
            return;
        }

        var result = BotOutfitBuilder.Build(RequestFor(body, p), Rules);
        Apply(body, result, DressMode.Full);
        p.OutfitTier = result.Level;
        p.OutfitStr = body.Str;
        p.OutfitVersion = CurrentVersion;
        BotStats.Add(BotStat.OutfitDressed);
    }

    /// <summary>
    /// Dresses a new bot (BotManager.SpawnBot), after its job template set skills and stats.
    /// A bot without a profile yet gets plain clothes.
    /// </summary>
    public static void DressNew(PlayerMobile body, BotProfile p)
    {
        if (p == null)
        {
            DressPlain(body);
            return;
        }

        Dress(body, p);
    }

    /// <summary>Plain blessed shirt, pants and shoes on empty layers.</summary>
    public static void DressPlain(PlayerMobile body) =>
        Apply(body, BotOutfitBuilder.BuildPlain(BotOutfitBuilder.SeedOf(body.Serial.Value), Rules), DressMode.MissingOnly);

    /// <summary>After a resurrection: only the missing pieces of the outfit the bot is dressed for.</summary>
    internal static void AfterResurrect(PlayerMobile bot, BotProfile p = null)
    {
        p ??= BotManager.ProfileOf(bot.Serial.Value);

        if (Enabled && p is { OutfitVersion: >= CurrentVersion })
        {
            Apply(bot, BotOutfitBuilder.Build(RequestFor(bot, p, p.OutfitTier), Rules), DressMode.MissingOnly);
            return;
        }

        DressPlain(bot);
    }

    /// <summary>
    /// A combat kit (weapon, shield, armour, spellbook) on top of what the bot wears: for an
    /// add-on that arms a bot whose job outfit has none. Outfit items on the kit's layers are
    /// replaced when <paramref name="replace"/>; nothing else is removed.
    /// </summary>
    public static void GiveKit(PlayerMobile bot, bool mage, bool armor, bool replace)
    {
        var p = BotManager.ProfileOf(bot.Serial.Value);
        var req = RequestFor(bot, p);
        req.Role = mage ? OutfitRole.Mage : OutfitRole.Fighter;
        req.Armor = armor;
        req.Clothes = false;
        req.Tools = false;

        Apply(bot, BotOutfitBuilder.Build(req, Rules), replace ? DressMode.Replace : DressMode.MissingOnly);
    }

    /// <summary>Deletes worn, movable Shirt, LongPants and Shoes; any other worn movable item goes to the pack.</summary>
    internal static void ClearOldClothes(PlayerMobile body)
    {
        var pack = body.Backpack;
        var ownKit = BotAddons.BuysOwnKit(body);

        for (var i = body.Items.Count - 1; i >= 0; i--)
        {
            if (i >= body.Items.Count)
            {
                continue;
            }

            var item = body.Items[i];

            if (!item.Movable || ownKit && IsGear(item) || item.Layer is Layer.Backpack or Layer.Bank or Layer.Hair or Layer.FacialHair or Layer.Mount)
            {
                continue;
            }

            var type = item.GetType();

            if (type == typeof(Shirt) || type == typeof(LongPants) || type == typeof(Shoes))
            {
                item.Delete();
            }
            else
            {
                pack?.DropItem(item);
            }
        }
    }

    /// <summary>
    /// Puts an outfit on a body. Returns how many pieces were given. Everything free goes through here: a bot that buys
    /// its own kit gets clothes and a spellbook only, and keeps the free gear it still wears until it has bought its own.
    /// </summary>
    internal static int Apply(PlayerMobile body, OutfitResult result, DressMode mode)
    {
        var ownKit = BotAddons.BuysOwnKit(body);

        if (mode == DressMode.Full)
        {
            for (var i = body.Items.Count - 1; i >= 0; i--)
            {
                if (i < body.Items.Count && body.Items[i] is var item && IsOutfit(item) && !(ownKit && IsGear(item)) &&
                    !result.Pieces.Exists(p => p.Layer == item.Layer))
                {
                    item.Delete();
                }
            }

            // Outfit tools put away in the pack: the new outfit brings its own.
            if (body.Backpack is { } pack)
            {
                for (var i = pack.Items.Count - 1; i >= 0; i--)
                {
                    if (i < pack.Items.Count && IsStowedOutfit(pack.Items[i]))
                    {
                        pack.Items[i].Delete();
                    }
                }
            }
        }

        var given = 0;

        foreach (var piece in result.Pieces)
        {
            if (ownKit && IsGearType(piece.Type))
            {
                continue;
            }

            var worn = body.FindItemOnLayer(piece.Layer);

            if (worn != null)
            {
                if (IsOutfit(worn) && worn.GetType().Name == piece.Type)
                {
                    if (piece.Hue != 0 && worn.Hue != piece.Hue)
                    {
                        worn.Hue = piece.Hue;
                    }

                    continue;
                }

                // Never touch what the bot bought or made, and never replace when only filling gaps.
                if (mode == DressMode.MissingOnly || !IsOutfit(worn))
                {
                    continue;
                }

                worn.Delete();
            }

            if (Equip(body, piece))
            {
                given++;
            }
        }

        BotStats.Add(BotStat.OutfitPieceGiven, given);
        return given;
    }

    /// <summary>Equips the piece, or the first of its fallbacks EquipItem takes.</summary>
    private static bool Equip(PlayerMobile body, OutfitPiece piece)
    {
        if (TryEquip(body, piece.Type, piece.Layer, piece.Hue))
        {
            return true;
        }

        foreach (var type in piece.Fallbacks)
        {
            if (TryEquip(body, type, piece.Layer, piece.Hue))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryEquip(PlayerMobile body, string type, Layer layer, int hue)
    {
        if (!Factories.TryGetValue(type, out var create))
        {
            return false;
        }

        var item = create();
        MakeOutfit(item, layer, hue);

        if (body.EquipItem(item))
        {
            return true;
        }

        item.Delete();
        return false;
    }

    private static void MakeOutfit(Item item, Layer layer, int hue)
    {
        item.LootType = LootType.Blessed;
        item.Movable = false;

        if (hue != 0)
        {
            item.Hue = hue;
        }

        // Only without client data (tests): a real item's layer comes from tiledata.
        if (item.Layer == Layer.Invalid)
        {
            item.Layer = layer;
        }
    }

    // ---- Upgrades -------------------------------------------------------------------

    // Chest and legs first, then the weapon and shield, then the rest.
    private static int Priority(Layer layer) =>
        layer switch
        {
            Layer.InnerTorso => 0,
            Layer.Pants      => 1,
            Layer.OneHanded  => 2,
            Layer.TwoHanded  => 3,
            Layer.Arms       => 4,
            Layer.Gloves     => 5,
            Layer.Neck       => 6,
            Layer.Helm       => 7,
            _                => 8
        };

    /// <summary>
    /// Call after a bot's skills change. If a fighter's or mage's skills have reached a level above
    /// the one it is dressed for, it notes the pieces to buy (most wanted first) and later shops
    /// for them with its own gold (shardfolk.outfitUpgrades). Cheap when nothing changed.
    /// </summary>
    public static void Refresh(PlayerMobile bot)
    {
        if (bot is { Deleted: false })
        {
            Refresh(bot, BotManager.ProfileOf(bot.Serial.Value), BotManager.GetBrain(bot));
        }
    }

    internal static void Refresh(PlayerMobile bot, BotProfile p, BotBrain brain)
    {
        if (!Enabled || !BotConfig.OutfitUpgrades || bot == null || bot.Deleted)
        {
            return;
        }

        if (p == null || p.OutfitVersion < CurrentVersion || BotOutfitBuilder.RoleOf(p.Job) == OutfitRole.Clothes)
        {
            return;
        }

        var req = RequestFor(bot, p);
        var level = BotOutfitBuilder.LevelFor(req);

        // It buys what its level asks for by itself, and what is bought here would not drop.
        if (BotAddons.BuysOwnKit(p))
        {
            p.OutfitWanted.Clear();
            p.OutfitTier = Math.Max(p.OutfitTier, level);
            return;
        }
        var levelUp = level > p.OutfitTier;
        var switched = !levelUp && WeaponSkillChanged(bot, p, req, out _);

        // Pieces it was too weak for may fit now (a weaker material was chosen instead).
        var stronger = !levelUp && bot.Str > p.OutfitStr;

        if (!levelUp && !switched && !stronger)
        {
            return;
        }

        // A fighter whose best weapon skill changed, or who got stronger, keeps its tier: only
        // the pieces that change are wanted, never a step down for the rest.
        if (!levelUp)
        {
            level = p.OutfitTier;
            req = RequestFor(bot, p, level);
        }

        var result = BotOutfitBuilder.Build(req, Rules);
        var wanted = new List<OutfitPiece>();

        foreach (var piece in result.Pieces)
        {
            var worn = bot.FindItemOnLayer(piece.Layer);

            if ((worn == null || !IsOutfit(worn) || worn.GetType().Name != piece.Type) && Types.ContainsKey(piece.Type))
            {
                wanted.Add(piece);
            }
        }

        wanted.Sort((a, b) => Priority(a.Layer).CompareTo(Priority(b.Layer)));

        var before = new List<string>(p.OutfitWanted);
        p.OutfitTier = level;
        p.OutfitStr = bot.Str;
        p.OutfitWanted.Clear();

        foreach (var piece in wanted)
        {
            p.OutfitWanted.Add(piece.Type);
        }

        BotManager.SaveProfiles();

        // Only Str changed and nothing more fits: nothing to tell.
        if (!levelUp && !switched && before.SequenceEqual(p.OutfitWanted))
        {
            return;
        }

        BotStats.Add(BotStat.OutfitUpgradeWanted, wanted.Count);

        // A wait after "no shop" or "too poor" was for the old list.
        if (brain != null)
        {
            brain.OutfitRetryAt = Core.TickCount;
            brain.OutfitNoShop = false;
        }

        var change = levelUp ? $"reached {BotOutfitBuilder.LevelName(level)}" :
            switched ? $"now fights with {BotOutfitBuilder.BestWeaponSkillName(req.Skill)}" :
            $"is stronger (Str {bot.Str})";
        logger.Information(
            "Shardfolk: {Name} {Change}; wants {Pieces}",
            p.Name, change, p.OutfitWanted.Count == 0 ? "nothing new" : string.Join(", ", p.OutfitWanted)
        );
    }

    /// <summary>
    /// Is a fighter's weapon (the one it wants, else the outfit weapon in its hands) for another
    /// skill than its best weapon skill now? Staff [set, companion growth and the re-roll can
    /// all move a fighter to another weapon skill without changing its level.
    /// </summary>
    private static bool WeaponSkillChanged(PlayerMobile bot, BotProfile p, OutfitRequest req, out SkillName best)
    {
        best = SkillName.Wrestling;

        if (req.Role != OutfitRole.Fighter || BotOutfitBuilder.BestWeaponSkill(req.Skill, out best) <= 0)
        {
            return false;
        }

        SkillName? current = null;

        foreach (var type in p.OutfitWanted)
        {
            if (BotOutfitBuilder.WeaponSkillOf(type) is { } s)
            {
                current = s;
                break;
            }
        }

        current ??= OutfitWeaponSkill(bot);
        return current != null && current != best;
    }

    /// <summary>
    /// A worker holds the tool for the work it is doing, as a player swaps tools. A step that
    /// needs a real tool the bot owns (<paramref name="realTool"/>: a crafter's sewing kit, a
    /// lumberjack's axe) gets it in hand, whatever the outfit settings. Otherwise the outfit tool:
    /// a pickaxe at the mine, a smith hammer at the forge (<paramref name="tool"/>, from the Work
    /// step), and its job's own tool otherwise (null). Tools are swapped, not made anew: the one
    /// put down goes into the pack and a free outfit tool already there is taken out again; one
    /// is made only the first time. A real tool of the bot's own is put in the pack too; nothing
    /// happens if the bot already holds the tool, holds something else of its own (a weapon it
    /// bought), or is not strong enough. Called when a step starts, never per tick.
    /// </summary>
    internal static void HoldToolFor(PlayerMobile bot, BotProfile p, string tool, Func<PlayerMobile, Item> realTool = null)
    {
        if (realTool?.Invoke(bot) is { } real)
        {
            BotCrafting.Hold(bot, real);
            return;
        }

        if (!Enabled || !BotConfig.OutfitTools || p.OutfitVersion < CurrentVersion ||
            BotOutfitBuilder.RoleOf(p.Job) != OutfitRole.Clothes)
        {
            return;
        }

        tool ??= BotOutfitBuilder.JobTool(p.Job, p.Speciality);

        if (tool == null || !Rules.TryGet(tool, out var rule) || !Factories.TryGetValue(tool, out var make))
        {
            return;
        }

        if (!BotOutfitBuilder.Fits(rule, new OutfitRequest { Str = bot.Str, Female = bot.Female }))
        {
            return;
        }

        var pack = bot.Backpack;

        if (pack == null)
        {
            return;
        }

        foreach (var layer in Hands)
        {
            if (bot.FindItemOnLayer(layer) is not { } item)
            {
                continue;
            }

            if (IsOutfit(item) && item.GetType().Name == tool || item.GetType().Name == tool && IsOwnTool(item))
            {
                return;
            }

            if (!IsOutfit(item) && !IsOwnTool(item))
            {
                return; // Not ours to swap.
            }
        }

        var next = TakeStowed(pack, tool);
        var made = next == null;

        if (made && IsGearType(tool) && BotAddons.BuysOwnKit(p))
        {
            return;
        }

        if (made)
        {
            next = make();
            MakeOutfit(next, rule.Layer, 0);
        }

        // Put down what is in the way, into the pack.
        var putDown = new List<Item>(2);

        foreach (var layer in Hands)
        {
            if (bot.FindItemOnLayer(layer) is { } held &&
                (layer == next.Layer || next.Layer == Layer.TwoHanded || held.Layer == Layer.TwoHanded))
            {
                putDown.Add(held);
                pack.DropItem(held);
            }
        }

        if (bot.EquipItem(next))
        {
            return;
        }

        // Could not hold it: back as it was.
        if (made)
        {
            next.Delete();
        }
        else
        {
            pack.DropItem(next);
        }

        foreach (var held in putDown)
        {
            bot.EquipItem(held);
        }
    }

    /// <summary>A real work tool the bot owns (movable, not blessed): a craft tool or an axe or pickaxe.</summary>
    private static bool IsOwnTool(Item item) =>
        item is BaseTool or BaseAxe && item.Movable && item.LootType != LootType.Blessed;

    /// <summary>Takes a free outfit tool of <paramref name="type"/> the bot put away earlier out of its pack, or null.</summary>
    private static Item TakeStowed(Container pack, string type)
    {
        foreach (var item in pack.Items)
        {
            if (item.GetType().Name == type && IsStowedOutfit(item))
            {
                return item;
            }
        }

        return null;
    }

    /// <summary>The ladder skill of the outfit weapon in the bot's hands, or null.</summary>
    private static SkillName? OutfitWeaponSkill(PlayerMobile bot)
    {
        foreach (var layer in Hands)
        {
            if (bot.FindItemOnLayer(layer) is { } item && IsOutfit(item) &&
                BotOutfitBuilder.WeaponSkillOf(item.GetType().Name) is { } s)
            {
                return s;
            }
        }

        return null;
    }

    private static readonly Layer[] Hands = { Layer.OneHanded, Layer.TwoHanded };

    /// <summary>The upgrade a bot would buy next: the piece, the shop, its price there, and whether the shop is past vendorSearchRange.</summary>
    internal readonly record struct UpgradeChoice(string Type, BaseVendor Vendor, int Price, bool Far);

    /// <summary>
    /// Most wanted first, from a shop near home; a piece no shop near home sells does not hold up
    /// the rest. Only when none of them is sold near home does the bot look further for the first
    /// one (a war fork is sold by weaponsmiths only), as far as it would go to work. Null if no
    /// shop in reach sells any of them.
    /// </summary>
    internal static UpgradeChoice? ChooseUpgrade(BotBrain brain, PlayerMobile bot)
    {
        var p = brain.Profile;

        if (FirstSoldNear(brain, bot, brain.Home, BotConfig.VendorSearchRange) is { } nearHome)
        {
            return nearHome;
        }

        if (p.OutfitWanted.Count == 0 || BotConfig.MaxWorkDistance <= BotConfig.VendorSearchRange)
        {
            return null;
        }

        // One pass over the vendors in reach for the whole list: the first piece any of them
        // sells, so a piece only a far or blocked shop has does not stop the rest.
        var types = new List<Type>(p.OutfitWanted.Count);

        foreach (var t in p.OutfitWanted)
        {
            types.Add(Types[t]);
        }

        var index = BotEconomy.FindVendorSellingFirst(
            bot, brain.Home, BotConfig.MaxWorkDistance, types, out var far, brain.IsTargetBlocked
        );

        return index < 0 ? null : new UpgradeChoice(p.OutfitWanted[index], far, BotEconomy.NpcPriceAt(far, types[index]), true);
    }

    /// <summary>The most wanted piece a shop within <paramref name="range"/> of <paramref name="near"/> sells (skipping shops the bot failed to walk to), or null.</summary>
    private static UpgradeChoice? FirstSoldNear(BotBrain brain, PlayerMobile bot, Point3D near, int range)
    {
        var p = brain.Profile;
        p.OutfitWanted.RemoveAll(t => !Types.ContainsKey(t));

        foreach (var t in p.OutfitWanted)
        {
            if (BotEconomy.FindVendorSelling(bot, near, range, Types[t], brain.IsTargetBlocked) is { } vendor)
            {
                return new UpgradeChoice(t, vendor, BotEconomy.NpcPriceAt(vendor, Types[t]), false);
            }
        }

        return null;
    }

    /// <summary>An outfit piece a bot wants and can afford, and the shop it would buy it from.</summary>
    public readonly record struct UpgradeOffer(string Type, BaseVendor Vendor, int Price);

    /// <summary>
    /// For code that controls a bot and decides itself when it shops: the wanted piece it would buy
    /// next from a shop within <paramref name="range"/> tiles of <paramref name="near"/>, by the
    /// normal upgrade rules (outfits and outfitUpgrades on, its outfit pass done, most wanted
    /// first, no shop it failed to walk to, not during the wait after a failed try) and only if it
    /// can pay the shop's price above its gold reserve. Buy it with <see cref="BuyUpgrade"/>.
    /// </summary>
    public static bool TryFindUpgradeNear(BotBrain brain, PlayerMobile bot, Point3D near, int range, out UpgradeOffer offer)
    {
        offer = default;

        if (brain == null || bot is not { Deleted: false, Alive: true })
        {
            return false;
        }

        var p = brain.Profile;
        Refresh(bot, p, brain);

        if (!Enabled || !BotConfig.OutfitUpgrades || p.OutfitWanted.Count == 0 || Core.TickCount - brain.OutfitRetryAt < 0)
        {
            return false;
        }

        if (FirstSoldNear(brain, bot, near, range) is not { } choice || !CanPay(bot, p, choice.Price))
        {
            return false;
        }

        offer = new UpgradeOffer(choice.Type, choice.Vendor, choice.Price);
        return true;
    }

    /// <summary>
    /// Buys one wanted piece from <paramref name="vendor"/> and wears it, exactly as a shopping
    /// trip does: the shop's price, paid from the pack and then the bank, never below the gold
    /// reserve; the old free piece is deleted; [BotStats counts it. A failed buy starts the usual
    /// wait before the next try. The bot must already stand within shopRange of the vendor.
    /// Returns true if it bought the piece.
    /// </summary>
    public static bool BuyUpgrade(BotBrain brain, PlayerMobile bot, BaseVendor vendor, string type)
    {
        if (brain == null || bot is not { Deleted: false, Alive: true } || vendor is not { Deleted: false } ||
            type == null || !Types.TryGetValue(type, out var t) || !bot.InRange(vendor, BotConfig.ShopRange + 1))
        {
            return false;
        }

        return BuyAndWear(brain, bot, vendor, type, t);
    }

    private static bool CanPay(PlayerMobile bot, BotProfile p, int price) =>
        price > 0 && (long)BotEconomy.PackGold(bot) + Banker.GetBalance(bot) - price >= BotEconomy.Keeps(bot, p.GoldReserve);

    /// <summary>
    /// From BotJobs at each new plan (and [BotOutfit name shopnow, <paramref name="staff"/>, which
    /// skips the wait after a failed try): if the bot wants an outfit piece and can pay for it
    /// above its gold reserve, plan a trip to the shop selling it. Returns true if it planned one.
    /// </summary>
    internal static bool PlanUpgrade(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan, bool staff = false)
    {
        var p = brain.Profile;
        Refresh(bot, p, brain);

        if (!Enabled || !BotConfig.OutfitUpgrades || p.OutfitWanted.Count == 0 ||
            !staff && Core.TickCount - brain.OutfitRetryAt < 0)
        {
            return false;
        }

        if (ChooseUpgrade(brain, bot) is not { } choice)
        {
            BotStats.Add(BotStat.OutfitNoVendor);
            brain.OutfitRetryAt = Core.TickCount + UpgradeRetryMs;
            brain.OutfitWaitReason = $"no shop within {BotConfig.MaxWorkDistance} tiles of home sells any wanted piece";
            brain.OutfitNoShop = true;
            return false;
        }

        brain.OutfitNoShop = false;

        if (!CanPay(bot, p, choice.Price))
        {
            BotStats.Add(BotStat.OutfitTooPoor);
            brain.OutfitRetryAt = Core.TickCount + UpgradeRetryMs;
            brain.OutfitWaitReason = $"too poor: a {choice.Type} costs {choice.Price} gold at {choice.Vendor.Name} and it keeps {BotEconomy.Keeps(bot, p.GoldReserve)}";
            return false;
        }

        var vendor = choice.Vendor;
        var typeName = choice.Type;
        var type = Types[typeName];
        brain.OutfitWaitReason = null;

        plan.Enqueue(BotStep.WalkTo($"heading to {vendor.Name} for better gear", bot.Map, vendor, BotConfig.ShopRange).Spread(SpotKind.Npc));
        plan.Enqueue(BotStep.Do("buying better gear", b => BuyAndWear(brain, b, vendor, typeName, type)));
        return true;
    }

    private static bool BuyAndWear(BotBrain brain, PlayerMobile bot, BaseVendor vendor, string typeName, Type type)
    {
        var p = brain.Profile;

        if (!p.OutfitWanted.Contains(typeName))
        {
            return false;
        }

        var item = BotEconomy.BuyOneFromNpcVendor(bot, vendor, type, BotEconomy.Keeps(bot, p.GoldReserve), out var price);

        if (item == null)
        {
            BotStats.Add(BotStat.OutfitTooPoor);
            brain.OutfitRetryAt = Core.TickCount + UpgradeRetryMs;
            brain.OutfitWaitReason = $"could not buy a {typeName} from {vendor.Name} (out of stock, or too poor above its reserve)";
            return false;
        }

        p.OutfitWanted.Remove(typeName);
        BotStats.Add(BotStat.OutfitPieceBought);
        BotStats.Add(BotStat.GoldOutfits, price);
        BotManager.SaveProfiles();

        var worn = WearBought(bot, p, item, typeName);
        brain.Watch?.Add($"bought a {typeName} from {vendor.Name} for {price} gold{(worn ? "" : "; cannot wear it")}");
        logger.Information(
            "Shardfolk: {Name} bought a {Item} from {Vendor} for {Price} gold{Result}",
            p.Name, typeName, vendor.Name, price, worn ? "" : "; it cannot wear it, so it stays in the pack"
        );

        return true;
    }

    /// <summary>[BotOutfit name show: the bot's level, wanted pieces with the shop and price for each, and why it is or is not shopping yet.</summary>
    internal static void ShowUpgrade(Mobile m, BotBrain brain)
    {
        var p = brain.Profile;

        if (brain.Body is not { Deleted: false } bot)
        {
            BotReply.Send(m, 33, $"{p.Name} is not running.");
            return;
        }

        var req = RequestFor(bot, p);
        var level = BotOutfitBuilder.LevelFor(req);
        var skills = req.Role switch
        {
            OutfitRole.Fighter => $"{BotOutfitBuilder.BestWeaponSkillName(req.Skill)} {BotOutfitBuilder.BestWeaponSkill(req.Skill, out _):0.#}, Tactics {bot.Skills.Tactics.Base:0.#}",
            OutfitRole.Mage    => $"Magery {bot.Skills.Magery.Base:0.#}",
            _                  => "job clothes"
        };

        BotReply.Send(m, $"{p.Name} ({p.Job}; {skills}; Str {bot.Str}): level {(level < 0 ? "-" : BotOutfitBuilder.LevelName(level))}, {Describe(p)}.");

        var pack = BotEconomy.PackGold(bot);
        var bank = Banker.GetBalance(bot);
        BotReply.Send(m, $"Gold: {pack} in the pack + {bank} in the bank; it keeps {BotEconomy.Keeps(bot, p.GoldReserve)}.");

        // What its next plan would bring the list to (a level, weapon skill or Str change).
        Refresh(bot, p, brain);

        for (var i = 0; i < p.OutfitWanted.Count; i++)
        {
            var t = p.OutfitWanted[i];

            if (!Types.TryGetValue(t, out var type))
            {
                continue;
            }

            var near = BotEconomy.FindVendorSelling(bot, brain.Home, BotConfig.VendorSearchRange, type, brain.IsTargetBlocked);
            var v = near ?? BotEconomy.FindVendorSelling(bot, brain.Home, BotConfig.MaxWorkDistance, type, brain.IsTargetBlocked);

            if (v == null)
            {
                // A shop it failed to walk to is skipped for walkBlockMinutes: say so, or it looks missing.
                if (BotEconomy.FindVendorSelling(bot, brain.Home, BotConfig.MaxWorkDistance, type) is { } blocked)
                {
                    BotReply.Send(
                        m, 33,
                        $"  {i + 1}. {t}: only {blocked.Name} ({blocked.GetType().Name}, {BotEconomy.Distance(brain.Home, blocked.Location)} tiles) sells one, and it could not walk there: skipped for up to {BotConfig.WalkBlockMinutes} minutes"
                    );
                }
                else
                {
                    BotReply.Send(m, 33, $"  {i + 1}. {t}: no shop within {BotConfig.MaxWorkDistance} tiles of home sells one");
                }

                continue;
            }

            var price = BotEconomy.NpcPriceAt(v, type);
            BotReply.Send(
                m,
                $"  {i + 1}. {t}: {price} gold at {v.Name} ({v.GetType().Name}), {BotEconomy.Distance(brain.Home, v.Location)} tiles from home{(near == null ? $" (past vendorSearchRange {BotConfig.VendorSearchRange})" : "")}"
            );
        }

        BotReply.Send(m, ShopState(brain, bot));
    }

    /// <summary>Why the bot is or is not about to shop for its outfit, in one line.</summary>
    private static string ShopState(BotBrain brain, PlayerMobile bot)
    {
        var p = brain.Profile;

        if (!Enabled)
        {
            return "Not shopping: shardfolk.outfits is off.";
        }

        if (!BotConfig.OutfitUpgrades)
        {
            return "Not shopping: shardfolk.outfitUpgrades is off.";
        }

        if (p.OutfitVersion < CurrentVersion)
        {
            return "Not shopping: it waits for its first (free) outfit pass.";
        }

        if (BotOutfitBuilder.RoleOf(p.Job) == OutfitRole.Clothes)
        {
            return "Not shopping: only adventurers and mages buy outfit upgrades.";
        }

        if (p.OutfitWanted.Count == 0)
        {
            return "Not shopping: it wants nothing; it is dressed for its level.";
        }

        if (!bot.Alive)
        {
            return "Not shopping: it is dead.";
        }

        if (brain.IsControlled)
        {
            return "Not shopping on its own while an add-on controls it: the add-on decides when it shops (a party companion may shop in town while its leader waits, or after it leaves).";
        }

        var wait = brain.OutfitRetryAt - Core.TickCount;

        if (wait > 0)
        {
            return $"Waits {wait / 60000.0:0.#} more minutes: {brain.OutfitWaitReason ?? "its last try failed"}. [BotOutfit {p.Name} shopnow tries now.";
        }

        if (ChooseUpgrade(brain, bot) is not { } choice)
        {
            return $"Will not shop: no shop within {BotConfig.MaxWorkDistance} tiles of home sells any wanted piece.";
        }

        if (!CanPay(bot, p, choice.Price))
        {
            return $"Will not shop: too poor for a {choice.Type} ({choice.Price} gold at {choice.Vendor.Name}) above the {BotEconomy.Keeps(bot, p.GoldReserve)} it keeps.";
        }

        var when = brain.StepsLeft == 0 ? "at its next think" : $"when its current plan ends ({brain.Activity}, {brain.StepsLeft} steps left)";
        var paused = BotConfig.PauseWhenEmpty ? " Bots stand still while no player is online." : "";
        return $"Shops next for a {choice.Type} at {choice.Vendor.Name} ({choice.Price} gold{(choice.Far ? ", a long trip" : "")}) {when}.{paused} [BotOutfit {p.Name} shopnow goes now.";
    }

    /// <summary>[BotOutfit name shopnow: drops what the bot is doing and plans its next upgrade trip at once, by the normal rules (real walk, NPC price, its own gold).</summary>
    internal static void ShopNow(Mobile m, BotBrain brain)
    {
        var p = brain.Profile;

        if (brain.Body is not { Deleted: false, Alive: true } bot)
        {
            BotReply.Send(m, 33, $"{p.Name} is dead or not running.");
            return;
        }

        if (brain.IsControlled)
        {
            BotReply.Send(m, 33, $"{p.Name} is controlled by an add-on (a party?); it shops once released.");
            return;
        }

        if (!brain.StartUpgradeTrip())
        {
            BotReply.Send(m, 33, $"{p.Name} has no upgrade trip to make. {ShopState(brain, bot)}");
            return;
        }

        BotReply.Send(m, $"{p.Name} drops what it was doing and goes: {brain.Activity}. [BotWatch {p.Name} follows it.");
    }

    /// <summary>
    /// Wears a piece the bot bought, at once, as a player would. The old piece comes off first
    /// and is deleted once the new one is on (an outfit piece was free, so it is never sold);
    /// if the new one cannot go on, the old one goes back and the new one stays in the pack as
    /// ordinary goods. Returns true if the new piece is worn.
    /// </summary>
    internal static bool WearBought(PlayerMobile bot, BotProfile p, Item item, string typeName) => Wear(bot, p, item, typeName, false, null);

    /// <summary>
    /// The same for a bot that buys its own kit: the piece stays an ordinary item, which drops when it dies. A free piece
    /// it replaces goes to <paramref name="takenOff"/>, or is deleted without one; an ordinary piece goes into the pack.
    /// </summary>
    public static bool WearOwn(PlayerMobile bot, BotProfile p, Item item, Action<Item> takenOff = null) =>
        Wear(bot, p, item, item.GetType().Name, true, takenOff);

    private static bool Wear(PlayerMobile bot, BotProfile p, Item item, string typeName, bool own, Action<Item> takenOff)
    {
        if (!Rules.TryGet(typeName, out var rule) ||
            !BotOutfitBuilder.Fits(rule, new OutfitRequest { Str = bot.Str, Female = bot.Female }))
        {
            return false;
        }

        var hue = 0;

        foreach (var piece in BotOutfitBuilder.Build(RequestFor(bot, p, p.OutfitTier), Rules).Pieces)
        {
            if (piece.Type == typeName)
            {
                hue = piece.Hue;
                break;
            }
        }

        if (item.Layer == Layer.Invalid)
        {
            item.Layer = rule.Layer;
        }

        var old = bot.FindItemOnLayer(item.Layer);
        var oldWasOutfit = IsOutfit(old);

        // A weapon of another skill also replaces the outfit weapon in the other hand: a bow
        // (two-handed) and a sword (one-handed) are never held together. A shield stays with a
        // one-handed weapon.
        var other = item is BaseWeapon ? bot.FindItemOnLayer(item.Layer == Layer.OneHanded ? Layer.TwoHanded : Layer.OneHanded) : null;

        var otherWasOutfit = IsOutfit(other);

        if (other is not BaseWeapon || !otherWasOutfit && !own)
        {
            other = null;
        }

        if (old != null)
        {
            bot.Backpack.DropItem(old);
        }

        if (otherWasOutfit)
        {
            other?.Internalize();
        }
        else if (other != null)
        {
            bot.Backpack.DropItem(other);
        }

        if (!own)
        {
            MakeOutfit(item, rule.Layer, hue);
        }

        if (bot.EquipItem(item))
        {
            takenOff ??= free => free.Delete();

            if (oldWasOutfit)
            {
                takenOff(old);
            }

            if (otherWasOutfit && other != null)
            {
                takenOff(other);
            }

            return true;
        }

        if (!own)
        {
            item.LootType = LootType.Regular;
            item.Movable = true;
        }

        if (old != null)
        {
            bot.EquipItem(old);
        }

        if (other != null)
        {
            bot.EquipItem(other);
        }

        return false;
    }

    // ---- [BotOutfit -----------------------------------------------------------------

    [Usage("BotOutfit <name | all | preview> | BotOutfit smiths [apply] | BotOutfit <name> show | shopnow")]
    [Description("Dresses a bot (or, with 'all', every bot when no player can see it) again for its current skills and Str, free and at once, upgrade pieces included; no re-roll. With shardfolk.outfits off: plain clothes. 'preview' shows the one-time level re-roll. 'smiths' lists smiths with no forge in reach and the trade each would change to; 'smiths apply' changes them (level kept, smith goods banked). '<name> show' lists its wanted pieces, the shop and price for each, and when it will shop; '<name> shopnow' sends it to buy the next one now, with its own gold.")]
    private static void BotOutfit_OnCommand(CommandEventArgs e)
    {
        var m = e.Mobile;
        var arg = e.ArgString.Trim();

        if (arg.Length == 0)
        {
            BotReply.Send(m, "Usage: [BotOutfit <name | all | preview | smiths [apply]>, or [BotOutfit <name> show | shopnow");
            return;
        }

        if (arg.Equals("preview", StringComparison.OrdinalIgnoreCase))
        {
            var lines = RerollPreviewLines();

            // Once every bot has rolled there is nothing left to preview: show where they stand.
            if (lines.Count == 0)
            {
                lines = LevelSpreadLines();
            }

            lines.AddRange(SpecialityPreviewLines());
            lines.AddRange(SmithLines(false, out _));

            foreach (var line in lines)
            {
                BotReply.Send(m, line);
            }

            return;
        }

        if (arg.Equals("smiths", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var line in SmithLines(true, out _))
            {
                BotReply.Send(m, line);
            }

            return;
        }

        if (arg.Equals("smiths apply", StringComparison.OrdinalIgnoreCase))
        {
            if (!BotManager.RefuseWhileReadOnly(m))
            {
                ApplySmithChanges(m);
            }

            return;
        }

        if (arg.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            if (BotManager.RefuseWhileReadOnly(m))
            {
                return;
            }

            foreach (var p in BotManager.AllProfiles)
            {
                Enqueue(p.Serial, true);
            }

            BotReply.Send(m, $"{_queue.Count} bots queued: each is dressed {(Enabled ? "for its job and level" : "in plain clothes")} when no player can see it ({BatchSize} a second).");
            return;
        }

        // Names may hold spaces: the action, if any, is the last word.
        var action = "";
        var space = arg.LastIndexOf(' ');

        if (space > 0 && arg[(space + 1)..].ToLowerInvariant() is "show" or "shopnow")
        {
            action = arg[(space + 1)..].ToLowerInvariant();
            arg = arg[..space].TrimEnd();
        }

        if (BotManager.FindBrainByName(arg) is not { Body: not null } brain)
        {
            BotReply.Send(m, 33, $"No running bot named '{arg}'.");
            return;
        }

        if (action == "show")
        {
            ShowUpgrade(m, brain);
            return;
        }

        if (BotManager.RefuseWhileReadOnly(m))
        {
            return;
        }

        if (action == "shopnow")
        {
            ShopNow(m, brain);
            return;
        }

        RedressNow(m, brain);
    }

    /// <summary>Re-dresses one bot now, free, and tells <paramref name="m"/> ([BotOutfit name, the [Bots panel).</summary>
    internal static void RedressNow(Mobile m, BotBrain brain)
    {
        if (brain.Body is not { Deleted: false } body)
        {
            BotReply.Send(m, 33, "That bot is no longer running.");
            return;
        }

        if (!body.Alive)
        {
            BotReply.Send(m, 33, $"{brain.Profile.Name} is dead; re-dress it once it is alive.");
            return;
        }

        Dress(body, brain.Profile);
        BotManager.SaveProfiles();
        BotReply.Send(m, $"{brain.Profile.Name}: {Describe(brain.Profile)}.");
    }

    /// <summary>"veteran fighter, rolled veteran Macing", "miner clothes" or "plain clothes", with any pieces still wanted.</summary>
    internal static string Describe(BotProfile p)
    {
        if (!Enabled || p.OutfitVersion < CurrentVersion)
        {
            return "plain clothes";
        }

        var role = BotOutfitBuilder.RoleOf(p.Job);
        var what = role switch
        {
            OutfitRole.Fighter => $"{BotOutfitBuilder.LevelName(p.OutfitTier)} fighter",
            OutfitRole.Mage    => $"{BotOutfitBuilder.LevelName(p.OutfitTier)} mage",
            _                  => $"{p.Job} clothes"
        };

        if (p.OutfitLevel >= 0)
        {
            what += $", rolled {BotOutfitBuilder.LevelName(p.OutfitLevel)} {p.MainSkill}";
        }

        if (p.OutfitWanted.Count > 0)
        {
            what += $"; wants {string.Join(", ", p.OutfitWanted)}";
        }

        return what;
    }

    // ---- Counts for [BotStats -------------------------------------------------------

    /// <summary>Items worn by bot bodies (outfit items among them) and the bodies counted.</summary>
    internal static void CountWorn(out int bodies, out int worn, out int outfit)
    {
        bodies = worn = outfit = 0;

        foreach (var p in BotManager.AllProfiles)
        {
            if (World.FindMobile((Serial)p.Serial) is not Mobile { Deleted: false } body)
            {
                continue;
            }

            bodies++;

            foreach (var item in body.Items)
            {
                if (item.Layer is Layer.Backpack or Layer.Bank or Layer.Hair or Layer.FacialHair)
                {
                    continue;
                }

                worn++;

                if (IsOutfit(item))
                {
                    outfit++;
                }
            }
        }
    }

    // ---- Smiths with no forge in reach -------------------------------------------------

    /// <summary>
    /// Smiths that cannot work for want of a forge (BotCrafting.SmithTradeChange), for [BotOutfit
    /// smiths (<paramref name="full"/>: one line per smith) and [BotOutfit preview (a summary). Nothing
    /// changes until staff run [BotOutfit smiths apply, so forges can be placed first.
    /// <paramref name="changes"/>: the smiths apply would move, with their new trade.
    /// </summary>
    internal static List<string> SmithLines(bool full, out List<(BotProfile P, CraftSpec To)> changes)
    {
        var lines = new List<string>();
        var stay = new List<BotProfile>();
        var waitFacet = new SortedDictionary<string, int>(StringComparer.Ordinal);
        changes = new List<(BotProfile, CraftSpec)>();

        foreach (var p in BotManager.AllProfiles)
        {
            switch (BotCrafting.SmithTradeChange(p, out var to))
            {
                case BotCrafting.SmithCheck.Changes:
                    {
                        changes.Add((p, to));
                        break;
                    }
                case BotCrafting.SmithCheck.NoOtherTrade:
                    {
                        stay.Add(p);
                        break;
                    }
                case BotCrafting.SmithCheck.FacetHasNoForge:
                    {
                        var facet = BotCrafting.HomeMapOf(p).Name;
                        waitFacet[facet] = waitFacet.GetValueOrDefault(facet) + 1;
                        break;
                    }
            }
        }

        var waiting = 0;

        foreach (var n in waitFacet.Values)
        {
            waiting += n;
        }

        if (changes.Count + stay.Count + waiting == 0)
        {
            if (full)
            {
                lines.Add("Smiths: every smith has a Forge waypoint with an anvil in reach.");
            }

            return lines;
        }

        lines.Add(
            $"Smiths with no forge in reach: {changes.Count} change trade with [BotOutfit smiths apply (level kept, smith goods, ingots, ore and tools banked), {stay.Count} stay smiths (no other trade open at home), {waiting} on a facet with no smith forge at all{(full ? ":" : "; [BotOutfit smiths lists them")}"
        );

        if (!full)
        {
            return lines;
        }

        foreach (var (p, to) in changes)
        {
            var value = World.FindMobile((Serial)p.Serial) is PlayerMobile body ? body.Skills[SkillName.Blacksmith].Base : 0;
            lines.Add($"  {p.Name} ({WhereLabel(p)}): blacksmith {value:F1} -> {to.Name}");
        }

        foreach (var p in stay)
        {
            lines.Add($"  {p.Name} ({WhereLabel(p)}): stays a blacksmith - place a forge and anvil within reach, and [BotAddWaypoint Forge");
        }

        foreach (var (facet, n) in waitFacet)
        {
            lines.Add($"  {facet}: {n} smiths wait - no Forge waypoint there has an anvil in reach: run [BotAutoWaypoints, or place a forge and anvil and [BotAddWaypoint Forge");
        }

        return lines;
    }

    // "Felucca, near Capital bank": the facet and the nearest Hangout waypoint to a bot's home.
    private static string WhereLabel(BotProfile p)
    {
        var map = BotCrafting.HomeMapOf(p);
        var home = BotCrafting.HomeOf(p);
        string label = null;
        var best = int.MaxValue;

        foreach (var wp in BotWaypoints.All)
        {
            if (wp.Kind.Equals("Hangout", StringComparison.OrdinalIgnoreCase) && wp.AppliesTo(map))
            {
                var d = BotEconomy.Distance(home, wp.Location);

                if (d < best)
                {
                    best = d;
                    label = wp.Label;
                }
            }
        }

        return label == null ? $"{map.Name} {home.X},{home.Y}" : $"{map.Name}, near {label}";
    }

    // [BotOutfit smiths apply: every smith on the list takes up its new trade now, and is dressed for
    // it when no player can see it. Ghosts wait for a later run.
    private static void ApplySmithChanges(Mobile m)
    {
        SmithLines(false, out var changes);
        int changed = 0, banked = 0, ghosts = 0;

        foreach (var (p, to) in changes)
        {
            if (World.FindMobile((Serial)p.Serial) is not PlayerMobile { Deleted: false } body)
            {
                continue;
            }

            if (!body.Alive)
            {
                ghosts++;
                continue;
            }

            banked += BotCrafting.ChangeSmithTrade(p, body, to);
            BotManager.GetBrain(body)?.ChangedTrade();
            Enqueue(p.Serial, true);
            changed++;
        }

        if (changed > 0)
        {
            BotManager.SaveProfiles();
        }

        BotReply.Send(
            m,
            $"{changed} smiths changed trade ({banked} items banked); each is dressed for its new trade when no player can see it.{(ghosts > 0 ? $" {ghosts} are dead: run it again once they are resurrected." : "")}"
        );
    }

    // ---- Re-roll preview -------------------------------------------------------------

    /// <summary>
    /// What the one-time re-roll does to the bots still waiting for it, per job: the levels
    /// rolled, and the main skills and stat before and after (average, lowest-highest). The
    /// re-roll is fixed per serial, so this is exactly what it will do.
    /// </summary>
    internal static List<string> RerollPreviewLines()
    {
        var lines = new List<string>();
        var byJob = new Dictionary<string, List<(BotProfile P, PlayerMobile Body)>>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in BotManager.AllProfiles)
        {
            if (p.OutfitLevel < 0 && BotLevels.Rolls(p.Job) &&
                World.FindMobile((Serial)p.Serial) is PlayerMobile { Deleted: false } body)
            {
                if (!byJob.TryGetValue(p.Job, out var list))
                {
                    byJob[p.Job] = list = new List<(BotProfile, PlayerMobile)>();
                }

                list.Add((p, body));
            }
        }

        if (byJob.Count == 0)
        {
            return lines;
        }

        var status = !Enabled ? "waits: shardfolk.outfits is off" :
            !BotConfig.OutfitRelevelExisting ? "waits: shardfolk.outfitRelevelExisting is off" :
            "runs with the outfit pass";
        lines.Add($"Level re-roll preview ({status}):");

        foreach (var (job, bots) in byJob)
        {
            var levels = new int[4];
            var weapons = new Dictionary<SkillName, int>();
            var main = new Spread();
            var mainAfter = new Spread();
            var tactics = new Spread();
            var tacticsAfter = new Spread();
            var side = new Spread();
            var sideAfter = new Spread();
            var str = new Spread();
            var strAfter = new Spread();
            var intel = new Spread();
            var intelAfter = new Spread();
            var t = BotPopulator.FindJob(job);
            var lowerJob = job.ToLowerInvariant();

            foreach (var (p, body) in bots)
            {
                var spec = BotCrafting.Find(p.Speciality) ?? (BotCrafting.NeedsSpeciality(p) ? BotCrafting.RollFor(p) : null);
                var roll = BotLevels.Roll(job, BotLevels.RerollSeed(p.Serial), spec?.Id ?? CrafterSpeciality.Blacksmith);
                levels[roll.Level]++;

                var before = lowerJob == "adventurer"
                    ? BotOutfitBuilder.BestWeaponSkill(s => body.Skills[s].Base, out _)
                    : body.Skills[roll.MainSkill].Base;

                main.Add(before);
                mainAfter.Add(roll.MainValue);

                if (lowerJob == "adventurer")
                {
                    weapons[roll.MainSkill] = weapons.GetValueOrDefault(roll.MainSkill) + 1;
                    tactics.Add(body.Skills.Tactics.Base);
                    tacticsAfter.Add(roll.Tactics);
                }

                foreach (var (skill, value) in roll.Sides)
                {
                    side.Add(body.Skills[skill].Base);
                    sideAfter.Add(value);
                }

                str.Add(body.RawStr);
                intel.Add(body.RawInt);

                var s2 = lowerJob == "adventurer" ? roll.MainStat : t != null ? Math.Clamp(body.RawStr, t.Str.Min, t.Str.Max) : body.RawStr;
                var i2 = lowerJob == "mage" ? roll.MainStat : t != null ? Math.Clamp(body.RawInt, t.Int.Min, t.Int.Max) : body.RawInt;
                strAfter.Add(s2);
                intelAfter.Add(i2);
            }

            var mainName = lowerJob switch
            {
                "adventurer" => "best weapon skill",
                "mage"       => "Magery",
                "crafter"    => "main craft skill",
                "miner"      => "Mining",
                _            => "Carpentry"
            };

            lines.Add(
                $"  {job} ({bots.Count}): novice {levels[0]}, journeyman {levels[1]}, veteran {levels[2]}, master {levels[3]}"
            );
            lines.Add($"    {mainName}: {main} -> {mainAfter}");

            if (lowerJob == "adventurer")
            {
                lines.Add($"    Tactics: {tactics} -> {tacticsAfter}");
                lines.Add(
                    $"    weapon after: Swords {weapons.GetValueOrDefault(SkillName.Swords)}, Macing {weapons.GetValueOrDefault(SkillName.Macing)}, Fencing {weapons.GetValueOrDefault(SkillName.Fencing)}, Archery {weapons.GetValueOrDefault(SkillName.Archery)}"
                );
            }

            if (side.Count > 0)
            {
                lines.Add($"    side skills: {side} -> {sideAfter}");
            }

            lines.Add($"    Str: {str} -> {strAfter}");

            if (lowerJob == "mage")
            {
                lines.Add($"    Int: {intel} -> {intelAfter}");
            }
        }

        return lines;
    }

    /// <summary>
    /// What the one-time crafter upgrade does to the crafters still without a speciality: the mix
    /// rolled (fixed per serial, as the upgrade does it), and per speciality its main skill before
    /// (Blacksmith) and after; a crafter that rolls a level instead is counted apart. Empty when
    /// none waits; with crafterSpecialities off, one line saying so.
    /// </summary>
    internal static List<string> SpecialityPreviewLines()
    {
        var lines = new List<string>();
        var waiting = 0;
        var count = new int[BotCrafting.Specs.Length];
        var levels = new int[BotCrafting.Specs.Length, 4];
        var before = new Spread[BotCrafting.Specs.Length];
        var after = new Spread[BotCrafting.Specs.Length];
        var rerolls = 0;
        var checks = 0;
        var changes = new SortedDictionary<string, int>();

        for (var i = 0; i < before.Length; i++)
        {
            before[i] = new Spread();
            after[i] = new Spread();
        }

        foreach (var p in BotManager.AllProfiles)
        {
            if (!BotCrafting.IsCrafter(p))
            {
                continue;
            }

            // Has a trade: changes it once if no NPC near home sells its tool (BotCrafting.CheckToolSeller).
            if (BotCrafting.Find(p.Speciality) is { } has)
            {
                if (BotCrafting.NeedsToolSellerCheck(p))
                {
                    checks++;

                    if (!BotCrafting.ToolSellerInReach(has, BotCrafting.HomeMapOf(p), BotCrafting.HomeOf(p)) &&
                        BotCrafting.RollFor(p) is { } to && to != has)
                    {
                        var key = $"{has.Name} -> {to.Name}";
                        changes[key] = changes.GetValueOrDefault(key) + 1;
                    }
                }

                continue;
            }

            waiting++;

            if (!BotConfig.CrafterSpecialities || World.FindMobile((Serial)p.Serial) is not PlayerMobile { Deleted: false } body)
            {
                continue;
            }

            var spec = BotCrafting.RollFor(p);
            var i = (int)spec.Id;
            count[i]++;

            if (p.OutfitLevel < 0)
            {
                rerolls++;
                continue;
            }

            levels[i, Math.Clamp(p.OutfitLevel, 0, 3)]++;
            before[i].Add(body.Skills[SkillName.Blacksmith].Base);
            after[i].Add(BotCrafting.MoveRoll(p, body, spec).MainValue);
        }

        if (checks > 0)
        {
            var changed = 0;

            foreach (var n in changes.Values)
            {
                changed += n;
            }

            lines.Add(
                $"Crafter tool sellers ({checks} crafters to check once, with the outfit pass): {changed} change trade, no NPC within {BotConfig.MaxWorkDistance} tiles of home sells their tool{(changed > 0 ? ":" : "")}"
            );

            foreach (var (change, n) in changes)
            {
                lines.Add($"  {change}: {n}");
            }
        }

        if (waiting == 0)
        {
            return lines;
        }

        if (!BotConfig.CrafterSpecialities)
        {
            lines.Add($"Crafter specialities: {waiting} crafters have none and stay blacksmiths (shardfolk.crafterSpecialities is off)");
            return lines;
        }

        lines.Add($"Crafter speciality upgrade preview ({waiting} crafters, runs with the outfit pass; level kept, Blacksmith moves to the new main skill; only trades whose tool an NPC within {BotConfig.MaxWorkDistance} tiles of home sells):");

        foreach (var spec in BotCrafting.Specs)
        {
            var i = (int)spec.Id;
            lines.Add(
                $"  {spec.Name} {count[i]} ({(waiting > 0 ? count[i] * 100.0 / waiting : 0):F0}%): novice {levels[i, 0]}, journeyman {levels[i, 1]}, veteran {levels[i, 2]}, master {levels[i, 3]}; Blacksmith {before[i]} -> {spec.Main} {after[i]}"
            );
        }

        if (rerolls > 0)
        {
            lines.Add($"  {rerolls} of them never rolled a level: they roll one in their new speciality{(BotConfig.OutfitRelevelExisting ? "" : " (not now: shardfolk.outfitRelevelExisting is off; they keep their skills)")}");
        }

        return lines;
    }

    /// <summary>
    /// The levels bots have now, per job that rolls one ([BotOutfit preview once no bot waits
    /// for the re-roll). Bots with no stored roll are counted as "not rolled".
    /// </summary>
    internal static List<string> LevelSpreadLines()
    {
        var byJob = new SortedDictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in BotManager.AllProfiles)
        {
            if (!BotLevels.Rolls(p.Job))
            {
                continue;
            }

            if (!byJob.TryGetValue(p.Job, out var counts))
            {
                byJob[p.Job] = counts = new int[5];
            }

            counts[p.OutfitLevel is >= 0 and <= 3 ? p.OutfitLevel : 4]++;
        }

        var status = !Enabled ? "shardfolk.outfits is off" :
            !BotConfig.OutfitRelevelExisting ? "shardfolk.outfitRelevelExisting is off" :
            "it has run";
        var lines = new List<string> { $"Level re-roll: no bot waits for it ({status}). Levels rolled now:" };

        foreach (var (job, c) in byJob)
        {
            lines.Add(
                $"  {job} ({c[0] + c[1] + c[2] + c[3] + c[4]}): novice {c[0]}, journeyman {c[1]}, veteran {c[2]}, master {c[3]}, not rolled {c[4]}"
            );
        }

        if (byJob.Count == 0)
        {
            lines.Add("  (no adventurers, mages, crafters, miners or builders)");
        }

        return lines;
    }

    /// <summary>Average and range of a set of values: "avg 70.1 (60-80)".</summary>
    private sealed class Spread
    {
        private double _sum;
        private double _min = double.MaxValue;
        private double _max = double.MinValue;

        public int Count { get; private set; }

        public void Add(double v)
        {
            _sum += v;
            _min = Math.Min(_min, v);
            _max = Math.Max(_max, v);
            Count++;
        }

        public override string ToString() => Count == 0 ? "-" : $"avg {_sum / Count:F1} ({_min:0.#}-{_max:0.#})";
    }
}
