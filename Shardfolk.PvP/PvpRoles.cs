// =====================================================================================
//  Shardfolk.PvP / PvpRoles.cs
//
//  Which bots are killers and which hunt them. Only adventurers and mages above novice that
//  live on a facet that is on; a percentage of those, so the numbers grow with the population.
//  A role lasts: it is kept with the bot (BotProfile.SetAddonData), and a later pass only fills
//  places that came free. The same record holds what the add-on did to the bot's murder counts,
//  so that it can take back exactly that (PvpMurders).
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using Server.Items;
using Server.Mobiles;

namespace Server.Shardfolk;

public enum PvpRole
{
    None,
    Killer,
    Hunter
}

/// <summary>How a killer's shopping goes (PvpShopping): one for what is missing, one for upgrades, so that neither holds up the other. Not saved.</summary>
public sealed class GearTrips
{
    /// <summary>When it looks again, the failures in a row, and why it bought nothing, for [BotWatch.</summary>
    public long NextAt = Core.TickCount;
    public int Fails;
    public string Why;

    /// <summary>Places in its set where it takes a lesser piece now: instead of which, and how many steps down.</summary>
    public Dictionary<Layer, (Type Aim, int Steps)> SettleFor;
}

/// <summary>What the add-on knows of one bot. The first group is saved with the bot.</summary>
public sealed class PvpState
{
    public PvpRole Role;

    /// <summary>Set by staff ([BotPvpTest): it keeps this role, also none, whatever the shares say.</summary>
    public bool Forced;

    /// <summary>Murder counts this add-on gave and has not taken off yet; the same for the short-term ones and ping-pongs.</summary>
    public int Given;
    public int GivenShort;
    public int GivenPingPongs;

    /// <summary>How far the next count has worn off, 0 to 1: a share, as the pace changes when it lies low.</summary>
    public double Worn;

    public bool LyingLow;

    /// <summary>The armour, shields and weapons it paid for (item serials), while it is a killer (PvpGear).</summary>
    public readonly HashSet<uint> Bought = new();

    /// <summary>The places its set has filled since it was first complete; empty before that. Only these can be "missing" (PvpGear.PlaceOf).</summary>
    public readonly HashSet<Layer> Places = new();

    /// <summary>Places where what it has will do although its level asks for better: the piece it gave up on, and at which level.</summary>
    public readonly Dictionary<Layer, (string Aim, int Level)> GoodEnough = new();

    // ---- Not saved ----------------------------------------------------------------

    public readonly BotProfile Profile;

    public PvpFight Fight;

    /// <summary>The bot's running clock when the counts were last looked at, and when that was last kept.</summary>
    public bool Clocked;
    public long LastRan;
    public long KeptAt;

    public long NextSearchAt = Core.TickCount;

    /// <summary>Why it did not attack when it last looked, for [BotWatch.</summary>
    public string Why;

    /// <summary>Its last corpse, until it is known whether a player looted it.</summary>
    public Corpse Corpse;

    /// <summary>A player took something from it. What lay on it at the last look: gold, and gear it had bought.</summary>
    public bool Looted;
    public int CorpseGold;
    public List<Item> CorpseGear;

    /// <summary>Its trips for missing pieces.</summary>
    public GearTrips Gear = new();

    /// <summary>Its trips for better ones, and the level they are for: they start afresh with each level.</summary>
    public GearTrips Upgrade = new();
    public int UpgradeLevel = -1;

    // Shopkeepers it could not get to, until no other sells what it lacks (PvpShopping).
    public HashSet<Mobile> UnreachedShops;

    public long NextBankAt = Core.TickCount;

    /// <summary>The price of a whole new set, and when that was worked out.</summary>
    public bool SavingKnown;
    public long SavingAt;
    public int Saving;

    public bool Dived;
    public long DivedAt;

    /// <summary>A spot it was shot from without getting at them: no fight starts near it for a while.</summary>
    public Map AvoidMap;
    public Point3D AvoidAt;
    public long AvoidUntil;

    public PvpState(BotProfile profile) => Profile = profile;

    /// <summary>It has a role, and its facet is on.</summary>
    public bool Active => Role != PvpRole.None && PvpFacets.IsHomeOn(Profile);

    private bool IsBlank => Role == PvpRole.None && !Forced && Given <= 0 && GivenShort <= 0 && GivenPingPongs <= 0 &&
        Bought.Count == 0 && Places.Count == 0 && GoodEnough.Count == 0;

    /// <summary>Keeps it with the bot; the next world save writes it.</summary>
    public void Keep()
    {
        Profile.SetAddonData(PvpAddon.DataName, IsBlank ? null : Write());
        BotManager.SaveProfiles();
    }

    // "role;forced;given;short term;ping-pongs;worn;lying low;bought;places;good enough", the last three as lists and only
    // if there is something in them. v2.19.0 wrote and reads the first eight.
    internal string Write()
    {
        var record = string.Create(
            CultureInfo.InvariantCulture,
            $"{Role};{(Forced ? 1 : 0)};{Given};{GivenShort};{GivenPingPongs};{Worn:F5};{(LyingLow ? 1 : 0)}{(Bought.Count > 0 ? ";" : "")}{string.Join(',', Bought)}"
        );

        if (Places.Count == 0 && GoodEnough.Count == 0)
        {
            return record;
        }

        var enough = new List<string>(GoodEnough.Count);

        foreach (var (place, (aim, level)) in GoodEnough)
        {
            enough.Add($"{(int)place}:{aim}:{level}");
        }

        var places = new List<int>(Places.Count);

        foreach (var place in Places)
        {
            places.Add((int)place);
        }

        return $"{record}{(Bought.Count > 0 ? "" : ";")};{string.Join(',', places)};{string.Join(',', enough)}";
    }

    /// <summary>What was kept with the bot, or null if there is nothing (or nothing readable).</summary>
    internal static PvpState Read(BotProfile profile)
    {
        var parts = profile.GetAddonData(PvpAddon.DataName)?.Split(';');

        if (parts is not { Length: >= 7 } || !Enum.TryParse<PvpRole>(parts[0], out var role) ||
            !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var given) ||
            !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var givenShort) ||
            !int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pingPongs) ||
            !double.TryParse(parts[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var worn))
        {
            return null;
        }

        var state = new PvpState(profile)
        {
            Role = role,
            Forced = parts[1] == "1",
            Given = Math.Max(0, given),
            GivenShort = Math.Max(0, givenShort),
            GivenPingPongs = Math.Max(0, pingPongs),
            Worn = double.IsFinite(worn) ? Math.Clamp(worn, 0, 1) : 0,
            LyingLow = parts[6] == "1"
        };

        foreach (var part in parts.Length > 7 ? parts[7].Split(',') : [])
        {
            if (uint.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var serial))
            {
                state.Bought.Add(serial);
            }
        }

        foreach (var part in parts.Length > 8 ? parts[8].Split(',') : [])
        {
            if (byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var place))
            {
                state.Places.Add((Layer)place);
            }
        }

        foreach (var part in parts.Length > 9 ? parts[9].Split(',') : [])
        {
            if (part.Split(':') is { Length: 3 } enough && byte.TryParse(enough[0], NumberStyles.None, CultureInfo.InvariantCulture, out var place) &&
                int.TryParse(enough[2], NumberStyles.None, CultureInfo.InvariantCulture, out var level))
            {
                state.GoodEnough[(Layer)place] = (enough[1], level);
            }
        }

        return state;
    }
}

public static class PvpRoles
{
    // Only bots with a role or with counts to take off: nearly every bot has no entry.
    private static readonly Dictionary<uint, PvpState> _states = new();

    public static Dictionary<uint, PvpState>.ValueCollection All => _states.Values;

    public static PvpState Get(BotBrain brain) => brain == null ? null : _states.GetValueOrDefault(brain.Profile.Serial);

    public static PvpState Get(BotProfile profile) => profile == null ? null : _states.GetValueOrDefault(profile.Serial);

    public static PvpState Get(Mobile bot) => bot == null ? null : _states.GetValueOrDefault(bot.Serial.Value);

    /// <summary>At start-up: what was kept with each bot.</summary>
    internal static void Load()
    {
        _states.Clear();

        foreach (var profile in BotManager.AllBotProfiles)
        {
            if (PvpState.Read(profile) is { } state)
            {
                _states[profile.Serial] = state;

                // Its facet was taken out of the settings while the shard was down.
                if (state.Bought.Count > 0 && !PvpGear.Applies(state))
                {
                    PvpGear.Release(state);
                }
                else if (PvpGear.Applies(state) && World.FindMobile((Serial)profile.Serial) is PlayerMobile { Deleted: false } bot)
                {
                    // Kept by v2.19.0, which did not note its places: before its next level asks for more of them.
                    PvpGear.NoteWhole(state, bot);
                }
            }
        }
    }

    internal static void Forget(uint serial) => _states.Remove(serial);

    /// <summary>Back to what was kept with the bot earlier (null or "": nothing).</summary>
    internal static void Restore(BotProfile profile, string kept)
    {
        _states.GetValueOrDefault(profile.Serial)?.Fight?.End("its record was put back");
        _states.Remove(profile.Serial);
        profile.SetAddonData(PvpAddon.DataName, kept);

        if (PvpState.Read(profile) is { } state)
        {
            _states[profile.Serial] = state;
        }

        BotManager.SaveProfiles();
    }

    internal static void ClearForTests() => _states.Clear();

    /// <summary>An adventurer or mage above novice.</summary>
    public static bool IsEligible(BotProfile profile) =>
        profile.OutfitTier > 0 && (profile.Job.InsensitiveEquals("adventurer") || profile.Job.InsensitiveEquals("mage"));

    /// <summary>How many of <paramref name="eligible"/> bots a share gives: rounded, a half up.</summary>
    public static int Share(int eligible, double percent) =>
        (int)Math.Min(eligible, Math.Round(eligible * percent / 100.0, MidpointRounding.AwayFromZero));

    /// <summary>
    /// Fills the free places on every facet that is on. A bot keeps its role while it is eligible; bots are only let
    /// go at start-up (<paramref name="trim"/>), when the settings now ask for clearly fewer.
    /// </summary>
    public static void Assign(bool trim = false)
    {
        if (!PvpFacets.AnyOn)
        {
            return;
        }

        Dictionary<string, List<BotProfile>> perFacet = null;

        foreach (var brain in BotManager.AllBrains)
        {
            var profile = brain.Profile;

            if (!PvpFacets.IsHomeOn(profile))
            {
                continue;
            }

            if (!IsEligible(profile))
            {
                if (_states.TryGetValue(profile.Serial, out var lost) && !lost.Forced && lost.Role != PvpRole.None)
                {
                    SetRole(profile, PvpRole.None, false);
                }

                continue;
            }

            perFacet ??= new Dictionary<string, List<BotProfile>>(StringComparer.OrdinalIgnoreCase);

            if (!perFacet.TryGetValue(profile.HomeMap, out var list))
            {
                perFacet[profile.HomeMap] = list = new List<BotProfile>();
            }

            list.Add(profile);
        }

        if (perFacet == null)
        {
            return;
        }

        foreach (var profiles in perFacet.Values)
        {
            var killers = Share(profiles.Count, PvpConfig.KillerPercent);

            if (PvpConfig.MaxKillersPerFacet > 0)
            {
                killers = Math.Min(killers, PvpConfig.MaxKillersPerFacet);
            }

            Fill(profiles, PvpRole.Killer, killers, trim);
            Fill(profiles, PvpRole.Hunter, Share(profiles.Count, PvpConfig.HunterPercent), trim);
        }
    }

    private static void Fill(List<BotProfile> profiles, PvpRole role, int wanted, bool trim)
    {
        var have = new List<BotProfile>();
        var free = new List<BotProfile>();

        foreach (var profile in profiles)
        {
            var state = _states.GetValueOrDefault(profile.Serial);

            if (state?.Role == role)
            {
                have.Add(profile);
            }
            else if (state is null or { Role: PvpRole.None, Forced: false })
            {
                free.Add(profile);
            }
        }

        // A population that shrank a little costs nobody its role; a share staff lowered does.
        var spare = wanted == 0 ? 0 : Math.Max(1, wanted / 5);

        if (trim && have.Count > wanted + spare)
        {
            have.Sort((a, b) => Compare(a, b, role));

            for (var i = have.Count - 1; i >= wanted; i--)
            {
                if (!_states[have[i].Serial].Forced)
                {
                    SetRole(have[i], PvpRole.None, false);
                }
            }

            return;
        }

        if (have.Count >= wanted)
        {
            return;
        }

        free.Sort((a, b) => Compare(a, b, role));

        for (var i = 0; i < free.Count && have.Count + i < wanted; i++)
        {
            SetRole(free[i], role, false);
        }
    }

    // Best suited first; without traits (all neutral), and between equals, a fixed order by serial.
    private static int Compare(BotProfile a, BotProfile b, PvpRole role)
    {
        var byScore = Score(b, role).CompareTo(Score(a, role));
        return byScore != 0 ? byScore : Mix(a.Serial).CompareTo(Mix(b.Serial));
    }

    /// <summary>Killers are brave and cold, hunters brave and warm.</summary>
    internal static int Score(BotProfile profile, PvpRole role)
    {
        var traits = BotTraits.Of(profile);
        return role == PvpRole.Killer ? traits.Nerve - traits.Warmth : traits.Nerve + traits.Warmth;
    }

    // Bots made together have serials in a row; spread them.
    private static uint Mix(uint serial) => (serial ^ serial >> 15) * 2654435761;

    /// <summary>Gives the bot a role, or none. Its murder counts stay and wear off.</summary>
    public static PvpState SetRole(BotProfile profile, PvpRole role, bool forced)
    {
        if (!_states.TryGetValue(profile.Serial, out var state))
        {
            _states[profile.Serial] = state = new PvpState(profile);
        }

        if (state.Role != role)
        {
            state.Fight?.End("it has another role now");
            state.LyingLow = false;
        }

        var wasKiller = state.Role == PvpRole.Killer;
        state.Role = role;
        state.Forced = forced;
        state.Keep();

        // After the change: from now on the core treats its gear as it does any other bot's.
        if (wasKiller && role != PvpRole.Killer)
        {
            PvpGear.Release(state);
        }

        return state;
    }

    /// <summary>Killers or hunters that live on this facet.</summary>
    public static int Count(Map map, PvpRole role)
    {
        var n = 0;

        foreach (var state in _states.Values)
        {
            if (state.Role == role && map.Name.InsensitiveEquals(state.Profile.HomeMap))
            {
                n++;
            }
        }

        return n;
    }

    // Back to being ordinary bots at once: they need not stay in sight any more.
    internal static void OnSwitchedOff(Map map)
    {
        foreach (var state in _states.Values)
        {
            if (!map.Name.InsensitiveEquals(state.Profile.HomeMap))
            {
                continue;
            }

            if (state.Role == PvpRole.Killer)
            {
                PvpGear.Release(state);
            }

            if (World.FindMobile((Serial)state.Profile.Serial) is { } body)
            {
                BotManager.GetBrain(body)?.StayInWorld(0);
            }
        }
    }
}
