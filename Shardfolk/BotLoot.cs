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

using System.Collections.Generic;
using ModernUO.CodeGeneratedEvents;
using Server.Collections;
using Server.Items;
using Server.Mobiles;

namespace Server.Shardfolk;

public static class BotLoot
{
    [OnEvent(nameof(CreatureEvents.CreatureDeathEvent))]
    public static void OnCreatureDeath(BaseCreature bc)
    {
        if (!BotConfig.Enabled || bc.Controlled || bc.Summoned || bc.NoKillAwards || bc.IsBonded ||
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
