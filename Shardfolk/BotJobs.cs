// =====================================================================================
//  Shardfolk / BotJobs.cs
//
//  THIS IS THE FILE TO EDIT TO CHANGE WHAT BOTS DO.
//
//  When a bot's step queue is empty, BotBrain calls PlanNext(). A planner looks at the
//  bot (its job, pack, gold, location, waypoints available) and enqueues the next few
//  steps. Planners should decide, enqueue, and return; the brain executes the steps.
//
//  JOBS
//    socialite   Hangs around, wanders, window-shops
//    miner       Mines ore -> smelts at a forge -> sells ingots to an NPC vendor -> banks gold
//    crafter     One of five specialities (BotCrafting): blacksmith, tailor, carpenter, tinker,
//                bowyer. Buys materials and a tool from NPCs (smiths and tinkers mine their own
//                ingots, carpenters and bowyers chop their own logs when they cannot), crafts
//                with ModernUO's own craft code, sells to NPC vendors
//    merchant    Browses player vendors and buys what it wants; sells leftovers to NPCs
//    adventurer  Travels to a dungeon waypoint, "hunts" for a while, returns with gold
//                and gems, sells the gems
//    mage        Like an adventurer, but casts, uses up reagents, and restocks them at an
//                NPC shop that sells them
//    builder     Saves gold, buys a house deed, walks to a build site and places it
//
//  MOST WORK IS SIMULATED. Bots do not drive the real mining/chopping/combat code (that code
//  expects a client with target cursors). Instead they walk to the right place, play the real
//  animation and sound, wait, and then the result appears in their pack. Crafting is the
//  exception: it calls the craft system's own CompleteCraft (BotCrafting).
//  It looks right to a watching player and is robust. The numbers that decide how much
//  money this injects into your economy are all in BotConfig.cs.
//
//  TO ADD A JOB
//    1. Write PlanYourJob(...) below, using the helpers at the bottom.
//    2. Add its name to the switch in PlanNext().
//    3. Add a JobTemplate for it in BotPopulator.cs so [BotPopulate can create them.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Items;
using Server.Logging;
using Server.Mobiles;
using Server.Multis.Deeds;
using Server.PathAlgorithms;

namespace Server.Shardfolk;

public static class BotJobs
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotJobs));

    // Sound / animation IDs. Tweak freely if something sounds wrong on your client.
    private const int SoundMining = 0x125;
    private const int SoundAnvil = 0x2A;

    // A bot this near a dungeon's inside landing point went through the gate (BotDungeons.Enter).
    private const int DungeonLandingTiles = 6;
    private const int SoundSwing = 0x23A;
    private const int AnimDig = 11;      // Same action the real mining code uses
    private const int AnimSwing = 9;     // One-handed attack swing
    private const int AnimCast = 16;     // Directed spell cast
    private const int SoundSpell = 0x29; // Lightning, a common attack spell

    // ---- Entry point --------------------------------------------------------------

    public static void PlanNext(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        var profile = brain.Profile;

        // A full pack first: no gathering, working or shopping until the surplus is gone.
        if (PackFull(bot))
        {
            // A builder's pack is full of the gold for its deed, and building needs no room in it.
            if (!profile.Job.Equals("builder", StringComparison.OrdinalIgnoreCase) || !PlanHouse(brain, bot, plan))
            {
                PlanFullPack(brain, bot, plan);
            }

            return;
        }

        switch (profile.Job.ToLowerInvariant())
        {
            case "miner":
                {
                    if (!MaybeShop(brain, bot, plan))
                    {
                        PlanMiner(brain, bot, plan);
                    }

                    break;
                }
            case "crafter":
                {
                    if (!MaybeShop(brain, bot, plan))
                    {
                        PlanCrafter(brain, bot, plan);
                    }

                    break;
                }
            case "merchant":
                {
                    PlanMerchant(brain, bot, plan);
                    break;
                }
            case "adventurer":
                {
                    if (!MaybeShop(brain, bot, plan) && !PlanBuyBandages(brain, bot, plan))
                    {
                        PlanAdventurer(brain, bot, plan, false);
                    }

                    break;
                }
            case "mage":
                {
                    if (!MaybeShop(brain, bot, plan) && !PlanBuyReagents(brain, bot, plan) && !PlanBuyBandages(brain, bot, plan))
                    {
                        PlanAdventurer(brain, bot, plan, true);
                    }

                    break;
                }
            case "builder":
                {
                    if (!MaybeShop(brain, bot, plan))
                    {
                        PlanBuilder(brain, bot, plan);
                    }

                    break;
                }
            default: // "socialite" and anything unknown
                {
                    if (!MaybeShop(brain, bot, plan))
                    {
                        PlanSocialite(brain, bot, plan);
                    }

                    break;
                }
        }
    }

    // =================================================================================
    //  FULL PACK
    // =================================================================================

    /// <summary>
    /// Does the bot's backpack hold BotConfig.PackFullPercent of its item count or weight
    /// limit? Then the next item may not fit, so the bot unloads before it gathers more.
    /// </summary>
    public static bool PackFull(PlayerMobile bot)
    {
        var pack = bot.Backpack;

        if (pack == null)
        {
            return false;
        }

        var percent = BotConfig.PackFullPercent;
        var maxItems = pack.MaxItems;
        var maxWeight = pack.MaxWeight;

        return (maxItems > 0 && pack.TotalItems * 100L >= (long)maxItems * percent) ||
               (maxWeight > 0 && pack.TotalWeight * 100L >= (long)maxWeight * percent);
    }

    /// <summary>
    /// What a full pack may get rid of, per job: the goods the job makes or gathers to sell.
    /// What the job works with stays (a crafter's ingots, a mage's reagents). Null = nothing.
    /// </summary>
    private static Func<Item, bool> SurplusOf(BotBrain brain, PlayerMobile bot) =>
        brain.Profile.Job.ToLowerInvariant() switch
        {
            "miner"                => IsMiningGoods,
            "crafter"              => CrafterSurplus(bot, BotCrafting.SpecOf(brain.Profile)),
            "merchant"             => IsTradeGood,
            "adventurer" or "mage" => IsGem,
            _                      => null
        };

    /// <summary>
    /// The pack is full: a miner or crafter carrying ore smelts it first. Otherwise the bot
    /// sells the job's surplus to an NPC vendor (that trip banks the takings), or if none will
    /// buy it, walks to a banker and deposits it, with any gold above twice its reserve (gold
    /// has weight too). With nothing to unload, or nowhere to take it, the bot does no work (it
    /// hangs out) until it can. Called by PlanNext and, mid-trip, by the brain after a Work
    /// step's result.
    /// </summary>
    public static void PlanFullPack(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        // Ore is heavy and its ingots light: a bot that smelts (miners, and smiths and tinkers mining
        // their own) unloads at the forge first, as its job would anyway.
        var job = brain.Profile.Job.ToLowerInvariant();

        var smelts = job == "miner" || job == "crafter" && BotCrafting.SpecOf(brain.Profile).Mines;

        if (smelts && bot.Backpack.GetAmount(typeof(IronOre)) > 0 && PlanSmelt(brain, bot, plan))
        {
            BotStats.Add(BotStat.PackFullSmelt);
            return;
        }

        var surplus = SurplusOf(brain, bot);
        var hasGoods = surplus != null && CountOf(bot, surplus) > 0;
        var keepGold = Math.Min(brain.Profile.GoldReserve * 2 + NextLoadCost(brain, bot), GoldForHalfAFullPack(bot));
        var extraGold = BotEconomy.PackGold(bot) > keepGold;

        if (hasGoods && (job == "crafter"
                ? PlanCrafterSellTrip(brain, bot, plan, BotCrafting.SpecOf(brain.Profile), surplus, true)
                : PlanSellTrip(brain, bot, plan, surplus)))
        {
            BotStats.Add(BotStat.PackFullUnload);
            return;
        }

        if ((hasGoods || extraGold) && PlanBankTrip(brain, bot, plan, hasGoods ? surplus : null, keepGold))
        {
            BotStats.Add(BotStat.PackFullBankTrip);
            return;
        }

        BotStats.Add(BotStat.PackFullIdle);
        WarnOnce(brain, "pack full and nothing to sell or bank (or nowhere to) - not working");
        PlanSocialite(brain, bot, plan);
    }

    // The gold that weighs half of what makes a pack full. A rich bot's reserve alone can weigh more
    // than a full pack: kept whole, it would leave the bot full, and idle, for good.
    private static int GoldForHalfAFullPack(PlayerMobile bot)
    {
        var coin = bot.Backpack.FindItemByType<Gold>()?.Weight ?? 0;
        var stones = bot.Backpack.MaxWeight * BotConfig.PackFullPercent / 200;

        return coin <= 0 || stones <= 0 ? int.MaxValue : (int)Math.Min(int.MaxValue, stones / coin);
    }

    /// <summary>
    /// Walk to a banker and deposit what matches <paramref name="filter"/> (null = no goods),
    /// and gold above <paramref name="keepGold"/>, as a player would. False if no banker is in
    /// reach, or nothing could be deposited on the last try (ten minutes ago or less).
    /// </summary>
    private static bool PlanBankTrip(
        BotBrain brain, PlayerMobile bot, Queue<BotStep> plan, Func<Item, bool> filter, int keepGold
    )
    {
        if (Core.TickCount - brain.BankFullUntil < 0)
        {
            return false;
        }

        var banker = BotEconomy.FindBanker(bot.Map, brain.Home, BotConfig.VendorSearchRange, brain.IsTargetBlocked);

        if (banker == null)
        {
            return false;
        }

        plan.Enqueue(BotStep.WalkTo("taking goods to the bank", bot.Map, banker, BotConfig.ShopRange).Spread(SpotKind.Npc));
        plan.Enqueue(BotStep.Do("depositing goods at the bank", b =>
        {
            var moved = filter != null ? BotEconomy.DepositGoods(b, banker, filter) : 0;
            var goldBefore = BotEconomy.PackGold(b);
            BotEconomy.DepositExtraGold(b, keepGold);

            if (moved == 0 && BotEconomy.PackGold(b) >= goldBefore)
            {
                // Bank box full (or the banker wandered off): don't walk back every plan.
                brain.BankFullUntil = Core.TickCount + 10 * 60 * 1000L;
            }
        }));

        return true;
    }

    // =================================================================================
    //  MINER
    // =================================================================================

    private static void PlanMiner(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        var pack = bot.Backpack;
        var ore = pack.GetAmount(typeof(IronOre));
        var ingots = pack.GetAmount(typeof(IronIngot));

        // 1. Plenty of ingots: sell them.
        if (ingots >= BotConfig.IngotsToSell)
        {
            if (PlanSellTrip(brain, bot, plan, IsMiningGoods))
            {
                return;
            }
        }

        // 2. Plenty of ore: smelt it at a forge.
        if (ore >= BotConfig.OreToSmelt && PlanSmelt(brain, bot, plan))
        {
            return;
        }

        // 3. Otherwise, or with no forge in reach: go mining. A pack that fills up meanwhile
        // goes to the bank (PlanFullPack).
        PlanMining(brain, bot, plan, BotConfig.MinerCyclesPerTrip);
    }

    /// <summary>Walk to a mine waypoint and mine for several rounds. Returns false if the shard has no Mine waypoint.</summary>
    private static bool PlanMining(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan, int cycles)
    {
        if (!FindWaypoint(brain, bot, "Mine", out var mine, out var allBlocked))
        {
            if (!allBlocked)
            {
                WarnOnce(brain, "no Mine waypoint in range - use [BotAddWaypoint Mine");
            }

            PlanSocialite(brain, bot, plan);
            return false;
        }

        plan.Enqueue(BotStep.WalkTo("walking to the mine", bot.Map, mine, 2).Spread(SpotKind.Mine));

        for (var i = 0; i < cycles; i++)
        {
            var dig = BotStep.Work(
                "mining ore",
                BotConfig.WorkCycleSeconds * 1000,
                b =>
                {
                    b.Animate(AnimDig, 5, 1, true, false, 0);
                    b.PlaySound(SoundMining);
                },
                b =>
                {
                    // A real skill check for gain, as Mining's own for iron ore (0-100, with the
                    // anti-macro limits); the yield stays as below.
                    b.CheckSkill(SkillName.Mining, 0.0, 100.0);

                    // Better miners dig more per round (1-3). Higher-skill ores (dull copper,
                    // shadow iron, ...) would be a natural extension here.
                    var skill = b.Skills[SkillName.Mining].Base;
                    var amount = 1 + Utility.Random(2) + (skill >= 70.0 ? 1 : 0);
                    BotEconomy.GiveItem(b, new IronOre(amount));
                }
            );
            dig.Tool = "Pickaxe";
            plan.Enqueue(dig);
        }

        return true;
    }

    /// <summary>
    /// Plans walking to a Forge waypoint and smelting all ore there. False (nothing planned) if
    /// no forge is in reach: none in range, or every one blocked. A bot never smelts without a
    /// forge, as a player cannot.
    /// </summary>
    private static bool PlanSmelt(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        var map = bot.Map;

        // A Forge waypoint with no workable forge by it would fail the smelt and block the bot's way
        // there: pass over it, as smiths pass over ones without an anvil.
        if (!FindWaypoint(
                brain, bot, "Forge", p => !BotForges.HasWorkableForge(map, p, BotForges.WaypointRange), out var forge,
                out var allBlocked
            ))
        {
            if (!allBlocked)
            {
                WarnOnce(brain, "no Forge waypoint with a workable forge in range - run [BotAutoWaypoints, or [BotAddWaypoint Forge next to a forge");
            }

            return false;
        }

        plan.Enqueue(BotStep.WalkTo("walking to the forge", bot.Map, forge, BotForges.WaypointRange).Spread(SpotKind.Forge));

        var smelt = BotStep.Work(
            "smelting ore into ingots",
            8000,
            b => b.PlaySound(SoundAnvil),
            b =>
            {
                var count = b.Backpack.GetAmount(typeof(IronOre));

                if (count > 0 && b.Backpack.ConsumeTotal(typeof(IronOre), count))
                {
                    BotEconomy.GiveItem(b, new IronIngot(count));
                }
            }
        );
        smelt.Needs = BotStation.Forge;
        smelt.Site = forge;
        plan.Enqueue(smelt);

        return true;
    }

    // =================================================================================
    //  CRAFTER (BotCrafting: specialities, what to make, the real craft call)
    // =================================================================================

    private const int AnimHammer = 9; // One-handed swing, as a smith at the anvil

    private static void PlanCrafter(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        var spec = BotCrafting.SpecOf(brain.Profile);
        // Until the outfit pass gives it a speciality (within seconds of start-up) it would plan as
        // a smith and buy a smith's tools.
        if (BotCrafting.NeedsSpeciality(brain.Profile))
        {
            PlanSocialite(brain, bot, plan);
            return;
        }

        // Which shops and trees it can get to takes a look at the way out of its home, one bot at a time.
        if (!BotRoads.HomeReady(bot.Map, brain.Home))
        {
            plan.Enqueue(BotStep.Wait("standing around", Utility.RandomMinMax(2000, 6000)));
            return;
        }

        var state = brain.Crafter ??= new BotCrafterState();
        BotCrafting.Refresh(brain, bot, state, () => CanGatherOwn(brain, bot, spec));

        // 0. Once, after a trade change: sell the old trade's goods and materials, bank the rest.
        if (PlanLeftovers(brain, bot, plan, spec))
        {
            return;
        }

        // 1. Lots of goods some NPC buys: sell them.
        var sellable = BotCrafting.SellableFilter(brain, bot, spec);

        if (CountOf(bot, sellable) >= 6 && PlanCrafterSellTrip(brain, bot, plan, spec, sellable))
        {
            return;
        }

        // 2. No tool: buy one, as a player must.
        if (BotCrafting.FindTool(bot, spec) == null)
        {
            if (!PlanBuyFirst(brain, bot, plan, spec, spec.Tools, $"a {spec.Name}'s tool"))
            {
                WarnOnce(brain, $"no tool to work with and no NPC in reach selling one ({spec.Tools[0].Name})");
                PlanSocialite(brain, bot, plan);
            }

            return;
        }

        // 3. Short of materials: buy what pays for itself, else gather its own, and only then buy at a
        // loss, to practise. Nothing at all of what no NPC in reach buys the goods of.
        var low = MaterialsLow(bot, spec, state);
        var makes = BotCrafting.CanMakeAny(bot, spec, state);

        if (low)
        {
            var resting = Core.TickCount - state.MaterialShortageUntil < 0;

            if (!resting && PlanBuyMaterials(brain, bot, plan, spec, state) || PlanGatherOwn(brain, bot, plan, spec, state))
            {
                return;
            }

            if (!resting)
            {
                if (!makes && PlanBuyForPractice(brain, bot, plan, spec, state))
                {
                    return;
                }

                state.MaterialShortageUntil = Core.TickCount + ShortageMs;
            }
        }

        // Enough material, yet it no longer earns with it at what it paid (a buyer went): use it up
        // rather than stand idle beside it.
        if (!makes && !low)
        {
            Array.Clear(state.Paid);
            makes = BotCrafting.CanMakeAny(bot, spec, state);
        }

        if (!makes)
        {
            PlanSocialite(brain, bot, plan);
            return;
        }

        // 4. Work: a smith at a forge with an anvil, the others near a shop of their trade.
        if (!PlanWorkplace(brain, bot, plan, spec, out var site))
        {
            PlanSocialite(brain, bot, plan);
            return;
        }

        var system = spec.System();

        for (var i = 0; i < BotConfig.CrafterCyclesPerTrip; i++)
        {
            var work = BotStep.Work(
                spec.Working,
                BotConfig.WorkCycleSeconds * 1000,
                b =>
                {
                    if (spec.Id is CrafterSpeciality.Blacksmith or CrafterSpeciality.Carpenter)
                    {
                        b.Animate(AnimHammer, 5, 1, true, false, 0);
                    }

                    system.PlayCraftEffect(b);
                },
                b => BotCrafting.CraftOnce(b, brain)
            );
            work.Tool = spec.OutfitTool;
            work.RealTool = b => BotCrafting.FindTool(b, spec);

            if (spec.Id == CrafterSpeciality.Blacksmith)
            {
                work.Needs = BotStation.ForgeAndAnvil;
                work.Site = site;
            }

            plan.Enqueue(work);
        }
    }

    /// <summary>
    /// Once per bot, after a trade change (or its first speciality): the goods and materials of the
    /// old trade go to any NPC near home that buys them, and what nobody buys to the bank on the
    /// same trip. False if there is nothing to clear (it is then marked done) or nowhere to take it.
    /// </summary>
    private static bool PlanLeftovers(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan, CraftSpec spec)
    {
        var profile = brain.Profile;

        if (profile.LeftoversCleared)
        {
            return false;
        }

        var leftover = BotCrafting.LeftoverFilter(bot, spec);

        if (CountOf(bot, leftover) == 0)
        {
            profile.LeftoversCleared = true;
            return false;
        }

        // The sell trip ends at this same banker, if there is one.
        var banker = BotEconomy.FindBanker(bot.Map, brain.Home, BotConfig.VendorSearchRange, brain.IsTargetBlocked);
        var selling = PlanSellTrip(brain, bot, plan, leftover);

        if (banker == null)
        {
            profile.LeftoversCleared = true;
            return selling;
        }

        if (!selling)
        {
            plan.Enqueue(BotStep.WalkTo("taking goods to the bank", bot.Map, banker, BotConfig.ShopRange).Spread(SpotKind.Npc));
        }

        plan.Enqueue(BotStep.Do("banking what nobody bought", b =>
        {
            BotEconomy.DepositGoods(b, banker, leftover);
            profile.LeftoversCleared = true;
        }));

        return true;
    }

    /// <summary>
    /// What a crafter's full pack may unload: its goods, another trade's leftovers, tools beyond one
    /// spare, and a material it holds more than twice crafterIngotsWanted of.
    /// </summary>
    private static Func<Item, bool> CrafterSurplus(PlayerMobile bot, CraftSpec spec)
    {
        var made = BotCrafting.MadeFilter(bot, spec);
        var leftover = BotCrafting.LeftoverFilter(bot, spec);
        var extra = BotCrafting.ExtraToolFilter(bot, spec);
        var plenty = BotConfig.CrafterIngotsWanted * 2;

        return item =>
        {
            if (made(item) || leftover(item) || extra(item))
            {
                return true;
            }

            for (var g = 0; g < spec.Materials.Length; g++)
            {
                if (Array.IndexOf(spec.Materials[g], item.GetType()) >= 0)
                {
                    return BotCrafting.Have(bot, spec, g) > plenty;
                }
            }

            return false;
        };
    }

    // How long a crafter that found no material worth buying waits before it looks again.
    private const long ShortageMs = 10 * 60 * 1000L;

    // Too few for the smallest thing it earns with counts as low too.
    private static bool IsLow(PlayerMobile bot, CraftSpec spec, BotCrafterState state, int group) =>
        BotCrafting.Have(bot, spec, group) < Math.Max(BotConfig.CrafterIngotsWanted * BotCrafting.RebuyPercent / 100, state.Fewest[group]);

    /// <summary>True if a material group it has a use for is below RebuyPercent of crafterIngotsWanted.</summary>
    private static bool MaterialsLow(PlayerMobile bot, CraftSpec spec, BotCrafterState state)
    {
        for (var g = 0; g < spec.Materials.Length; g++)
        {
            if (BotCrafting.UsesGroup(bot, spec, state, g) && IsLow(bot, spec, state, g))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Mines or chops its own, only when short of that very material and with a use for it: a tinker
    /// short of boards must not go mining, whatever ingots it has.
    /// </summary>
    private static bool PlanGatherOwn(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan, CraftSpec spec, BotCrafterState state)
    {
        var group = BotCrafting.GatheredGroup(spec);

        if (group < 0 || !BotCrafting.UsesGroup(bot, spec, state, group) || !IsLow(bot, spec, state, group) ||
            !(spec.Mines ? PlanGatherOre(brain, bot, plan) : PlanChopping(brain, bot, plan, 6)))
        {
            return false;
        }

        state.Paid[group] = 0;
        return true;
    }

    /// <summary>
    /// Buys every material group that is low and pays for itself at the prices in reach (BotTrade), from the
    /// shop whose stock earns most for the walk. Its gold covers the trip before it sets out: from the pack,
    /// down to a quarter of its reserve, after a stop at a banker near home if the pack alone will not do. Up
    /// to twice maxWorkDistance only for one that cannot gather its own. False if nothing planned.
    /// </summary>
    private static bool PlanBuyMaterials(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan, CraftSpec spec, BotCrafterState state)
    {
        if (state.Market == null)
        {
            return false;
        }

        var banker = BotEconomy.FindBanker(bot.Map, brain.Home, BotConfig.VendorSearchRange, brain.IsTargetBlocked);
        var gold = (long)BotEconomy.PackGold(bot) + (banker != null ? Banker.GetBalance(bot) : 0) - brain.Profile.GoldReserve / 4;
        var range = state.CanGather ? BotConfig.MaxWorkDistance : BotConfig.MaxWorkDistance * 2;
        var offers = new List<(int Group, BotTrade.Offer Offer)>();

        for (var g = 0; g < spec.Materials.Length; g++)
        {
            if (!BotCrafting.GroupPays(bot, spec, state, g) || !IsLow(bot, spec, state, g))
            {
                continue;
            }

            var have = BotCrafting.Have(bot, spec, g);

            if (BotTrade.TryFindMaterial(
                    brain, bot, state.Market, spec.Materials[g], state.Worth[g], BotConfig.CrafterIngotsWanted - have,
                    Math.Max(1, state.Fewest[g] - have), gold, range, out var offer
                ))
            {
                offers.Add((g, offer));
                gold -= (long)offer.Units * offer.Price;
            }
        }

        return EnqueueBuying(brain, bot, plan, spec, state, banker, offers, false);
    }

    /// <summary>
    /// With nothing to make that pays: a little material to practise on, at a loss, from a shop not far
    /// away, within crafterPractiseGold a day, above the gold reserve, and not while it saves for a house.
    /// </summary>
    private static bool PlanBuyForPractice(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan, CraftSpec spec, BotCrafterState state)
    {
        if (state.Market == null || BotAddons.SavingFor(brain) > 0)
        {
            return false;
        }

        var banker = BotEconomy.FindBanker(bot.Map, brain.Home, BotConfig.VendorSearchRange, brain.IsTargetBlocked);
        var gold = Math.Min(
            BotCrafting.PractiseGoldLeft(brain.Profile),
            (long)BotEconomy.PackGold(bot) + (banker != null ? Banker.GetBalance(bot) : 0) - brain.Profile.GoldReserve
        );
        var offers = new List<(int Group, BotTrade.Offer Offer)>();

        for (var g = 0; g < spec.Materials.Length && gold > 0; g++)
        {
            if (!BotCrafting.MayPractiseOn(bot, spec, state, g) || !IsLow(bot, spec, state, g))
            {
                continue;
            }

            if (BotTrade.TryFindPractice(
                    brain, bot, state.Market, spec.Materials[g], BotConfig.CrafterIngotsWanted - BotCrafting.Have(bot, spec, g), gold,
                    BotConfig.VendorSearchRange * ToolSearchFactor, out var offer
                ))
            {
                offers.Add((g, offer));
                gold -= (long)offer.Units * offer.Price;
            }
        }

        return EnqueueBuying(brain, bot, plan, spec, state, banker, offers, true);
    }

    // The trips to buy what was found, after a stop at the bank for the gold the pack is short of: a shop
    // takes only what a customer carries (a player's purchase of less than 2000 gold is the same).
    private static bool EnqueueBuying(
        BotBrain brain, PlayerMobile bot, Queue<BotStep> plan, CraftSpec spec, BotCrafterState state, Banker banker,
        List<(int Group, BotTrade.Offer Offer)> offers, bool practice
    )
    {
        if (offers.Count == 0)
        {
            return false;
        }

        var keep = brain.Profile.GoldReserve / 4;
        var needs = keep;

        foreach (var (_, offer) in offers)
        {
            needs += offer.Units * offer.Price;
        }

        if (banker != null && BotEconomy.PackGold(bot) < needs)
        {
            plan.Enqueue(BotStep.WalkTo("going to the bank for gold", bot.Map, banker, BotConfig.ShopRange).Spread(SpotKind.Npc));
            plan.Enqueue(BotStep.Do("withdrawing gold", b => BotEconomy.WithdrawAt(b, banker, needs - BotEconomy.PackGold(b))));
        }

        foreach (var (group, offer) in offers)
        {
            BotTrade.Claim(bot, offer);
            var name = offer.Type.Name.ToLowerInvariant();
            plan.Enqueue(BotStep.WalkTo($"heading to buy {name}", bot.Map, offer.Vendor, BotConfig.ShopRange).Spread(SpotKind.Npc));
            plan.Enqueue(BotStep.Do($"buying {name}", b => BuyOffer(brain, b, spec, state, group, offer, keep, practice)));
        }

        return true;
    }

    private static void BuyOffer(
        BotBrain brain, PlayerMobile bot, CraftSpec spec, BotCrafterState state, int group, BotTrade.Offer offer, int keep, bool practice
    )
    {
        var gold = BotEconomy.PackGold(bot);
        var amount = BotConfig.CrafterIngotsWanted - BotCrafting.Have(bot, spec, group);

        if (practice)
        {
            amount = Math.Min(amount, BotCrafting.PractiseGoldLeft(brain.Profile) / offer.Price);
        }

        // What others are on their way for stays on the shelf.
        amount = Math.Min(Math.Min(amount, BotTrade.CarryRoom(bot, offer.Type)), BotTrade.FreeStock(offer.Vendor, offer.Type, bot));
        BotTrade.Unclaim(bot, offer.Type);

        var bought = amount > 0 ? BotEconomy.BuyFromNpcVendor(bot, offer.Vendor, offer.Type, amount, keep) : 0;
        var spent = gold - BotEconomy.PackGold(bot);

        BotStats.AddCrafter(spec.Id, BotStats.CrafterStat.GoldOut, spent);
        BotStats.AddCrafter(spec.Id, practice ? BotStats.CrafterStat.GoldPractice : BotStats.CrafterStat.GoldMaterials, spent);
        BotStats.AddCrafter(spec.Id, BotStats.CrafterStat.BuyTrips);

        if (practice)
        {
            BotCrafting.SpendPractiseGold(brain.Profile, spent);
        }

        if (bought == 0)
        {
            BotStats.AddCrafter(spec.Id, BotStats.CrafterStat.EmptyTrips);
            state.MaterialShortageUntil = Core.TickCount + ShortageMs;
            return;
        }

        state.Paid[group] = practice ? 0 : offer.Price;
    }

    // What a full load of the materials it buys to earn with costs: kept in the pack when it banks its
    // takings, beside the usual gold. 0 for every other job.
    private static int NextLoadCost(BotBrain brain, PlayerMobile bot)
    {
        if (!BotCrafting.IsCrafter(brain.Profile) || brain.Crafter is not { Market: { } market } state)
        {
            return 0;
        }

        var spec = BotCrafting.SpecOf(brain.Profile);
        var cost = 0;

        for (var g = 0; g < spec.Materials.Length; g++)
        {
            if (BotCrafting.GroupPays(bot, spec, state, g))
            {
                cost += BotConfig.CrafterIngotsWanted * market.Asks(spec.Materials[g]);
            }
        }

        return cost;
    }

    // How much further than vendorSearchRange a crafter looks before it goes as far as maxWorkDistance.
    private const int ToolSearchFactor = 4;

    /// <summary>
    /// The nearest NPC with one of <paramref name="types"/> in stock (index into types, or -1):
    /// within vendorSearchRange of home, else four times that, else as far as any trip from home
    /// (maxWorkDistance), as for outfit pieces. Some tools have a single trade selling them
    /// (fletcher's tools: Bowyers only).
    /// Only shops the road joins to home count (BotRoads.Joined): never one on an island.
    /// </summary>
    private static int FindSupplier(BotBrain brain, PlayerMobile bot, Type[] types, out BaseVendor vendor)
    {
        var range = BotConfig.VendorSearchRange;

        // Only a shop it can reach by road from home: fast travel would otherwise cross the sea.
        var map = bot.Map;
        var home = brain.Home;
        Predicate<Mobile> skip = v => brain.IsTargetBlocked(v) || !BotRoads.Joined(map, home, v.Location);
        var index = BotEconomy.FindVendorSellingFirst(bot, brain.Home, range, types, out vendor, skip);

        if (index < 0)
        {
            index = BotEconomy.FindVendorSellingFirst(bot, brain.Home, range * ToolSearchFactor, types, out vendor, skip);
        }

        if (index < 0 && BotConfig.MaxWorkDistance > range * ToolSearchFactor)
        {
            index = BotEconomy.FindVendorSellingFirst(bot, brain.Home, BotConfig.MaxWorkDistance, types, out vendor, skip);
        }

        return index;
    }

    /// <summary>
    /// Buys the first of <paramref name="types"/> an NPC sells (one item: a tool), near home first,
    /// else up to <see cref="ToolSearchFactor"/> times further; paid from pack and bank down to a
    /// quarter of the gold reserve. False if no NPC sells any; it then waits ten minutes before
    /// searching again.
    /// </summary>
    private static bool PlanBuyFirst(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan, CraftSpec spec, Type[] types, string what)
    {
        var state = brain.Crafter ??= new BotCrafterState();

        if (Core.TickCount - state.ToolSearchUntil < 0)
        {
            return false;
        }

        var index = FindSupplier(brain, bot, types, out var vendor);

        if (index < 0)
        {
            state.ToolSearchUntil = Core.TickCount + 10 * 60 * 1000L;
            return false;
        }

        var type = types[index];
        var reserve = brain.Profile.GoldReserve / 4;

        plan.Enqueue(BotStep.WalkTo($"heading to buy {what}", bot.Map, vendor, BotConfig.ShopRange).Spread(SpotKind.Npc));
        plan.Enqueue(BotStep.Do($"buying {what}", b =>
        {
            if (BotEconomy.BuyOneFromNpcVendor(b, vendor, type, reserve, out var price) != null)
            {
                BotStats.AddCrafter(spec.Id, BotStats.CrafterStat.ToolsBought);
                BotStats.AddCrafter(spec.Id, BotStats.CrafterStat.GoldOut, price);
            }
            else
            {
                // Sold out, or too poor (revived with an empty pack, say): not every think.
                state.ToolSearchUntil = Core.TickCount + 10 * 60 * 1000L;
            }
        }));

        return true;
    }

    /// <summary>A smith or tinker short of ingots: smelt the ore it carries, or mine some. False if it cannot.</summary>
    private static bool PlanGatherOre(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        if (bot.Backpack.GetAmount(typeof(IronOre)) >= 12)
        {
            return PlanSmelt(brain, bot, plan);
        }

        if (!FindWaypoint(brain, bot, "Mine", out _, out var allBlocked))
        {
            if (!allBlocked)
            {
                WarnOnce(brain, "no ingots for sale in reach and no Mine waypoint in range to mine its own - use [BotAddWaypoint Mine");
            }

            return false;
        }

        return PlanMining(brain, bot, plan, 6);
    }

    /// <summary>
    /// Where a crafter works: a smith at a forge with an anvil, as a player must (Forge waypoints
    /// need only a forge, so it passes over those without an anvil in reach), joined to its home by
    /// road, within maxWorkDistance, else up to <see cref="BotForges.FarForgeFactor"/> times that; the
    /// others next to the nearest NPC of their trade, else at a Hangout waypoint, else at their own
    /// house. Plans the walk there. False (nothing planned) if a smith has no forge.
    /// </summary>
    private static bool PlanWorkplace(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan, CraftSpec spec, out Point3D site)
    {
        var map = bot.Map;

        if (spec.Id == CrafterSpeciality.Blacksmith)
        {
            // Across the sea the walk would never get there (Skara Brae to Britain): such a forge counts as
            // missing.
            var home = brain.Home;
            Predicate<Point3D> unsuitable = p =>
                !BotForges.HasForgeAndAnvilNear(map, p, BotForges.WaypointRange) || !BotRoads.Joined(map, home, p);
            Predicate<Point3D> unsuitableFar = p =>
                BotEconomy.Distance(home, p) <= BotConfig.MaxWorkDistance ||
                !BotForges.HasForgeAndAnvilNear(map, p, BotForges.WaypointRange) || !BotRoads.Joined(map, home, p);

            if (!FindWaypoint(brain, bot, "Forge", unsuitable, out site, out var allBlocked) &&
                (allBlocked || !FindWaypoint(
                    brain, bot, "Forge", unsuitableFar, out site, out allBlocked, BotConfig.MaxWorkDistance * BotForges.FarForgeFactor
                )))
            {
                if (!allBlocked)
                {
                    WarnOnce(brain, $"no Forge waypoint with an anvil in reach on {map?.Name} (none joined to home by road within {BotConfig.MaxWorkDistance * BotForges.FarForgeFactor} tiles) - run [BotAutoWaypoints, or [BotAddWaypoint Forge next to a forge and anvil; [BotOutfit smiths lists such smiths");
                }

                return false;
            }

            plan.Enqueue(BotStep.WalkTo("walking to the forge", map, site, BotForges.WaypointRange).Spread(SpotKind.ForgeAndAnvil));
            return true;
        }

        if (FindTradeVendor(brain, bot, spec) is { } shop)
        {
            site = shop.Location;
            plan.Enqueue(BotStep.WalkTo($"walking to the {shop.GetType().Name.ToLowerInvariant()}'s shop to work", map, shop, 4).Spread(SpotKind.Npc));
            return true;
        }

        if (FindWaypoint(brain, bot, "Hangout", out site, out _))
        {
            plan.Enqueue(BotStep.WalkTo("finding a quiet spot to work", map, site, 2).Spread(SpotKind.Hangout));
            return true;
        }

        var house = Multis.BaseHouse.GetHouses(bot) is { Count: > 0 } houses ? houses[0] : null;

        if (house?.Sign is { Deleted: false } sign && sign.Map == map)
        {
            site = sign.Location;
            plan.Enqueue(BotStep.WalkTo("going home to work", map, site, 3).Spread(SpotKind.Home));
            return true;
        }

        site = brain.Home;
        plan.Enqueue(BotStep.WalkTo("going home to work", map, site, 3).Spread(SpotKind.Home));
        return true;
    }

    /// <summary>The nearest NPC of the crafter's trade near home that this bot has not given up on, or null.</summary>
    private static BaseVendor FindTradeVendor(BotBrain brain, PlayerMobile bot, CraftSpec spec)
    {
        BaseVendor best = null;
        var bestDist = int.MaxValue;
        var from = BotDungeons.MeasureFrom(bot);

        foreach (var v in bot.Map.GetMobilesInRange<BaseVendor>(brain.Home, BotConfig.VendorSearchRange))
        {
            if (v.Deleted || brain.IsTargetBlocked(v) || Array.IndexOf(spec.TradeVendors, v.GetType()) < 0)
            {
                continue;
            }

            var d = BotEconomy.CrowdedDistance(bot.Map, from, v.Location);

            if (d < bestDist)
            {
                best = v;
                bestDist = d;
            }
        }

        return best;
    }

    /// <summary>
    /// A crafter's sell trip: PlanSellTrip to the NPC that pays most for the load, less the walk
    /// (BotTrade.FindBuyer), counting the gold per speciality and noting what went unsold
    /// (BotCrafting.NoteSellResult), so it stops making that. <paramref name="full"/>: its pack is full,
    /// so any buyer in reach will do.
    /// </summary>
    private static bool PlanCrafterSellTrip(
        BotBrain brain, PlayerMobile bot, Queue<BotStep> plan, CraftSpec spec, Func<Item, bool> filter, bool full = false
    )
    {
        // Goods an add-on holds back are not offered, so they never count as unsold.
        filter = NotHeld(brain, filter);

        BaseVendor buyer = null;

        if (brain.Crafter is { Market: { } market } state)
        {
            buyer = BotTrade.FindBuyer(brain, bot, state, filter, full);

            if (buyer == null)
            {
                return false;
            }
        }
        else
        {
            market = null;
        }

        var offered = new HashSet<Type>();

        foreach (var item in bot.Backpack.Items)
        {
            if (filter(item))
            {
                offered.Add(item.GetType());
            }
        }

        return PlanSellTrip(brain, bot, plan, filter, (b, gold, visited) =>
        {
            BotStats.AddCrafter(spec.Id, BotStats.CrafterStat.GoldIn, gold);

            // What this NPC does not buy may still sell elsewhere, and only goods no other NPC in
            // reach buys count as unsold.
            BotCrafting.NoteSellResult(brain, b, spec, filter, offered, t => market?.AnotherBuys(t, visited) ?? BotEconomy.FindVendorBuying(
                b, brain.Home, BotConfig.VendorSearchRange, item => item.GetType() == t,
                m => m == visited || brain.IsTargetBlocked(m)
            ) != null);
        }, buyer);
    }

    // =================================================================================
    //  CHOPPING (carpenters and bowyers short of boards)
    // =================================================================================

    private const int SoundChop = 0x13E; // Lumberjacking's own effect sound
    private const int AnimChop = 13;     // Lumberjacking's own effect action

    /// <summary>
    /// Walks to a Tree waypoint and chops for <paramref name="cycles"/> rounds with a real axe the
    /// bot owns, held in its hands as lumberjacking requires (one is bought first if it has none).
    /// The wood is simulated like mining: logs by Lumberjacking skill. The axe wears as the real
    /// lumberjacking code wears it. False if there is no Tree waypoint or no axe to be had.
    /// </summary>
    private static bool PlanChopping(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan, int cycles)
    {
        if (!FindTree(brain, bot, out var tree, out var allBlocked))
        {
            if (!allBlocked)
            {
                WarnOnce(brain, "no Tree waypoint in range - run [BotAutoWaypoints trees, or [BotAddWaypoint Tree");
            }

            return false;
        }

        if (BotCrafting.FindAxe(bot) == null)
        {
            return PlanBuyFirst(brain, bot, plan, BotCrafting.SpecOf(brain.Profile), BotCrafting.AxeTypes, "an axe");
        }

        plan.Enqueue(BotStep.WalkTo("walking to the trees", bot.Map, tree, 2).Spread(SpotKind.Tree));

        for (var i = 0; i < cycles; i++)
        {
            var chop = BotStep.Work(
                "chopping wood",
                BotConfig.WorkCycleSeconds * 1000,
                b =>
                {
                    b.Animate(AnimChop, 5, 1, true, false, 0);
                    b.PlaySound(SoundChop);
                },
                b =>
                {
                    var axe = BotCrafting.FindAxe(b);

                    // Lumberjacking needs the axe in hand ("The axe must be equipped...").
                    if (axe == null || !BotCrafting.Hold(b, axe))
                    {
                        return;
                    }

                    // A real skill check for gain, as Lumberjacking's own for ordinary logs (0-100, with
                    // the anti-macro limits); the yield stays as below.
                    b.CheckSkill(SkillName.Lumberjacking, 0.0, 100.0);

                    var skill = b.Skills[SkillName.Lumberjacking].Base;
                    var amount = 2 + Utility.Random(3) + (skill >= 70.0 ? 2 : 0);
                    BotEconomy.GiveItem(b, new Log(amount));

                    // HarvestSystem: a tool wears only if it counts its uses.
                    if (axe is IUsesRemaining uses)
                    {
                        uses.ShowUsesRemaining = true;

                        if (uses.UsesRemaining > 0)
                        {
                            uses.UsesRemaining--;
                        }

                        if (uses.UsesRemaining < 1)
                        {
                            axe.Delete();
                        }
                    }
                }
            );
            chop.Tool = "Hatchet";
            chop.RealTool = BotCrafting.FindAxe;
            plan.Enqueue(chop);
        }

        return true;
    }

    /// <summary>
    /// A Tree waypoint the road network joins to home, by a guarded town (BotWaypoints.NearGuards):
    /// a bot chops with no thought of monsters, so never out in the wild, and never on an island
    /// it would only reach by fast travel. [BotCheckWaypoints flags the others.
    /// </summary>
    private static bool FindTree(BotBrain brain, PlayerMobile bot, out Point3D tree, out bool allBlocked)
    {
        var map = bot.Map;
        var home = brain.Home;

        return FindWaypoint(
            brain, bot, "Tree", p => !BotRoads.Joined(map, home, p) || !BotWaypoints.NearGuards(map, p, out _),
            out tree, out allBlocked
        );
    }

    /// <summary>Could it gather its own material: a usable Tree waypoint (carpenters, bowyers) or Mine waypoint (smiths, tinkers)?</summary>
    private static bool CanGatherOwn(BotBrain brain, PlayerMobile bot, CraftSpec spec) =>
        spec.Chops && FindTree(brain, bot, out _, out _) || spec.Mines && FindWaypoint(brain, bot, "Mine", out _, out _);

    // =================================================================================
    //  MERCHANT
    // =================================================================================

    private static void PlanMerchant(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        var profile = brain.Profile;

        // 1. A pack full of bought goods: sell the surplus to an NPC vendor to raise cash.
        if (CountGoods(bot) >= 20 && PlanSellTrip(brain, bot, plan, IsTradeGood))
        {
            return;
        }

        // 2. Money to spend: browse a few player shops.
        var browsing = BotEconomy.PackGold(bot) + Banker.GetBalance(bot) > BotEconomy.Keeps(bot, profile.GoldReserve) &&
                       PlanShopping(brain, bot, plan, 3);

        // 3. Then hang around town for a while before the next round.
        PlanHangout(brain, bot, plan, 45, 150);

        if (!browsing)
        {
            WarnOnce(brain, "no player vendors nearby (or no money) - idling");
        }
    }

    private static bool IsTradeGood(Item item) => item is BaseWeapon or BaseArmor or BaseJewel;

    private static int CountGoods(PlayerMobile bot)
    {
        var n = 0;

        foreach (var item in bot.Backpack.Items)
        {
            if (IsTradeGood(item))
            {
                n++;
            }
        }

        return n;
    }

    // =================================================================================
    //  ADVENTURER
    // =================================================================================

    /// <summary>A dungeon trip. A <paramref name="caster"/> (mage) casts instead of swinging and
    /// uses up a couple of reagents each round, which PlanBuyReagents restocks.</summary>
    private static void PlanAdventurer(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan, bool caster)
    {
        // 1. Carrying gems from the last trip: sell them (and bank the gold).
        if (CountOf(bot, IsGem) >= 4 && PlanSellTrip(brain, bot, plan, IsGem))
        {
            return;
        }

        // 2. Go "hunting" at a dungeon waypoint whose rated spawn the bot can take (BotDungeons);
        // else one with no hostile spawn found (not rated: unknown, not safe); else the least
        // dangerous rated one.
        // A goal of an add-on's may send it to another one, for this trip only.
        Point3D dungeon;
        bool found;
        var allBlocked = false;

        if (BotAddons.ChooseDungeon(brain, bot) is { } goal)
        {
            found = true;

            if (BotConfig.SpotSpread || !BotPopulator.TryFindSpot(bot.Map, goal.X, goal.Y, goal.Z, 2, out dungeon))
            {
                dungeon = goal;
            }
        }
        else
        {
            found = FindWaypoint(brain, bot, "Dungeon", BotDungeons.NoFitFor(bot, bot.Map), out dungeon, out allBlocked);
        }

        if (!found)
        {
            found = FindWaypoint(brain, bot, "Dungeon", BotDungeons.IsRated(bot.Map), out dungeon, out var unratedBlocked);
            allBlocked |= unratedBlocked;

            if (found)
            {
                brain.Watch?.Add("no rated dungeon in range fits it: an unrated one");
            }
        }

        if (!found)
        {
            if (!allBlocked && BotDungeons.TryLeastDangerous(brain, bot, out dungeon, out var ratio))
            {
                brain.Watch?.Add($"no dungeon in range rates below huntMaxDanger for it: the least dangerous ({ratio:F2})");
            }
            else
            {
                allBlocked = BotWaypoints.TryFind("Dungeon", bot.Map, brain.Home, null, null, out _);

                if (!allBlocked)
                {
                    WarnOnce(brain, "no Dungeon waypoint in range - use [BotAddWaypoint Dungeon");
                }

                PlanSocialite(brain, bot, plan);
                return;
            }
        }

        var site = BotDungeons.SiteNear(bot.Map, dungeon);

        if (site != null)
        {
            brain.DungeonNote = BotDungeons.Describe(bot, site);
            brain.Watch?.Add($"chose {brain.DungeonNote}");
        }

        // Already inside the dungeon it chose (its last plan ended in there): it hunts on from
        // there, at a spot of its own around the landing point, instead of leaving to come back in.
        if (site != null && BotDungeons.IsInside(site, bot.Map, bot.Location))
        {
            if (BotConfig.SpotSpread)
            {
                var spread = BotStep.WalkTo("finding a spot in the dungeon", site.InsideMap, site.Inside, 2).Spread(SpotKind.Dungeon);
                spread.OnlyWithin = BotDungeons.SpawnRange;
                plan.Enqueue(spread);
            }
        }
        else
        {
            plan.Enqueue(BotStep.WalkTo("travelling to the dungeon", bot.Map, dungeon, 2).Spread(SpotKind.Dungeon));
        }

        // Through the entrance to where the spawn is; the cycles below then run (and hunt) there.
        if (site?.HasInside == true && !BotDungeons.IsInside(site, bot.Map, bot.Location))
        {
            plan.Enqueue(BotStep.WalkToGate("walking into the dungeon", site));
            plan.Enqueue(BotStep.Do("entering the dungeon", b => BotDungeons.Enter(b, site)));

            // Every bot lands on the teleporter's one destination tile: step off it to a spot of
            // its own, as a player would. Only once inside: a bot the gate did not take stays put.
            if (BotConfig.SpotSpread)
            {
                var spread = BotStep.WalkTo("finding a spot in the dungeon", site.InsideMap, site.Inside, 2).Spread(SpotKind.Dungeon);
                spread.OnlyWithin = DungeonLandingTiles;
                plan.Enqueue(spread);
            }
        }

        for (var i = 0; i < BotConfig.AdventurerCyclesPerTrip; i++)
        {
            // A cycle in which a hunt could have started (a player character watched and a
            // creature fit to hunt was in range) pays no simulated loot: what the bot gets then,
            // it gets from the real creatures it fights (BotFight). Any other cycle pays as usual.
            var couldHunt = false;
            var scanned = false;
            var scan = new HuntScan();

            plan.Enqueue(BotStep.Work(
                caster ? "casting at monsters in the dungeon" : "fighting monsters in the dungeon",
                BotConfig.WorkCycleSeconds * 1000,
                b =>
                {
                    if (BotConfig.WatchedHunting && BotBrain.PlayerCharacterSees(b.Map, b.Location))
                    {
                        scanned = true;
                        scan = new HuntScan();

                        var huntBrain = BotManager.GetBrain(b);
                        var anchor = site?.HasInside == true && b.Map == site.InsideMap && b.InRange(site.Inside, BotDungeons.SpawnRange)
                            ? site.Inside
                            : dungeon;

                        if (BotFight.FindHuntTarget(b, anchor, huntBrain, ref scan) is { } prey)
                        {
                            couldHunt = true;

                            if (huntBrain?.StartHunt(b, prey, anchor) == true)
                            {
                                return;
                            }
                        }
                        else
                        {
                            // Swinging at air in front of a player: pass the time like one instead.
                            huntBrain?.IdleNow(b);
                            return;
                        }
                    }

                    b.Animate(caster ? AnimCast : AnimSwing, caster ? 7 : 5, 1, true, false, 0);
                    b.PlaySound(caster ? SoundSpell : SoundSwing);
                },
                b =>
                {
                    if (scanned)
                    {
                        HuntReason(b, scan, couldHunt);
                    }

                    BotAddons.DungeonRound(BotManager.GetBrain(b), b, scanned);

                    if (couldHunt)
                    {
                        BotStats.Add(BotStat.WatchedCycleNoLoot);
                        return;
                    }

                    if (caster)
                    {
                        UseReagents(b, 2);
                    }

                    // Loot for the round. Gold is the economy faucet; tune it in BotConfig.
                    var gold = BotEconomy.Scale(Utility.RandomMinMax(BotConfig.AdventurerGoldMin, BotConfig.AdventurerGoldMax));
                    BotStats.Add(BotStat.GoldLoot, gold);
                    BotEconomy.GiveGold(b, gold);

                    if (Utility.Random(100) < 15)
                    {
                        BotEconomy.GiveItem(b, Utility.RandomBool() ? new Citrine() : new Amber());
                    }
                }
            ));
        }

        if (site?.HasInside == true)
        {
            if (site.ExitGate != Point3D.Zero)
            {
                plan.Enqueue(BotStep.WalkTo("walking out of the dungeon", site.InsideMap, site.ExitGate, 1));
            }

            plan.Enqueue(BotStep.Do("leaving the dungeon", b => BotDungeons.Leave(b, site)));
        }

        // Head home afterwards so the next plan starts in town (sell, shop, bank).
        plan.Enqueue(BotStep.WalkTo("heading back to town", bot.Map, brain.Home, 4).Spread(SpotKind.Home));
    }

    // =================================================================================
    //  MAGE (an adventurer that casts, and keeps itself in reagents)
    // =================================================================================

    private static readonly Type[] Reagents =
    {
        typeof(BlackPearl), typeof(Bloodmoss), typeof(Garlic), typeof(Ginseng),
        typeof(MandrakeRoot), typeof(Nightshade), typeof(SpidersSilk), typeof(SulfurousAsh)
    };

    /// <summary>
    /// If any reagent is below a quarter of BotConfig.MageReagentsWanted, walk to an NPC shop
    /// that sells reagents and top them all up. Returns false (go hunting instead) when nothing
    /// is needed or no shop is in range; a failed trip backs off for ten minutes.
    /// </summary>
    private static bool PlanBuyReagents(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        var wanted = BotConfig.MageReagentsWanted;

        if (wanted <= 0 || Core.TickCount - brain.ReagentShortageUntil < 0)
        {
            return false;
        }

        var low = false;

        foreach (var type in Reagents)
        {
            if (bot.Backpack.GetAmount(type) < wanted / 4)
            {
                low = true;
                break;
            }
        }

        if (!low)
        {
            return false;
        }

        var vendor = BotEconomy.FindVendorSelling(bot, brain.Home, BotConfig.VendorSearchRange, typeof(BlackPearl), brain.IsTargetBlocked);

        if (vendor == null)
        {
            // Every reagent vendor is one this bot recently failed to reach: try again after the block.
            if (BotEconomy.FindVendorSelling(bot, brain.Home, BotConfig.VendorSearchRange, typeof(BlackPearl)) != null)
            {
                return false;
            }

            brain.ReagentShortageUntil = Core.TickCount + 10 * 60 * 1000L;
            WarnOnce(brain, "no NPC vendor selling reagents near home");
            return false;
        }

        var keep = brain.Profile.GoldReserve / 4;

        plan.Enqueue(BotStep.WalkTo("heading to the mage shop for reagents", bot.Map, vendor, BotConfig.ShopRange).Spread(SpotKind.Npc));
        plan.Enqueue(BotStep.Do("buying reagents", b =>
        {
            var bought = 0;

            foreach (var type in Reagents)
            {
                var need = wanted - b.Backpack.GetAmount(type);

                if (need > 0)
                {
                    bought += BotEconomy.BuyFromNpcVendor(b, vendor, type, need, keep);
                }
            }

            if (bought == 0)
            {
                // Out of stock or out of money: hunt for a while before trying again.
                brain.ReagentShortageUntil = Core.TickCount + 10 * 60 * 1000L;
            }
        }));
        return true;
    }

    /// <summary>
    /// The end of a dungeon cycle a player character watched: why it hunted or not, in the bot's
    /// [BotWatch log, and with huntLog in the server log.
    /// </summary>
    private static void HuntReason(PlayerMobile bot, in HuntScan scan, bool couldHunt)
    {
        var brain = BotManager.GetBrain(bot);

        if (brain?.Watch == null && !BotConfig.HuntLog)
        {
            return;
        }

        var reason = scan.Describe(bot);
        var pays = couldHunt ? "no simulated loot" : "simulated loot paid";
        brain?.Watch?.Add($"{reason}; {pays}");

        if (BotConfig.HuntLog)
        {
            logger.Information("Shardfolk hunt: {Bot} at {Location} {Map}: {Reason}; {Pays}", bot.Name, bot.Location, bot.Map, reason, pays);
        }
    }

    /// <summary>
    /// An adventurer or mage with Healing keeps BotConfig.BandagesWanted bandages for its fights
    /// (BotFight bandages itself with them): below a quarter of that, walk to an NPC selling them
    /// and buy back up. Returns false when none are needed or no shop is in range; a failed trip
    /// backs off for ten minutes.
    /// </summary>
    private static bool PlanBuyBandages(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        var wanted = BotConfig.BandagesWanted;

        if (wanted <= 0 || !BotConfig.SelfDefence || bot.Skills.Healing.Value < BotCombat.BandageSkill ||
            Core.TickCount - brain.BandageShortageUntil < 0 || bot.Backpack.GetAmount(typeof(Bandage)) >= wanted / 4)
        {
            return false;
        }

        var vendor = BotEconomy.FindVendorSelling(bot, brain.Home, BotConfig.VendorSearchRange, typeof(Bandage), brain.IsTargetBlocked);

        if (vendor == null)
        {
            // Every bandage seller is one this bot recently failed to reach: try again after the block.
            if (BotEconomy.FindVendorSelling(bot, brain.Home, BotConfig.VendorSearchRange, typeof(Bandage)) != null)
            {
                return false;
            }

            brain.BandageShortageUntil = Core.TickCount + 10 * 60 * 1000L;
            WarnOnce(brain, "no NPC vendor selling bandages near home");
            return false;
        }

        var keep = brain.Profile.GoldReserve / 4;

        plan.Enqueue(BotStep.WalkTo("heading to the healer for bandages", bot.Map, vendor, BotConfig.ShopRange).Spread(SpotKind.Npc));
        plan.Enqueue(BotStep.Do("buying bandages", b =>
        {
            var need = wanted - b.Backpack.GetAmount(typeof(Bandage));

            if (need <= 0 || BotEconomy.BuyFromNpcVendor(b, vendor, typeof(Bandage), need, keep) == 0)
            {
                // Out of stock or out of money: hunt for a while before trying again.
                brain.BandageShortageUntil = Core.TickCount + 10 * 60 * 1000L;
            }
        }));
        return true;
    }

    /// <summary>Uses up one each of <paramref name="kinds"/> randomly chosen reagents the bot has.</summary>
    private static void UseReagents(PlayerMobile bot, int kinds)
    {
        for (var i = 0; i < kinds; i++)
        {
            var type = Reagents[Utility.Random(Reagents.Length)];
            bot.Backpack?.ConsumeTotal(type, 1);
        }
    }

    private static bool IsGem(Item item) => item is Citrine or Amber;

    private static int CountOf(PlayerMobile bot, Func<Item, bool> filter)
    {
        var n = 0;

        foreach (var item in bot.Backpack.Items)
        {
            if (filter(item))
            {
                n += item.Amount;
            }
        }

        return n;
    }

    // =================================================================================
    //  BUILDER
    // =================================================================================

    private static void PlanBuilder(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        if (!PlanHouse(brain, bot, plan))
        {
            PlanSocialite(brain, bot, plan);
        }
    }

    /// <summary>A builder with no house yet works towards one of its own (<see cref="PlanHouse"/>); null for any other bot.</summary>
    internal static BotGoal? HouseGoal(BotBrain brain)
    {
        if (!string.Equals(brain.Profile.Job, "builder", StringComparison.OrdinalIgnoreCase) || brain.Body is not { Deleted: false } bot ||
            Multis.BaseHouse.HasHouse(bot))
        {
            return null;
        }

        var progress = bot.Backpack?.FindItemByType<HouseDeed>() != null
            ? "a house, has the deed and looks for a plot"
            : $"a house, {(long)BotEconomy.PackGold(bot) + Banker.GetBalance(bot)} of {BotConfig.HouseDeedCost} gp for the deed";

        return new BotGoal(BotGoalKind.House, "a house of my own", progress);
    }

    /// <summary>A builder's next step to a house of its own. False (nothing planned): it has one, or cannot get on with it now.</summary>
    private static bool PlanHouse(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        if (Multis.BaseHouse.HasHouse(bot))
        {
            return false;
        }

        // 1. No deed yet: pay for one once there is enough money.
        var deed = bot.Backpack.FindItemByType<HouseDeed>();
        var total = BotEconomy.PackGold(bot) + Banker.GetBalance(bot);

        if (deed == null)
        {
            if (total < BotConfig.HouseDeedCost)
            {
                return false;
            }

            plan.Enqueue(BotStep.Do("buying a house deed", b => BotEconomy.TryBuyHouseDeed(b, BotConfig.HouseDeedCost)));
            return true;
        }

        // A walk to a goal the bot just gave up on is refused at once: no trip, so it must not count as one.
        if (BotWaypoints.ClaimedBuildSite(bot.Serial.Value) is { } claimed && brain.IsGoalBlocked(bot.Map, claimed))
        {
            return false;
        }

        // 2. Have a deed: go and place it on a reserved plot.
        if (!BotManager.TryReserveBuildSite(bot, out var site))
        {
            WarnOnce(brain, "no free build site near enough (buildSiteMaxTiles) - use [BotAddWaypoint BuildSite <label>");
            return false;
        }

        plan.Enqueue(BotStep.WalkTo("going to look at a plot of land", bot.Map, site, 2));
        plan.Enqueue(BotStep.Do("building a house", b =>
        {
            if (BotEconomy.TryPlaceHouse(b, site))
            {
                BotWaypoints.BuildSiteUsed(b.Serial.Value, b.Name);
            }
            else if (!Multis.BaseHouse.HasHouse(b) && b.Backpack?.FindItemByType<HouseDeed>() != null)
            {
                BotWaypoints.BuildSiteRefused(b.Serial.Value, b.Name);
            }
            else
            {
                // Nothing wrong with the plot: the deed is gone, or it got a house some other way.
                BotWaypoints.ReleaseBuildSite(b.Serial.Value);
            }
        }));
        return true;
    }

    // =================================================================================
    //  SOCIALITE
    // =================================================================================

    private static void PlanSocialite(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan) =>
        PlanHangout(brain, bot, plan, 20, 90);

    /// <summary>Go to a Hangout waypoint (or a random spot near home) and stand around.</summary>
    private static void PlanHangout(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan, int minSeconds, int maxSeconds)
    {
        var kind = SpotKind.Hangout;

        if (!FindWaypoint(brain, bot, "Hangout", out var spot, out _))
        {
            kind = SpotKind.Stroll;

            if (!TryPickStrollSpot(brain, bot, out spot) && !BotPopulator.TryFindNearestSpot(bot.Map, brain.Home, 3, out spot, bot))
            {
                spot = brain.Home;
            }
        }

        plan.Enqueue(BotStep.WalkTo("strolling around town", bot.Map, spot, 2).Spread(kind));
        var seconds = Math.Max(1, BotAddons.Tune(brain, BotKnob.HangoutSeconds, Utility.RandomMinMax(minSeconds, maxSeconds)));
        var chat = BotStep.Wait("chatting and watching the world go by", (int)Math.Min(seconds * 1000, int.MaxValue));
        chat.Social = true;
        plan.Enqueue(chat);
    }

    /// <summary>
    /// A random spot within 10 tiles of home to stroll to: standable, on about home's level
    /// (not a roof or a cellar), not blocked for this bot, and reachable from home on foot.
    /// With <paramref name="needFreeTile"/> (a full hangout's fallback), the spot must also have a
    /// stroll tile no other bot has claimed, and when the random tries find none, the nearest such
    /// spot to home is searched for, so a crowd at nearby hangouts never leaves the bot without one.
    /// </summary>
    internal static bool TryPickStrollSpot(BotBrain brain, PlayerMobile bot, out Point3D spot, bool needFreeTile = false)
    {
        var map = bot.Map;
        var home = brain.Home;

        // Home's coordinates only mean something on home's facet.
        var checkPath = brain.Profile.HomeMap.Equals(map.Name, StringComparison.OrdinalIgnoreCase);
        var serial = brain.Profile.Serial;

        for (var i = 0; i < 5; i++)
        {
            var x = home.X + Utility.RandomMinMax(-StrollTiles, StrollTiles);
            var y = home.Y + Utility.RandomMinMax(-StrollTiles, StrollTiles);

            if (!BotPopulator.TryFindSpot(map, x, y, home.Z, 1, out spot) || Math.Abs(spot.Z - home.Z) > 10 ||
                brain.IsGoalBlocked(map, spot) ||
                needFreeTile && !BotSpots.HasFreeTile(map, spot, SpotKind.Stroll, serial, bot) ||
                checkPath && !ReachableFromHome(bot, map, home, spot))
            {
                continue;
            }

            return true;
        }

        if (needFreeTile && TryNearestFreeStrollSpot(brain, bot, checkPath, out spot))
        {
            return true;
        }

        spot = default;
        return false;
    }

    // How far from home a stroll goes, and how many candidates the nearest-free search may test
    // with the pathfinder: the search runs only when a hangout is full, and each test is an A* call.
    private const int StrollTiles = 10;
    private const int StrollPathTests = 4;

    /// <summary>
    /// The free stroll spot nearest home, ring by ring out to <see cref="StrollTiles"/>: a tile on
    /// home's level, not blocked for this bot, that no other bot has claimed and no mobile stands
    /// on, and reachable from home. Only the first few such tiles are tested for a path.
    /// </summary>
    private static bool TryNearestFreeStrollSpot(BotBrain brain, PlayerMobile bot, bool checkPath, out Point3D spot)
    {
        var map = bot.Map;
        var home = brain.Home;
        var serial = brain.Profile.Serial;
        var pathTests = 0;

        for (var r = 0; r <= StrollTiles; r++)
        {
            for (var dx = -r; dx <= r; dx++)
            {
                for (var dy = -r; dy <= r; dy++)
                {
                    // Only the ring's edge: the inner tiles were tried at a smaller r.
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
                    {
                        continue;
                    }

                    var x = home.X + dx;
                    var y = home.Y + dy;

                    if (!map.CanSpawnMobile(x, y, home.Z - 15, home.Z + 15, false, false, out var z) ||
                        Math.Abs(z - home.Z) > 10)
                    {
                        continue;
                    }

                    var p = new Point3D(x, y, z);

                    if (brain.IsGoalBlocked(map, p) || !BotSpots.IsFree(map, p, serial, bot) ||
                        !BotSpots.HasFreeTile(map, p, SpotKind.Stroll, serial, bot))
                    {
                        continue;
                    }

                    if (checkPath && !ReachableFromHome(bot, map, home, p))
                    {
                        if (++pathTests >= StrollPathTests)
                        {
                            spot = default;
                            return false;
                        }

                        continue;
                    }

                    spot = p;
                    return true;
                }
            }
        }

        spot = default;
        return false;
    }

    // MovementPath always starts where the mobile stands, so ask the pathfinder directly for a route
    // from home. A stroll spot is within 11 tiles, inside its 38-tile search box.
    private static bool ReachableFromHome(PlayerMobile bot, Map map, Point3D home, Point3D spot)
    {
        if (Utility.InRange(home, spot, 1))
        {
            return true;
        }

        var alg = BitmapAStarAlgorithm.Instance;
        return alg.CheckCondition(bot, map, home, spot) && alg.Find(bot, map, home, spot)?.Length > 0;
    }

    /// <summary>
    /// A waypoint of <paramref name="kind"/> for this bot, skipping goals it recently failed to
    /// reach. <paramref name="allBlocked"/> is true when there are waypoints of that kind but
    /// every one is blocked for this bot.
    /// </summary>
    private static bool FindWaypoint(BotBrain brain, PlayerMobile bot, string kind, out Point3D point, out bool allBlocked) =>
        FindWaypoint(brain, bot, kind, null, out point, out allBlocked);

    /// <summary>
    /// A waypoint of <paramref name="kind"/> this bot has not recently given up on. Waypoints
    /// <paramref name="unsuitable"/> rejects (this bot can never use them) count as missing, so
    /// <paramref name="allBlocked"/> is true only when suitable ones exist but all are blocked.
    /// <paramref name="maxDistance"/>: how far from home; 0 = maxWorkDistance.
    /// </summary>
    private static bool FindWaypoint(
        BotBrain brain, PlayerMobile bot, string kind, Predicate<Point3D> unsuitable, out Point3D point, out bool allBlocked,
        int maxDistance = 0
    )
    {
        var map = bot.Map;
        var unfit = unsuitable;
        Predicate<Point3D> blocked = p => brain.IsGoalBlocked(map, p);

        // A dungeon it cannot get into is as good as missing: the next one in range takes its place, however
        // much farther (waypointSpreadTiles), or the bot would do nothing for as long as the block lasts.
        if (kind.Equals("Dungeon", StringComparison.OrdinalIgnoreCase))
        {
            unsuitable = BotDungeons.OrBlocked(brain, map, unsuitable);
            blocked = null;
        }

        // Waypoints where this bot died lately, or many bots did (BotDanger), count as missing
        // first, so a safer one is chosen; with nothing else left, the dangerous one is used.
        if (BotDanger.AvoidFor(brain, map) is { } avoid)
        {
            Predicate<Point3D> both = unsuitable == null ? avoid : p => unsuitable(p) || avoid(p);

            if (BotWaypoints.TryFind(kind, map, brain.Home, blocked, both, out point, BotConfig.SpotSpread, maxDistance))
            {
                allBlocked = false;
                return true;
            }
        }

        if (BotWaypoints.TryFind(kind, map, brain.Home, blocked, unsuitable, out point, BotConfig.SpotSpread, maxDistance))
        {
            allBlocked = false;
            return true;
        }

        allBlocked = BotWaypoints.TryFind(kind, map, brain.Home, null, unfit, out _, false, maxDistance);
        return false;
    }

    // =================================================================================
    //  SHARED HELPERS
    // =================================================================================

    /// <summary>
    /// An outfit upgrade the bot can pay for comes first (BotOutfits.PlanUpgrade), then an add-on's plan
    /// for the bot's goal (BotAddons.PlanGoal); otherwise, if a shopping trip is due and the bot has
    /// money, plan one. Returns true if it planned any.
    /// </summary>
    private static bool MaybeShop(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        if (BotOutfits.PlanUpgrade(brain, bot, plan) || BotAddons.PlanGoal(brain, bot, plan))
        {
            return true;
        }

        if (!brain.ShopDue || BotAddons.HoldsOffShopping(brain))
        {
            return false;
        }

        var money = BotEconomy.PackGold(bot) + Banker.GetBalance(bot);

        if (money <= BotEconomy.Keeps(bot, brain.Profile.GoldReserve))
        {
            return false;
        }

        brain.DelayShopping(TimeSpan.FromMinutes(Utility.RandomMinMax(4, 12)));

        return PlanShopping(brain, bot, plan, 2);
    }

    /// <summary>Visit up to <paramref name="maxShops"/> nearby player vendors and buy from the want-list.</summary>
    private static bool PlanShopping(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan, int maxShops)
    {
        var shops = new List<PlayerVendor>();

        foreach (var v in bot.Map.GetMobilesInRange<PlayerVendor>(brain.Home, BotConfig.VendorSearchRange))
        {
            if (!v.Deleted && !v.IsOwner(bot) && !brain.IsTargetBlocked(v))
            {
                shops.Add(v);
            }
        }

        if (shops.Count == 0)
        {
            return false;
        }

        for (var i = 0; i < maxShops && shops.Count > 0; i++)
        {
            var index = Utility.Random(shops.Count);
            var shop = shops[index];
            shops.RemoveAt(index);

            plan.Enqueue(BotStep.WalkTo($"browsing {shop.Name}'s shop", bot.Map, shop, BotConfig.ShopRange).Spread(SpotKind.Npc));
            plan.Enqueue(BotStep.Do("shopping", b => BotEconomy.TryBuyFromPlayerVendor(b, shop, brain.Profile)));
            plan.Enqueue(BotStep.Wait("looking over the wares", Utility.RandomMinMax(2, 6) * 1000));
        }

        return true;
    }

    /// <summary>
    /// Walk to the nearest NPC vendor that buys something matching <paramref name="filter"/>,
    /// sell it, then walk to a banker and deposit the takings. Returns false if no vendor
    /// near home will buy anything (the caller should then do something else).
    /// <paramref name="vendor"/>: the NPC to go to, if already chosen.
    /// </summary>
    private static bool PlanSellTrip(
        BotBrain brain, PlayerMobile bot, Queue<BotStep> plan, Func<Item, bool> filter,
        Action<PlayerMobile, int, BaseVendor> sold = null, BaseVendor vendor = null
    )
    {
        filter = NotHeld(brain, filter);

        // Everything it would sell is held back for a player: nothing to take to an NPC now.
        if (!HasAny(bot, filter))
        {
            return false;
        }

        vendor ??= BotEconomy.FindVendorBuying(bot, brain.Home, BotConfig.VendorSearchRange, filter, brain.IsTargetBlocked);

        if (vendor == null)
        {
            // Every vendor that would buy is one this bot recently failed to reach: do something else for now.
            if (BotEconomy.FindVendorBuying(bot, brain.Home, BotConfig.VendorSearchRange, filter) != null)
            {
                return false;
            }

            WarnOnce(brain, "no NPC vendor near home will buy what I carry");
            return false;
        }

        plan.Enqueue(BotStep.WalkTo("taking goods to sell", bot.Map, vendor, BotConfig.ShopRange).Spread(SpotKind.Npc));
        plan.Enqueue(BotStep.Do("selling to a vendor", b =>
        {
            var gold = BotEconomy.SellToNpcVendor(b, vendor, filter);
            sold?.Invoke(b, gold, vendor);
        }));

        var keep = brain.Profile.GoldReserve * 2 + NextLoadCost(brain, bot);
        var banker = BotEconomy.FindBanker(bot.Map, brain.Home, BotConfig.VendorSearchRange, brain.IsTargetBlocked);

        if (banker != null)
        {
            plan.Enqueue(BotStep.WalkTo("going to the bank", bot.Map, banker, BotConfig.ShopRange).Spread(SpotKind.Npc));
        }

        plan.Enqueue(BotStep.Do("banking gold", b => BotEconomy.DepositExtraGold(b, keep)));

        return true;
    }

    /// <summary><paramref name="filter"/>, less the items an add-on holds back (<see cref="BotAddons.HoldsItem"/>).</summary>
    private static Func<Item, bool> NotHeld(BotBrain brain, Func<Item, bool> filter) =>
        item => filter(item) && !BotAddons.HoldsItem(brain, item);

    private static bool HasAny(PlayerMobile bot, Func<Item, bool> filter)
    {
        if (bot.Backpack == null)
        {
            return false;
        }

        foreach (var item in bot.Backpack.Items)
        {
            if (filter(item))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsMiningGoods(Item item) => item is IronIngot or IronOre;

    private static void WarnOnce(BotBrain brain, string message)
    {
        if (brain.WarnedOnce)
        {
            return;
        }

        brain.WarnedOnce = true;
        logger.Warning("Shardfolk: {Name} ({Job}): {Message}", brain.Profile.Name, brain.Profile.Job, message);
    }
}
