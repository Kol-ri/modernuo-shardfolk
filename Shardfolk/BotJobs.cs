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
//    crafter     Buys ingots from an NPC vendor (or mines its own if stock is out) ->
//                crafts weapons/armor at a forge -> sells them to an NPC vendor
//    merchant    Browses player vendors and buys what it wants; sells leftovers to NPCs
//    adventurer  Travels to a dungeon waypoint, "hunts" for a while, returns with gold
//                and gems, sells the gems
//    mage        Like an adventurer, but casts, uses up reagents, and restocks them at an
//                NPC shop that sells them
//    builder     Saves gold, buys a house deed, walks to a build site and places it
//
//  WORK IS SIMULATED. Bots do not drive the real mining/crafting/combat code (that code
//  expects a client with gumps and target cursors). Instead they walk to the right place,
//  play the real animation and sound, wait, and then the result appears in their pack.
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
            PlanFullPack(brain, bot, plan);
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
                    if (!MaybeShop(brain, bot, plan))
                    {
                        PlanAdventurer(brain, bot, plan, false);
                    }

                    break;
                }
            case "mage":
                {
                    if (!MaybeShop(brain, bot, plan) && !PlanBuyReagents(brain, bot, plan))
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
            "crafter"              => item => IsMadeBy(item, bot),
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
        // Ore is heavy and its ingots light: a bot that smelts (miners, and crafters mining their
        // own) unloads at the forge first, as its job would anyway.
        var job = brain.Profile.Job.ToLowerInvariant();

        if ((job is "miner" or "crafter") && bot.Backpack.GetAmount(typeof(IronOre)) > 0 && PlanSmelt(brain, bot, plan))
        {
            BotStats.Add(BotStat.PackFullSmelt);
            return;
        }

        var surplus = SurplusOf(brain, bot);
        var hasGoods = surplus != null && CountOf(bot, surplus) > 0;
        var keepGold = brain.Profile.GoldReserve * 2;
        var extraGold = BotEconomy.PackGold(bot) > keepGold;

        if (hasGoods && PlanSellTrip(brain, bot, plan, surplus))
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

        plan.Enqueue(BotStep.WalkTo("taking goods to the bank", bot.Map, banker, BotConfig.ShopRange));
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

        plan.Enqueue(BotStep.WalkTo("walking to the mine", bot.Map, mine, 2));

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
        if (!FindWaypoint(brain, bot, "Forge", out var forge, out var allBlocked))
        {
            if (!allBlocked)
            {
                WarnOnce(brain, "no Forge waypoint in range - run [BotAutoWaypoints, or [BotAddWaypoint Forge next to a forge");
            }

            return false;
        }

        plan.Enqueue(BotStep.WalkTo("walking to the forge", bot.Map, forge, BotForges.WaypointRange));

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
    //  CRAFTER
    // =================================================================================

    // Approximate ingot costs; adjust to match your craft gumps. Costs are what the bot
    // pays, skill is the minimum Blacksmith skill to choose the item.
    private sealed record CraftItem(string Name, Func<Item> Make, int Ingots, double MinSkill);

    private static readonly CraftItem[] CraftCatalog =
    {
        new("dagger", () => new Dagger(), 3, 0),
        new("mace", () => new Mace(), 6, 25),
        new("kryss", () => new Kryss(), 8, 45),
        new("longsword", () => new Longsword(), 12, 35),
        new("broadsword", () => new Broadsword(), 14, 40),
        new("buckler", () => new Buckler(), 10, 40),
        new("chainmail tunic", () => new ChainChest(), 20, 60),
        new("heater shield", () => new HeaterShield(), 18, 60),
        new("plate helm", () => new PlateHelm(), 15, 65),
        new("plate legs", () => new PlateLegs(), 20, 65),
        new("plate armor", () => new PlateChest(), 25, 75),
    };

    private static void PlanCrafter(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        var pack = bot.Backpack;
        var ingots = pack.GetAmount(typeof(IronIngot));
        var made = CountMade(bot);

        // 1. Lots of finished goods: sell them.
        if (made >= 6 && PlanSellTrip(brain, bot, plan, item => IsMadeBy(item, bot)))
        {
            return;
        }

        // 2. Short of ingots: buy some from an NPC vendor, or mine our own if the shop is empty.
        if (ingots < 25)
        {
            var shortage = Core.TickCount - brain.IngotShortageUntil < 0;
            var vendor = shortage ? null : BotEconomy.FindVendorSelling(bot, brain.Home, BotConfig.VendorSearchRange, typeof(IronIngot), brain.IsTargetBlocked);

            if (vendor != null)
            {
                var keep = brain.Profile.GoldReserve / 4;

                plan.Enqueue(BotStep.WalkTo("heading to the blacksmith to buy ingots", bot.Map, vendor, BotConfig.ShopRange));
                plan.Enqueue(BotStep.Do("buying ingots", b =>
                {
                    var bought = BotEconomy.BuyFromNpcVendor(b, vendor, typeof(IronIngot), BotConfig.CrafterIngotsWanted, keep);

                    if (bought == 0)
                    {
                        // Out of stock or out of money: mine our own for a while instead.
                        brain.IngotShortageUntil = Core.TickCount + 10 * 60 * 1000L;
                    }
                }));
                return;
            }

            // Fallback: mine ore, then smelt it.
            if (pack.GetAmount(typeof(IronOre)) >= 12)
            {
                if (!PlanSmelt(brain, bot, plan))
                {
                    PlanSocialite(brain, bot, plan);
                }
            }
            else
            {
                PlanMining(brain, bot, plan, 6);
            }

            return;
        }

        // 3. Craft at a forge with an anvil, as a player must. Forge waypoints need only a forge
        // (enough to smelt), so a smith passes over those without an anvil in reach.
        var map = bot.Map;

        if (!FindWaypoint(
                brain, bot, "Forge", p => !BotForges.HasForgeAndAnvilNear(map, p, BotForges.WaypointRange),
                out var forge, out var allBlocked
            ))
        {
            if (!allBlocked)
            {
                WarnOnce(brain, "no Forge waypoint with an anvil in range - run [BotAutoWaypoints, or [BotAddWaypoint Forge next to a forge and anvil");
            }

            PlanSocialite(brain, bot, plan);
            return;
        }

        plan.Enqueue(BotStep.WalkTo("walking to the forge", bot.Map, forge, BotForges.WaypointRange));

        for (var i = 0; i < BotConfig.CrafterCyclesPerTrip; i++)
        {
            var work = BotStep.Work(
                "smithing at the forge",
                BotConfig.WorkCycleSeconds * 1000,
                b =>
                {
                    b.Animate(AnimSwing, 5, 1, true, false, 0);
                    b.PlaySound(SoundAnvil);
                },
                CraftOne
            );
            work.Needs = BotStation.ForgeAndAnvil;
            work.Tool = "SmithHammer";
            work.Site = forge;
            plan.Enqueue(work);
        }
    }

    /// <summary>Pick something the bot can afford and has the skill for, and make it.</summary>
    private static void CraftOne(PlayerMobile bot)
    {
        var have = bot.Backpack.GetAmount(typeof(IronIngot));
        var skill = bot.Skills[SkillName.Blacksmith].Base;
        var options = new List<CraftItem>();

        foreach (var c in CraftCatalog)
        {
            if (c.Ingots <= have && c.MinSkill <= skill)
            {
                options.Add(c);
            }
        }

        if (options.Count == 0)
        {
            return;
        }

        var pick = options[Utility.Random(options.Count)];

        if (!bot.Backpack.ConsumeTotal(typeof(IronIngot), pick.Ingots))
        {
            return;
        }

        var item = pick.Make();

        // Same marker the real crafting system uses, so it shows "crafted by <bot>".
        // IsMadeBy() relies on it to tell its own goods from things it bought.
        switch (item)
        {
            case BaseWeapon w:
                {
                    w.Crafter = bot.RawName;
                    break;
                }
            case BaseArmor a:
                {
                    a.Crafter = bot.RawName;
                    break;
                }
        }

        BotEconomy.GiveItem(bot, item);
    }

    private static bool IsMadeBy(Item item, PlayerMobile bot) =>
        item is BaseWeapon w && w.Crafter == bot.RawName || item is BaseArmor a && a.Crafter == bot.RawName;

    private static int CountMade(PlayerMobile bot)
    {
        var n = 0;

        foreach (var item in bot.Backpack.Items)
        {
            if (IsMadeBy(item, bot))
            {
                n++;
            }
        }

        return n;
    }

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
        var browsing = BotEconomy.PackGold(bot) + Banker.GetBalance(bot) > profile.GoldReserve &&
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

        // 2. Go "hunting" at a dungeon waypoint.
        if (!FindWaypoint(brain, bot, "Dungeon", out var dungeon, out var allBlocked))
        {
            if (!allBlocked)
            {
                WarnOnce(brain, "no Dungeon waypoint in range - use [BotAddWaypoint Dungeon");
            }

            PlanSocialite(brain, bot, plan);
            return;
        }

        plan.Enqueue(BotStep.WalkTo("travelling to the dungeon", bot.Map, dungeon, 2));

        for (var i = 0; i < BotConfig.AdventurerCyclesPerTrip; i++)
        {
            plan.Enqueue(BotStep.Work(
                caster ? "casting at monsters in the dungeon" : "fighting monsters in the dungeon",
                BotConfig.WorkCycleSeconds * 1000,
                b =>
                {
                    b.Animate(caster ? AnimCast : AnimSwing, caster ? 7 : 5, 1, true, false, 0);
                    b.PlaySound(caster ? SoundSpell : SoundSwing);
                },
                b =>
                {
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

        // Head home afterwards so the next plan starts in town (sell, shop, bank).
        plan.Enqueue(BotStep.WalkTo("heading back to town", bot.Map, brain.Home, 4));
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

        plan.Enqueue(BotStep.WalkTo("heading to the mage shop for reagents", bot.Map, vendor, BotConfig.ShopRange));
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
        if (Multis.BaseHouse.HasHouse(bot))
        {
            PlanSocialite(brain, bot, plan); // Already housed: just live here.
            return;
        }

        // 1. No deed yet: pay for one once there is enough money.
        var deed = bot.Backpack.FindItemByType<HouseDeed>();
        var total = BotEconomy.PackGold(bot) + Banker.GetBalance(bot);

        if (deed == null)
        {
            if (total < BotConfig.HouseDeedCost)
            {
                PlanSocialite(brain, bot, plan);
                return;
            }

            plan.Enqueue(BotStep.Do("buying a house deed", b => BotEconomy.TryBuyHouseDeed(b, BotConfig.HouseDeedCost)));

            return;
        }

        // 2. Have a deed: go and place it on a reserved plot.
        if (!BotManager.TryReserveBuildSite(bot, out var site))
        {
            WarnOnce(brain, "no free build site - use [BotAddWaypoint BuildSite <label> this");
            PlanSocialite(brain, bot, plan);
            return;
        }

        plan.Enqueue(BotStep.WalkTo("going to look at a plot of land", bot.Map, site, 2));
        plan.Enqueue(BotStep.Do("building a house", b =>
        {
            if (!BotEconomy.TryPlaceHouse(b, site))
            {
                logger.Warning("Shardfolk: {Name} could not place a house at {Site}", b.Name, site);
            }
        }));
    }

    // =================================================================================
    //  SOCIALITE
    // =================================================================================

    private static void PlanSocialite(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan) =>
        PlanHangout(brain, bot, plan, 20, 90);

    /// <summary>Go to a Hangout waypoint (or a random spot near home) and stand around.</summary>
    private static void PlanHangout(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan, int minSeconds, int maxSeconds)
    {
        if (!FindWaypoint(brain, bot, "Hangout", out var spot, out _) && !TryPickStrollSpot(brain, bot, out spot) &&
            !BotPopulator.TryFindNearestSpot(bot.Map, brain.Home, 3, out spot, bot))
        {
            spot = brain.Home;
        }

        plan.Enqueue(BotStep.WalkTo("strolling around town", bot.Map, spot, 2));
        var chat = BotStep.Wait("chatting and watching the world go by", Utility.RandomMinMax(minSeconds, maxSeconds) * 1000);
        chat.Social = true;
        plan.Enqueue(chat);
    }

    /// <summary>
    /// A random spot within 10 tiles of home to stroll to: standable, on about home's level
    /// (not a roof or a cellar), not blocked for this bot, and reachable from home on foot.
    /// </summary>
    private static bool TryPickStrollSpot(BotBrain brain, PlayerMobile bot, out Point3D spot)
    {
        var map = bot.Map;
        var home = brain.Home;

        // Home's coordinates only mean something on home's facet.
        var checkPath = brain.Profile.HomeMap.Equals(map.Name, StringComparison.OrdinalIgnoreCase);

        for (var i = 0; i < 5; i++)
        {
            var x = home.X + Utility.RandomMinMax(-10, 10);
            var y = home.Y + Utility.RandomMinMax(-10, 10);

            if (!BotPopulator.TryFindSpot(map, x, y, home.Z, 1, out spot) || Math.Abs(spot.Z - home.Z) > 10 ||
                brain.IsGoalBlocked(map, spot))
            {
                continue;
            }

            // MovementPath always starts where the mobile stands, so ask the pathfinder directly
            // for a route from home. The spot is within 11 tiles, inside its 38-tile search box.
            if (checkPath && !Utility.InRange(home, spot, 1))
            {
                var alg = BitmapAStarAlgorithm.Instance;

                if (!alg.CheckCondition(bot, map, home, spot) || !(alg.Find(bot, map, home, spot)?.Length > 0))
                {
                    continue;
                }
            }

            return true;
        }

        spot = default;
        return false;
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
    /// </summary>
    private static bool FindWaypoint(
        BotBrain brain, PlayerMobile bot, string kind, Predicate<Point3D> unsuitable, out Point3D point, out bool allBlocked
    )
    {
        var map = bot.Map;

        if (BotWaypoints.TryFind(kind, map, brain.Home, p => brain.IsGoalBlocked(map, p), unsuitable, out point))
        {
            allBlocked = false;
            return true;
        }

        allBlocked = BotWaypoints.TryFind(kind, map, brain.Home, null, unsuitable, out _);
        return false;
    }

    // =================================================================================
    //  SHARED HELPERS
    // =================================================================================

    /// <summary>
    /// An outfit upgrade the bot can pay for comes first (BotOutfits.PlanUpgrade); otherwise, if a
    /// shopping trip is due and the bot has money, plan one. Returns true if it planned either.
    /// </summary>
    private static bool MaybeShop(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        if (BotOutfits.PlanUpgrade(brain, bot, plan))
        {
            return true;
        }

        if (!brain.ShopDue)
        {
            return false;
        }

        var money = BotEconomy.PackGold(bot) + Banker.GetBalance(bot);

        if (money <= brain.Profile.GoldReserve)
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

            plan.Enqueue(BotStep.WalkTo($"browsing {shop.Name}'s shop", bot.Map, shop, BotConfig.ShopRange));
            plan.Enqueue(BotStep.Do("shopping", b => BotEconomy.TryBuyFromPlayerVendor(b, shop, brain.Profile)));
            plan.Enqueue(BotStep.Wait("looking over the wares", Utility.RandomMinMax(2, 6) * 1000));
        }

        return true;
    }

    /// <summary>
    /// Walk to the nearest NPC vendor that buys something matching <paramref name="filter"/>,
    /// sell it, then walk to a banker and deposit the takings. Returns false if no vendor
    /// near home will buy anything (the caller should then do something else).
    /// </summary>
    private static bool PlanSellTrip(BotBrain brain, PlayerMobile bot, Queue<BotStep> plan, Func<Item, bool> filter)
    {
        var vendor = BotEconomy.FindVendorBuying(bot, brain.Home, BotConfig.VendorSearchRange, filter, brain.IsTargetBlocked);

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

        plan.Enqueue(BotStep.WalkTo("taking goods to sell", bot.Map, vendor, BotConfig.ShopRange));
        plan.Enqueue(BotStep.Do("selling to a vendor", b => BotEconomy.SellToNpcVendor(b, vendor, filter)));

        var keep = brain.Profile.GoldReserve * 2;
        var banker = BotEconomy.FindBanker(bot.Map, brain.Home, BotConfig.VendorSearchRange, brain.IsTargetBlocked);

        if (banker != null)
        {
            plan.Enqueue(BotStep.WalkTo("going to the bank", bot.Map, banker, BotConfig.ShopRange));
        }

        plan.Enqueue(BotStep.Do("banking gold", b => BotEconomy.DepositExtraGold(b, keep)));

        return true;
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
