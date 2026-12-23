// =====================================================================================
//  Shardfolk / BotLivingCosts.cs
//
//  A gold sink: for each hour a bot runs (BotBrain.RunningMs) it pays shardfolk.livingCostPercent
//  of its gold above a free amount, from its bank. Asked where a bot plans its next job, so it
//  needs no timer and no pass over the bots.
//
//  The time of the last payment is kept in the brain only, on the bot's running clock, which
//  starts at 0 with every brain: a restart loses the unpaid part of an hour and never charges
//  an hour twice.
//
//  COMMANDS (GameMaster, only with shardfolk.devCommands)
//    [BotCostTest fast | normal         A running hour lasts one minute for living costs, until restart
//    [BotCostTest gold <bot> <amount>   Puts gold in a bot's bank, not counted as gold in
// =====================================================================================

using System;
using Server.Commands;
using Server.Items;
using Server.Mobiles;
using Server.Multis;
using Server.Multis.Deeds;

namespace Server.Shardfolk;

/// <summary>What one bot's living costs stand at; owned by its brain.</summary>
internal sealed class BotCostState
{
    /// <summary>The bot's running clock at its last payment, or 0: the start of the time to pay for.</summary>
    public long From;

    /// <summary>The part of an hour to wait from <see cref="From"/>: random at first, then a whole one.</summary>
    public double Wait = Utility.RandomDouble();

    /// <summary>The last payment that took gold: how much, and when on the running clock. 0 = none yet.</summary>
    public int Paid;
    public long PaidAt;
}

public static class BotLivingCosts
{
    internal const long HourMs = 60 * 60 * 1000L;
    private const long FastHourMs = 60 * 1000L;

    /// <summary>The most running hours one payment covers.</summary>
    internal const int MaxHours = 4;

    private const int MaxTestGold = 1000000;

    // How long a running hour lasts here ([BotCostTest fast).
    private static long _hourMs = HourMs;

    internal static bool Fast
    {
        get => _hourMs != HourMs;
        set => _hourMs = value ? FastHourMs : HourMs;
    }

    /// <summary>
    /// The gold a bot pays nothing for: the highest of livingCostFree, its reserve, what an add-on has it
    /// saving for, and the price of a deed for a builder that still needs one.
    /// </summary>
    internal static int FreeAmount(BotBrain brain, PlayerMobile bot)
    {
        var free = Math.Max(Math.Max(BotConfig.LivingCostFree, brain.Profile.GoldReserve), BotAddons.SavingFor(brain));

        return string.Equals(brain.Profile.Job, "builder", StringComparison.OrdinalIgnoreCase) && !BaseHouse.HasHouse(bot) &&
               bot.Backpack?.FindItemByType<HouseDeed>() == null
            ? Math.Max(free, BotConfig.HouseDeedCost)
            : free;
    }

    /// <summary>What <paramref name="hours"/> of running cost a bot with this much gold, all of it in reach.</summary>
    internal static int Cost(long gold, int free, double hours, double percent)
    {
        var over = gold - free;

        if (over <= 0 || hours <= 0 || percent <= 0)
        {
            return 0;
        }

        // The small addition: 4 % of 10,000 may come out a hair under 400.
        var cost = (long)(over * Math.Min(hours, MaxHours) * percent / 100 + 1e-6);
        return (int)Math.Min(Math.Min(cost, over), int.MaxValue);
    }

    /// <summary>When the bot plans its next job: its living costs, if they are due. Returns what it paid.</summary>
    internal static int PayIfDue(BotBrain brain, PlayerMobile bot)
    {
        // A trade with a player has the bot under control from the offer to the end of the deal.
        if (BotConfig.LivingCostPercent <= 0 || brain.IsControlled || bot is not { Deleted: false, Alive: true })
        {
            return 0;
        }

        var state = brain.Costs ??= new BotCostState();
        var now = brain.RunningMs;
        var hours = (double)(now - state.From) / _hourMs;

        if (hours < state.Wait)
        {
            return 0;
        }

        state.From = now;
        state.Wait = 1;

        var bank = Banker.GetBalance(bot);
        var free = FreeAmount(brain, bot);
        var cost = Math.Min(Cost((long)BotEconomy.PackGold(bot) + bank, free, hours, BotConfig.LivingCostPercent), bank);

        if (cost <= 0 || !Banker.Withdraw(bot, cost))
        {
            return 0;
        }

        state.Paid = cost;
        state.PaidAt = now;
        BotStats.Add(BotStat.GoldLivingCosts, cost);
        brain.Watch?.Add($"living costs: paid {cost} gp from the bank for {Math.Min(hours, MaxHours):F1} h of running");
        return cost;
    }

    /// <summary>For [BotWatch: the last payment and the next, or null while living costs are off.</summary>
    internal static string WatchLine(BotBrain brain)
    {
        if (BotConfig.LivingCostPercent <= 0 || brain.Body is not { Deleted: false } bot)
        {
            return null;
        }

        var now = brain.RunningMs;
        var free = $"nothing is asked for its first {FreeAmount(brain, bot)} gp";

        if (brain.Costs is not { } state)
        {
            return $"Living costs: none paid since start-up; first asked within an hour of running; {free}";
        }

        var last = state.Paid > 0 ? $"last paid {state.Paid} gp {(now - state.PaidAt) / 60000} min of running ago" : "none paid since start-up";
        var wait = (long)(state.Wait * _hourMs) - (now - state.From);
        var next = wait > 0 ? $"next due in {Math.Max(1, wait / 60000)} min of running" : "due when it plans its next job";

        return $"Living costs: {last}; {next}; {free}";
    }

    // ---- [BotCostTest ----------------------------------------------------------------

    internal static void RegisterDev() => CommandSystem.Register("BotCostTest", AccessLevel.GameMaster, BotCostTest_OnCommand);

    [Usage("BotCostTest fast | normal | gold <bot name> <amount>")]
    [Description("Testing living costs: 'fast' makes a running hour last one minute for them until restart, 'normal' an hour again. 'gold' puts that much gold in a bot's bank. Only with devCommands.")]
    private static void BotCostTest_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;
        var what = e.Length > 0 ? e.GetString(0).ToLowerInvariant() : "";

        if (e.Length == 1 && what is "fast" or "normal")
        {
            Fast = what == "fast";
            BotReply.Send(
                from,
                $"Living costs: a running hour lasts {(Fast ? "one minute, until restart" : "an hour")}; {BotConfig.LivingCostPercent}% of the gold above {BotConfig.LivingCostFree} gp."
            );
            return;
        }

        if (what != "gold" || e.Length < 3 || !int.TryParse(e.Arguments[^1], out var amount) || amount is < 1 or > MaxTestGold)
        {
            BotReply.Send(from, $"Usage: [BotCostTest fast | normal | gold <bot name> <amount, 1 to {MaxTestGold}>");
            return;
        }

        var name = string.Join(" ", e.Arguments, 1, e.Length - 2);

        if (BotManager.FindBrainByName(name) is not { Body: { Deleted: false } bot } brain)
        {
            BotReply.Send(from, $"No bot called \"{name}\".");
            return;
        }

        BotReply.Send(
            from,
            Banker.Deposit(bot, amount)
                ? $"{brain.Profile.Name} has {amount} gp more in its bank: {Banker.GetBalance(bot)} gp there, {BotEconomy.PackGold(bot)} gp in its pack."
                : $"{brain.Profile.Name}'s bank box is full."
        );
    }
}
