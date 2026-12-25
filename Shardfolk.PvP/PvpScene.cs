// =====================================================================================
//  Shardfolk.PvP / PvpScene.cs
//
//  [BotPvpTest scene: test help for one member of staff and one player character. A scene picks
//  a fitting bot, brings it to the player, holds it for a countdown and then sets off the very
//  attack [BotPvpTest attack does. It lifts no protection but the rest times between its bot and
//  that player. What happens is told to the staff member and the console log ("PvP test: ...").
//
//  Only with devCommands. Without a scene the rest of the add-on asks one null reference
//  (PvpScene.Of) and nothing else.
//
//  Putting back: what a borrowed bot was (place, role, counts) and owned (PvpSceneGoods: gold,
//  gear, supplies) is kept with its profile while the scene lasts. ModernUO does not save the world
//  when it stops, so after a save in the middle of a scene the next start finds that record and
//  puts the bot back (PutBackLeftovers). The hold itself is only in memory (BotBrain.Rooted).
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using Server.Engines.PartySystem;
using Server.Engines.PlayerMurderSystem;
using Server.Items;
using Server.Logging;
using Server.Mobiles;
using Server.Multis;

namespace Server.Shardfolk;

public sealed class PvpScene
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(PvpScene));

    /// <summary>The key of a borrowed bot's record in BotProfile.GetAddonData.</summary>
    internal const string UndoName = "pvp-scene";

    internal const string Names = "attack, hunter, red, loot, shop, upgrade, friend, bots";

    internal const int StaffTiles = 12;
    internal const int CountdownMs = 10_000;
    internal const int FriendMs = 2 * 60 * 1000;
    internal const int RedCounts = 6;

    private const int TickMs = 200;
    private const int BringTiles = 6;

    // A held or waiting bot is paused again and again, never for long: nothing to undo later.
    private const int PauseMs = 1000;

    // A chase told once is not told again until it has rested this long.
    private const int ChaseGapMs = 5000;

    private const int Bandages = 30;
    private const int Reagents = 30;
    private const int Ammo = 100;

    private enum Part
    {
        Main,
        Victim,
        Friend
    }

    private sealed class Actor
    {
        public BotBrain Brain;
        public Part Part;

        /// <summary>It takes no step and plans nothing.</summary>
        public bool Held;

        /// <summary>It is in the player's party, under the control of whoever runs companions.</summary>
        public bool Joined;

        /// <summary>It goes shopping by itself and is not kept in place meanwhile.</summary>
        public bool OnTrip;

        /// <summary>What it owned before the scene.</summary>
        public PvpSceneGoods Goods;

        public PlayerMobile Body => Brain.Body is { Deleted: false } body ? body : null;

        public string Name => Brain.Profile.Name;
    }

    internal static PvpScene Current { get; private set; }

    /// <summary>The scene this bot plays in, or null.</summary>
    internal static PvpScene Of(BotBrain brain) => Current is { } scene && scene.Find(brain) != null ? scene : null;

    private readonly Mobile _staff;
    private readonly PlayerMobile _player;
    private readonly string _name;
    private readonly List<Actor> _actors = new();

    private TimerExecutionToken _timer;
    private bool _over;

    // The next thing the scene does, and when.
    private Action _next;
    private long _nextAt;

    private bool _flagged;
    private bool _chased;
    private long _chasedAt;
    private readonly HashSet<Serial> _helpers = new();

    // scene shop and upgrade: the purchase it sets out for.
    private PvpShopping.Offer? _offer;

    private PvpScene(Mobile staff, PlayerMobile player, string name)
    {
        _staff = staff;
        _player = player;
        _name = name;
    }

    private Actor Main => _actors.Find(a => a.Part == Part.Main);

    private Actor Find(BotBrain brain)
    {
        foreach (var actor in _actors)
        {
            if (actor.Brain == brain)
            {
                return actor;
            }
        }

        return null;
    }

    // ---- What the rest of the add-on asks and tells ----------------------------------------

    /// <summary>Its bot does nothing at all yet: the countdown runs.</summary>
    internal bool Waits(BotBrain brain) => _next != null && Find(brain) is { Part: Part.Main };

    /// <summary>The rest times (just revived, killed by a bot lately) do not count between the scene's bot and its player.</summary>
    internal static bool LiftsRest(BotBrain brain, Mobile person) =>
        Current is { } scene && scene._player == person && scene.Find(brain) is { Part: Part.Main };

    /// <summary>One line to the staff member and the same to the log. It names no real player.</summary>
    internal void Note(string line) => Tell(_staff, line);

    /// <summary>Tests listen here.</summary>
    internal static Action<string> ToldForTests;

    private static void Tell(Mobile staff, string line)
    {
        ToldForTests?.Invoke(line);
        BotReply.Send(staff, line);
        logger.Information("PvP test: {Line}", line);
    }

    private string Who(Mobile m) =>
        m == null ? "nobody" : m == _player ? "the player" : BotManager.IsBot(m) ? m.Name : BotCombat.Describe(m);

    internal void Attacks(PlayerMobile bot, Mobile foe, bool defending) =>
        Note($"{bot.Name} attacks {Who(foe)}{(defending ? ", who struck first" : "")}");

    internal void TurnsTo(PlayerMobile bot, Mobile foe) => Note($"{bot.Name} turns to {Who(foe)}");

    internal void Chases(PlayerMobile bot, Mobile foe)
    {
        var now = Core.TickCount;

        if (!_chased || now - _chasedAt >= ChaseGapMs)
        {
            Note($"{bot.Name} chases {Who(foe)}, {BotEconomy.Distance(bot.Location, foe.Location)} tiles away");
        }

        _chased = true;
        _chasedAt = now;
    }

    internal void RunsAway(PlayerMobile bot, string why) =>
        Note(why == PvpFight.AtLine ? $"{bot.Name} stopped at the guard line and turns back" : $"{bot.Name} runs away ({why})");

    internal void Looted(PlayerMobile bot, Mobile looter)
    {
        Find(BotManager.GetBrain(bot))?.Goods.LostTo(looter, 0);
        Note($"{bot.Name} was looted by {Who(looter)}");
    }

    /// <summary>A purchase during the scene, which is undone at its end.</summary>
    internal void Bought(PlayerMobile bot, Item item, int price, Mobile vendor) =>
        Find(BotManager.GetBrain(bot))?.Goods.Bought(item, price, vendor);

    /// <summary>Where a piece goes that a bought one replaces: it is not deleted, as it goes back on at the end.</summary>
    internal Action<Item> TakenOff(PlayerMobile bot) =>
        Find(BotManager.GetBrain(bot)) is { Goods: { } goods } ? item => goods.PutAside(bot, item) : null;

    /// <summary>The bot took this from a body.</summary>
    internal void Took(PlayerMobile bot, PlayerMobile victim, Type type, int amount)
    {
        Find(BotManager.GetBrain(bot))?.Goods.Took(victim, type, amount);
        Note($"{bot.Name} took {amount} {PvpGear.NameOf(type)} from {Who(victim)}'s body");
    }

    internal void LeavesBody(PlayerMobile bot, Corpse corpse)
    {
        var left = new List<string>();

        foreach (var item in corpse.Items)
        {
            if (item.Movable)
            {
                left.Add(item.Amount > 1 ? $"{item.Amount} {PvpGear.NameOf(item.GetType())}" : PvpGear.NameOf(item.GetType()));
            }
        }

        Note($"{bot.Name} is done at the body; it left there: {(left.Count > 0 ? string.Join(", ", left) : "nothing")}");
    }

    /// <summary>A player took gold or gear off the body of one of its bots.</summary>
    internal void TookFrom(BotProfile profile, Mobile looter, int gold, List<Item> gear)
    {
        if (_actors.Find(a => a.Brain.Profile == profile) is not { } actor)
        {
            return;
        }

        actor.Goods.LostTo(looter, gold);
        var what = new List<string>();

        if (gold > 0)
        {
            what.Add($"{gold} gold");
        }

        foreach (var item in gear ?? [])
        {
            what.Add(PvpGear.NameOf(item.GetType()));
        }

        Note($"{Who(looter)} took {string.Join(", ", what)} from {actor.Name}'s body");
    }

    internal void Died(PlayerMobile victim)
    {
        var killer = victim.LastKiller;

        if (victim == _player)
        {
            Note(BotManager.IsBot(killer) ? $"{killer.Name} killed the player" : $"the player died (killed by {Who(killer)})");
        }
        else if (BotManager.GetBrain(victim) is { } brain && Find(brain) is { } actor)
        {
            actor.Goods.NoteBody(victim.Corpse as Corpse);
            Note($"{victim.Name} was killed by {Who(killer)}");
        }
    }

    /// <summary>A killer's kill gave no murder count: staff would look for one.</summary>
    internal void NoCount(PlayerMobile killer, PlayerMobile victim)
    {
        if (victim == _player && PvpRoles.Get(killer) is { Role: PvpRole.Killer })
        {
            Note(
                PlayerMurderSystem.IsRecentlyReported(victim, killer)
                    ? $"no murder count for {killer.Name}: it had one for the player in the last 10 minutes"
                    : $"no murder count for {killer.Name}: the player was a criminal or murderer when it attacked, or struck first"
            );
        }
    }

    internal static void OnSwitchedOff(Map map)
    {
        if (Current is { } scene && scene._player.Map == map)
        {
            scene.End("PvP by bots was switched off here");
        }
    }

    internal static void OnShutdown() => Current?.End("the shard stops");

    // ---- The commands ----------------------------------------------------------------------

    /// <summary>[BotPvpTest scene name.</summary>
    internal static void Start(Mobile staff, string name)
    {
        if (Array.IndexOf(Names.Split(", "), name) < 0)
        {
            BotReply.Send(staff, 33, $"There is no scene \"{name}\". Scenes: {Names}.");
            return;
        }

        if (FindPlayer(staff, out var player) is { } nobody)
        {
            Tell(staff, $"scene {name} not started: {nobody}");
            return;
        }

        if (WhyNotPlayer(player, name) is { } why)
        {
            Tell(staff, $"scene {name} not started: the player character {why}");
            return;
        }

        var scene = new PvpScene(staff, player, name);

        // The last scene ends first; only for an attack a companion the player invited stays, or it could never help.
        if (Current is { } last)
        {
            last.End($"scene {name} is next", last._player == player && name == "attack" ? scene : null);
        }

        Current = scene;
        var refusal = scene.Prepare();

        if (refusal != null)
        {
            scene.Note($"scene {name} not started: {refusal}");
        }

        if (scene._actors.Count == 0)
        {
            Current = null;
            return;
        }

        Timer.StartTimer(TimeSpan.FromMilliseconds(TickMs), TimeSpan.FromMilliseconds(TickMs), scene.Tick, out scene._timer);
    }

    /// <summary>[BotPvpTest hurt.</summary>
    internal static void Hurt(Mobile staff)
    {
        if (!TryMain(staff, out var scene, out var actor))
        {
            return;
        }

        if (actor.Body is not { Alive: true } bot)
        {
            BotReply.Send(staff, 33, $"{actor.Name} is dead.");
            return;
        }

        // Hurt now, it would refuse to attack when the countdown ends.
        if (scene.Waits(actor.Brain))
        {
            BotReply.Send(staff, 33, $"The countdown still runs: {actor.Name} would not attack hurt. Hurt it once it fights.");
            return;
        }

        bot.Hits = Math.Max(1, bot.HitsMax / 10);
        scene.Note($"{bot.Name} is hurt: {bot.Hits} of {bot.HitsMax} health{(actor.Brain.InFight ? "" : ", but it is in no fight")}");
    }

    /// <summary>[BotPvpTest back.</summary>
    internal static void Back(Mobile staff)
    {
        if (!TryMain(staff, out var scene, out var actor))
        {
            return;
        }

        if (actor.Joined)
        {
            BotReply.Send(staff, 33, $"{actor.Name} is in the player's party and comes along by itself.");
            return;
        }

        if (actor.Body is not { } bot || scene.FindSpot(bot, 2, default) is not { } spot)
        {
            BotReply.Send(staff, 33, $"There is no free spot beside the player for {actor.Name}.");
            return;
        }

        if (actor.Part == Part.Main)
        {
            scene._next = null;
            actor.Held = scene._name == "red";
        }

        scene._helpers.Clear();
        Settle(actor);
        Refresh(bot);
        bot.MoveToWorld(spot, scene._player.Map);
        bot.Direction = bot.GetDirectionTo(scene._player);
        scene.Hold(actor);
        scene.Note($"{bot.Name} was brought back beside the player, healed; it starts nothing until the next scene");
    }

    /// <summary>[BotPvpTest done.</summary>
    internal static void Done(Mobile staff)
    {
        if (Current is not { } scene)
        {
            BotReply.Send(staff, 33, "There is no scene.");
            return;
        }

        scene.End("done");
    }

    // The bot hurt and back are about: the attacker, or the friend while it is the only one.
    private static bool TryMain(Mobile staff, out PvpScene scene, out Actor actor)
    {
        scene = Current;
        actor = scene?.Main ?? scene?._actors[0];

        if (actor == null)
        {
            BotReply.Send(staff, 33, $"There is no scene. [BotPvpTest scene <name>: {Names}.");
            return false;
        }

        return true;
    }

    // ---- The player --------------------------------------------------------------------------

    private static string FindPlayer(Mobile staff, out PlayerMobile player)
    {
        player = null;
        var map = staff.Map;

        if (map == null || map == Map.Internal)
        {
            return "you are not in the world";
        }

        foreach (var m in map.GetMobilesInRange<PlayerMobile>(staff.Location, StaffTiles))
        {
            if (m.NetState == null || m.AccessLevel > AccessLevel.Player || BotManager.IsBot(m))
            {
                continue;
            }

            if (player != null)
            {
                return $"there is more than one player character within {StaffTiles} tiles of you";
            }

            player = m;
        }

        return player == null ? $"there is no player character within {StaffTiles} tiles of you" : null;
    }

    // Nobody fights in these, and shops are in towns.
    private static bool IsShopping(string scene) => scene is "shop" or "upgrade";

    private static string WhyNotPlayer(PlayerMobile player, string scene) =>
        !player.Alive ? "is dead" :
        player.Young ? "is Young" :
        player.Hidden ? "is hidden" :
        BaseHouse.FindHouseAt(player) != null ? "is in a house" :
        PvpTargets.IsIdle(player, Core.TickCount) ? "has not moved, spoken or fought for 10 minutes: let it take a few steps" :
        scene == "loot" && !CarriesLoot(player) ? "carries no loose gold and no reagents: put some in its pack, and something a killer must not take" :
        !IsShopping(scene) && PvpGuards.NearLine(player.Map, player.Location) ? $"is within reach of guards ({PvpGuards.LineTiles} tiles)" :
        player.HasTrade ? "is in a trade" :
        PvpTargets.WhyOff(player) is { } off ? $"is where no bot fights: {off}" : null;

    private static bool CarriesLoot(PlayerMobile player)
    {
        foreach (var item in player.Backpack?.Items ?? [])
        {
            if (item is Gold or BaseReagent && PvpLoot.IsLoot(item))
            {
                return true;
            }
        }

        return false;
    }

    // ---- Picking ------------------------------------------------------------------------------

    /// <summary>Picks, brings and holds the bots, and plans what comes next. The reason if it cannot; then nothing was moved.</summary>
    private string Prepare()
    {
        switch (_name)
        {
            case "attack":
            case "loot":
                {
                    return Bring(
                            PickAttacker(PvpRole.Killer),
                            $"killer that is free{_poor} (or each has a murder count for this player from the last 10 minutes)"
                        ) ??
                        Then(CountdownMs, $"then it attacks the player{(_name == "loot" ? ": let it win, and watch the body" : "")}", () => Attack(_player));
                }
            case "shop":
                {
                    return PrepareShop();
                }
            case "upgrade":
                {
                    return PrepareUpgrade();
                }
            case "hunter":
                {
                    return Bring(PickAttacker(PvpRole.Hunter), "hunter that is free") ??
                        Then(CountdownMs, "then it tries the player", HunterTries);
                }
            case "red":
                {
                    var refusal = Bring(PickRed(), $"killer that is free with fewer than {RedCounts} murder counts{_poor}");

                    if (refusal != null)
                    {
                        return refusal;
                    }

                    PvpMurders.SetForTest(PvpRoles.Get(Main.Brain), Main.Body, RedCounts);
                    return Then(CountdownMs, "then it is at half health and yours to attack", () =>
                        {
                            Main.Body.Hits = Math.Max(1, Main.Body.HitsMax / 2);
                            Note($"{Main.Name} is ready: red, half health, held in place; it fights back when struck");
                        }
                    );
                }
            case "friend":
                {
                    if (_player.Murderer)
                    {
                        return "the player character is a murderer, whom no bot joins";
                    }

                    return Bring(PickFriend(), "fighter that is free and joins players", Part.Friend) ??
                        Then(FriendMs, "it waits that long for the player's party invitation", () => End("nobody invited it"));
                }
            default:
                {
                    var killer = PickAttacker(PvpRole.Killer, false);
                    var victim = killer == null ? null : PickVictim(killer);

                    return killer == null ? $"there is no killer that is free{_poor}" :
                        Bring(killer, null, Part.Main, victim) ??
                        Then(CountdownMs, $"then {killer.Profile.Name} attacks {victim!.Profile.Name}", () => Attack(victim.Body));
                }
        }
    }

    private string Then(int ms, string what, Action next)
    {
        _next = next;
        _nextAt = Core.TickCount + ms;
        Note($"countdown: {ms / 1000} seconds, {what}");
        return null;
    }

    // ---- scene shop ------------------------------------------------------------------------------

    /// <summary>
    /// A killer, one with a whole set of its own if there is one, lacks a piece that a shop near the player sells and goes to buy it.
    /// </summary>
    private string PrepareShop()
    {
        BotBrain best = null;
        var bestWhole = false;

        foreach (var state in PvpRoles.All)
        {
            if (!IsFree(state, PvpRole.Killer, out var brain, out var bot) || bot.Murderer)
            {
                continue;
            }

            var missing = PvpGear.Missing(state, bot);
            var whole = missing.Count == 0;

            if (best != null && (bestWhole || !whole))
            {
                continue;
            }

            var wanted = whole ? PvpGear.Needs(state, bot) : missing;
            var budget = PvpShopping.Budget(state, bot);
            wanted.RemoveAll(need => !BotPrices.TryGetNpcPrice(need.Best, out var price) || price > budget);

            if (wanted.Count > 0 && PvpShopping.FindOffer(brain, bot, _player.Location, wanted, wanted.ConvertAll(need => need.Best)) is { } offer)
            {
                best = brain;
                bestWhole = whole;
                _offer = offer;
            }
        }

        if (Bring(
                best,
                $"killer that is free, not red, can pay for a piece of its set and has a shop for it within {PvpShopping.SearchTiles} tiles of the player by road"
            ) is { } refusal)
        {
            return refusal;
        }

        var main = Main;
        var trip = _offer!.Value;
        var name = PvpGear.NameOf(trip.Type);
        var role = PvpRoles.Get(best);

        if (PvpGear.Find(role, main.Body, trip.Need) is { } own)
        {
            main.Goods.PutAside(main.Body, own);
            Note($"{main.Name} lacks its {name}, as if a player had looted it, and is done lying low");
        }
        else
        {
            Note($"{main.Name} has not bought its {name} yet; it wears free pieces until then");
        }

        return Then(CountdownMs, "then it goes shopping: follow it", GoShopping);
    }

    // ---- scene upgrade ---------------------------------------------------------------------------

    /// <summary>
    /// A killer with a whole set, one piece of it from a lower level, goes to buy the better one. First choice is a killer
    /// that really wears such a piece; else the scene lends it one and keeps its own until the end.
    /// </summary>
    private string PrepareUpgrade()
    {
        BotBrain best = null;
        var bestRank = -1;

        foreach (var state in PvpRoles.All)
        {
            if (!IsFree(state, PvpRole.Killer, out var brain, out var bot) || bot.Murderer || !HasOrCanBuySet(state, bot, out var whole))
            {
                continue;
            }

            // What it lacks of its set the scene buys first (Place).
            var budget = PvpShopping.Budget(state, bot) - (whole ? 0 : PvpGear.PriceOf(PvpGear.Missing(state, bot)));
            var wanted = PvpGear.Needs(state, bot);
            wanted.RemoveAll(need => !BotPrices.TryGetNpcPrice(need.Best, out var price) || price > budget);

            var lower = wanted.FindAll(need => PvpGear.Find(state, bot, need) is { } own && PvpGear.IsBetter(bot, need.Best, own));
            var rank = whole ? 2 : 1;

            if (rank > bestRank && FindUpgrade(brain, bot, lower) is { } real)
            {
                best = brain;
                bestRank = rank;
                _offer = real;
                continue;
            }

            wanted.RemoveAll(need => need.Types.Length < 2);
            rank = whole ? 1 : 0;

            if (rank > bestRank && FindUpgrade(brain, bot, wanted) is { } lent)
            {
                best = brain;
                bestRank = rank;
                _offer = lent;
            }
        }

        if (Bring(
                best,
                $"killer that is free, not red{_poor}, can pay for one better piece besides, and has a shop for it within {PvpShopping.SearchTiles} tiles of the player by road"
            ) is { } refusal)
        {
            return refusal;
        }

        var main = Main;
        var body = main.Body;
        var trip = _offer!.Value;
        var role = PvpRoles.Get(best);
        var worn = PvpGear.Find(role, body, trip.Need);
        var isLent = !PvpGear.IsBetter(body, trip.Type, worn);

        if (isLent)
        {
            main.Goods.PutAside(body, worn);
            worn = trip.Need.Types[1].CreateInstance<Item>();
            main.Goods.Lend(worn);
            body.Backpack.DropItem(worn);
            PvpGear.NoteBought(role, worn);
            BotOutfits.WearOwn(body, role.Profile, worn, TakenOff(body));
        }

        Note(
            $"{main.Name} has a whole set of its own; its {PvpGear.NameOf(worn.GetType())} is from a lower level{(isLent ? " (lent by the scene)" : "")}, " +
            $"and its level now asks for {PvpGear.NameOf(trip.Type)}"
        );

        return Then(CountdownMs, "then it goes shopping: follow it", GoShopping);
    }

    private PvpShopping.Offer? FindUpgrade(BotBrain brain, PlayerMobile bot, List<GearNeed> wanted) =>
        wanted.Count > 0 && PvpShopping.FindOffer(brain, bot, _player.Location, wanted, wanted.ConvertAll(need => need.Best)) is { } offer
            ? offer with { Upgrade = true }
            : null;

    private void GoShopping()
    {
        var main = Main;
        var offer = _offer!.Value;
        LetGo(main);
        main.OnTrip = true;
        Note(
            $"{main.Name} sets out for {offer.Vendor.Name}, {(offer.Listing != null ? "a bot's shop" : "an NPC shop")} at {offer.Vendor.X} {offer.Vendor.Y}, " +
            $"{BotEconomy.Distance(main.Body.Location, offer.Vendor.Location)} tiles away: {PvpGear.NameOf(offer.Type)} for {offer.Price} gold"
        );
    }

    /// <summary>Its bot plans what it does next (<see cref="IBotAddon.PlanGoal"/>).</summary>
    internal bool PlansTrip(PvpState state, BotBrain brain, PlayerMobile bot, Queue<BotStep> plan)
    {
        if (_offer is not { } offer || Find(brain) is not { Part: Part.Main, OnTrip: true })
        {
            return false;
        }

        _offer = null;
        PvpShopping.PlanTrip(state, brain, bot, offer, plan);
        return true;
    }

    /// <summary>The purchase is made, or came to nothing: it waits there for the end of the scene.</summary>
    internal void TripOver(string why)
    {
        if (Main is not { OnTrip: true } main)
        {
            return;
        }

        main.OnTrip = false;

        if (why != null)
        {
            Note(why);
        }
    }

    // ---- What a killer needs for a fight -----------------------------------------------------------

    // For a refusal: the killers that were free but too poor.
    private string _poor = "";

    /// <summary>A killer attacks nobody without a set of its own: it has one, or can pay for what is missing.</summary>
    private bool HasOrCanBuySet(PvpState state, PlayerMobile bot, out bool whole)
    {
        var missing = PvpGear.Missing(state, bot);
        whole = missing.Count == 0;
        var lacks = PvpGear.PriceOf(missing) - PvpShopping.Budget(state, bot);

        if (whole || lacks <= 0)
        {
            return true;
        }

        if (_poor.Length == 0 || lacks < _leastLacking)
        {
            _leastLacking = lacks;
            _poor = $" and has, or can pay for, a set of its own (the nearest to it is {bot.Name}, {lacks} gold short)";
        }

        return false;
    }

    private long _leastLacking;

    /// <summary>What it lacks of its set, at the NPC price and with its own gold, without the way there; undone at the end.</summary>
    private void BuySet(Actor actor, PvpState state, PlayerMobile bot)
    {
        var names = new List<string>();
        var paid = 0;

        foreach (var need in PvpGear.Missing(state, bot))
        {
            if (!BotPrices.TryGetNpcPrice(need.Best, out var price) || !BotEconomy.TryPay(bot, price))
            {
                continue;
            }

            var item = need.Best.CreateInstance<Item>();
            bot.Backpack.DropItem(item);
            PvpGear.NoteBought(state, item);
            actor.Goods.Bought(item, price, null);
            BotOutfits.WearOwn(bot, state.Profile, item, TakenOff(bot));
            names.Add(PvpGear.NameOf(need.Best));
            paid += price;
        }

        PvpGear.PutOn(state, bot, TakenOff(bot));

        if (names.Count > 0)
        {
            Note($"{bot.Name} bought for the scene, with its own gold: {string.Join(", ", names)} ({paid} gold)");
        }

        // Nobody loots it on a shopping trip.
        if (IsShopping(_name))
        {
            return;
        }

        // As after a visit to its bank.
        var more = PvpLoot.Carried(bot) - BotEconomy.PackGold(bot);

        if (more > 0 && Banker.Withdraw(bot, more))
        {
            BotEconomy.GiveGold(bot, more);
        }

        var worn = new List<string>();

        foreach (var need in PvpGear.Needs(state, bot))
        {
            if (PvpGear.Find(state, bot, need) is { } item)
            {
                worn.Add(PvpGear.NameOf(item.GetType()));
            }
        }

        Note($"{bot.Name} can be looted of: {string.Join(", ", worn)}, and {BotEconomy.PackGold(bot)} gold");
    }

    /// <summary>In the world on the player's facet, at nobody's service, and not fighting now or a moment ago.</summary>
    private bool IsFree(BotBrain brain, out PlayerMobile bot)
    {
        bot = brain.Body;

        return bot is { Deleted: false, Alive: true } && bot.Map == _player.Map && Find(brain) == null &&
            brain.BusyWith == null && brain.Request == null && !brain.MustStay && bot.Party == null && !bot.Criminal &&
            !BotDeathRobe.IsRobed(bot) && !PvpTargets.IsServing(brain);
    }

    private bool IsFree(PvpState state, PvpRole role, out BotBrain brain, out PlayerMobile bot)
    {
        bot = null;
        brain = BotManager.GetBrain(World.FindMobile((Serial)state.Profile.Serial));
        return brain != null && state.Role == role && state.Active && state.Fight == null && !state.LyingLow && IsFree(brain, out bot);
    }

    /// <summary>The strongest: a player that only stands there still strikes back by itself, and has to lose.</summary>
    private BotBrain PickAttacker(PvpRole role, bool atPlayer = true)
    {
        BotBrain best = null;
        var strongest = 0.0;
        var bestWhole = false;

        foreach (var state in PvpRoles.All)
        {
            var whole = false;

            if (!IsFree(state, role, out var brain, out var bot) ||
                role == PvpRole.Killer && (bot.Kills >= PvpTargets.Limit(bot.Map) || atPlayer && PlayerMurderSystem.IsRecentlyReported(_player, bot) ||
                    !HasOrCanBuySet(state, bot, out whole)))
            {
                continue;
            }

            var strength = PvpTargets.Strength(bot);

            // One that has its set already comes first.
            if (whole && !bestWhole || whole == bestWhole && strength > strongest)
            {
                best = brain;
                strongest = strength;
                bestWhole = whole;
            }
        }

        return best;
    }

    /// <summary>
    /// The weakest, as one player has to kill it; but first one whose set has a weapon (a mage may wear no more than
    /// gloves), so that there is something of each kind to loot, then one that has its set already.
    /// </summary>
    private BotBrain PickRed()
    {
        BotBrain best = null;
        var weakest = double.MaxValue;
        var bestRank = -1;

        foreach (var state in PvpRoles.All)
        {
            if (!IsFree(state, PvpRole.Killer, out var brain, out var bot) || bot.Kills >= RedCounts || !HasOrCanBuySet(state, bot, out var whole))
            {
                continue;
            }

            var strength = PvpTargets.Strength(bot);
            var armed = PvpGear.Needs(state, bot).Exists(need => need.Best.IsSubclassOf(typeof(BaseWeapon)));
            var rank = (armed ? 2 : 0) + (whole ? 1 : 0);

            if (rank > bestRank || rank == bestRank && strength < weakest)
            {
                best = brain;
                weakest = strength;
                bestRank = rank;
            }
        }

        return best;
    }

    private BotBrain PickFriend()
    {
        BotBrain best = null;
        var strongest = 0.0;

        foreach (var brain in BotManager.AllBrains)
        {
            if (!IsOrdinary(brain, out var bot) || !BotCombat.IsFighter(bot, brain.Profile) || !BotManager.AcceptsPartyInvites(bot) ||
                BotStanding.IsGrudge(BotAddons.StandingOf(brain, _player)))
            {
                continue;
            }

            var strength = PvpTargets.Strength(bot);

            if (strength > strongest)
            {
                best = brain;
                strongest = strength;
            }
        }

        return best;
    }

    /// <summary>The strongest ordinary bot the killer thinks it can beat: the longest fight to watch.</summary>
    private BotBrain PickVictim(BotBrain killer)
    {
        BotBrain best = null;
        var strongest = 0.0;
        var now = Core.TickCount;
        var traits = BotTraits.Of(killer.Profile);

        foreach (var brain in BotManager.AllBrains)
        {
            if (brain == killer || !IsOrdinary(brain, out var bot) || bot.Young || PvpTargets.IsIdle(bot, now) ||
                PvpTargets.WhyResting(bot, now) != null || PlayerMurderSystem.IsRecentlyReported(bot, killer.Body))
            {
                continue;
            }

            var strength = PvpTargets.Strength(bot);

            if (strength > strongest && PvpTargets.CanWin(killer.Body, bot, traits))
            {
                best = brain;
                strongest = strength;
            }
        }

        return best;
    }

    private bool IsOrdinary(BotBrain brain, out PlayerMobile bot) =>
        IsFree(brain, out bot) && PvpRoles.Get(brain) is not { Active: true } && !bot.Murderer;

    // ---- Bringing ------------------------------------------------------------------------------

    private string Bring(BotBrain brain, string wanted, Part part = Part.Main, BotBrain victim = null)
    {
        if (brain == null)
        {
            return $"there is no {wanted} on {_player.Map.Name}";
        }

        if (_name == "bots" && victim == null)
        {
            return $"there is no ordinary bot free that {brain.Profile.Name} could beat";
        }

        if (FindSpot(brain.Body, BringTiles, default) is not { } spot)
        {
            return $"there is no free spot about {BringTiles} tiles from the player character that can be walked to";
        }

        Point3D? other = null;

        if (victim != null)
        {
            other = FindSpot(victim.Body, BringTiles, spot);

            if (other == null)
            {
                return "there is no second free spot near the player character";
            }
        }

        Place(brain, part, spot);

        if (victim != null)
        {
            Place(victim, Part.Victim, other.Value);
        }

        return null;
    }

    private void Place(BotBrain brain, Part part, Point3D spot)
    {
        var bot = brain.Body;
        var actor = new Actor { Brain = brain, Part = part, Held = true };
        KeepRecord(brain, bot);
        actor.Goods = PvpSceneGoods.Note(brain.Profile, bot);
        _actors.Add(actor);
        Settle(actor);
        Refresh(bot);

        if (PvpRoles.Get(brain) is { } state)
        {
            state.AvoidMap = null;

            if (PvpGear.Applies(state) && _name != "shop")
            {
                BuySet(actor, state, bot);
            }
        }

        Restock(bot);

        bot.MoveToWorld(spot, _player.Map);
        bot.Direction = bot.GetDirectionTo(_player);
        Hold(actor);

        Note(
            $"{bot.Name} was brought, {BotEconomy.Distance(spot, _player.Location)} tiles from the player ({RoleOf(brain, part)}, {brain.Profile.Job}, " +
            $"{bot.HitsMax} health)"
        );
    }

    private static string RoleOf(BotBrain brain, Part part) =>
        PvpRoles.Get(brain) is { Active: true } state ? state.Role == PvpRole.Killer ? "killer" : "hunter" :
        part == Part.Friend ? "a friend to invite" : "ordinary bot";

    /// <summary>Its own business and any fight are dropped, on both sides, and it is alive.</summary>
    private static void Settle(Actor actor)
    {
        var brain = actor.Brain;

        if (actor.Body is not { } bot)
        {
            return;
        }

        PvpRoles.Get(brain)?.Fight?.End("the test ended it");

        // Nobody else controls it: this drops its plan, a request and a trip on the road.
        if (!brain.IsControlled)
        {
            brain.TakeControl("standing around");
            brain.ReleaseControl();
        }

        brain.CancelLogout();
        brain.ReviveNow(bot);

        for (var i = bot.Aggressors.Count - 1; i >= 0; i--)
        {
            if (i < bot.Aggressors.Count)
            {
                brain.DropFight(bot.Aggressors[i].Attacker);
            }
        }

        for (var i = bot.Aggressed.Count - 1; i >= 0; i--)
        {
            if (i < bot.Aggressed.Count)
            {
                brain.DropFight(bot.Aggressed[i].Defender);
            }
        }
    }

    private static void Refresh(PlayerMobile bot)
    {
        bot.CurePoison(bot);
        bot.Hits = bot.HitsMax;
        bot.Mana = bot.ManaMax;
        bot.Stam = bot.StamMax;
    }

    private static void Restock(PlayerMobile bot)
    {
        if (bot.Skills.Healing.Value >= BotCombat.BandageSkill)
        {
            TopUp(bot, typeof(Bandage), Bandages, n => new Bandage(n));
        }

        if (bot.Skills.Magery.Value >= BotCombat.CastSkill)
        {
            TopUp(bot, typeof(BlackPearl), Reagents, n => new BlackPearl(n));
            TopUp(bot, typeof(Bloodmoss), Reagents, n => new Bloodmoss(n));
            TopUp(bot, typeof(Garlic), Reagents, n => new Garlic(n));
            TopUp(bot, typeof(Ginseng), Reagents, n => new Ginseng(n));
            TopUp(bot, typeof(MandrakeRoot), Reagents, n => new MandrakeRoot(n));
            TopUp(bot, typeof(Nightshade), Reagents, n => new Nightshade(n));
            TopUp(bot, typeof(SpidersSilk), Reagents, n => new SpidersSilk(n));
            TopUp(bot, typeof(SulfurousAsh), Reagents, n => new SulfurousAsh(n));
        }

        var ranged = bot.Weapon as BaseRanged ?? bot.Backpack?.FindItemByType<BaseRanged>();

        if (ranged?.AmmoType == typeof(Arrow))
        {
            TopUp(bot, typeof(Arrow), Ammo, n => new Arrow(n));
        }
        else if (ranged?.AmmoType == typeof(Bolt))
        {
            TopUp(bot, typeof(Bolt), Ammo, n => new Bolt(n));
        }
    }

    private static void TopUp(PlayerMobile bot, Type type, int wanted, Func<int, Item> create)
    {
        var have = bot.Backpack?.GetAmount(type) ?? wanted;

        if (have < wanted)
        {
            // Blessed, or a player could loot what the scene lent; apart from its own, or one stack would take that off.
            var item = create(wanted - have);
            item.LootType = LootType.Blessed;
            bot.Backpack!.AddItem(item);
        }
    }

    /// <summary>
    /// A free tile about <paramref name="tiles"/> from the player that it can walk to, in its sight if there is one,
    /// away from guards and houses and from <paramref name="taken"/>.
    /// </summary>
    private Point3D? FindSpot(PlayerMobile bot, int tiles, Point3D taken)
    {
        var map = _player.Map;
        var centre = _player.Location;
        Point3D? unseen = null;

        foreach (var off in (ReadOnlySpan<int>)[0, -1, 1, -2, 2])
        {
            var distance = tiles + off;

            if (distance < 1)
            {
                continue;
            }

            for (var turn = 0; turn < 16; turn++)
            {
                var angle = turn * Math.PI / 8;
                var p = new Point3D(
                    centre.X + (int)Math.Round(Math.Cos(angle) * distance), centre.Y + (int)Math.Round(Math.Sin(angle) * distance), centre.Z
                );

                if (!BotPopulator.TryFindNearestSpot(map, p, 0, out var spot, bot) || spot == centre ||
                    taken != default && BotEconomy.Distance(spot, taken) < 3 || !IsShopping(_name) && PvpGuards.NearLine(map, spot) ||
                    BaseHouse.FindHouseAt(spot, map, 16) != null ||
                    BotEconomy.Distance(spot, centre) > 1 && !new MovementPath(_player, spot).Success)
                {
                    continue;
                }

                if (_player.InLOS(spot))
                {
                    return spot;
                }

                unseen ??= spot;
            }
        }

        return unseen;
    }

    // ---- The course of it ------------------------------------------------------------------------

    private void Hold(Actor actor)
    {
        actor.Brain.Rooted = actor.Held;
        actor.Brain.PauseFor(TimeSpan.FromMilliseconds(PauseMs));
    }

    private void LetGo(Actor actor)
    {
        actor.Held = false;
        actor.Brain.Rooted = false;
        actor.Brain.PauseFor(TimeSpan.Zero);
    }

    internal void Tick()
    {
        try
        {
            TickCore();
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk.PvP: the test scene {Scene} failed", _name);
            End("something went wrong");
        }
    }

    private void TickCore()
    {
        if (_over)
        {
            _timer.Cancel();
            return;
        }

        if (_player.Deleted || _player.NetState == null || _player.Map == null || _player.Map == Map.Internal)
        {
            End("the player logged out");
            return;
        }

        if (PvpTargets.WhyOff(_player) is { } off)
        {
            End(off);
            return;
        }

        // The flag ran out by itself: one the player earns later is none of ours.
        if (_flagged && !_player.Criminal)
        {
            _flagged = false;
        }

        foreach (var actor in _actors)
        {
            if (actor.Body == null)
            {
                End($"{actor.Name} was deleted");
                return;
            }

            Follow(actor);
        }

        WatchHelpers();

        if (Main is { Body: { } main } && PvpRoles.Get(main) is { } state)
        {
            // A dead bot's own think does not look.
            PvpMurders.CheckLooted(state, main);
        }

        if (_next != null && Core.TickCount - _nextAt >= 0)
        {
            var next = _next;
            _next = null;
            next();
        }
    }

    private void Follow(Actor actor)
    {
        var brain = actor.Brain;

        if (actor.Body is not { } bot)
        {
            return;
        }

        if (brain.IsControlled)
        {
            if (!actor.Joined && Party.Get(bot)?.Contains(_player) == true)
            {
                actor.Joined = true;
                actor.Held = false;
                brain.Rooted = false;
                Note($"{bot.Name} joined the player's party");

                if (actor.Part == Part.Friend && Main == null)
                {
                    _next = null;
                }
            }

            return;
        }

        if (actor.Joined)
        {
            actor.Joined = false;
            Note($"{bot.Name} left the player's party");
        }

        if (actor.OnTrip)
        {
            brain.CancelLogout();
            return;
        }

        // It waits where it is, but for a fight.
        if (actor.Held || !brain.InFight)
        {
            brain.CancelLogout();
            Hold(actor);
        }
    }

    // The player's companions, whoever runs them: bots in the same party that go for the scene's bot.
    private void WatchHelpers()
    {
        if (Main?.Body is not { Alive: true } main || Party.Get(_player) is not { } party)
        {
            return;
        }

        foreach (var member in party.Members)
        {
            var m = member.Mobile;

            if (m != main && m.Combatant == main && BotManager.IsBot(m) && _helpers.Add(m.Serial))
            {
                Note($"{m.Name}, the player's companion, joins the fight against {main.Name}");
            }
        }
    }

    private void HunterTries()
    {
        if (_player.Criminal || _player.Murderer)
        {
            Note($"the player is a {(_player.Murderer ? "murderer" : "criminal")} already: no refusal to show");
            Attack(_player);
            return;
        }

        if (Attack(_player))
        {
            return;
        }

        Then(CountdownMs, "then the player is flagged criminal and it tries again", () =>
            {
                if (!_player.Criminal && !_player.Murderer)
                {
                    _player.Criminal = true;
                    _flagged = true;
                    KeepFlag();
                    Note("the player is a criminal now");
                }

                Attack(_player);
            }
        );
    }

    /// <summary>As [BotPvpTest attack does it. A refusal is told, and the bot stays where it is.</summary>
    private bool Attack(PlayerMobile target)
    {
        var main = Main;

        if (PvpCommands.TryAttack(main.Brain, target, out var outcome))
        {
            foreach (var actor in _actors)
            {
                if (actor.Held)
                {
                    LetGo(actor);
                }
            }

            Note($"{main.Name} goes for {Who(target)}, {outcome}");
            return true;
        }

        Note($"refused: {main.Name} {outcome}");
        return false;
    }

    // ---- The end, and putting back ------------------------------------------------------------------

    /// <summary>Everybody goes back. With <paramref name="heir"/> the player's companion goes on into that scene instead.</summary>
    internal void End(string why, PvpScene heir = null)
    {
        if (_over)
        {
            return;
        }

        _over = true;
        _next = null;
        _timer.Cancel();

        if (_flagged && !_player.Deleted)
        {
            _player.Criminal = false;
        }

        var names = new List<string>();
        var gone = new List<string>();
        var stays = "";
        var home = new List<Actor>();
        var goods = new List<PvpSceneGoods>();
        var missing = new List<string>();

        foreach (var actor in _actors)
        {
            if (heir != null && actor.Joined)
            {
                heir._actors.Add(new Actor { Brain = actor.Brain, Part = Part.Friend, Joined = true, Goods = actor.Goods });
                stays = $"; {actor.Name} stays with the player";
                continue;
            }

            goods.Add(actor.Goods);
            actor.OnTrip = false;

            if (actor.Body is not { } bot)
            {
                gone.Add(actor.Name);
                actor.Brain.Profile.SetAddonData(UndoName, null);
                BotManager.SaveProfiles();
                continue;
            }

            if (PvpRoles.Get(actor.Brain) is { } state)
            {
                // What a player took a moment ago.
                PvpMurders.CheckLooted(state, bot);
                state.Corpse = null;
            }

            names.Add(actor.Name);
            home.Add(actor);
            LeaveParty(bot);
            Settle(actor);
            LetGo(actor);
            actor.Brain.StayInWorld(0);
            Refresh(bot);
        }

        // Before the roles: what was bought in the scene is not in the record of before.
        PvpSceneGoods.PutBack(goods, missing);

        foreach (var actor in home)
        {
            PutBack(actor.Brain.Profile);
        }

        Note(
            $"scene {_name} is over ({why}){(names.Count > 0 ? $"; back as before{(missing.Count > 0 ? "" : ", gear and gold too")}: {string.Join(", ", names)}" : "")}" +
            $"{(gone.Count > 0 ? $"; deleted, so not put back: {string.Join(", ", gone)}" : "")}{stays}"
        );

        foreach (var line in missing)
        {
            Note($"not put back: {line}");
        }

        if (Current == this)
        {
            Current = null;
        }
    }

    private void LeaveParty(PlayerMobile bot)
    {
        if (Party.Get(bot) is { } party && party.Contains(_player))
        {
            party.Remove(bot);
        }
        else if (bot.Party == _player)
        {
            // Invited, and it has not answered yet.
            party = Party.Get(_player);
            party?.Candidates.Remove(bot);
            bot.Party = null;
        }
    }

    // "map;x;y;z;kills;short term;ping-pongs;criminal;player flagged|the add-on's own record"
    private static void KeepRecord(BotBrain brain, PlayerMobile bot)
    {
        var profile = brain.Profile;
        PvpRoles.Get(brain)?.Keep();

        var record = string.Create(
            CultureInfo.InvariantCulture,
            $"{bot.Map.Name};{bot.X};{bot.Y};{bot.Z};{bot.Kills};{bot.ShortTermMurders};{bot.PingPongs};{(bot.Criminal ? 1 : 0)};0|{profile.GetAddonData(PvpAddon.DataName)}"
        );

        profile.SetAddonData(UndoName, record);
        BotManager.SaveProfiles();
    }

    // ModernUO saves a criminal flag with the world, so the record knows whom the scene flagged.
    private void KeepFlag()
    {
        var profile = Main.Brain.Profile;
        var record = profile.GetAddonData(UndoName);
        var bar = record.IndexOf('|');
        profile.SetAddonData(UndoName, $"{record[..record.LastIndexOf(';', bar)]};{_player.Serial.Value}{record[bar..]}");
        BotManager.SaveProfiles();
    }

    /// <summary>At start-up: bots of a scene the last run was stopped in, if the world was saved meanwhile.</summary>
    internal static void PutBackLeftovers()
    {
        var goods = new List<PvpSceneGoods>();
        var missing = new List<string>();

        foreach (var profile in BotManager.AllBotProfiles)
        {
            if (PvpSceneGoods.Read(profile) is { } kept)
            {
                goods.Add(kept);
            }
        }

        PvpSceneGoods.PutBack(goods, missing);

        foreach (var line in missing)
        {
            logger.Information("PvP test: not put back: {Line}", line);
        }

        foreach (var profile in BotManager.AllBotProfiles)
        {
            if (profile.GetAddonData(UndoName) != null)
            {
                PutBack(profile, true);
                logger.Information("PvP test: {Name} was still in a scene when the shard stopped; back as before", profile.Name);
            }
        }
    }

    /// <summary>Place, murder counts, criminal flag and role as the record says; then the record goes.</summary>
    private static void PutBack(BotProfile profile, bool startUp = false)
    {
        var record = profile.GetAddonData(UndoName);
        profile.SetAddonData(UndoName, null);
        BotManager.SaveProfiles();

        var bar = record?.IndexOf('|') ?? -1;

        if (bar < 0)
        {
            return;
        }

        var parts = record[..bar].Split(';');

        if (parts.Length != 9)
        {
            logger.Warning("PvP test: the record of {Name} cannot be read; it stays where it is", profile.Name);
            return;
        }

        var n = new int[7];

        for (var i = 0; i < n.Length; i++)
        {
            _ = int.TryParse(parts[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i]);
        }

        if (World.FindMobile((Serial)profile.Serial) is PlayerMobile { Deleted: false } bot)
        {
            // The kills first: ModernUO drops the record when the last of the other numbers reaches 0.
            bot.Kills = n[3];
            PlayerMurderSystem.ManuallySetShortTermMurders(bot, n[4]);
            PlayerMurderSystem.ManuallySetPingPong(bot, n[5]);
            bot.Criminal = n[6] == 1;

            if (PvpFacets.Find(parts[0]) is { } map)
            {
                var place = new Point3D(n[0], n[1], n[2]);

                if (bot.Map == Map.Internal)
                {
                    bot.LogoutLocation = place;
                    bot.LogoutMap = map;
                }
                else
                {
                    bot.MoveToWorld(place, map);
                }
            }
        }

        PvpRoles.Restore(profile, record[(bar + 1)..]);

        if (startUp && uint.TryParse(parts[8], NumberStyles.None, CultureInfo.InvariantCulture, out var flagged) && flagged != 0 &&
            World.FindMobile((Serial)flagged) is PlayerMobile player)
        {
            player.Criminal = false;
        }
    }

    internal static void ClearForTests() => Current?.End("test over");
}
