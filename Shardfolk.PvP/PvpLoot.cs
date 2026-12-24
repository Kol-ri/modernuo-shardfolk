// =====================================================================================
//  Shardfolk.PvP / PvpLoot.cs
//
//  Gold on both sides of a kill.
//
//    What a killer carries: its own fixed share of all its gold (carryGoldMinPercent to
//    carryGoldMaxPercent, at most carryGoldCap), so that whoever kills it finds something. It
//    puts away or draws the difference only at a bank it walked to.
//
//    What it takes (PvpLooting, one body): gold up to lootGoldMax, reagents and bandages that lie
//    loose on the body, and nothing else; nothing at all from a Young player. ModernUO is told of
//    each piece as when a player lifts it, so the killer is flagged by the same rule.
//
//    What players take from a killer is only counted, for [BotStats.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Items;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class PvpLoot
{
    // Its own roll, not one an outfit choice uses.
    private const int ShareSalt = 91;

    // It goes to the bank for at least this much, and not again for a while.
    private const int WorthATrip = 100;
    private const int BankEveryMs = 20 * 60 * 1000;

    /// <summary>The share of its gold this killer carries, in percent: always the same for a bot.</summary>
    internal static double ShareOf(uint serial)
    {
        var at = BotOutfitBuilder.Roll(BotOutfitBuilder.SeedOf(serial), ShareSalt) % 1001 / 1000.0;
        return PvpConfig.CarryGoldMinPercent + (Math.Max(PvpConfig.CarryGoldMinPercent, PvpConfig.CarryGoldMaxPercent) - PvpConfig.CarryGoldMinPercent) * at;
    }

    /// <summary>The gold it should have in its pack, of what it has now.</summary>
    internal static int Carried(PlayerMobile bot)
    {
        var gold = (int)Math.Min(int.MaxValue, PvpGear.Gold(bot) * ShareOf(bot.Serial.Value) / 100);
        return PvpConfig.CarryGoldCap > 0 ? Math.Min(gold, PvpConfig.CarryGoldCap) : gold;
    }

    /// <summary>
    /// A trip to a bank of its own, when it carries far more or far less than its share: no other trip of an adventurer
    /// goes there for gold alone, and a murderer has to pick a bank without guards that would kill it.
    /// </summary>
    internal static bool PlanBank(PvpState state, BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        if (Core.TickCount - state.NextBankAt < 0 || bot.Criminal || BotDeathRobe.IsRobed(bot))
        {
            return false;
        }

        var share = Carried(bot);
        var over = BotEconomy.PackGold(bot) - share;
        var least = Math.Max(WorthATrip, share / 2);

        // Lying low it puts gold away, but fetches none.
        if (over < least && (state.LyingLow || -over < least))
        {
            return false;
        }

        state.NextBankAt = Core.TickCount + BankEveryMs;
        Predicate<Mobile> skip = m => !PvpShopping.MayGo(brain, bot, m, brain.Home);

        if ((BotEconomy.FindBanker(bot.Map, brain.Home, BotConfig.VendorSearchRange, skip) ??
             BotEconomy.FindBanker(bot.Map, brain.Home, BotConfig.MaxWorkDistance, skip)) is not { } banker)
        {
            return false;
        }

        plan.Enqueue(BotStep.WalkTo("going to the bank", bot.Map, banker, BotConfig.ShopRange).Spread(SpotKind.Npc));
        plan.Enqueue(BotStep.Do("seeing to its gold", b => BotEconomy.DepositExtraGold(b, 0)));
        return true;
    }

    // ---- What it takes ---------------------------------------------------------------

    /// <summary>Loose gold, reagents and bandages, that are nobody's to keep by any rule of ModernUO's.</summary>
    internal static bool IsLoot(Item item) =>
        item is Gold or BaseReagent or Bandage &&
        item is { Deleted: false, Movable: true, LootType: LootType.Regular, Insured: false, QuestItem: false, Nontransferable: false, Amount: > 0 };

    /// <summary>What it will take from the body of <paramref name="victim"/>, or null: nothing there for it.</summary>
    internal static PvpLooting Begin(PvpState state, PlayerMobile bot, PlayerMobile victim)
    {
        if (!PvpGear.Applies(state) || victim is not { Young: false, Corpse: Corpse { Deleted: false } corpse } || corpse.Owner != victim ||
            corpse.Map != bot.Map || PvpGuards.IsGuarded(corpse.Map, corpse.Location))
        {
            return null;
        }

        foreach (var item in corpse.Items)
        {
            if (IsLoot(item))
            {
                return new PvpLooting(corpse, victim, BotTraits.Of(state.Profile));
            }
        }

        return null;
    }

    // ---- What players take ---------------------------------------------------------------

    /// <summary>The killer or hunter just died: what lies on its body now, to see later what a player took.</summary>
    internal static void NoteCorpse(PvpState state, Corpse corpse)
    {
        state.Corpse = corpse;
        state.Looted = false;
        state.CorpseGold = corpse?.GetAmount(typeof(Gold)) ?? 0;
        state.CorpseGear = null;

        if (corpse == null)
        {
            return;
        }

        foreach (var item in corpse.Items)
        {
            if (PvpGear.IsOwn(state, item))
            {
                (state.CorpseGear ??= []).Add(item);
            }
        }
    }

    /// <summary>Counts what is gone since the last look. Only while a player is known to have taken something, and never what the bot took back.</summary>
    internal static void CountLost(PvpState state, Corpse corpse, Mobile looter)
    {
        var gold = corpse.GetAmount(typeof(Gold));
        var lost = Math.Max(0, state.CorpseGold - gold);
        state.CorpseGold = gold;

        List<Item> gone = null;

        for (var i = (state.CorpseGear?.Count ?? 0) - 1; i >= 0; i--)
        {
            var item = state.CorpseGear![i];

            if (item.Parent != corpse)
            {
                (gone ??= []).Add(item);
                state.CorpseGear.RemoveAt(i);
            }
        }

        if (lost == 0 && gone == null)
        {
            return;
        }

        PvpStats.GoldLost += lost;
        PvpStats.GearLost += gone?.Count ?? 0;
        PvpGear.ForgetDemand();
        PvpScene.Current?.TookFrom(state.Profile, looter, lost, gone);
    }
}

/// <summary>A killer at one body. It reaches for one thing after the other; whoever strikes it meanwhile stops it (PvpFight).</summary>
internal sealed class PvpLooting
{
    // 3 to 8 seconds, and for a greedy bot up to 15.
    private const int LeastMs = 3_000;
    private const int MoreMs = 5_000;
    private const int GreedMs = 7_000;

    // A body it cannot get to in this time is left.
    internal const int ReachMs = 8_000;
    internal const int ReachTiles = 2;

    private readonly PlayerMobile _victim;
    private readonly int _ms;
    private readonly List<Item> _items = new();
    private int _goldLeft = PvpConfig.LootGoldMax;
    private int _at;
    private bool _begun;
    private long _nextAt;
    private int _stepMs;

    public Corpse Corpse { get; }

    public int Gold { get; private set; }

    public PvpLooting(Corpse corpse, PlayerMobile victim, BotTraits traits)
    {
        Corpse = corpse;
        _victim = victim;
        _ms = LeastMs + PvpReactions.Roll(MoreMs + 1) + (int)(GreedMs * Math.Max(0, PvpReactions.Lean(traits.Greed)));
    }

    /// <summary>At the body. True when it is done there.</summary>
    public bool Tick(PlayerMobile bot, long now)
    {
        if (!_begun)
        {
            _begun = true;

            foreach (var item in Corpse.Items)
            {
                if (PvpLoot.IsLoot(item))
                {
                    _items.Add(item);
                }
            }

            _stepMs = _ms / Math.Max(1, _items.Count);
            _nextAt = now + _stepMs;
            bot.Direction = bot.GetDirectionTo(Corpse);
            bot.Animate(32, 5, 1, true, false, 0); // Bends down.
            return _items.Count == 0;
        }

        if (now - _nextAt < 0)
        {
            return false;
        }

        _nextAt += _stepMs;

        if (_at < _items.Count)
        {
            Take(bot, _items[_at++]);
        }

        return _at >= _items.Count;
    }

    private void Take(PlayerMobile bot, Item item)
    {
        // Somebody else was quicker, or the pack is full.
        if (item.Deleted || item.Parent != Corpse || !PvpLoot.IsLoot(item) || bot.Backpack is not { } pack || !Corpse.CanLoot(bot, item))
        {
            return;
        }

        var amount = item is Gold ? Math.Min(item.Amount, _goldLeft) : item.Amount;

        if (amount <= 0)
        {
            return;
        }

        var type = item.GetType();

        if (amount < item.Amount)
        {
            var part = new Gold(amount);

            if (!pack.TryDropItem(bot, part, false))
            {
                part.Delete();
                return;
            }

            // Flags it, and notes it as a looter: as when a player lifts something.
            Corpse.OnItemLifted(bot, item);
            item.Amount -= amount;
        }
        else
        {
            if (!pack.CheckHold(bot, item, false, true))
            {
                return;
            }

            Corpse.OnItemLifted(bot, item);

            if (!pack.TryDropItem(bot, item, false))
            {
                return;
            }
        }

        if (type == typeof(Gold))
        {
            Gold += amount;
            _goldLeft -= amount;
            bot.PlaySound(0x2E6);

            if (BotManager.IsBot(_victim))
            {
                PvpStats.GoldFromBots += amount;
            }
            else
            {
                PvpStats.GoldFromPlayers += amount;
            }
        }
        else
        {
            bot.PlaySound(0x48);
        }

        PvpScene.Of(BotManager.GetBrain(bot))?.Took(bot, _victim, type, amount);
    }
}
