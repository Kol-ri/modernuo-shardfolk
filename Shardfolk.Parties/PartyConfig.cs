// =====================================================================================
//  Shardfolk.Parties / PartyConfig.cs
//
//  Settings for the party companion add-on, read once at start-up from modernuo.json
//  under "shardfolk.parties.*" (e.g. "shardfolk.parties.maxPerPlayer": "2"). A missing
//  key uses the default here; keys are never written back. Shardfolk.Parties/README.md lists every key.
// =====================================================================================

namespace Server.Shardfolk;

public static class PartyConfig
{
    private static int Int(string key, int defaultValue) => ServerConfiguration.GetSetting(ShardfolkSettings.Key("parties." + key), defaultValue);

    private static bool Bool(string key, bool defaultValue) => ServerConfiguration.GetSetting(ShardfolkSettings.Key("parties." + key), defaultValue);

    private static double Double(string key, double defaultValue) => ServerConfiguration.GetSetting(ShardfolkSettings.Key("parties." + key), defaultValue);

    /// <summary>shardfolk.parties.enabled: off = the add-on does not register; bots answer
    /// party invites as ModernUO does for any NPC.</summary>
    public static readonly bool Enabled = Bool("enabled", true);

    /// <summary>shardfolk.parties.maxPerPlayer: bots one player may have in their party.</summary>
    public static readonly int MaxPerPlayer = Int("maxPerPlayer", 3);

    /// <summary>shardfolk.parties.minCombatSkill: a bot only joins if a weapon skill or Magery
    /// is at least this. Crafters, miners and socialites usually aren't, so they decline.</summary>
    public static readonly double MinCombatSkill = Double("minCombatSkill", 40.0);

    /// <summary>shardfolk.parties.inviteRange: the inviter must be this close (party "Add"
    /// already limits it to 8).</summary>
    public static readonly int InviteRange = Int("inviteRange", 12);

    /// <summary>shardfolk.parties.thinkMs: how often a companion thinks. 200 ms = one step per
    /// tick at running speed.</summary>
    public static readonly int ThinkMs = Int("thinkMs", 200);

    /// <summary>shardfolk.parties.followDistance: tiles behind the master when idle.</summary>
    public static readonly int FollowDistance = Int("followDistance", 3);

    /// <summary>shardfolk.parties.scanRange: how far it looks for foes.</summary>
    public static readonly int ScanRange = Int("scanRange", 12);

    /// <summary>shardfolk.parties.aggroRange: Aggressive stance attacks hostiles this close to
    /// the master.</summary>
    public static readonly int AggroRange = Int("aggroRange", 8);

    /// <summary>shardfolk.parties.leash: drops a foe that gets this far from the master or
    /// its stay spot.</summary>
    public static readonly int Leash = Int("leash", 14);

    /// <summary>shardfolk.parties.orderLeash: the leash for a foe it was told to attack.</summary>
    public static readonly int OrderLeash = Int("orderLeash", 24);

    /// <summary>shardfolk.parties.rangedDistance: archers and mages fight from here.</summary>
    public static readonly int RangedDistance = Int("rangedDistance", 6);

    /// <summary>shardfolk.parties.spellRange.</summary>
    public static readonly int SpellRange = Int("spellRange", 10);

    /// <summary>shardfolk.parties.healSearchRange: out of combat, walks this far to bandage
    /// a friend.</summary>
    public static readonly int HealSearchRange = Int("healSearchRange", 12);

    /// <summary>shardfolk.parties.healPercent / selfHealPercent: heal party members at or
    /// below this % of their hits, and the bot itself at its own threshold.</summary>
    public static readonly int HealPercent = Int("healPercent", 70);
    public static readonly int SelfHealPercent = Int("selfHealPercent", 60);

    /// <summary>shardfolk.parties.manaReservePercent: mana kept back for healing; attack
    /// spells stop below it.</summary>
    public static readonly int ManaReservePercent = Int("manaReservePercent", 30);

    /// <summary>shardfolk.parties.catchUpRange / catchUpDelaySeconds: master farther than this
    /// (or on another facet, e.g. after a recall) for that long: the bot "recalls" to them.</summary>
    public static readonly int CatchUpRange = Int("catchUpRange", 30);
    public static readonly int CatchUpDelaySeconds = Int("catchUpDelaySeconds", 4);

    /// <summary>shardfolk.parties.stuckSeconds: no progress toward the master for this long: the
    /// bot sidesteps and tries a fresh path; still stuck after three times this, it says so.</summary>
    public static readonly int StuckSeconds = Int("stuckSeconds", 8);

    /// <summary>shardfolk.parties.chaseStuckSeconds: chasing a foe out of attack range without
    /// getting any closer for this long (or with no path to it): it gives that foe up.</summary>
    public static readonly int ChaseStuckSeconds = Int("chaseStuckSeconds", 4);

    /// <summary>shardfolk.parties.unreachableSeconds: a foe (or shop) it gave up on is ignored this
    /// long, unless it comes to hit the companion in melee range.</summary>
    public static readonly int UnreachableSeconds = Int("unreachableSeconds", 30);

    /// <summary>shardfolk.parties.companionUpgrades: a companion with an outfit upgrade waiting
    /// buys it while its master stands still in town (upgradeIdleSeconds) and the shop is within
    /// upgradeShopRange of the master. Off = it buys only after it leaves the party.</summary>
    public static readonly bool CompanionUpgrades = Bool("companionUpgrades", true);
    public static readonly int UpgradeIdleSeconds = Int("upgradeIdleSeconds", 20);
    public static readonly int UpgradeShopRange = Int("upgradeShopRange", 15);

    /// <summary>shardfolk.parties.reviveSeconds: a dead companion follows as a ghost and comes
    /// back to life after this long.</summary>
    public static readonly int ReviveSeconds = Int("reviveSeconds", 45);

    /// <summary>shardfolk.parties.outfit / armor: give a joining bot a combat kit from the core's
    /// outfit builder (weapon and shield by its best weapon skill and level, spellbook, and with
    /// armor, armour for its level). With shardfolk.outfits on, adventurers and mages that have had
    /// their outfit pass already wear theirs and get none. Everything given is blessed and
    /// immovable, so it cannot be looted from a dead companion.</summary>
    public static readonly bool Outfit = Bool("outfit", true);
    public static readonly bool Armor = Bool("armor", true);

    /// <summary>shardfolk.parties.freeSupplies: keep bandages, reagents and arrows topped up
    /// (blessed), checked every supplySeconds. Off = companions run dry.</summary>
    public static readonly bool FreeSupplies = Bool("freeSupplies", true);
    public static readonly int SupplySeconds = Int("supplySeconds", 30);
    public static readonly int Bandages = Int("bandages", 30);
    public static readonly int Reagents = Int("reagents", 20);
    public static readonly int Arrows = Int("arrows", 100);

    /// <summary>shardfolk.parties.growthRate: scales what a companion learns from a kill it
    /// helped with (skill points and the chance of +1 to a stat). 0 = no growth.</summary>
    public static readonly double GrowthRate = Double("growthRate", 1.0);

    /// <summary>shardfolk.parties.danger: off = companions do not rate foes, warn, or refuse
    /// hopeless fights.</summary>
    public static readonly bool Danger = Bool("danger", true);

    /// <summary>shardfolk.parties.dangerWarn / dangerRefuse: a foe's threat divided by the
    /// companion's power (see CompanionDanger). At or above dangerWarn it warns its master once;
    /// at or above dangerRefuse it will not pick the foe itself and wants an order twice.</summary>
    public static readonly double DangerWarn = Double("dangerWarn", 1.0);
    public static readonly double DangerRefuse = Double("dangerRefuse", 3.0);
}
