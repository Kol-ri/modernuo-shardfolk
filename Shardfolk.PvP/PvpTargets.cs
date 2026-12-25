// =====================================================================================
//  Shardfolk.PvP / PvpTargets.cs
//
//  Whom a killer or hunter may attack, and why not. The search, the first blow, every tick of a
//  fight and [BotPvpTest attack ask the same methods:
//
//    WhyNotSelf    the bot's own state (lying low, hurt, busy, no supplies)
//    WhyNotFight   rules that hold all through a fight (facet, map rules, server flag, staff,
//                  Young, hidden, in a house; a hunter's target must be a criminal or murderer)
//    WhyNotStart   protections that matter only before a fight (trading, idle, just revived,
//                  killed lately, a friend, near guards, enough attackers)
//
//  Bots have no Player flag, so ModernUO's own checks let them past the pvp_combat flag and, for
//  criminals, past a facet's harm rules: both are checked here. Searches are spatial, only for a
//  bot a player character sees, and only every 10 to 20 seconds.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Engines.PartySystem;
using Server.Items;
using Server.Mobiles;
using Server.Multis;

namespace Server.Shardfolk;

public static class PvpTargets
{
    internal const int SearchTiles = 12;
    private const int SearchMinMs = 10_000;
    private const int SearchMaxMs = 20_000;

    internal const int IdleMs = 10 * 60 * 1000;
    internal const int RevivedMs = 5 * 60 * 1000;

    // Pets and party members this close to the target fight beside it.
    private const int HelpTiles = 10;

    // The chance per look, in percent, that it goes for the target it likes best.
    internal const int KillerChance = 35;
    internal const int HunterChance = 60;
    internal const int GrudgeChance = 40;

    // Own strength against the target's from which it thinks it can win.
    private const double WinRatio = 1.1;

    // An attack needs this much health, and of a mage this much mana and of each reagent.
    private const int StartHealthPercent = 80;
    private const int StartManaPercent = 40;
    private const int StartReagents = 5;

    private const int PruneAt = 256;

    private static readonly Type[] AttackReagents = [typeof(BlackPearl), typeof(SulfurousAsh), typeof(MandrakeRoot), typeof(Nightshade)];

    // When real players last did something other than walk (Mobile.LastMoveTime has that), and
    // when anyone was last revived or killed by a bot. Tick counts; memory only.
    private static readonly Dictionary<uint, long> _acted = new();
    private static readonly Dictionary<uint, long> _revived = new();
    private static readonly Dictionary<uint, long> _killedByBot = new();

    // ModernUO has no event for every way back to life: the dead are watched, once a second, while there are any.
    private static readonly HashSet<PlayerMobile> _dead = new();
    private static TimerExecutionToken _deadTimer;

    // ---- The bot itself ------------------------------------------------------------

    /// <summary>How many counts a killer stops at: maxMurders, and before it turns red where guards kill reds.</summary>
    public static int Limit(Map map) => PvpGuards.RedsAllowed(map) ? PvpConfig.MaxMurders : Math.Min(PvpConfig.MaxMurders, 4);

    /// <summary>Why the bot attacks nobody now, or null.</summary>
    public static string WhyNotSelf(PvpState state, BotBrain brain, PlayerMobile bot)
    {
        if (state == null || state.Role == PvpRole.None)
        {
            return "it is neither a killer nor a hunter";
        }

        if (WhyOff(bot) is { } off)
        {
            return off;
        }

        if (!PvpFacets.IsHomeOn(state.Profile))
        {
            return "PvP by bots is off where it lives";
        }

        if (!bot.Alive)
        {
            return "it is dead";
        }

        if (brain.IsControlled)
        {
            return "an add-on controls it (a party companion?)";
        }

        if (brain.BusyWith is { } busy)
        {
            return $"it is busy: {busy}";
        }

        if (brain.Request != null)
        {
            return "it does something for a player";
        }

        if (BotDeathRobe.IsRobed(bot))
        {
            return "it is still in its death robe";
        }

        if (state.Role == PvpRole.Killer)
        {
            if (state.LyingLow)
            {
                return "it lies low";
            }

            var limit = Limit(bot.Map);

            if (bot.Kills >= limit)
            {
                return $"it has {bot.Kills} murder counts and stops at {limit}";
            }

            if (PvpGear.WhyNotReady(state, bot) is { } gear)
            {
                return gear;
            }
        }

        if (bot.Hits * 100 < bot.HitsMax * StartHealthPercent)
        {
            return "it is hurt";
        }

        if (BotCombat.IsPureMage(bot, BotCombat.CastSkill))
        {
            if (bot.Mana * 100 < bot.ManaMax * StartManaPercent)
            {
                return "it is low on mana";
            }

            foreach (var type in AttackReagents)
            {
                if ((bot.Backpack?.GetAmount(type) ?? 0) < StartReagents)
                {
                    return "it is low on reagents";
                }
            }
        }

        return null;
    }

    /// <summary>Why no bot fights a person on this facet, or null.</summary>
    internal static string WhyOff(PlayerMobile bot)
    {
        var map = bot.Map;

        if (map == null || map == Map.Internal)
        {
            return "it is not in the world";
        }

        if (PvpFacets.IsBlocked(map))
        {
            return "blocked by facet rules";
        }

        if (!PvpFacets.IsOn(map))
        {
            return "PvP by bots is off on this facet";
        }

        return ServerFeatureFlags.PvPCombat ? null : "the server's pvp_combat flag is off";
    }

    // ---- The target ----------------------------------------------------------------

    /// <summary>Why the bot must not fight this one, or not go on fighting them; null if it may.</summary>
    public static string WhyNotFight(PvpState state, PlayerMobile bot, Mobile target)
    {
        if (WhyOff(bot) is { } off)
        {
            return off;
        }

        if (target is not PlayerMobile { Deleted: false } person || person == bot)
        {
            return "not a player or a bot";
        }

        if (!person.Alive)
        {
            return "dead";
        }

        if (person.Map != bot.Map)
        {
            return "on another facet";
        }

        if (person.AccessLevel > AccessLevel.Player)
        {
            return "staff";
        }

        if (person.Young)
        {
            return "Young";
        }

        if (person.Hidden)
        {
            return "hidden";
        }

        if (BaseHouse.FindHouseAt(person) != null)
        {
            return "in a house";
        }

        if (!BotCombat.CanHarm(bot, person))
        {
            return "not to be harmed here";
        }

        if (state.Role == PvpRole.Hunter && !person.Criminal && !person.Murderer && !HasStruck(person, bot))
        {
            return "no criminal or murderer";
        }

        if (BotManager.IsBot(person))
        {
            // Nothing between two bots happens where nobody sees it.
            if (!BotBrain.PlayerCharacterSees(bot.Map, bot.Location) && !BotBrain.PlayerCharacterSees(person.Map, person.Location))
            {
                return "no player sees them";
            }
        }
        else if (person.NetState == null)
        {
            return "logged out";
        }

        return null;
    }

    /// <summary>Why the bot must not start on this one, or null. Asks <see cref="WhyNotFight"/> too.</summary>
    public static string WhyNotStart(PvpState state, BotBrain brain, PlayerMobile bot, Mobile target)
    {
        if (WhyNotFight(state, bot, target) is { } why)
        {
            return why;
        }

        var person = (PlayerMobile)target;
        var now = Core.TickCount;
        var other = BotManager.GetBrain(person);

        if (person.HasTrade || other != null && IsServing(other))
        {
            return "in a trade";
        }

        if (IsIdle(person, now))
        {
            return "has not moved or acted for 10 minutes";
        }

        // A test scene lifts these two, for its own bot and the player it plays with.
        if (!PvpScene.LiftsRest(brain, person) && WhyResting(person, now) is { } resting)
        {
            return resting;
        }

        if (other == null && BotStanding.IsFriend(BotAddons.StandingOf(brain, person)))
        {
            return "a friend";
        }

        if (BotManager.IsBot(person) && !(BotBrain.PlayerCharacterSees(bot.Map, bot.Location) && BotBrain.PlayerCharacterSees(person.Map, person.Location)))
        {
            return "no player sees them";
        }

        if (PvpGuards.NearLine(bot.Map, bot.Location) || PvpGuards.NearLine(person.Map, person.Location))
        {
            return "too close to the guards";
        }

        if (state.AvoidMap == bot.Map && now - state.AvoidUntil < 0 && BotEconomy.Distance(state.AvoidAt, person.Location) <= SearchTiles)
        {
            return "it was shot from there lately, out of its reach";
        }

        return PvpFight.AttackersOf(person) >= PvpConfig.MaxAttackersPerTarget ? "enough bots are on them" : null;
    }

    internal static string WhyResting(PlayerMobile person, long now) =>
        Within(_revived, person, now, RevivedMs) || _dead.Contains(person) ? "was revived in the last 5 minutes" :
        Within(_killedByBot, person, now, PvpConfig.VictimRestMinutes * 60_000L) ? $"was killed by a bot in the last {PvpConfig.VictimRestMinutes} minutes" :
        null;

    // A bot has no connection, so Mobile.HasTrade never says so: a player it deals with does.
    internal static bool IsServing(BotBrain other)
    {
        foreach (var player in BotManager.OnlinePlayers)
        {
            if (BotAddons.WaitsOnPlayer(other, player))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasStruck(Mobile person, PlayerMobile bot)
    {
        var aggressors = bot.Aggressors;

        for (var i = 0; i < aggressors.Count; i++)
        {
            if (aggressors[i].Attacker == person)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsIdle(PlayerMobile person, long now) =>
        now - person.LastMoveTime >= IdleMs && !Within(_acted, person, now, IdleMs) && person.Combatant == null;

    private static bool Within(Dictionary<uint, long> when, Mobile m, long now, long ms) =>
        when.TryGetValue(m.Serial.Value, out var at) && now - at < ms;

    // ---- Rating --------------------------------------------------------------------

    /// <summary>What somebody is worth in a fight now: power, health left and armour.</summary>
    internal static double Strength(PlayerMobile m)
    {
        var health = Math.Clamp(m.Hits / (double)Math.Max(1, m.HitsMax), 0, 1);
        var armour = Math.Clamp(Core.AOS ? m.PhysicalResistance : m.ArmorRating, 0, 100) / 100.0;
        return BotCombat.Power(m, BotCombat.CastSkill) * (0.3 + 0.7 * health) * (1 + 0.5 * armour);
    }

    /// <summary>The target's strength with the pets, summons and party members beside it.</summary>
    internal static double StrengthWithHelp(PlayerMobile target)
    {
        var strength = Strength(target);
        var party = Party.Get(target);

        foreach (var m in target.Map.GetMobilesInRange(target.Location, HelpTiles))
        {
            if (m == target || !m.Alive)
            {
                continue;
            }

            if (m is BaseCreature bc)
            {
                if (bc.GetMaster() == target)
                {
                    strength += BotCombat.Threat(bc) * 0.5;
                }
            }
            else if (m is PlayerMobile friend && party?.Contains(friend) == true)
            {
                strength += Strength(friend);
            }
        }

        return strength;
    }

    /// <summary>Above 1 it is the stronger one.</summary>
    internal static double Ratio(PlayerMobile bot, PlayerMobile target) => Strength(bot) / Math.Max(0.1, StrengthWithHelp(target));

    /// <summary>It thinks it can win: a brave bot sooner.</summary>
    internal static bool CanWin(PlayerMobile bot, PlayerMobile target, BotTraits traits) =>
        Ratio(bot, target) >= WinRatio - 0.25 * PvpReactions.Lean(traits.Nerve);

    // ---- Looking for one -----------------------------------------------------------

    /// <summary>Whom the bot goes for now, or null; <see cref="PvpState.Why"/> says why nobody. Every 10 to 20 seconds, and only where a player character sees it.</summary>
    internal static PlayerMobile Look(PvpState state, BotBrain brain, PlayerMobile bot)
    {
        var now = Core.TickCount;

        if (now - state.NextSearchAt < 0)
        {
            return null;
        }

        state.NextSearchAt = now + Utility.RandomMinMax(SearchMinMs, SearchMaxMs);

        if (!BotBrain.PlayerCharacterSees(bot.Map, bot.Location))
        {
            state.Why = "no player character sees it";
            return null;
        }

        if (WhyNotSelf(state, brain, bot) is { } why)
        {
            state.Why = why;
            return null;
        }

        PvpStats.Searches++;
        var traits = BotTraits.Of(state.Profile);
        PlayerMobile best = null;
        var bestRatio = 0.0;
        var seen = 0;
        string last = null;

        foreach (var person in bot.Map.GetMobilesInRange<PlayerMobile>(bot.Location, SearchTiles))
        {
            if (person == bot)
            {
                continue;
            }

            seen++;

            if ((WhyNotStart(state, brain, bot, person) ?? (bot.InLOS(person) ? null : "out of sight")) is { } not)
            {
                last = not;
                continue;
            }

            if (!CanWin(bot, person, traits))
            {
                last = "too strong for it";
                continue;
            }

            var ratio = Ratio(bot, person) + (HasGrudge(brain, person) ? 1 : 0);

            if (best == null || ratio > bestRatio)
            {
                best = person;
                bestRatio = ratio;
            }
        }

        if (best == null)
        {
            state.Why = seen == 0 ? "nobody within reach" : $"looked at {seen}: none will do ({last})";
            return null;
        }

        if (PvpReactions.Roll(100) >= Chance(state, brain, best))
        {
            state.Why = $"could attack {BotCombat.Describe(best)}, but let it be this time";
            return null;
        }

        state.Why = null;
        return best;
    }

    private static bool HasGrudge(BotBrain brain, PlayerMobile person) =>
        !BotManager.IsBot(person) && BotStanding.IsGrudge(BotAddons.StandingOf(brain, person));

    internal static int Chance(PvpState state, BotBrain brain, PlayerMobile person) =>
        (state.Role == PvpRole.Hunter ? HunterChance : KillerChance) + (HasGrudge(brain, person) ? GrudgeChance : 0);

    // ---- What happened to whom -----------------------------------------------------

    /// <summary>A real player spoke, struck or did something else that shows there is somebody there.</summary>
    internal static void NoteActed(Mobile m)
    {
        if (m is PlayerMobile { NetState: not null } && !BotManager.IsBot(m))
        {
            Note(_acted, m, IdleMs);
        }
    }

    internal static void NoteDeath(PlayerMobile victim)
    {
        if (BotManager.IsBot(victim.LastKiller))
        {
            Note(_killedByBot, victim, PvpConfig.VictimRestMinutes * 60_000L);
        }

        WatchDead(victim);
    }

    internal static void WatchDead(PlayerMobile ghost)
    {
        if (_dead.Add(ghost) && !_deadTimer.Running)
        {
            Timer.StartTimer(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), CheckDead, out _deadTimer);
        }
    }

    internal static void CheckDead()
    {
        // Removing while enumerating is allowed for HashSet.
        foreach (var m in _dead)
        {
            if (m.Deleted)
            {
                _dead.Remove(m);
            }
            else if (m.Alive)
            {
                _dead.Remove(m);
                Note(_revived, m, RevivedMs);
            }
        }

        if (_dead.Count == 0)
        {
            _deadTimer.Cancel();
        }
    }

    private static void Note(Dictionary<uint, long> when, Mobile m, long keepMs)
    {
        var now = Core.TickCount;

        if (when.Count >= PruneAt)
        {
            // Removing while enumerating is allowed for Dictionary.
            foreach (var (serial, at) in when)
            {
                if (now - at >= keepMs)
                {
                    when.Remove(serial);
                }
            }
        }

        when[m.Serial.Value] = now;
    }

    internal static void NoteKilledByBotForTests(Mobile m) => Note(_killedByBot, m, long.MaxValue);

    internal static void ClearForTests()
    {
        _acted.Clear();
        _revived.Clear();
        _killedByBot.Clear();
        _dead.Clear();
        _deadTimer.Cancel();
    }
}
