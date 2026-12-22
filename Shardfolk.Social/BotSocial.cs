// =====================================================================================
//  Shardfolk.Social / BotSocial.cs
//
//  Registers the social add-on with the core (BotAddons) and turns what happens to bots
//  into notes about players: meeting and talking (IBotAddon hooks), buying from a player's
//  vendor, joining a party, fighting beside, being helped, healed, insulted or attacked
//  (BotEvents). The notes go to the LLM prompt when that player speaks (PromptExtra) and into
//  greetings. Each deed also moves the player's standing with the bot (SocialStanding), which
//  the core and the other add-ons ask for through BotAddons.StandingOf.
//  The add-on keeps the per-player notes, so the core stops writing "Talked with X."
//
//  It never references another add-on: party changes come through BotEvents, raised by
//  whichever add-on runs parties.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using ModernUO.CodeGeneratedEvents;
using Server.Collections;
using Server.Logging;
using Server.Mobiles;

namespace Server.Shardfolk;

public sealed class BotSocial : IBotAddon
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotSocial));

    private static readonly BotSocial Instance = new();

    /// <summary>The store in use; null while the add-on is off.</summary>
    internal static ISocialStore Store { get; private set; }

    /// <summary>Why sqlite was asked for but json is used, or null.</summary>
    internal static string Fallback { get; private set; }

    internal static string JsonPath => Path.Combine(ShardfolkPaths.DataDir, "social.json");

    internal static string DbPath => Path.Combine(ShardfolkPaths.DataDir, "social.db");

    public static void Configure()
    {
        BotAddons.Declare(
            "Shardfolk.Social", "social.enabled", SocialConfig.Enabled, "Bots remember the players they meet and chat with each other."
        );

        if (!BotConfig.Enabled || !SocialConfig.Enabled)
        {
            return;
        }

        BotAddons.Register(Instance);
        SocialCommands.Register();
    }

    public static void Initialize()
    {
        if (!BotConfig.Enabled || !SocialConfig.Enabled)
        {
            return;
        }

        Store = OpenStore();

        if (!Store.Start())
        {
            Fallback ??= "the store could not start";
        }

        BotEvents.VendorBought += OnVendorBought;
        BotEvents.PartyChanged += OnPartyChanged;
        BotEvents.FightEnded += OnFightEnded;
        BotEvents.Died += OnDied;
        BotEvents.PlayerDeed += OnPlayerDeed;
        EventSink.WorldSave += () => Store.OnWorldSave();
        EventSink.Shutdown += () => Store.Shutdown();

        DropStale();
        SocialChatter.Start();

        logger.Information(
            "Shardfolk.Social: storage {Mode}{Fallback}",
            Store.Mode,
            Fallback != null ? $" (asked for sqlite: {Fallback})" : ""
        );
    }

    private static ISocialStore OpenStore()
    {
        if (SocialConfig.Storage == "sqlite")
        {
#if SHARDFOLK_SQLITE
            var sqlite = new SqliteSocialStore(DbPath, SocialConfig.NotesPerPlayer);

            if (sqlite.Start())
            {
                return new StartedStore(sqlite);
            }

            Fallback = $"social.db could not be opened ({sqlite.OpenError})";
#else
            Fallback = "this build has no SQLite (SHARDFOLK_SQLITE is not defined)";
#endif
            logger.Warning("Shardfolk.Social: shardfolk.social.storage is sqlite, but {Reason}; using social.json", Fallback);
        }
        else if (SocialConfig.Storage != "json")
        {
            logger.Warning("Shardfolk.Social: shardfolk.social.storage '{Value}' is not json or sqlite; using json", SocialConfig.Storage);
        }

        var json = new JsonSocialStore(JsonPath, SocialConfig.NotesPerPlayer, SocialConfig.PlayersPerBot);
        json.RegisterWriter();
        return json;
    }

    /// <summary>An already started store: its Start is not run twice.</summary>
    private sealed class StartedStore : ISocialStore
    {
        public readonly ISocialStore Inner;

        public StartedStore(ISocialStore inner) => Inner = inner;

        public string Mode => Inner.Mode;
        public bool Start() => true;
        public SocialPair Get(uint bot, uint player) => Inner.Get(bot, player);
        public List<SocialPair> PairsOf(uint bot) => Inner.PairsOf(bot);

        public void Touch(uint bot, string botName, uint player, string playerName, string place, bool talked) =>
            Inner.Touch(bot, botName, player, playerName, place, talked);

        public void AddNote(uint bot, string botName, uint player, string playerName, SocialNoteKind kind, string text, string place, int gold = 0) =>
            Inner.AddNote(bot, botName, player, playerName, kind, text, place, gold);

        public bool ResetStanding(uint bot, uint player) => Inner.ResetStanding(bot, player);

        public int Forget(uint bot, uint? player) => Inner.Forget(bot, player);
        public void DropBot(uint bot) => Inner.DropBot(bot);
        public void DropEarlierOwner(uint bot, DateTime created) => Inner.DropEarlierOwner(bot, created);
        public void DropPlayer(uint player) => Inner.DropPlayer(player);
        public void OnPlayerLogin(uint player) => Inner.OnPlayerLogin(player);
        public void OnWorldSave() => Inner.OnWorldSave();
        public void Shutdown() => Inner.Shutdown();
        public SocialStoreStats Stats() => Inner.Stats();
    }

#if SHARDFOLK_SQLITE
    /// <summary>The SQLite store, if that is the one in use.</summary>
    internal static SqliteSocialStore Sqlite => (Store as StartedStore)?.Inner as SqliteSocialStore;
#endif

    /// <summary>
    /// Start-up: drops pairs whose bot or player character no longer exists or was renamed, and those
    /// an earlier bot with the same serial left.
    /// </summary>
    private static void DropStale()
    {
        if (Store is JsonSocialStore json)
        {
            var bots = new HashSet<uint>();
            var players = new HashSet<uint>();
            json.Serials(bots, players);
            var (b, p) = DropMissing(bots, players);

            // Renamed players: compared pair by pair (json holds every pair in memory).
            var renamed = new HashSet<uint>();

            foreach (var pair in json.AllPairs())
            {
                if (World.FindMobile((Serial)pair.Player) is { } m && pair.PlayerName != null && m.Name != pair.PlayerName)
                {
                    renamed.Add(pair.Player);
                }
            }

            foreach (var player in renamed)
            {
                json.DropPlayer(player);
            }

            if (b + p + renamed.Count > 0)
            {
                logger.Information(
                    "Shardfolk.Social: forgot {Bots} deleted bots, {Players} deleted and {Renamed} renamed player characters",
                    b, p, renamed.Count
                );
            }

            return;
        }

#if SHARDFOLK_SQLITE
        // Names are checked when each player logs in (their pairs are loaded then).
        Sqlite?.Serials((bots, players) =>
            {
                var (b, p) = DropMissing(bots, players);

                if (b + p > 0)
                {
                    logger.Information("Shardfolk.Social: forgot {Bots} deleted bots and {Players} deleted player characters", b, p);
                }
            }
        );
#endif
    }

    /// <summary>Drops what an earlier bot with this serial left. Nothing goes if the bot's creation time is not known.</summary>
    internal static void DropEarlierOwner(ISocialStore store, uint bot)
    {
        if (BotIdentity.TryGetCreated(bot, out var created))
        {
            store.DropEarlierOwner(bot, created);
        }
    }

    private static (int Bots, int Players) DropMissing(IEnumerable<uint> bots, IEnumerable<uint> players)
    {
        var b = 0;
        var p = 0;

        foreach (var bot in bots)
        {
            if (World.FindMobile((Serial)bot) == null)
            {
                Store.DropBot(bot);
                b++;
            }
            else
            {
                DropEarlierOwner(Store, bot);
            }
        }

        foreach (var player in players)
        {
            if (World.FindMobile((Serial)player) == null)
            {
                Store.DropPlayer(player);
                p++;
            }
        }

        return (b, p);
    }

    [OnEvent(nameof(PlayerMobile.PlayerLoginEvent))]
    public static void OnPlayerLogin(PlayerMobile pm)
    {
        if (Store != null && !BotManager.IsBot(pm))
        {
            Store.OnPlayerLogin(pm.Serial.Value);
        }
    }

    [OnEvent(nameof(PlayerMobile.PlayerDeletedEvent))]
    public static void OnPlayerDeleted(PlayerMobile pm)
    {
        if (Store == null)
        {
            return;
        }

        // A deleted bot or a deleted player character: either way its pairs go.
        Store.DropBot(pm.Serial.Value);
        Store.DropPlayer(pm.Serial.Value);
    }

    // ---- IBotAddon -----------------------------------------------------------------------

    public string Name => "Shardfolk.Social";

    public bool KeepsPlayerNotes => Store != null;

    public bool OnSpeech(Mobile speaker, string text)
    {
        SocialChatter.OnPlayerSpeech(speaker, text);
        NoteInsult(speaker, text);
        return false;
    }

    public void OnBrainStopped(BotBrain brain)
    {
        // Stopped means deleted or retired: its memory goes with it.
        SocialChatter.OnBrainStopped(brain);
        Store?.DropBot(brain.Profile.Serial);
    }

    public string PromptExtra(BotBrain brain, Mobile speaker)
    {
        if (Store == null || SocialConfig.PromptNotes <= 0 || !IsPlayer(speaker, out var player) ||
            Valid(brain, player) is not { } pair)
        {
            return null;
        }

        return SocialNotes.PromptLine(pair, SocialConfig.PromptNotes, DateTime.UtcNow, StandingOf(pair));
    }

    // ---- Standing ------------------------------------------------------------------------

    // A bot that a player killed keeps out of their way for this long.
    private static readonly TimeSpan FearFor = TimeSpan.FromDays(1);

    // Below this a grudge is past words.
    private const int NotAWordBelow = -50;

    private static int? StandingOf(SocialPair pair) => SocialConfig.Standing ? pair?.Score?.Total(DateTime.UtcNow) ?? 0 : null;

    public int? Standing(BotBrain brain, Mobile player) =>
        Store != null && SocialConfig.Standing && player is PlayerMobile { Deleted: false } && !BotManager.IsBot(player)
            ? StandingOf(Valid(brain, player))
            : null;

    public BotWelcome Welcome(BotBrain brain, PlayerMobile player)
    {
        if (Store == null || !SocialConfig.Standing || Valid(brain, player) is not { Score: { } score } pair)
        {
            return BotWelcome.Greet;
        }

        if (score.KilledAt is { } killed && DateTime.UtcNow - killed < FearFor)
        {
            return BotWelcome.StepAway;
        }

        return StandingOf(pair) < NotAWordBelow ? BotWelcome.Silent : BotWelcome.Greet;
    }

    /// <summary>A friend gets part of the spread off: friendSpreadPercent at standing 100, less in proportion below.</summary>
    public int SpreadOff(BotBrain brain, Mobile player) =>
        Standing(brain, player) is { } standing && BotStanding.IsFriend(standing)
            ? SocialConfig.FriendSpreadPercent * standing / BotStanding.Max
            : 0;

    public bool RefusesTrade(BotBrain brain, Mobile player) =>
        Standing(brain, player) is { } standing && standing < 0 && standing <= SocialConfig.GrudgeRefuseBelow;

    public string RejectReply(BotBrain brain, Mobile speaker, string reply) =>
        SocialConfig.Standing && SocialPromises.OffersFavour(reply) ? "offers a discount or a gift" : null;

    // One insult a minute is counted per bot and player, however fast they come.
    private const int InsultGapMs = 60 * 1000;
    private const int InsultPruneAt = 128;

    private static readonly Dictionary<(uint Bot, uint Player), long> _insultedAt = new();

    internal static void ClearInsultsForTests() => _insultedAt.Clear();

    // Only the bot it is said to minds: one named in the line, or in talk with the player.
    private static void NoteInsult(Mobile speaker, string text)
    {
        if (Store == null || !SocialConfig.Standing || speaker is not PlayerMobile { Alive: true } player || BotManager.IsBot(player) ||
            BotManager.PickListener(player, text, _ => true, ignoreReplyCooldown: true) is not { Body: { } bot } brain ||
            !BotChat.IsNamed(text, bot.Name) && !BotManager.IsTalkingWith(player, bot) || !SocialInsults.IsInsult(text, bot.Name))
        {
            return;
        }

        var key = (bot.Serial.Value, player.Serial.Value);
        var now = Core.TickCount;

        if (_insultedAt.TryGetValue(key, out var at) && now - at < InsultGapMs)
        {
            return;
        }

        if (_insultedAt.Count >= InsultPruneAt)
        {
            foreach (var (other, when) in _insultedAt)
            {
                if (now - when >= InsultGapMs)
                {
                    _insultedAt.Remove(other);
                }
            }
        }

        _insultedAt[key] = now;
        Note(brain, player, SocialNoteKind.Insulted, "they insulted you", bot);
    }

    public void OnAnswered(BotBrain brain, Mobile speaker, string heard, string said)
    {
        if (Store != null && IsPlayer(speaker, out var player))
        {
            Store.Touch(brain.Profile.Serial, brain.Profile.Name, player.Serial.Value, player.Name, PlaceOf(brain.Body), true);
        }
    }

    public string Greeting(BotBrain brain, PlayerMobile player)
    {
        if (Store == null || BotManager.IsBot(player))
        {
            return null;
        }

        var pair = Valid(brain, player);
        var line = SocialNotes.Greeting(pair, StandingOf(pair));
        Store.Touch(brain.Profile.Serial, brain.Profile.Name, player.Serial.Value, player.Name, PlaceOf(brain.Body), false);
        return line;
    }

    public void AddStatsLines(List<string> lines) => SocialCommands.AddStatsLines(lines);

    /// <summary>The pair, if its player still has the name it was noted under; a renamed one is forgotten.</summary>
    private static SocialPair Valid(BotBrain brain, Mobile player)
    {
        var pair = Store.Get(brain.Profile.Serial, player.Serial.Value);

        if (pair != null && pair.PlayerName != null && pair.PlayerName != player.Name)
        {
            Store.DropPlayer(player.Serial.Value);
            return null;
        }

        return pair;
    }

    // ---- Events --------------------------------------------------------------------------

    private static void OnVendorBought(BotBrain brain, Mobile vendor, Mobile owner, string item, int amount, int price)
    {
        if (Store == null || !IsPlayer(owner, out var player))
        {
            return;
        }

        var what = amount > 1 ? $"{amount} {item}" : $"{(item.Length > 0 && "aeiou".Contains(char.ToLowerInvariant(item[0])) ? "an" : "a")} {item}";
        Note(brain, player, SocialNoteKind.Traded, $"you bought {what} from their vendor for {price} gold", vendor);
    }

    private static void OnPartyChanged(BotBrain brain, Mobile m, bool joined)
    {
        if (joined && Store != null && IsPlayer(m, out var player))
        {
            Note(brain, player, SocialNoteKind.Partied, "you joined their party", brain.Body);
        }
    }

    private static void OnFightEnded(BotBrain brain, Mobile foe, BotFightOutcome outcome, bool killed)
    {
        if (Store == null || brain.Body is not { } bot)
        {
            return;
        }

        var foeName = BotCombat.Describe(foe);

        // A player (or their pet) as the foe. With standing on, who struck first decides (OnPlayerDeed).
        if (IsPlayer(foe, out var attacker))
        {
            if (SocialConfig.Standing)
            {
                return;
            }

            Note(brain, attacker, SocialNoteKind.AttackedBy, foe == attacker ? "they attacked you" : "their pet attacked you", bot);
            return;
        }

        // Players who hurt the same foe: helped when the bot was attacked, fought beside otherwise.
        var seen = new HashSet<uint>();

        foreach (var de in foe.DamageEntries)
        {
            if (IsPlayer(de.Damager, out var p) && seen.Add(p.Serial.Value))
            {
                if (outcome is BotFightOutcome.Defended or BotFightOutcome.Fled)
                {
                    Note(brain, p, SocialNoteKind.Helped, $"they helped you against {foeName}", bot);
                }
                else
                {
                    Note(brain, p, SocialNoteKind.FoughtBeside, $"you fought {foeName} together{(killed ? " and won" : "")}", bot);
                }
            }
        }
    }

    private static void OnDied(BotBrain brain, Mobile killer, string place)
    {
        if (Store != null && !SocialConfig.Standing && IsPlayer(killer, out var player))
        {
            Note(brain, player, SocialNoteKind.AttackedBy, killer == player ? "they killed you" : "their pet killed you", brain.Body);
        }
    }

    private static void OnPlayerDeed(BotBrain brain, PlayerMobile player, BotPlayerDeed deed)
    {
        if (Store == null || !SocialConfig.Standing || BotManager.IsBot(player))
        {
            return;
        }

        var who = deed.ByPet ? "their pet" : "they";

        var (kind, text) = deed.Kind switch
        {
            BotDeed.Attacked    => (SocialNoteKind.AttackedBy, $"{who} attacked you"),
            BotDeed.Killed      => (SocialNoteKind.Killed, $"{who} killed you"),
            BotDeed.Healed      => (SocialNoteKind.Healed, "they healed your wounds"),
            BotDeed.Resurrected => (SocialNoteKind.Resurrected, "they brought you back to life"),
            BotDeed.GaveGold    => (SocialNoteKind.GaveGold, $"they gave you {deed.Gold} gold"),
            _                   => (SocialNoteKind.Traded, deed.What ?? "you traded with them")
        };

        Note(brain, player, kind, text, brain.Body, deed.Gold);
    }

    private static void Note(BotBrain brain, PlayerMobile player, SocialNoteKind kind, string text, IEntity where, int gold = 0) =>
        Store.AddNote(brain.Profile.Serial, brain.Profile.Name, player.Serial.Value, player.Name, kind, text, PlaceOf(where), gold);

    /// <summary>Tests only: runs on <paramref name="store"/>, listening to deeds, until disposed.</summary>
    internal static IDisposable UseStoreForTests(ISocialStore store, out IBotAddon addon)
    {
        addon = Instance;
        return new TestStore(store);
    }

    private sealed class TestStore : IDisposable
    {
        private readonly ISocialStore _before = Store;

        public TestStore(ISocialStore store)
        {
            Store = store;
            BotEvents.VendorBought += OnVendorBought;
            BotEvents.PartyChanged += OnPartyChanged;
            BotEvents.FightEnded += OnFightEnded;
            BotEvents.Died += OnDied;
            BotEvents.PlayerDeed += OnPlayerDeed;
        }

        public void Dispose()
        {
            Store = _before;
            BotEvents.VendorBought -= OnVendorBought;
            BotEvents.PartyChanged -= OnPartyChanged;
            BotEvents.FightEnded -= OnFightEnded;
            BotEvents.Died -= OnDied;
            BotEvents.PlayerDeed -= OnPlayerDeed;
            ClearInsultsForTests();
        }
    }

    /// <summary>A real player character (not a bot), or the player who controls this creature.</summary>
    internal static bool IsPlayer(Mobile m, out PlayerMobile player)
    {
        player = m switch
        {
            PlayerMobile pm                                                  => pm,
            BaseCreature { Controlled: true, ControlMaster: PlayerMobile pm } => pm,
            BaseCreature { Summoned: true, SummonMaster: PlayerMobile pm }    => pm,
            _                                                                => null
        };

        if (player == null || player.Deleted || BotManager.IsBot(player))
        {
            player = null;
            return false;
        }

        return true;
    }

    /// <summary>The region's name, else the facet's; null if nowhere.</summary>
    internal static string PlaceOf(IEntity e)
    {
        if (e?.Map is not { } map || map == Map.Internal)
        {
            return null;
        }

        return Region.Find(e.Location, map)?.Name is { Length: > 0 } region ? region : map.Name;
    }
}
