// =====================================================================================
//  Shardfolk / BotLoot.cs
//
//  Looting rights for a bot's kills. ModernUO gives creature-corpse looting rights only to
//  mobiles with the Player flag (BaseCreature.GetLootingRights), which bots lack. When a
//  creature dies, this applies the same rule as if bots were players: whoever did the most
//  damage, and everyone close enough behind it, has the right. A bot with the right loots the
//  corpse at once (BotFight), unless a real player has looting rights to it by ModernUO's own
//  rule (Corpse.Aggressors): then the corpse is theirs and no bot touches it.
// =====================================================================================

using System;
using System.Collections.Generic;
using ModernUO.CodeGeneratedEvents;
using Server.Collections;
using Server.Commands;
using Server.Items;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class BotLoot
{
    private const int LootTestGold = 100;

    public static void Configure()
    {
        if (BotConfig.DevCommands)
        {
            CommandSystem.Register("BotLootTest", AccessLevel.GameMaster, BotLootTest_OnCommand);
        }
    }

    [Usage("BotLootTest <bot name> [creature type]")]
    [Description("Spawns a creature (an orc unless named) carrying 100 gold next to the bot and sets it on the bot, and watches the bot ([BotWatch shows the fight and the loot). Only with devCommands.")]
    private static void BotLootTest_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;
        var args = e.ArgString.Trim();

        if (args.Length == 0)
        {
            BotReply.Send(from, "Usage: [BotLootTest <bot name> [creature type]");
            return;
        }

        // Names may have spaces: the last word is a creature type only if it is one.
        var name = args;
        var type = typeof(Orc);
        var space = args.LastIndexOf(' ');

        if (space > 0 && AssemblyHandler.FindTypeByName(args[(space + 1)..]) is { } named &&
            typeof(BaseCreature).IsAssignableFrom(named) && !named.IsAbstract)
        {
            name = args[..space].Trim();
            type = named;
        }

        // A two-word name may be quoted, as for [GoBot.
        name = name.Trim().Trim('"').Trim();

        if (BotManager.FindBrainByName(name) is not { } brain || brain.Body is not { } bot)
        {
            // A misspelt type reads as part of the name: say so when the rest names a bot.
            if (type == typeof(Orc) && space > 0 &&
                BotManager.FindBrainByName(args[..space].Trim().Trim('"').Trim()) is { } meant)
            {
                BotReply.Send(from, $"'{args[(space + 1)..]}' is not a creature type (check the spelling, e.g. OgreLord); bot '{meant.Profile.Name}' found.");
                return;
            }

            BotReply.Send(from, $"No bot named '{name}'.");
            return;
        }

        if (!bot.Alive || bot.Map == null || bot.Map == Map.Internal)
        {
            BotReply.Send(from, $"{bot.Name} is dead or not in the world.");
            return;
        }

        if (brain.IsControlled)
        {
            BotReply.Send(from, $"{bot.Name} is controlled by an add-on (a party companion?): its fights are not BotFight's.");
            return;
        }

        if (Activator.CreateInstance(type) is not BaseCreature foe)
        {
            BotReply.Send(from, $"Could not create a {type.Name}.");
            return;
        }

        var map = bot.Map;
        var spot = BotPopulator.TryFindNearestSpot(map, new Point3D(bot.X + 2, bot.Y, bot.Z), 3, out var p, null, true) ? p : bot.Location;

        foe.PackItem(new Gold(LootTestGold));
        foe.MoveToWorld(spot, map);
        foe.Combatant = bot;

        BotStats.Watch(brain);
        brain.Watch.Add($"[BotLootTest] {BotCombat.Describe(foe)} with {LootTestGold} gold attacks, danger {BotCombat.DangerRatio(bot, foe, BotCombat.CastSkill):F2}");

        BotReply.Send(
            from,
            $"{BotCombat.Describe(foe)} with {LootTestGold} gold (danger {BotCombat.DangerRatio(bot, foe, BotCombat.CastSkill):F2} for {bot.Name}) attacks at {spot}. Watching {bot.Name}: [BotWatch shows the fight and the loot."
        );
    }

    [OnEvent(nameof(CreatureEvents.CreatureDeathEvent))]
    public static void OnCreatureDeath(BaseCreature bc)
    {
        // Not just Controlled: a pet is deleted by now and not Controlled any more.
        if (!BotConfig.Enabled || !bc.IsWild || bc.Summoned || bc.NoKillAwards || bc.IsBonded ||
            bc.Corpse is not Corpse { Deleted: false } corpse || !AnyBotDamaged(bc))
        {
            return;
        }

        if (PlayerHasRights(corpse))
        {
            return;
        }

        foreach (var ds in LootingRights(bc.DamageEntries, bc.HitsMax))
        {
            if (ds.m_HasRight && ds.m_Mobile is PlayerMobile { Alive: true } bot &&
                BotManager.GetBrain(bot) is { IsControlled: false } brain)
            {
                brain.AddKill(corpse);
            }
        }
    }

    /// <summary>Whether a bot did any damage: the cheap test that skips nearly every creature death.</summary>
    private static bool AnyBotDamaged(BaseCreature bc)
    {
        foreach (var de in bc.DamageEntries)
        {
            if (de.DamageGiven > 0 && BotManager.IsBot(de.Damager))
            {
                return true;
            }

            var resp = de.Responsible;

            for (var i = 0; i < resp?.Count; i++)
            {
                if (BotManager.IsBot(resp[i].Damager))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a real player (not a bot) has looting rights to <paramref name="corpse"/> by
    /// ModernUO's own rule; those are the mobiles it lists as the corpse's aggressors.
    /// </summary>
    internal static bool PlayerHasRights(Corpse corpse)
    {
        var list = corpse.Aggressors;

        for (var i = 0; i < list?.Count; i++)
        {
            if (list[i] is { Player: true } m && !BotManager.IsBot(m))
            {
                return true;
            }
        }

        return false;
    }

    private static bool CountsAsPlayer(Mobile m) => m is { Deleted: false } && (m.Player || BotManager.IsBot(m));

    /// <summary>
    /// BaseCreature.GetLootingRights with bots counted as players: the same damage sums (a pet's
    /// damage goes to its master), the same bonus for the last damager, the same share of the top
    /// damage needed for a right.
    /// </summary>
    internal static List<DamageStore> LootingRights(in ValueLinkList<DamageEntry> damageEntries, int hitsMax)
    {
        var rights = new List<DamageStore>();
        DamageStore firstDamager = null;

        foreach (var de in damageEntries.ByDescending())
        {
            var damage = de.DamageGiven;
            var respList = de.Responsible;

            for (var j = 0; j < respList?.Count; ++j)
            {
                var subEntry = respList[j];
                var master = subEntry.Damager;

                if (!CountsAsPlayer(master))
                {
                    continue;
                }

                firstDamager = Credit(rights, master, subEntry.DamageGiven);
                damage -= subEntry.DamageGiven;
            }

            var m = de.Damager;

            if (!CountsAsPlayer(m) || damage <= 0)
            {
                continue;
            }

            firstDamager = Credit(rights, m, damage);
        }

        if (rights.Count == 0)
        {
            return rights;
        }

        if (firstDamager != null)
        {
            firstDamager.m_Damage = (int)(firstDamager.m_Damage * 1.25);
        }

        if (rights.Count > 1)
        {
            rights.Sort();
        }

        var topDamage = rights[0].m_Damage;

        var minDamage = hitsMax switch
        {
            >= 3000 => topDamage / 16,
            >= 1000 => topDamage / 8,
            >= 200  => topDamage / 4,
            _       => topDamage / 2
        };

        for (var i = 0; i < rights.Count; ++i)
        {
            rights[i].m_HasRight = rights[i].m_Damage >= minDamage;
        }

        return rights;
    }

    private static DamageStore Credit(List<DamageStore> rights, Mobile m, int damage)
    {
        for (var k = 0; k < rights.Count; ++k)
        {
            if (rights[k].m_Mobile == m)
            {
                rights[k].m_Damage += damage;
                return rights[k];
            }
        }

        var ds = new DamageStore(m, damage);
        rights.Add(ds);
        return ds;
    }
}
