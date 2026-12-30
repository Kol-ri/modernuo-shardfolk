// =====================================================================================
//  Shardfolk / BotManager.cs
//
//  Starts everything up, owns the list of brains, listens for player speech, and
//  provides the admin commands.
//
//  ModernUO calls these static methods by name when it loads scripts:
//    Configure()   - very early, before the world loads (register commands here)
//    Initialize()  - after the world is loaded (bodies exist now, so start brains here)
//
//  COMMANDS (GameMaster+)
//    [BotCreate ["First Last"] [job]  Make a new bot where you are standing
//    [BotList                     List bots and where they are
//    [BotDelete <name>            Remove a bot and its body
//    [BotUnstick [range]          Send every bot within range (default 30) of you home
//    [BotResetFacet <facet> [confirm]   (Administrator) After a facet's map is replaced:
//                                 rebuild its waypoints/spawn points and rehome its bots
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using ModernUO.CodeGeneratedEvents;
using Server.Collections;
using Server.Commands;
using Server.Gumps;
using Server.Items;
using Server.Logging;
using Server.Mobiles;
using Server.Network;
using Server.Regions;
using Server.Text;

namespace Server.Shardfolk;

public static class BotManager
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotManager));

    private static readonly List<BotProfile> Profiles = new();
    private static readonly Dictionary<uint, BotBrain> Brains = new();

    // Bots over shardfolk.maxActive: a profile and a hidden, blessed body, but no brain (Sleep, WakeDormant).
    private static readonly HashSet<uint> _dormant = new();

    // How many profiles hold each name, case-insensitive (a count: names are not yet unique
    // before the start-up clean-up). Kept in step by AddProfile, RemoveProfile and RenameBot.
    private static readonly Dictionary<string, int> _nameCounts = new(StringComparer.OrdinalIgnoreCase);

    // Who answered each player last, and until when a line from them without a name goes to
    // that bot (chatFollowUpSeconds); and until when that player gets no reply to a line that
    // named no bot (chatAmbientCooldownSeconds). Tick-count deadlines. Pruned when read and
    // when they grow past ChatStateLimit.
    private static readonly Dictionary<Serial, (Serial Bot, long Until)> _followUps = new();
    private static readonly Dictionary<Serial, long> _ambientUntil = new();

    // Until when no bot greets each player (greetCooldownSeconds). Tick-count deadlines, pruned
    // with the chat tables.
    private static readonly Dictionary<Serial, long> _greetedUntil = new();
    private const int ChatStateLimit = 200;

    // A where-question nobody was picked for goes to the nearest bot within this many tiles.
    private const int WhereAnswerRange = 8;

    private static readonly string[] SamplePersonas =
    {
        "A grumpy old blacksmith who talks in short sentences and complains about prices.",
        "A cheerful young mage who loves to chat and asks lots of questions.",
        "A cautious merchant who is always looking for a bargain and is suspicious of strangers.",
        "A laid-back adventurer who has been playing since the beta and uses old-school UO slang.",
        "A shy tailor who rarely says much but is helpful when asked directly."
    };

    public static void Configure()
    {
        CommandSystem.Register("BotCreate", AccessLevel.GameMaster, BotCreate_OnCommand);
        CommandSystem.Register("BotList", AccessLevel.GameMaster, BotList_OnCommand);
        CommandSystem.Register("BotDelete", AccessLevel.GameMaster, BotDelete_OnCommand);
        CommandSystem.Register("BotPopulate", AccessLevel.GameMaster, BotPopulate_OnCommand);
        CommandSystem.Register("BotAddSpawn", AccessLevel.GameMaster, BotAddSpawn_OnCommand);
        CommandSystem.Register("BotRetireFacet", AccessLevel.Administrator, BotRetireFacet_OnCommand);
        CommandSystem.Register("BotAddTownSpawns", AccessLevel.GameMaster, BotAddTownSpawns_OnCommand);
        CommandSystem.Register("BotResetFacet", AccessLevel.Administrator, BotResetFacet_OnCommand);
        CommandSystem.Register("BotUnstick", AccessLevel.GameMaster, BotUnstick_OnCommand);
        CommandSystem.Register("BotLlm", AccessLevel.Administrator, BotLlm_OnCommand);
        CommandSystem.Register("BotRhythm", AccessLevel.Administrator, BotRhythm.BotRhythm_OnCommand);
        CommandSystem.Register("BotDeleteFacet", AccessLevel.Administrator, BotDeleteFacet_OnCommand);
        CommandSystem.Register("BotUninstall", AccessLevel.Administrator, BotUninstall.BotUninstall_OnCommand);
        CommandSystem.Register("BotModules", AccessLevel.GameMaster, BotModules.BotModules_OnCommand);

        if (BotConfig.DevCommands)
        {
            CommandSystem.Register("GoBot", AccessLevel.GameMaster, GoBot_OnCommand);
            CommandSystem.Register("BotDeleteBody", AccessLevel.Administrator, BotDeleteBody_OnCommand);
            BotChatTest.Register();
            BotLivingCosts.RegisterDev();
        }
    }

    /// <summary>
    /// Makes <paramref name="brain"/>'s bot say <paramref name="line"/> with the normal typing delay
    /// (see <see cref="BotBrain.SayTyped"/>). Returns the delay in ms; 0 if nothing is said. Game loop.
    /// </summary>
    public static int Say(
        BotBrain brain, string line, Mobile faceToward = null, Action said = null, Func<bool> stillWanted = null, bool holdReplies = true
    ) => brain?.SayTyped(line, faceToward, said, stillWanted, holdReplies) ?? 0;

    /// <summary>True if this mobile is one of the bots.</summary>
    public static bool IsBot(Mobile m) => m != null && Brains.ContainsKey(m.Serial.Value);

    /// <summary>The brain driving this mobile, or null if it isn't a bot.</summary>
    public static BotBrain GetBrain(Mobile m) => m != null && Brains.TryGetValue(m.Serial.Value, out var brain) ? brain : null;

    /// <summary>
    /// True if <paramref name="m"/> is a bot and an installed add-on answers party invites for
    /// bots. Bot bodies lack the Mobile.Player flag, so ModernUO's party "Add" checks must ask
    /// this instead of rejecting them as creatures (see patches/README.md, "Party invite patch").
    /// </summary>
    public static bool AcceptsPartyInvites(Mobile m)
    {
        // A ghost answers nothing until it is resurrected.
        if (!IsBot(m) || !m.Alive)
        {
            return false;
        }

        foreach (var addon in BotAddons.All)
        {
            if (addon.AcceptsPartyInvites)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True if <paramref name="m"/> is a bot, running or dormant, which becomes a ghost on death like a player
    /// instead of being deleted (bots lack the Mobile.Player flag). Called by ModernUO's
    /// PlayerMobile.OnDeath and Alive (see patches/README.md, "Bot death patch"); without that patch, or
    /// with shardfolk.enabled off, dying bots are deleted and saved ghosts load as living bodies.
    /// </summary>
    public static bool KeepsBodyOnDeath(Mobile m) => IsBot(m) || IsDormant(m);

    // A player clicks CONTINUE a moment after the offer; a bot takes as long.
    private static readonly TimeSpan ResurrectAcceptDelay = TimeSpan.FromSeconds(1);

    /// <summary>
    /// A resurrection offered to a mobile with no client (a ResurrectGump: the Resurrection spell, a
    /// bandage, a healer NPC, Noble Sacrifice). A bot ghost accepts it a moment later, as a player
    /// clicking CONTINUE (or paying a healer's fee from its bank) would; anything else is ignored, as
    /// the gump would have been. Called by ModernUO's GumpSystem.SendGump (see patches/README.md,
    /// "Bot resurrection patch").
    /// </summary>
    public static void OfferResurrection(Mobile m, ResurrectGump gump)
    {
        if (m is not PlayerMobile bot || bot.Alive || !IsBot(bot))
        {
            return;
        }

        Timer.DelayCall(ResurrectAcceptDelay, () => AcceptResurrection(bot, gump));
    }

    /// <summary>
    /// The bot accepts <paramref name="gump"/> if it is still a dead bot. A bot an add-on controls
    /// (a party companion) is cleaned up here (AfterResurrected), as its own think skips that; any
    /// other bot is cleaned up, and sets off back to its corpse, at its next think.
    /// </summary>
    internal static void AcceptResurrection(PlayerMobile bot, ResurrectGump gump)
    {
        var brain = GetBrain(bot);

        if (bot.Deleted || bot.Alive || brain == null)
        {
            return;
        }

        // Accept's death robe is made now: AfterResurrected takes robes made since this.
        var before = Core.Now;
        gump.Accept(bot);

        if (bot.Alive && brain.IsControlled)
        {
            AfterResurrected(bot, brain.Profile, before);
        }
    }

    /// <summary>
    /// <paramref name="m"/> got back <paramref name="restored"/> health from <paramref name="from"/>. Called by
    /// ModernUO's PlayerMobile.OnHeal for every player and bot (see patches/README.md, "Bot death patch");
    /// only a bot healed by a real player matters (<see cref="BotDeeds.NoteHeal"/>).
    /// </summary>
    public static void OnHealed(Mobile m, int restored, Mobile from)
    {
        if (restored > 0 && from != m && GetBrain(m) is { } brain)
        {
            BotDeeds.NoteHeal(brain, restored, from);
        }
    }

    /// <summary>
    /// <paramref name="m"/> accepted a resurrection from <paramref name="healer"/>, a player. Called by
    /// ModernUO's ResurrectGump.Accept (see patches/README.md, "Bot resurrection patch").
    /// </summary>
    public static void OnResurrected(Mobile m, Mobile healer)
    {
        if (m is { Alive: true } && GetBrain(m) is { } brain)
        {
            BotDeeds.NoteResurrection(brain, healer);
        }
    }

    /// <summary>True if this mobile is a dormant bot (over shardfolk.maxActive); IsBot is false for it.</summary>
    internal static bool IsDormant(Mobile m) => m != null && _dormant.Contains(m.Serial.Value);

    /// <summary>How many real players (clients with a character) are online. Bots freeze at 0.</summary>
    public static int PlayersOnline { get; private set; }

    // The running clock: the time bots were not all paused (pauseWhenEmpty). Moved on only when a pause
    // starts or ends, so reading it is a subtraction.
    private static long _ranMs;
    private static long _runningSince;
    private static bool _running;
    private static long _clockAheadForTests;

    private static long ClockNow => Core.TickCount + _clockAheadForTests;

    /// <summary>
    /// How long bots have been running since start-up, in ms: it stands still while they are all paused. For how
    /// long one bot has run, see <see cref="BotBrain.RunningMs"/>.
    /// </summary>
    internal static long RunningMs => _running ? _ranMs + ClockNow - _runningSince : _ranMs;

    private static void UpdateClock()
    {
        var running = !BotConfig.PauseWhenEmpty || PlayersOnline > 0;

        if (running == _running)
        {
            return;
        }

        if (running)
        {
            _runningSince = ClockNow;
        }
        else
        {
            _ranMs = RunningMs;
        }

        _running = running;
    }

    /// <summary>Tests only: as if <paramref name="ms"/> had gone by, paused or not.</summary>
    internal static void AdvanceClockForTests(long ms) => _clockAheadForTests += ms;

    // Online real players, rebuilt in place by CountPlayers. Brains check them instead of a
    // range scan: with few players online that is a few comparisons instead of a sector walk.
    private static PlayerMobile[] _players = new PlayerMobile[16];
    private static int _playerCount;

    /// <summary>
    /// Players with a client, as of the last CountPlayers (every 2 s, and at every login and
    /// logout). An entry may have lost its client since: check NetState before use.
    /// </summary>
    public static ReadOnlySpan<PlayerMobile> OnlinePlayers => _players.AsSpan(0, _playerCount);

    private static void CountPlayers()
    {
        var n = 0;
        var players = 0;

        foreach (var ns in NetState.Instances)
        {
            if (ns.Mobile == null)
            {
                continue;
            }

            n++;

            if (ns.Mobile is PlayerMobile pm)
            {
                if (players == _players.Length)
                {
                    Array.Resize(ref _players, _players.Length * 2);
                }

                _players[players++] = pm;
            }
        }

        // Clear the tail so a player who left is not held on to.
        Array.Clear(_players, players, _playerCount - players > 0 ? _playerCount - players : 0);
        _playerCount = players;

        var wasEmpty = PlayersOnline == 0;
        PlayersOnline = n;
        UpdateClock();

        if (wasEmpty && n > 0 && BotConfig.PauseWhenEmpty)
        {
            SpreadResumes();
        }
    }

    [OnEvent(nameof(PlayerMobile.PlayerLoginEvent))]
    public static void OnPlayerLogin(PlayerMobile pm)
    {
        if (BotConfig.Enabled)
        {
            CountPlayers();
        }
    }

    // A logging-out player's client may still be listed; brains check NetState, and the 2 s
    // count drops the entry.
    private static void OnLogout(Mobile m) => CountPlayers();

    /// <summary>
    /// Each brain waits a random 0..resumeSpreadSeconds before it walks or plans again, so a
    /// whole population does not plan on the same tick. A bot a player can see starts at once.
    /// </summary>
    private static void SpreadResumes()
    {
        var spreadMs = BotConfig.ResumeSpreadSeconds * 1000;

        if (spreadMs <= 0)
        {
            return;
        }

        foreach (var brain in Brains.Values)
        {
            brain.ResumeAfter(Utility.Random(spreadMs));
        }
    }

    public static void Initialize()
    {
        // Every Configure() has run, so every config class has read its keys by now.
        ShardfolkSettings.ReportLegacyKeys();

        if (!BotConfig.Enabled)
        {
            return;
        }

        // Count once now and then every 2 seconds. Cheap, and avoids every bot scanning clients.
        CountPlayers();
        Timer.StartTimer(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), CountPlayers);
        BotDeeds.Start();

        var mergedNotes = 0;
        var mergedBots = 0;

        var profiles = BotProfileStore.Load();

        // Before a profile changes or a file is written.
        BotSaveCheck.AtStartup(World.SavePath);

        foreach (var loaded in profiles)
        {
            AddProfile(loaded);

            // Profiles saved before Remember deduplicated can hold the same note many times.
            var merged = loaded.MergeRepeatedMemory();

            if (merged > 0)
            {
                mergedNotes += merged;
                mergedBots++;
            }
        }

        if (mergedNotes > 0)
        {
            logger.Information("Shardfolk: merged {Notes} repeated memory notes in {Bots} bots", mergedNotes, mergedBots);
            SaveProfiles();
        }

        // No bots.json and no .bak, yet bot bodies stand in the world: the file was lost, not
        // never made. Writing a new one would bury those bots for good.
        if (Profiles.Count == 0 && !BotProfileStore.ReadOnly && BotProfileStore.NoFile)
        {
            var bodies = BotOrphans.Find().Count;

            if (bodies > 0)
            {
                BotProfileStore.EnterReadOnly($"bots.json and bots.json.bak are missing, but {bodies} bot bodies exist");
            }
        }

        ProfilesLoaded = !BotProfileStore.LoadFailed && !BotProfileStore.ReadOnly;

        var stagger = 0;

        var stale = 0;
        var offline = 0;
        var statsRaised = 0;

        // Iterate a copy: profiles whose body is gone are removed from the list.
        foreach (var profile in Profiles.ToArray())
        {
            // The body was saved by ModernUO. If a GM deleted it (e.g. [ClearFacet, [Delete),
            // drop the profile so it doesn't warn on every start-up.
            if (World.FindMobile((Serial)profile.Serial) is not PlayerMobile body)
            {
                logger.Information("Bot {Name}: body {Serial} no longer exists, removing its profile", profile.Name, profile.Serial);
                RemoveProfile(profile);
                stale++;
                continue;
            }

            if (BotConfig.RaiseStatsOnStartup && BotPopulator.RaiseStatsToJob(profile, body))
            {
                statsRaised++;
            }

            if (!HasFreeSlot(BotConfig.MaxActiveBots))
            {
                Sleep(profile, body);
                continue;
            }

            Activate(profile, body, stagger);

            if (profile.Online)
            {
                stagger = (stagger + 37) % BotConfig.ThinkIntervalMs; // Spread starts across the interval.
            }
            else
            {
                offline++;
            }
        }

        // A timer rather than a call wherever a bot goes: some of those run while brains are enumerated.
        if (_dormant.Count > 0)
        {
            Timer.StartTimer(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), () => WakeDormant(BotConfig.MaxActiveBots));
        }

        if (offline > 0)
        {
            logger.Information("Shardfolk: {Count} bots are logged out (daily rhythm)", offline);
        }

        BotRhythm.Start();

        // After the stale profiles are gone. Without the profiles every bot in the file would be unknown.
        if (ProfilesLoaded)
        {
            BotRumourStore.Load();
        }

        if (stale > 0)
        {
            SaveProfiles();
        }

        if (BotConfig.FixBotNames && ProfilesLoaded)
        {
            FixBotNames();
        }

        var retitled = BotTitles.RefreshAll(Profiles);

        if (retitled > 0)
        {
            logger.Information(
                "Shardfolk: skill titles {What} {Count} bots", BotConfig.SkillTitles ? "set or updated on" : "removed from", retitled
            );
        }

        // Has to run before the first timer tick (see BotHouses), and after bots are renamed: a
        // house can be named after its bot.
        BotHouses.AtStartup(Profiles);

        ReportUnknownJobs();

        // The reverse case: bodies whose profile is gone (stale profiles were dropped above).
        // In read-only mode every bot body would be listed; the read-only error says it all.
        if (!BotProfileStore.ReadOnly)
        {
            BotOrphans.CheckAtStartup();
        }

        // Hook player speech. This fires for client chat only; bot Say() does not trigger it,
        // so bots will not talk to each other unless you add that explicitly (see OnSpeech).
        EventSink.Speech += OnSpeech;
        EventSink.Logout += OnLogout;
        EventSink.Disconnected += OnLogout;

        logger.Information("Shardfolk {Version} loaded", BotVersion.Version);
        logger.Information("Shardfolk: {Count} bots started", Brains.Count - offline);

        // Now rather than on the first shopping trip, so the cost and the count are at start-up.
        BotPrices.Build();

        if (BotConfig.RaiseStatsOnStartup)
        {
            logger.Information("Shardfolk: raised stats of {Count} bots to their job's range", statsRaised);
        }

        foreach (var addon in BotAddons.All)
        {
            logger.Information("Shardfolk: add-on {Addon} loaded", addon.Name);
        }

        foreach (var addon in BotAddons.All)
        {
            addon.OnStarted();
        }

        BotOutfits.Start();

        if (_dormant.Count > 0)
        {
            logger.Information("Shardfolk: {Dormant} bots left dormant (shardfolk.maxActive = {Cap})", _dormant.Count, BotConfig.MaxActiveBots);
        }

        // Optional: keep the population at BotConfig.AutoPopulateTarget (0 = off). Never while
        // read-only: new bots would be written over the profiles that could not be read.
        if (BotProfileStore.ReadOnly)
        {
            logger.Error("Shardfolk: read-only, so no bots were created (auto-populate skipped)");
        }
        else if (BotConfig.AutoPopulateTarget > 0 || BotConfig.AutoPopulateFacets.Length > 0)
        {
            BotPopulator.TopUp();
        }
    }

    /// <summary>
    /// For commands that create, delete or move bots: true (and tells <paramref name="from"/>)
    /// while the profile store is read-only, because the change could not be saved.
    /// </summary>
    internal static bool RefuseWhileReadOnly(Mobile from)
    {
        if (!BotProfileStore.ReadOnly)
        {
            return false;
        }

        BotReply.Send(from, 33, $"Shardfolk is read-only: {BotProfileStore.ReadOnlyReason}. See the server log.");
        return true;
    }

    /// <summary>
    /// True once [BotUninstall confirm ran: no bot is created for the rest of this run
    /// (shardfolk.enabled is already false in modernuo.json for the next one).
    /// </summary>
    internal static bool Uninstalled { get; private set; }

    internal static void MarkUninstalled() => Uninstalled = true;

    internal static void SetUninstalledForTests(bool value) => Uninstalled = value;

    internal static void SetPlayersOnlineForTests(int count)
    {
        PlayersOnline = count;
        UpdateClock();
    }

    /// <summary>For commands that create bots: true (and tells <paramref name="from"/>) after [BotUninstall.</summary>
    internal static bool RefuseAfterUninstall(Mobile from)
    {
        if (!Uninstalled)
        {
            return false;
        }

        BotReply.Send(from, 33, "Shardfolk was uninstalled: no bots are created until the server restarts with it enabled.");
        return true;
    }

    /// <summary>[BotUninstall: stops every brain and forgets it. Profiles and bodies are left to the caller.</summary>
    internal static void StopAllBrains()
    {
        foreach (var brain in Brains.Values)
        {
            brain.Stop();
        }

        Brains.Clear();
        _dormant.Clear();
    }

    /// <summary>[BotUninstall: drops one profile (its brain is already stopped).</summary>
    internal static void RemoveProfileForUninstall(BotProfile profile) => RemoveProfile(profile);

    /// <summary>Makes <paramref name="brain"/>'s body count as a bot without starting it (tests).</summary>
    internal static void AddBrainForTests(BotBrain brain) => Brains[brain.Profile.Serial] = brain;

    /// <summary>Undoes AddBrainForTests.</summary>
    internal static void RemoveBrainForTests(BotBrain brain) => Brains.Remove(brain.Profile.Serial);

    // ---- Dormant bots (over shardfolk.maxActive) -------------------------------------

    /// <summary>True if one more bot may have a brain (<paramref name="maxActive"/> 0 = no cap).</summary>
    private static bool HasFreeSlot(int maxActive) => maxActive <= 0 || Brains.Count < maxActive;

    /// <summary>
    /// Over the cap: the bot is kept (it still counts toward maxBots) but gets no brain. Its body
    /// is hidden, and blessed because it cannot flee, fight back or be resurrected.
    /// </summary>
    internal static void Sleep(BotProfile profile, PlayerMobile body)
    {
        _dormant.Add(profile.Serial);
        body.Hidden = true;

        if (!body.Blessed)
        {
            body.Blessed = true;
            profile.BlessedWhileDormant = true;
            SaveProfiles();
        }
    }

    /// <summary>Gives a bot its brain, at start-up or when a dormant one wakes: visible and mortal again, or logged out if it was.</summary>
    private static void Activate(BotProfile profile, PlayerMobile body, int staggerMs)
    {
        _dormant.Remove(profile.Serial);
        body.Hidden = false;

        if (profile.BlessedWhileDormant)
        {
            body.Blessed = false;
            profile.BlessedWhileDormant = false;
            SaveProfiles();
        }

        if (BotRhythm.AssignStyle(profile))
        {
            SaveProfiles();
        }

        // Logged out by the daily rhythm: a brain that does not think until it logs in (BotRhythm).
        if (!profile.Online)
        {
            var brain = new BotBrain(profile);
            Brains[profile.Serial] = brain;
            brain.StartOffline(body);
            return;
        }

        // Online, but its body was left on the internal map (a hand edit): back where it left.
        if (body.Map == Map.Internal && body.LogoutMap != null)
        {
            body.MoveToWorld(body.LogoutLocation, body.LogoutMap);
        }

        StartBrain(profile, staggerMs);
    }

    /// <summary>
    /// Wakes dormant bots, in bots.json order, while fewer than <paramref name="maxActive"/> are
    /// active, and forgets those whose body was deleted ([remove, [Delete), which would still
    /// count toward maxBots. Returns how many woke. Game thread, never while Brains or Profiles
    /// is enumerated.
    /// </summary>
    internal static int WakeDormant(int maxActive)
    {
        if (_dormant.Count == 0 || Uninstalled)
        {
            return 0;
        }

        List<BotProfile> gone = null;
        var woken = 0;

        foreach (var profile in Profiles)
        {
            if (!_dormant.Contains(profile.Serial))
            {
                continue;
            }

            if (World.FindMobile((Serial)profile.Serial) is not PlayerMobile { Deleted: false } body)
            {
                (gone ??= new List<BotProfile>()).Add(profile);
            }
            else if (HasFreeSlot(maxActive))
            {
                Activate(profile, body, Utility.Random(BotConfig.ThinkIntervalMs));
                woken++;
                logger.Information("Shardfolk: dormant bot {Name} woke (an active slot was free)", profile.Name);
            }
        }

        if (gone != null)
        {
            foreach (var profile in gone)
            {
                RemoveProfile(profile);
                logger.Information("Shardfolk: dormant bot {Name}: body deleted outside [BotDelete; profile removed", profile.Name);
            }

            SaveProfiles();
        }

        return woken;
    }

    private static void StartBrain(BotProfile profile, int staggerMs)
    {
        var brain = new BotBrain(profile);
        Brains[profile.Serial] = brain;
        brain.Start(staggerMs);

        if (BotConfig.ResumeSpreadSeconds > 0)
        {
            brain.ResumeAfter(Utility.Random(BotConfig.ResumeSpreadSeconds * 1000));
        }
    }

    /// <summary>Every brain, for a pass over the population (stats sampling). Game thread; do not start or stop brains while iterating.</summary>
    internal static Dictionary<uint, BotBrain>.ValueCollection AllBrains => Brains.Values;

    /// <summary>The running or offline bot with this full name (case-insensitive), or null.</summary>
    public static BotBrain FindBrainByName(string name)
    {
        foreach (var brain in Brains.Values)
        {
            if (brain.Profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return brain;
            }
        }

        return null;
    }

    // ---- Speech -------------------------------------------------------------------

    private static void OnSpeech(SpeechEventArgs e)
    {
        var speaker = e.Mobile;

        // Only react to real players (they have a NetState) speaking in the open.
        if (speaker?.Map == null || speaker.NetState == null || string.IsNullOrWhiteSpace(e.Speech))
        {
            return;
        }

        // Add-ons see speech first: orders to party companions ("Bob follow") are not chat.
        foreach (var addon in BotAddons.All)
        {
            if (addon.OnSpeech(speaker, e.Speech, e.Type))
            {
                return;
            }
        }

        // IDEA: to let bots chat with EACH OTHER, call a bot's Answer from DeliverReply for
        // other bots in range - but add a depth/cooldown cap or they will talk forever.

        AnswerSpeech(speaker, e.Speech);
    }

    /// <summary>
    /// At most one bot answers each spoken line: the nearest bot named in it; none if it names
    /// only someone in range who can't answer (a player, a dormant or busy bot); else the bot
    /// this player is talking with (it answered them within chatFollowUpSeconds); else, unless
    /// a bot answered such a line from this player within chatAmbientCooldownSeconds, the
    /// first bot in random order that passes its Chattiness roll. Only bots that can reply
    /// (alive, in hearing range, off their reply cooldown) take part, and a ghost is answered
    /// only by bots that can see it.
    /// </summary>
    internal static void AnswerSpeech(Mobile speaker, string text)
    {
        // Not `using var`: the shuffle writes through the indexer, which a using variable forbids.
        var candidates = PooledRefList<BotBrain>.Create();

        try
        {
            AnswerSpeech(speaker, text, ref candidates);
        }
        finally
        {
            candidates.Dispose();
        }
    }

    private static void AnswerSpeech(Mobile speaker, string text, ref PooledRefList<BotBrain> candidates)
    {
        var now = Core.TickCount;
        var followUpBot = FollowUpBot(speaker.Serial, now);

        BotBrain named = null;
        BotBrain followUp = null;
        var namedDistance = int.MaxValue;
        var namesSomeone = false;
        var partnerBusy = false;

        foreach (var m in speaker.Map.GetMobilesInRange<PlayerMobile>(speaker.Location, BotConfig.HearingRange))
        {
            if (m == speaker)
            {
                continue;
            }

            var isNamed = BotChat.IsNamed(text, m.Name);
            namesSomeone |= isNamed;

            if (!Brains.TryGetValue(m.Serial.Value, out var brain))
            {
                continue;
            }

            // Sent away by this player: it answers them only when named.
            if (!isNamed && brain.IsAvoiding(speaker))
            {
                continue;
            }

            // A ghost's words reach only those who can see it.
            if (!speaker.Alive && brain.Body?.CanSee(speaker) != true)
            {
                continue;
            }

            if (!brain.CanReply(speaker))
            {
                // The player's conversation partner is here but still thinking or typing: it answers next.
                partnerBusy |= m.Serial == followUpBot && brain.Body is { Deleted: false, Alive: true };
                continue;
            }

            if (isNamed)
            {
                var distance = BotEconomy.Distance(speaker.Location, m.Location);

                if (distance < namedDistance)
                {
                    named = brain;
                    namedDistance = distance;
                }
            }

            if (m.Serial == followUpBot)
            {
                followUp = brain;
            }

            candidates.Add(brain);
        }

        if (candidates.Count > 0)
        {
            BotStats.Add(BotStat.ChatHeard);
        }

        if (named != null)
        {
            named.Answer(speaker, text);
            return;
        }

        // The line is for someone in range who can't answer now (a player, a dormant bot, a bot
        // on its reply cooldown): another bot answering would be butting in.
        if (namesSomeone)
        {
            return;
        }

        if (followUp != null)
        {
            followUp.Answer(speaker, text);
            return;
        }

        if (partnerBusy)
        {
            return;
        }

        // A where-question no bot was picked for: the nearest bot within reach answers it (one bot,
        // canned, no LLM).
        if (candidates.Count > 0 && BotWhere.TryAnswer(speaker, text, out _))
        {
            BotBrain nearest = null;
            var nearestDistance = WhereAnswerRange + 1;

            for (var i = 0; i < candidates.Count; i++)
            {
                if (candidates[i].Body is { } body)
                {
                    var d = BotEconomy.Distance(speaker.Location, body.Location);

                    if (d < nearestDistance)
                    {
                        nearest = candidates[i];
                        nearestDistance = d;
                    }
                }
            }

            if (nearest != null)
            {
                nearest.Answer(speaker, text);
                return;
            }
        }

        if (candidates.Count == 0 || _ambientUntil.TryGetValue(speaker.Serial, out var until) && now - until < 0)
        {
            return;
        }

        // Random order, so the same bot isn't always the first to try.
        for (var i = candidates.Count - 1; i > 0; i--)
        {
            var j = Utility.Random(i + 1);
            (candidates[i], candidates[j]) = (candidates[j], candidates[i]);
        }

        for (var i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].RollChattiness())
            {
                candidates[i].Answer(speaker, text);

                PruneChatState(now);
                _ambientUntil[speaker.Serial] = now + BotConfig.ChatAmbientCooldownSeconds * 1000L;
                return;
            }
        }
    }

    /// <summary>
    /// For an add-on answering a spoken line itself: the one bot that should answer it, by the
    /// same order as chat - the nearest bot named in it; none if it names only someone in range
    /// who can't take it; else the bot this player is talking with; else the nearest. Only bots
    /// that can reply (alive, in hearing range, off their reply cooldown) and that
    /// <paramref name="accepts"/> take part. With <paramref name="ignoreReplyCooldown"/>, a bot still
    /// typing or on its reply cooldown takes part too (for lines that are requests, not chat).
    /// Null if there is none. Game loop.
    /// </summary>
    public static BotBrain PickListener(Mobile speaker, string text, Predicate<BotBrain> accepts, bool ignoreReplyCooldown = false)
    {
        if (speaker?.Map == null || speaker.Map == Map.Internal || string.IsNullOrWhiteSpace(text) || accepts == null)
        {
            return null;
        }

        var followUpBot = FollowUpBot(speaker.Serial, Core.TickCount);

        BotBrain named = null, followUp = null, nearest = null;
        int namedDistance = int.MaxValue, nearestDistance = int.MaxValue;
        var namesSomeone = false;

        foreach (var m in speaker.Map.GetMobilesInRange<PlayerMobile>(speaker.Location, BotConfig.HearingRange))
        {
            if (m == speaker)
            {
                continue;
            }

            var isNamed = BotChat.IsNamed(text, m.Name);
            namesSomeone |= isNamed;

            if (!Brains.TryGetValue(m.Serial.Value, out var brain) || !(brain.CanReply(speaker) || ignoreReplyCooldown && brain.Body is { Deleted: false, Alive: true }) ||
                !isNamed && brain.IsAvoiding(speaker) || !accepts(brain))
            {
                continue;
            }

            var distance = BotEconomy.Distance(speaker.Location, m.Location);

            if (isNamed && distance < namedDistance)
            {
                named = brain;
                namedDistance = distance;
            }

            if (m.Serial == followUpBot)
            {
                followUp = brain;
            }

            if (distance < nearestDistance)
            {
                nearest = brain;
                nearestDistance = distance;
            }
        }

        if (named != null)
        {
            return named;
        }

        return namesSomeone ? null : followUp ?? nearest;
    }

    /// <summary>The bot this player is talking with, or Serial.MinusOne. Drops an expired entry.</summary>
    private static Serial FollowUpBot(Serial speaker, long now)
    {
        if (!_followUps.TryGetValue(speaker, out var entry))
        {
            return Serial.MinusOne;
        }

        if (now - entry.Until >= 0)
        {
            _followUps.Remove(speaker);
            return Serial.MinusOne;
        }

        return entry.Bot;
    }

    /// <summary>True if <paramref name="bot"/> answered <paramref name="speaker"/> within chatFollowUpSeconds. Game thread.</summary>
    internal static bool IsTalkingWith(Mobile speaker, Mobile bot) =>
        speaker != null && bot != null && FollowUpBot(speaker.Serial, Core.TickCount) == bot.Serial;

    /// <summary>True if some bot answered, greeted or spoke to this player within chatFollowUpSeconds. Game thread.</summary>
    public static bool IsInTalk(Mobile player) => player != null && FollowUpBot(player.Serial, Core.TickCount) != Serial.MinusOne;

    /// <summary>
    /// For an add-on whose bot is about to speak to this player unasked: no bot greets them for greetCooldownSeconds
    /// (at least 30), so that the two do not come together. Game thread.
    /// </summary>
    public static void HoldGreetings(Mobile player)
    {
        if (player != null)
        {
            var now = Core.TickCount;
            PruneChatState(now);
            _greetedUntil[player.Serial] = now + Math.Max(30, BotConfig.GreetCooldownSeconds) * 1000L;
        }
    }

    /// <summary>A bot is answering <paramref name="speaker"/>: their next lines go to it for chatFollowUpSeconds. Game thread.</summary>
    internal static void NoteAnswer(Mobile speaker, Mobile bot)
    {
        if (speaker == null || bot == null)
        {
            return;
        }

        var now = Core.TickCount;
        PruneChatState(now);
        _followUps[speaker.Serial] = (bot.Serial, now + BotConfig.ChatFollowUpSeconds * 1000L);
    }

    /// <summary>The player's next lines no longer go to <paramref name="bot"/> unless they name it. Game thread.</summary>
    internal static void EndTalk(Mobile speaker, Mobile bot)
    {
        if (_followUps.TryGetValue(speaker.Serial, out var entry) && entry.Bot == bot.Serial)
        {
            _followUps.Remove(speaker.Serial);
        }
    }

    /// <summary>
    /// A bot wants to greet <paramref name="player"/>: true if no bot did within greetCooldownSeconds,
    /// and then no other bot may for that long (whether or not this one goes on to say anything).
    /// Game thread.
    /// </summary>
    internal static bool TryClaimGreeting(Mobile player)
    {
        var now = Core.TickCount;

        if (_greetedUntil.TryGetValue(player.Serial, out var until) && now - until < 0)
        {
            return false;
        }

        PruneChatState(now);
        _greetedUntil[player.Serial] = now + BotConfig.GreetCooldownSeconds * 1000L;
        return true;
    }

    /// <summary>Once a table passes ChatStateLimit entries, drops its expired ones.</summary>
    private static void PruneChatState(long now)
    {
        if (_followUps.Count >= ChatStateLimit)
        {
            foreach (var (speaker, entry) in _followUps)
            {
                if (now - entry.Until >= 0)
                {
                    _followUps.Remove(speaker);
                }
            }
        }

        if (_ambientUntil.Count >= ChatStateLimit)
        {
            foreach (var (speaker, until) in _ambientUntil)
            {
                if (now - until >= 0)
                {
                    _ambientUntil.Remove(speaker);
                }
            }
        }

        if (_greetedUntil.Count >= ChatStateLimit)
        {
            foreach (var (player, until) in _greetedUntil)
            {
                if (now - until >= 0)
                {
                    _greetedUntil.Remove(player);
                }
            }
        }
    }

    // ---- Build sites --------------------------------------------------------------

    /// <summary>Plots come from BuildSite waypoints ([BotAddWaypoint BuildSite ...); each is used up once a house stands on it.</summary>
    public static bool TryReserveBuildSite(PlayerMobile bot, out Point3D site) =>
        BotWaypoints.ClaimBuildSite(bot.Serial.Value, bot.Name, bot.Map, bot.Location, BuildersReady, out site);

    // The builders that could take a plot now: online, free to work, with a deed and no house.
    internal static List<(uint Bot, Map Map, Point3D At)> BuildersReady()
    {
        var ready = new List<(uint, Map, Point3D)>();

        foreach (var brain in Brains.Values)
        {
            if (brain.Profile.Job.Equals("builder", StringComparison.OrdinalIgnoreCase) && !brain.IsControlled &&
                brain.Body is { Deleted: false, Alive: true } body && body.Map != null && body.Map != Map.Internal &&
                body.Backpack?.FindItemByType<Multis.Deeds.HouseDeed>() != null && !Multis.BaseHouse.HasHouse(body))
            {
                ready.Add((brain.Profile.Serial, body.Map, body.Location));
            }
        }

        return ready;
    }

    // ---- Commands -----------------------------------------------------------------

    /// <summary>
    /// Reads [BotCreate's arguments: an optional name ("First Last" in quotes, or 'random'), a job
    /// and a crafter's speciality. No name, 'random', or a job first makes a name up. Returns the
    /// message to show when they are refused, or null.
    /// </summary>
    internal static string ParseCreate(
        string[] args, HashSet<string> playerNames, out string name, out string job, out string speciality, out bool female
    )
    {
        name = null;
        job = null;
        speciality = null;
        female = Utility.RandomBool();

        var next = 0;
        var first = args.Length > 0 ? args[0].Trim() : "";

        if (first.Equals("random", StringComparison.OrdinalIgnoreCase))
        {
            next = 1;
        }
        else if (first.Length > 0 && (first.Contains(' ') || BotPopulator.FindJob(first) == null))
        {
            var problem = BotNames.CheckNewName(first, playerNames);

            // Unquoted "Hank Ironhand crafter" splits into three words: say how to quote it.
            if (problem == BotNames.NameProblem.NotTwoWords && args.Length > 1 && BotPopulator.FindJob(args[1]) == null)
            {
                return $"Put the first and last name in quotes: [BotCreate \"{first} {args[1]}\" [job] [speciality].";
            }

            if (problem != BotNames.NameProblem.None)
            {
                return BotNames.Explain(problem, first);
            }

            name = first;
            next = 1;

            // The name lists say which body fits; a name not in them keeps the random pick.
            var given = name[..name.IndexOf(' ')];

            if (Array.FindIndex(BotNames.FemaleFirst, n => n.Equals(given, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                female = true;
            }
            else if (Array.FindIndex(BotNames.MaleFirst, n => n.Equals(given, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                female = false;
            }
        }

        var jobArg = args.Length > next ? args[next] : BotPopulator.DefaultJob;
        var template = BotPopulator.FindJob(jobArg);

        if (template == null)
        {
            return $"Unknown job '{jobArg}'. Jobs: {BotPopulator.JobNames}.";
        }

        job = template.Job;

        if (args.Length > next + 1)
        {
            var specArg = args[next + 1];
            var spec = job == "crafter" ? BotCrafting.Find(specArg) : null;

            if (spec == null)
            {
                return job == "crafter"
                    ? $"Unknown speciality '{specArg}'. Specialities: {BotCrafting.Names}."
                    : $"Only crafters take a speciality ({BotCrafting.Names}).";
            }

            speciality = spec.Name;
        }

        if (name == null)
        {
            name = MakeBotName(female, playerNames);

            if (name == null)
            {
                return "Every generated bot name is taken. Give one: [BotCreate \"First Last\" [job].";
            }
        }

        return null;
    }

    [Usage("BotCreate [\"First Last\" | random] [job] [speciality]")]
    [Description("Creates a player bot at your location. The name is a first and a last name in quotes (\"Hank Ironhand\"), unique among bots and player characters, no digits, no job as the last name; none or 'random' makes one up. Jobs: socialite, crafter, miner, adventurer, mage, merchant, builder. Default: the first job not in shardfolk.disabledJobs. A crafter takes a speciality (blacksmith, tailor, carpenter, tinker, bowyer); without one it rolls by shardfolk.crafterMix.")]
    private static void BotCreate_OnCommand(CommandEventArgs e)
    {
        if (RefuseWhileReadOnly(e.Mobile) || RefuseAfterUninstall(e.Mobile))
        {
            return;
        }

        var gm = e.Mobile;

        if (ProfileCount >= BotConfig.MaxBots)
        {
            BotReply.Send(gm, $"Bot limit ({BotConfig.MaxBots}) reached.");
            return;
        }

        var error = ParseCreate(e.Arguments, BotNames.PlayerCharacterNames(), out var name, out var job, out var speciality, out var female);

        if (error != null)
        {
            BotReply.Send(gm, error);
            return;
        }

        var profile = SpawnBot(name, job, gm.Map, gm.Location, female, BotPopulator.FindJob(job), speciality);

        if (profile == null)
        {
            BotReply.Send(gm, "No spot near you that a bot could walk away from (inside a wall or a sealed nook?). Bot not created.");
            return;
        }

        SaveProfiles();

        BotReply.Send(gm, $"Created bot {name} ({BotCrafting.JobLabel(profile)}). To customise its persona, edit Data/Shardfolk/bots.json while the server is stopped (keep a copy: a JSON mistake makes the file unreadable).");
    }

    [Usage("BotPopulate <count> [here [radius]]")]
    [Description("Creates many bots at once, spread over the spawn points (or around you with 'here').")]
    private static void BotPopulate_OnCommand(CommandEventArgs e)
    {
        if (RefuseWhileReadOnly(e.Mobile) || RefuseAfterUninstall(e.Mobile))
        {
            return;
        }

        var gm = e.Mobile;

        if (e.Length < 1 || e.GetInt32(0) < 1)
        {
            BotReply.Send(gm, "Usage: [BotPopulate <count> [here [radius]]");
            return;
        }

        var count = Math.Min(e.GetInt32(0), BotConfig.MaxBots - ProfileCount);

        if (count < 1)
        {
            BotReply.Send(gm, $"Bot limit ({BotConfig.MaxBots}) reached.");
            return;
        }

        var here = e.Length > 1 && e.GetString(1).Equals("here", StringComparison.OrdinalIgnoreCase);
        var radius = here && e.Length > 2 ? Math.Clamp(e.GetInt32(2), 1, 50) : 12;

        var made = BotPopulator.Populate(count, here ? gm : null, radius);

        BotReply.Send(gm, $"Created {made} of {count} bots. Total now {ProfileCount}{DormantNote()}.");

        if (!here && made == 0 && BotPopulator.SpawnPoints.Count == 0)
        {
            BotReply.Send(gm, "There are no spawn points yet: add them with [BotAddTownSpawns or [BotAddSpawn.");
        }

        if (made < count)
        {
            BotReply.Send(gm, "Some spawn attempts failed (no valid tiles). Check spawnpoints.json or use [BotAddSpawn.");
        }
    }

    [Usage("BotAddSpawn [radius]")]
    [Description("Adds your current location as a bot spawn point (radius in tiles, default 10).")]
    private static void BotAddSpawn_OnCommand(CommandEventArgs e)
    {
        var radius = e.Length > 0 ? Math.Clamp(e.GetInt32(0), 1, 50) : 10;
        BotPopulator.AddSpawnPoint(e.Mobile, radius, $"Added by {e.Mobile.Name}");
        BotReply.Send(e.Mobile, $"Spawn point added at {e.Mobile.Location} (radius {radius}). {BotPopulator.SpawnPoints.Count} total.");
    }

    // ---- Spawning (used by [BotCreate and BotPopulator) ------------------------------

    /// <summary>Bots with a brain: logged-out ones included, dormant ones not (ProfileCount has all).</summary>
    public static int BotCount => Brains.Count;

    /// <summary>Bots over shardfolk.maxActive, waiting for a free slot.</summary>
    internal static int DormantCount => _dormant.Count;

    /// <summary>" (N dormant)", or nothing if none are.</summary>
    private static string DormantNote() => _dormant.Count > 0 ? $" ({_dormant.Count} dormant)" : "";

    /// <summary>True if a bot (active or dormant) has this full name, case-insensitive.</summary>
    public static bool NameInUse(string name) => !string.IsNullOrWhiteSpace(name) && _nameCounts.ContainsKey(name.Trim());

    private static void AddName(string name)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            var key = name.Trim();
            _nameCounts[key] = _nameCounts.GetValueOrDefault(key) + 1;
        }
    }

    private static void RemoveName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var key = name.Trim();

        if (_nameCounts.TryGetValue(key, out var n))
        {
            if (n <= 1)
            {
                _nameCounts.Remove(key);
            }
            else
            {
                _nameCounts[key] = n - 1;
            }
        }
    }

    private static void AddProfile(BotProfile profile)
    {
        Profiles.Add(profile);
        AddName(profile.Name);
    }

    private static void RemoveProfile(BotProfile profile)
    {
        if (Profiles.Remove(profile))
        {
            _dormant.Remove(profile.Serial);
            RemoveName(profile.Name);
            BotRumours.Forget(profile.Serial);
        }
    }

    /// <summary>Adds a profile without a body or brain (tests: names in use, the clean-up).</summary>
    internal static void AddProfileForTests(BotProfile profile) => AddProfile(profile);

    /// <summary>Undoes AddProfileForTests.</summary>
    internal static void RemoveProfileForTests(BotProfile profile) => RemoveProfile(profile);

    /// <summary>A new name for a new bot (not a bot's or a player character's), or null if none is left.</summary>
    public static string MakeBotName(bool female, HashSet<string> playerNames) =>
        BotNames.Make(female, n => NameInUse(n) || playerNames?.Contains(n) == true);

    /// <summary>
    /// Renames a bot: its body and profile, the name set, and the maker's mark on its own goods
    /// in pack and bank (old name to new, on every item type that keeps the crafter's name as
    /// text), so a crafter still knows its goods (BotCrafting.IsMadeBy). Marks profiles changed.
    /// The caller checks the new name (BotNames.CheckNewName). Game thread.
    /// </summary>
    public static void RenameBot(BotProfile profile, string newName)
    {
        if (profile == null || string.IsNullOrWhiteSpace(newName))
        {
            return;
        }

        newName = newName.Trim();
        var body = World.FindMobile((Serial)profile.Serial) as PlayerMobile;
        var oldMark = body?.RawName ?? profile.Name;

        RemoveName(profile.Name);
        profile.Name = newName;
        AddName(newName);

        if (body != null)
        {
            body.Name = newName;
            RemarkGoods(body.Backpack, oldMark, newName);
            RemarkGoods(body.FindBankNoCreate(), oldMark, newName);
        }

        SaveProfiles();
    }

    /// <summary>
    /// The start-up clean-up (shardfolk.fixBotNames): renames the bots BotNames.PlanRenames picks,
    /// rewrites other bots' memory notes that name a renamed bot, logs the counts and appends the
    /// renames to Data/Shardfolk/renames-yyyy-MM-dd.txt. Idempotent: a second run finds nothing.
    /// Runs once in Initialize, after profiles and bodies are loaded.
    /// </summary>
    /// <summary>
    /// Logs bots whose job is not a known job (made by [BotCreate before v1.7.0, which took any
    /// second word as the job: "Hank Adams" became Hank, job Adams). They run as plain bots with
    /// no job. Nothing is changed; returns how many there are.
    /// </summary>
    internal static int ReportUnknownJobs()
    {
        var names = new List<string>();

        foreach (var p in Profiles)
        {
            if (BotPopulator.FindJob(p.Job) == null)
            {
                names.Add($"{p.Name} ({p.Job})");
            }
        }

        if (names.Count > 0)
        {
            logger.Warning(
                "Shardfolk: {Count} bots have a job that is not a known job ({Jobs}); they run without a job: {Bots}. Delete them, or set Job in bots.json while the server is stopped",
                names.Count, BotPopulator.JobNames, string.Join(", ", names.Count > 10 ? names.GetRange(0, 10) : names)
            );
        }

        return names.Count;
    }

    internal static int FixBotNames()
    {
        var watch = Stopwatch.StartNew();
        var bots = new List<BotNames.BotName>(Profiles.Count);
        var bySerial = new Dictionary<uint, BotProfile>(Profiles.Count);
        var synced = 0;

        foreach (var profile in Profiles)
        {
            var body = World.FindMobile((Serial)profile.Serial) as PlayerMobile;

            // bots.json and the world save are written together, but a hand edit can part them.
            if (body != null && body.RawName != profile.Name)
            {
                body.Name = profile.Name;
                synced++;
            }

            bySerial[profile.Serial] = profile;
            bots.Add(new BotNames.BotName(profile.Serial, profile.Name, body?.Female ?? Utility.RandomBool()));
        }

        var playerNames = BotNames.PlayerCharacterNames();
        var plan = BotNames.PlanRenames(bots, playerNames);

        if (synced > 0)
        {
            logger.Information("Shardfolk: {Count} bot bodies took their profile's name", synced);
        }

        if (plan.Count == 0)
        {
            return 0;
        }

        // Memory notes name a bot by its old name ("Was killed by Hank12 ..."). Only names that
        // were one bot's alone can be rewritten: a duplicate or a player's name is ambiguous.
        var holders = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var bot in bots)
        {
            holders[bot.Name] = holders.GetValueOrDefault(bot.Name) + 1;
        }

        var rewrite = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int digits = 0, jobs = 0, invalid = 0, players = 0, duplicates = 0;

        foreach (var r in plan)
        {
            RenameBot(bySerial[r.Serial], r.NewName);

            switch (r.Reason)
            {
                case BotNames.RenameReason.Digits:
                    {
                        digits++;
                        break;
                    }
                case BotNames.RenameReason.JobSurname:
                    {
                        jobs++;
                        break;
                    }
                case BotNames.RenameReason.Invalid:
                    {
                        invalid++;
                        break;
                    }
                case BotNames.RenameReason.PlayerName:
                    {
                        players++;
                        break;
                    }
                default:
                    {
                        duplicates++;
                        break;
                    }
            }

            if (r.Reason is not (BotNames.RenameReason.Duplicate or BotNames.RenameReason.PlayerName) &&
                holders.GetValueOrDefault(r.OldName) == 1 && !playerNames.Contains(r.OldName))
            {
                rewrite[r.OldName] = r.NewName;
            }
        }

        var notes = RewriteMemoryNames(rewrite);

        logger.Information(
            "Shardfolk: renamed {Count} bots (digits {Digits}, job surnames {Jobs}, duplicates {Duplicates}, invalid or too long {Invalid}, player names {Players}); {Notes} memory notes updated, {Ms} ms",
            plan.Count, digits, jobs, duplicates, invalid, players, notes, watch.ElapsedMilliseconds
        );

        WriteRenamesFile(plan);
        return plan.Count;
    }

    /// <summary>Replaces whole-word old bot names (up to three words) in every profile's memory notes; returns the notes changed.</summary>
    internal static int RewriteMemoryNames(Dictionary<string, string> renames)
    {
        if (renames.Count == 0)
        {
            return 0;
        }

        var lookup = renames.GetAlternateLookup<ReadOnlySpan<char>>();
        var changed = 0;

        foreach (var profile in Profiles)
        {
            var memory = profile.Memory;

            for (var i = 0; i < memory.Count; i++)
            {
                if (RewriteNames(memory[i], lookup) is { } note)
                {
                    memory[i] = note;
                    changed++;
                }
            }
        }

        return changed;
    }

    /// <summary>The note with whole-word names replaced, or null if it names none of them.</summary>
    internal static string RewriteNames(string note, Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> renames)
    {
        if (string.IsNullOrEmpty(note))
        {
            return null;
        }

        var text = note.AsSpan();
        using var sb = ValueStringBuilder.Create(note.Length + 16);
        var copied = 0;
        var found = false;
        var i = 0;

        while (i < text.Length)
        {
            if (!char.IsLetterOrDigit(text[i]) || i > 0 && char.IsLetterOrDigit(text[i - 1]))
            {
                i++;
                continue;
            }

            // Longest match first: "Will Cooper" before "Will". Words are joined by one space.
            var matchEnd = -1;
            string replacement = null;
            var end = i;

            for (var words = 0; words < 3; words++)
            {
                if (words > 0)
                {
                    if (end + 1 >= text.Length || text[end] != ' ' || !char.IsLetterOrDigit(text[end + 1]))
                    {
                        break;
                    }

                    end++;
                }

                while (end < text.Length && char.IsLetterOrDigit(text[end]))
                {
                    end++;
                }

                if (renames.TryGetValue(text[i..end], out var value))
                {
                    matchEnd = end;
                    replacement = value;
                }
            }

            if (matchEnd < 0)
            {
                i++;
                continue;
            }

            sb.Append(text[copied..i]);
            sb.Append(replacement);
            copied = i = matchEnd;
            found = true;
        }

        if (!found)
        {
            return null;
        }

        sb.Append(text[copied..]);
        return sb.ToString();
    }

    private static void WriteRenamesFile(List<BotNames.Rename> plan)
    {
        var now = DateTime.Now;
        var path = System.IO.Path.Combine(ShardfolkPaths.DataDir, $"renames-{now:yyyy-MM-dd}.txt");

        try
        {
            var lines = new List<string>(plan.Count + 1) { $"# {now:yyyy-MM-dd HH:mm:ss}: serial, old name, new name, reason" };

            foreach (var r in plan)
            {
                lines.Add($"{(Serial)r.Serial}\t{r.OldName}\t{r.NewName}\t{r.Reason}");
            }

            System.IO.File.AppendAllLines(path, lines);
        }
        catch (Exception ex)
        {
            logger.Warning(ex, "Shardfolk: could not write {Path}", path);
        }
    }

    /// <summary>Changes the maker's mark from <paramref name="oldName"/> to <paramref name="newName"/> on every item in the container, nested ones too.</summary>
    internal static int RemarkGoods(Container container, string oldName, string newName)
    {
        if (container == null || string.IsNullOrEmpty(oldName))
        {
            return 0;
        }

        var changed = 0;
        var stack = new Stack<Container>();
        stack.Push(container);

        while (stack.Count > 0)
        {
            foreach (var item in stack.Pop().Items)
            {
                if (Remark(item, oldName, newName))
                {
                    changed++;
                }

                if (item is Container inner)
                {
                    stack.Push(inner);
                }
            }
        }

        return changed;
    }

    // Every ModernUO item type that keeps its crafter's name as text.
    private static bool Remark(Item item, string oldName, string newName)
    {
        switch (item)
        {
            case BaseWeapon w when w.Crafter == oldName:
                {
                    w.Crafter = newName;
                    return true;
                }
            case BaseArmor a when a.Crafter == oldName:
                {
                    a.Crafter = newName;
                    return true;
                }
            case BaseClothing c when c.Crafter == oldName:
                {
                    c.Crafter = newName;
                    return true;
                }
            case BaseQuiver q when q.Crafter == oldName:
                {
                    q.Crafter = newName;
                    return true;
                }
            case BaseHarvestTool h when h.Crafter == oldName:
                {
                    h.Crafter = newName;
                    return true;
                }
            case BaseTool t when t.Crafter == oldName:
                {
                    t.Crafter = newName;
                    return true;
                }
            case BaseInstrument i when i.Crafter == oldName:
                {
                    i.Crafter = newName;
                    return true;
                }
            case Spellbook s when s.Crafter == oldName:
                {
                    s.Crafter = newName;
                    return true;
                }
            case Runebook r when r.Crafter == oldName:
                {
                    r.Crafter = newName;
                    return true;
                }
            case RepairDeed d when d.Crafter == oldName:
                {
                    d.Crafter = newName;
                    return true;
                }
            default:
                {
                    return false;
                }
        }
    }

    /// <summary>
    /// Marks the profiles changed. bots.json is written with every world save and only then,
    /// in step with the world file that holds the bodies: a profile written at any other time
    /// would not match the bodies after a crash or a stop without a save (a new bot without a
    /// body, or a deleted one back as an orphan).
    /// </summary>
    public static void SaveProfiles() => ProfilesDirtySince ??= DateTime.Now;

    /// <summary>When the profiles were first marked changed since the last bots.json write; null if not.</summary>
    internal static DateTime? ProfilesDirtySince { get; private set; }

    /// <summary>
    /// Copies every profile into <paramref name="copies"/> for a world-save write (fields and
    /// lists, no JSON), so the writer thread never reads a profile the loop is changing.
    /// Copies already in the array are overwritten in place; the array grows if needed.
    /// Returns how many entries hold profiles. Game thread.
    /// </summary>
    internal static int CopyProfilesForSave(ref BotProfile[] copies)
    {
        var count = Profiles.Count;

        if (copies == null || copies.Length < count)
        {
            Array.Resize(ref copies, count);
        }

        for (var i = 0; i < count; i++)
        {
            Profiles[i].CopyInto(copies[i] ??= new BotProfile());
        }

        ProfilesDirtySince = null;
        return count;
    }

    /// <summary>True once bots.json was read at start-up. False while Shardfolk is disabled
    /// or if the file could not be read: then no body can be judged an orphan.</summary>
    internal static bool ProfilesLoaded { get; private set; }

    internal static void SetProfilesLoadedForTests(bool loaded) => ProfilesLoaded = loaded;

    /// <summary>Every bot, dormant ones included: what counts toward shardfolk.maxBots.</summary>
    internal static int ProfileCount => Profiles.Count;

    /// <summary>Every profile, running or dormant. Read only; do not change the list.</summary>
    internal static IReadOnlyList<BotProfile> AllProfiles => Profiles;

    /// <summary>Every bot profile, online, offline and dormant. Read only: change a profile through its own properties. Game loop.</summary>
    public static IReadOnlyList<BotProfile> AllBotProfiles => Profiles;

    /// <summary>The profile of the bot with this serial, running or dormant, or null.</summary>
    internal static BotProfile ProfileOf(uint serial)
    {
        if (Brains.TryGetValue(serial, out var brain))
        {
            return brain.Profile;
        }

        foreach (var p in Profiles)
        {
            if (p.Serial == serial)
            {
                return p;
            }
        }

        return null;
    }

    /// <summary>Bots per home facet, dormant bots included.</summary>
    internal static Dictionary<string, int> BotsPerHomeFacet()
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in Profiles)
        {
            counts[p.HomeMap] = counts.GetValueOrDefault(p.HomeMap) + 1;
        }

        return counts;
    }

    /// <summary>The facet a bot is on: where it logged out, while the daily rhythm has it offline.</summary>
    internal static Map EffectiveMap(Mobile body) =>
        body == null ? null : body.Map == Map.Internal && body.LogoutMap != null ? body.LogoutMap : body.Map;

    /// <summary>The body serials that have a bot profile, dormant bots included.</summary>
    internal static HashSet<uint> ProfileSerials()
    {
        var set = new HashSet<uint>(Profiles.Count);

        foreach (var p in Profiles)
        {
            set.Add(p.Serial);
        }

        return set;
    }

    // ---- Facet changes (e.g. replacing Felucca's map) ------------------------------------

    [Usage("BotRetireFacet <facet>")]
    [Description("For when a facet's map is replaced: deletes the bots living there and removes that facet's waypoints and spawn points. Retiring Felucca or Trammel limits 'Both' entries to the other one.")]
    private static void BotRetireFacet_OnCommand(CommandEventArgs e)
    {
        if (RefuseWhileReadOnly(e.Mobile))
        {
            return;
        }

        if (e.Length < 1)
        {
            BotReply.Send(e.Mobile, "Usage: [BotRetireFacet <facet>   e.g. [BotRetireFacet Felucca");
            return;
        }

        var facet = e.GetString(0);

        // Only a map's own name: Map.TryParse also takes numbers, which no entry is stored under.
        if (!Map.TryParse(facet, null, out var retired) || retired == null || retired == Map.Internal ||
            !retired.Name.Equals(facet, StringComparison.OrdinalIgnoreCase))
        {
            BotReply.Send(e.Mobile, 33, $"Unknown facet '{facet}'.");
            return;
        }

        // "Both" entries now point at the other facet of the pair, if bots live there.
        var other = BotConfig.OtherBothFacet(facet);

        // 1. Bots living on that facet.
        var doomed = BotsToRetire(facet);

        foreach (var profile in doomed)
        {
            DeleteBot(profile);
        }

        SaveProfiles();

        // 2. Waypoints.
        var wpRemoved = BotWaypoints.All.RemoveAll(w => w.Map.Equals(facet, StringComparison.OrdinalIgnoreCase));
        var wpChanged = 0;
        foreach (var w in BotWaypoints.All)
        {
            if (other != null && BotConfig.IsBoth(w.Map))
            {
                w.Map = other;
                wpChanged++;
            }
        }

        BotWaypoints.SaveNow();

        // 3. Spawn points.
        var spRemoved = BotPopulator.SpawnPoints.RemoveAll(s => s.Map.Equals(facet, StringComparison.OrdinalIgnoreCase));
        foreach (var s in BotPopulator.SpawnPoints)
        {
            if (other != null && BotConfig.IsBoth(s.Map))
            {
                s.Map = other;
            }
        }

        BotPopulator.SaveSpawnPoints();

        BotReply.Send(
            e.Mobile,
            66,
            $"{facet}: deleted {doomed.Count} bots, {wpRemoved} waypoints and {spRemoved} spawn points; " +
            $"{wpChanged} 'Both' waypoints now {other ?? "unchanged"}."
        );
    }

    /// <summary>The bots [BotRetireFacet deletes, dormant ones included: home on that facet, or standing on it.</summary>
    internal static List<BotProfile> BotsToRetire(string facet)
    {
        var doomed = new List<BotProfile>();
        foreach (var profile in Profiles)
        {
            var body = World.FindMobile((Serial)profile.Serial);
            if (profile.HomeMap.Equals(facet, StringComparison.OrdinalIgnoreCase) ||
                EffectiveMap(body)?.Name.Equals(facet, StringComparison.OrdinalIgnoreCase) == true)
            {
                doomed.Add(profile);
            }
        }

        return doomed;
    }

    /// <summary>What [BotRetireFacet would delete on <paramref name="facet"/>: bots, waypoints, spawn points.</summary>
    internal static (int Bots, int Waypoints, int SpawnPoints) RetireCounts(string facet)
    {
        var waypoints = 0;
        foreach (var w in BotWaypoints.All)
        {
            if (w.Map.Equals(facet, StringComparison.OrdinalIgnoreCase))
            {
                waypoints++;
            }
        }

        var spawnPoints = 0;
        foreach (var s in BotPopulator.SpawnPoints)
        {
            if (s.Map.Equals(facet, StringComparison.OrdinalIgnoreCase))
            {
                spawnPoints++;
            }
        }

        return (BotsToRetire(facet).Count, waypoints, spawnPoints);
    }

    [Usage("BotUnstick [range]")]
    [Description("Sends every bot within range (default 30 tiles) of you to its home, or a town if its home is unusable.")]
    private static void BotUnstick_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;
        var range = e.Length > 0 ? Math.Clamp(e.GetInt32(0), 1, 200) : 30;
        var moved = 0;

        foreach (var brain in Brains.Values)
        {
            var body = brain.Body;
            if (body != null && body.Map == from.Map && body.InRange(from.Location, range))
            {
                brain.Rescue(body, $"unstuck by {from.Name}", force: true);
                moved++;
            }
        }

        BotReply.Send(from, moved > 0 ? 66 : 0, $"Sent {moved} bot(s) within {range} tiles home.");
    }

    [Usage("BotResetFacet <facet> [confirm]")]
    [Description("For a facet whose map was replaced: rebuilds its waypoints and spawn points from the new map and moves its bots to the new towns. Bots are kept.")]
    private static void BotResetFacet_OnCommand(CommandEventArgs e)
    {
        if (RefuseWhileReadOnly(e.Mobile))
        {
            return;
        }

        var from = e.Mobile;

        if (e.Length < 1)
        {
            BotReply.Send(from, "Usage: [BotResetFacet <facet> [confirm]   e.g. [BotResetFacet Felucca");
            return;
        }

        Map map;
        try
        {
            map = Map.Parse(e.GetString(0));
        }
        catch
        {
            map = null;
        }

        if (map == null || map == Map.Internal)
        {
            BotReply.Send(from, 33, $"Unknown facet '{e.GetString(0)}'.");
            return;
        }

        var facet = map.Name;
        var confirm = e.Length > 1 && e.GetString(1).Equals("confirm", StringComparison.OrdinalIgnoreCase);

        // "Both" entries were made for Britannia's layout. Resetting Felucca or Trammel moves
        // them to the other one, or removes them if bots don't live there; other facets never
        // used them.
        var affectsBoth = BotConfig.IsBothFacet(facet);
        var other = BotConfig.OtherBothFacet(facet);

        bool IsFacet(string name) => name.Equals(facet, StringComparison.OrdinalIgnoreCase);
        bool IsBoth(string name) => affectsBoth && BotConfig.IsBoth(name);

        var wpFacet = BotWaypoints.All.FindAll(w => IsFacet(w.Map)).Count;
        var wpBoth = BotWaypoints.All.FindAll(w => BotConfig.IsBoth(w.Map)).Count;
        var spFacet = BotPopulator.SpawnPoints.FindAll(s => IsFacet(s.Map)).Count;
        var spBoth = BotPopulator.SpawnPoints.FindAll(s => BotConfig.IsBoth(s.Map)).Count;

        var bots = new List<BotBrain>();
        foreach (var brain in Brains.Values)
        {
            if (brain.Body?.Map == map || IsFacet(brain.Profile.HomeMap))
            {
                bots.Add(brain);
            }
        }

        // Dormant bots can wake later, so they move too, through a brain that is never started.
        foreach (var profile in Profiles)
        {
            if (_dormant.Contains(profile.Serial) &&
                (World.FindMobile((Serial)profile.Serial)?.Map == map || IsFacet(profile.HomeMap)))
            {
                bots.Add(new BotBrain(profile));
            }
        }

        var bothTo = !affectsBoth ? "left alone" : other != null ? $"moved to {other}" : "removed";

        if (!confirm)
        {
            BotReply.Send(from, $"[BotResetFacet {facet}] would:");
            BotReply.Send(from, $"  remove {wpFacet} {facet} waypoints and {spFacet} {facet} spawn points (made for the old map);");
            BotReply.Send(from, $"  {bothTo}: {wpBoth} 'Both' waypoints and {spBoth} 'Both' spawn points;");
            BotReply.Send(from, $"  add spawn points at every {facet} town and rebuild its waypoints from its NPCs, mines and dungeons;");
            BotReply.Send(from, $"  give {bots.Count} bots a new home in those towns and move them there. No bots are deleted.");
            BotReply.Send(from, $"Run [BotResetFacet {facet} confirm to do it.");
            return;
        }

        // 1. Waypoints and spawn points made for the old map.
        BotWaypoints.All.RemoveAll(w => IsFacet(w.Map) || (other == null && IsBoth(w.Map)));
        BotPopulator.SpawnPoints.RemoveAll(s => IsFacet(s.Map) || (other == null && IsBoth(s.Map)));

        foreach (var w in BotWaypoints.All)
        {
            if (IsBoth(w.Map))
            {
                w.Map = other;
            }
        }

        foreach (var s in BotPopulator.SpawnPoints)
        {
            if (IsBoth(s.Map))
            {
                s.Map = other;
            }
        }

        // 2. New spawn points: one per town on the new map.
        var towns = 0;
        foreach (var region in Region.Regions)
        {
            if (region.Map == map && region is TownRegion && region.GoLocation != Point3D.Zero)
            {
                var p = region.GoLocation;
                BotPopulator.SpawnPoints.Add(new SpawnPoint { Map = facet, X = p.X, Y = p.Y, Z = p.Z, Radius = 12, Label = region.Name });
                towns++;
            }
        }

        BotPopulator.SaveSpawnPoints();

        // 3. New waypoints from the new map's bankers, smiths, mountains and dungeons.
        var skipped = new List<string>();
        var summary = BotAutoWaypoints.Generate(new List<Map> { map }, from, skipped);

        // 4. Rehome the bots in the new towns.
        var moved = 0;
        foreach (var brain in bots)
        {
            if (BotPopulator.TryPickSpawnSpot(map, out var spot, brain.Body))
            {
                brain.Relocate(map, spot);
                moved++;
            }
        }

        SaveProfiles();

        BotReply.Send(from, 66, $"{facet} reset: {towns} town spawn points; {summary.ToLowerInvariant()}");

        foreach (var line in skipped)
        {
            BotReply.Send(from, 33, line);
        }

        BotReply.Send(from, 66, $"{moved} of {bots.Count} bots moved to new homes. {wpBoth} 'Both' waypoints and {spBoth} 'Both' spawn points {bothTo}.");

        if (towns == 0)
        {
            BotReply.Send(from, 33, $"No town regions found on {facet} - bots couldn't be moved. Are the new map's regions loaded?");
        }
    }

    [Usage("BotAddTownSpawns [radius]")]
    [Description("Adds a bot spawn point at every town region on your current facet.")]
    private static void BotAddTownSpawns_OnCommand(CommandEventArgs e)
    {
        var map = e.Mobile.Map;
        var radius = e.Length > 0 ? Math.Clamp(e.GetInt32(0), 1, 50) : 12;
        var added = 0;

        foreach (var region in Region.Regions)
        {
            if (region.Map != map || region is not TownRegion || region.GoLocation == Point3D.Zero)
            {
                continue;
            }

            var p = region.GoLocation;
            BotPopulator.SpawnPoints.Add(new SpawnPoint
            {
                Map = map.Name, X = p.X, Y = p.Y, Z = p.Z, Radius = radius, Label = region.Name
            });
            added++;
        }

        BotPopulator.SaveSpawnPoints();
        BotReply.Send(e.Mobile, $"Added {added} town spawn points on {map.Name}.");
    }

    /// <summary>
    /// Creates one bot (body + profile + brain) and puts it in the world.
    /// Does NOT write bots.json - call SaveProfiles() after a batch.
    /// Returns null if the cap is reached.
    /// </summary>
    public static BotProfile SpawnBot(string name, string job, Map map, Point3D location, bool female, JobTemplate template) =>
        SpawnBot(name, job, map, location, female, template, (string)null);

    /// <summary>As above, for a bot whose job was rolled with <paramref name="temperament"/> (IBotAddon.Temperament).</summary>
    internal static BotProfile SpawnBot(
        string name, string job, Map map, Point3D location, bool female, JobTemplate template, BotTraits? temperament
    ) =>
        SpawnBot(name, job, map, location, female, template, (string)null, temperament);

    /// <summary>As above; a crafter gets <paramref name="speciality"/> (BotCrafting) instead of a rolled one.</summary>
    public static BotProfile SpawnBot(
        string name, string job, Map map, Point3D location, bool female, JobTemplate template, string speciality
    ) =>
        SpawnBot(name, job, map, location, female, template, speciality, (BotTraits?)null);

    private static BotProfile SpawnBot(
        string name, string job, Map map, Point3D location, bool female, JobTemplate template, string speciality,
        BotTraits? temperament
    )
    {
        if (Uninstalled || ProfileCount >= BotConfig.MaxBots || string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var body = CreateBody(name, female);

        // Spawn points only say a mobile fits: the body must also be able to walk away.
        if (map != null && map != Map.Internal && !BotPopulator.CanLeave(body, map, location))
        {
            if (!BotPopulator.TryFindNearestSpot(map, location, 8, out var usable, body))
            {
                logger.Warning("Shardfolk: no spot near {Location} on {Map} that {Name} could walk away from; not created", location, map.Name, name);
                body.Delete();
                return null;
            }

            location = usable;
        }

        body.MoveToWorld(location, map);

        var profile = new BotProfile
        {
            Serial = body.Serial.Value,
            Name = name,
            Job = job,
            Persona = SamplePersonas[Utility.Random(SamplePersonas.Length)],
            HomeX = location.X,
            HomeY = location.Y,
            HomeZ = location.Z,
            HomeMap = map?.Name ?? BotConfig.DefaultFacet.Name,
            Speciality = speciality,
            WantList = { "Sword", "Mace", "Armor", "Spellbook" } // Overwritten below if a template applies
        };

        if (template != null)
        {
            BotPopulator.ApplyTemplate(template, profile, body);
        }
        else
        {
            body.Backpack?.DropItem(new Gold(2000)); // Plain bot: flat starting gold
        }

        // After the template: the outfit and the title follow the skills and stats it set.
        BotOutfits.DressNew(body, profile);
        BotTitles.Refresh(profile, body);

        BotRhythm.AssignStyle(profile);

        foreach (var addon in BotAddons.All)
        {
            addon.OnBotCreated(profile, temperament);
        }

        AddProfile(profile);
        StartBrain(profile, Utility.Random(BotConfig.ThinkIntervalMs));

        return profile;
    }

    // ---- Think time --------------------------------------------------------------

    // One bucket per second for the last minute, reused when its second comes round again.
    // _thinkSecond says which second (Core.TickCount / 1000) a bucket holds.
    private const int ThinkWindowSeconds = 60;
    private static readonly long[] _thinkSecond = NewSecondBuckets();
    private static readonly int[] _thinkCalls = new int[ThinkWindowSeconds];
    private static readonly long[] _thinkTicks = new long[ThinkWindowSeconds];
    private static readonly long[] _thinkWorst = new long[ThinkWindowSeconds];
    private static readonly SlowThink[] _thinkWorstBot = new SlowThink[ThinkWindowSeconds];

    /// <summary>The bot behind a second's slowest Think() call, and its step before and after the call.</summary>
    internal readonly record struct SlowThink(long Second, long Us, string Name, string Job, string StepBefore, string StepAfter);

    private static long[] NewSecondBuckets()
    {
        var a = new long[ThinkWindowSeconds];
        Array.Fill(a, long.MinValue);
        return a;
    }

    /// <summary>
    /// Adds one BotBrain.Think() call that took <paramref name="ticks"/> Stopwatch ticks, or other work done for a
    /// bot on a timer of its own between two thinks.
    /// </summary>
    internal static void RecordThink(long ticks, BotBrain brain, string stepBefore)
    {
        var second = Core.TickCount / 1000;
        var i = (int)((second % ThinkWindowSeconds + ThinkWindowSeconds) % ThinkWindowSeconds);

        if (_thinkSecond[i] != second)
        {
            _thinkSecond[i] = second;
            _thinkCalls[i] = 0;
            _thinkTicks[i] = 0;
            _thinkWorst[i] = 0;
        }

        _thinkCalls[i]++;
        _thinkTicks[i] += ticks;

        if (ticks > _thinkWorst[i])
        {
            _thinkWorst[i] = ticks;

            // References to strings the brain already holds: nothing is allocated.
            _thinkWorstBot[i] = new SlowThink(second, 0, brain.Profile.Name, brain.Profile.Job, stepBefore, brain.Activity);
        }
    }

    /// <summary>Each second of the last minute whose slowest Think() call took at least <paramref name="minUs"/>, oldest first.</summary>
    internal static List<SlowThink> SlowThinks(long minUs)
    {
        var now = Core.TickCount / 1000;
        var list = new List<SlowThink>();

        for (var i = 0; i < ThinkWindowSeconds; i++)
        {
            var second = _thinkSecond[i];
            var us = ToMicroseconds(_thinkWorst[i]);

            if (second != long.MinValue && now - second >= 0 && now - second < ThinkWindowSeconds && us >= minUs)
            {
                list.Add(_thinkWorstBot[i] with { Us = us });
            }
        }

        list.Sort((a, b) => (a.Second - b.Second).CompareTo(0L));
        return list;
    }

    /// <summary>
    /// Think() over the last minute: calls, total time, the busiest second's total and the
    /// slowest single call. Times in microseconds.
    /// </summary>
    internal static void ThinkLastMinute(out long calls, out long totalUs, out long worstSecondUs, out long worstCallUs) =>
        ThinkLastMinute(out calls, out totalUs, out worstSecondUs, out worstCallUs, out _);

    internal static void ThinkLastMinute(
        out long calls, out long totalUs, out long worstSecondUs, out long worstCallUs, out SlowThink slowest
    )
    {
        var now = Core.TickCount / 1000;
        long ticks = 0, worstSecond = 0, worstCall = 0;
        calls = 0;
        slowest = default;

        for (var i = 0; i < ThinkWindowSeconds; i++)
        {
            var second = _thinkSecond[i];

            // Subtraction, so a tick count that wraps still ages buckets correctly.
            if (second == long.MinValue || now - second < 0 || now - second >= ThinkWindowSeconds)
            {
                continue;
            }

            calls += _thinkCalls[i];
            ticks += _thinkTicks[i];
            worstSecond = Math.Max(worstSecond, _thinkTicks[i]);

            if (_thinkWorst[i] > worstCall)
            {
                worstCall = _thinkWorst[i];
                slowest = _thinkWorstBot[i];
            }
        }

        totalUs = ToMicroseconds(ticks);
        worstSecondUs = ToMicroseconds(worstSecond);
        worstCallUs = ToMicroseconds(worstCall);
    }

    private static long ToMicroseconds(long ticks) => (long)(ticks * 1_000_000.0 / Stopwatch.Frequency);

    /// <summary>What the first add-on with something to say reports about this bot, or null ([BotList, [Bots).</summary>
    internal static string AddonText(BotBrain brain)
    {
        foreach (var addon in BotAddons.All)
        {
            var extra = addon.Describe(brain);

            if (extra != null)
            {
                return extra;
            }
        }

        return null;
    }

    [Usage("BotList")]
    [Description("Lists all bots.")]
    private static void BotList_OnCommand(CommandEventArgs e)
    {
        BotReply.Send(e.Mobile, $"Shardfolk {BotVersion.Version}: {Brains.Count} active bots{DormantNote()}:");
        BotReply.Send(e.Mobile, $"Online per home facet: {BotRhythm.CountsLine()}; logins {BotStats.LastHour(BotStat.RhythmLogin)}, logouts {BotStats.LastHour(BotStat.RhythmLogout)} in the last hour (dailyRhythm {(BotConfig.DailyRhythm ? "on" : "off")})");

        ThinkLastMinute(out var calls, out var totalUs, out var worstSecondUs, out var worstCallUs);
        BotReply.Send(
            e.Mobile,
            $"Think, last minute: {calls} calls, {totalUs / 1000.0:F1} ms total, avg {(calls > 0 ? totalUs / calls : 0)} us, busiest second {worstSecondUs / 1000.0:F1} ms, slowest call {worstCallUs / 1000.0:F1} ms"
        );

        foreach (var brain in Brains.Values)
        {
            var body = brain.Body;
            var extra = AddonText(brain);

            if (!brain.Profile.Online)
            {
                BotReply.Send(e.Mobile, $"  {brain.Profile.Name} ({BotCrafting.JobLabel(brain.Profile)}) offline, left at {body?.LogoutLocation} on {body?.LogoutMap}");
                continue;
            }

            if (extra != null)
            {
                BotReply.Send(e.Mobile, $"  {brain.Profile.Name} ({BotCrafting.JobLabel(brain.Profile)}) at {body?.Location} on {body?.Map} - {extra}");
            }
            else
            {
                BotReply.Send(e.Mobile, $"  {brain.Profile.Name} ({BotCrafting.JobLabel(brain.Profile)}) at {body?.Location} on {body?.Map}");
            }
        }
    }

    [Usage("BotLlm [on|off]")]
    [Description("Shows or toggles bot LLM chat until the next restart.")]
    private static void BotLlm_OnCommand(CommandEventArgs e)
    {
        if (e.Length >= 1)
        {
            switch (e.GetString(0).ToLowerInvariant())
            {
                case "on":
                    {
                        BotConfig.LlmEnabled = true;
                        BotLlm.ResetBackoff();
                        break;
                    }
                case "off":
                    {
                        BotConfig.LlmEnabled = false;
                        break;
                    }
                default:
                    {
                        BotReply.Send(e.Mobile, "Usage: [BotLlm [on|off]");
                        return;
                    }
            }
        }

        BotReply.Send(e.Mobile, $"Bot LLM chat is {(BotConfig.LlmEnabled ? "on" : "off")} (until restart; default from shardfolk.llmEnabled).");

        var backoff = BotLlm.BackoffSecondsLeft;
        if (BotConfig.LlmEnabled && backoff > 0)
        {
            BotReply.Send(e.Mobile, $"The LLM server failed: canned lines for {backoff} more seconds. [BotLlm on retries now.");
        }
    }

    [Usage("GoBot [name]")]
    [Description("Teleports you to the named bot (the nearest one, if several share the name), or with no name to the nearest active bot (any facet if none is on yours).")]
    private static void GoBot_OnCommand(CommandEventArgs e)
    {
        var from = e.Mobile;
        var name = e.ArgString.Trim().Trim('"').Trim();
        var named = name.Length > 0;
        Mobile best = null;
        var bestDist = double.MaxValue;
        var bestSameMap = false;
        var matches = 0;
        BotBrain offlineMatch = null;

        foreach (var brain in Brains.Values)
        {
            var body = brain.Body;

            if (named && !brain.Profile.Online && body != null && brain.Profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                offlineMatch = brain;
            }

            if (body == null || body.Deleted || body.Map == null || body.Map == Map.Internal)
            {
                continue;
            }

            if (named && !brain.Profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            matches++;
            var sameMap = body.Map == from.Map;

            if (bestSameMap && !sameMap)
            {
                continue;
            }

            var dist = sameMap ? from.GetDistanceToSqrt(body) : double.MaxValue;

            if (best == null || (sameMap && !bestSameMap) || dist < bestDist)
            {
                best = body;
                bestDist = dist;
                bestSameMap = sameMap;
            }
        }

        if (best == null)
        {
            if (named)
            {
                if (offlineMatch != null && offlineMatch.Body is { } off)
                {
                    BotReply.Send(from, $"{offlineMatch.Profile.Name} is offline (logged out at {off.LogoutLocation} on {off.LogoutMap}).");
                    return;
                }

                BotReply.Send(from, $"No active bot named {name}.");
            }
            else
            {
                BotReply.Send(from, "There are no active bots in the world.");
            }

            return;
        }

        from.MoveToWorld(best.Location, best.Map);

        if (matches > 1 && named)
        {
            BotReply.Send(from, $"Moved to {best.Name} at {best.Location} on {best.Map} (the nearest of {matches} bots with that name).");
        }
        else
        {
            BotReply.Send(from, $"Moved to {best.Name} at {best.Location} on {best.Map}.");
        }
    }

    [Usage("BotDelete <name>")]
    [Description("Deletes a bot, active or dormant, and its body.")]
    internal static void BotDelete_OnCommand(CommandEventArgs e)
    {
        if (RefuseWhileReadOnly(e.Mobile))
        {
            return;
        }

        if (e.Length < 1)
        {
            BotReply.Send(e.Mobile, "Usage: [BotDelete <name>");
            return;
        }

        var name = e.GetString(0);

        foreach (var profile in Profiles)
        {
            if (!profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var dormant = _dormant.Contains(profile.Serial);
            DeleteBot(profile);
            SaveProfiles();
            BotReply.Send(e.Mobile, $"Deleted {name}{(dormant ? " (dormant)" : "")}.");
            return; // We modified the collection; stop enumerating.
        }

        BotReply.Send(e.Mobile, $"No bot named {name}.");
    }

    /// <summary>
    /// Deletes the running bot with this body serial, its body and profile, as [BotDelete does.
    /// False if no running bot has that serial. It changes the brains: a caller enumerating them must stop right after.
    /// </summary>
    internal static bool DeleteBot(uint serial)
    {
        if (!Brains.TryGetValue(serial, out var brain))
        {
            return false;
        }

        DeleteBot(brain.Profile);
        SaveProfiles();
        return true;
    }

    /// <summary>Deletes one bot, running or dormant: brain, body and profile. The caller calls SaveProfiles.</summary>
    private static void DeleteBot(BotProfile profile)
    {
        if (Brains.TryGetValue(profile.Serial, out var brain))
        {
            brain.Stop();
        }

        World.FindMobile((Serial)profile.Serial)?.Delete();
        Brains.Remove(profile.Serial);
        RemoveProfile(profile);
    }

    /// <summary>
    /// A running bot whose body was deleted some other way ([remove, [Delete, a script): drop
    /// its brain and profile as [BotDelete does, so it is not counted or saved any more.
    /// Called from the brain's own think (its timer) or, for an offline bot, the rhythm tick;
    /// never while Brains is enumerated.
    /// </summary>
    internal static void ForgetDeletedBot(BotBrain brain)
    {
        var serial = brain.Profile.Serial;

        if (!Brains.TryGetValue(serial, out var known) || known != brain)
        {
            return;
        }

        Brains.Remove(serial);
        RemoveProfile(brain.Profile);
        BotSpots.Release(serial);
        SaveProfiles();
        logger.Information(
            "Shardfolk: {Name} ({Serial}): body deleted outside [BotDelete; bot and profile removed",
            brain.Profile.Name, (Serial)serial
        );
    }

    [Usage("BotDeleteBody <name>")]
    [Description("Dev only (devCommands): deletes a bot's body the way [remove would, bypassing [BotDelete, to test that the bot and profile are then forgotten. Works on offline bots too.")]
    private static void BotDeleteBody_OnCommand(CommandEventArgs e)
    {
        var name = e.ArgString.Trim();

        foreach (var brain in Brains.Values)
        {
            if (!brain.Profile.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || brain.Body is not { } body)
            {
                continue;
            }

            var online = brain.Profile.Online;
            body.Delete();
            logger.Information("Shardfolk: {Staff} deleted the body of {Name} with [BotDeleteBody (dev)", e.Mobile.Name, brain.Profile.Name);
            if (online)
            {
                BotReply.Send(e.Mobile, $"Deleted the body of {brain.Profile.Name} (online); its next think forgets the bot and profile.");
            }
            else
            {
                BotReply.Send(e.Mobile, $"Deleted the body of {brain.Profile.Name} (offline); the next rhythm tick (within 15 s) forgets the bot and profile.");
            }

            return;
        }

        BotReply.Send(e.Mobile, $"No bot named '{name}'. Usage: [BotDeleteBody <name>");
    }

    [Usage("BotDeleteFacet [confirm]")]
    [Description("Deletes every bot (active and dormant) standing on your current facet. Waypoints and spawn points are kept. Without 'confirm' it only counts them.")]
    private static void BotDeleteFacet_OnCommand(CommandEventArgs e)
    {
        if (RefuseWhileReadOnly(e.Mobile))
        {
            return;
        }

        var from = e.Mobile;
        var map = from.Map;

        if (map == null || map == Map.Internal)
        {
            BotReply.Send(from, "You must be on a facet.");
            return;
        }

        var confirm = e.Length > 0 && e.GetString(0).Equals("confirm", StringComparison.OrdinalIgnoreCase);

        var doomed = BotsOnFacet(map);

        if (!confirm)
        {
            BotReply.Send(from, $"{doomed.Count} bots are on {map}. Type [BotDeleteFacet confirm to delete them.");
            return;
        }

        foreach (var (profile, body) in doomed)
        {
            if (Brains.Remove(profile.Serial, out var brain))
            {
                brain.Stop();
            }

            body.Delete();
            RemoveProfile(profile);
        }

        SaveProfiles();

        logger.Information("{Staff} deleted {Count} bots on {Map}", from.Name, doomed.Count, map);
        BotReply.Send(from, $"Deleted {doomed.Count} bots on {map}. {Profiles.Count} bots remain.");
    }

    /// <summary>Every bot whose body stands on <paramref name="map"/>, dormant bots included ([BotDeleteFacet, [Bots).</summary>
    internal static List<(BotProfile Profile, Mobile Body)> BotsOnFacet(Map map)
    {
        // Dormant bots (over shardfolk.maxActive) have a profile and body but no brain, so
        // walk the profiles rather than the brains.
        var doomed = new List<(BotProfile Profile, Mobile Body)>();
        foreach (var profile in Profiles)
        {
            if (World.FindMobile((Serial)profile.Serial) is { Deleted: false } body && EffectiveMap(body) == map)
            {
                doomed.Add((profile, body));
            }
        }

        return doomed;
    }

    // ---- Body creation ------------------------------------------------------------

    /// <summary>
    /// Brings a dead bot back to life. With deathRobe (BotDeathRobe) it keeps the DeathRobe
    /// PlayerMobile.Resurrect puts on it and its outfit waits in a store until it reaches its
    /// corpse; otherwise that robe is deleted (never dropped) and missing outfit pieces given back.
    /// Either way it is topped up to reviveBandages bandages.
    /// Only robes the resurrection created go: a DeathRobe the bot already had, worn or in its
    /// pack (bought, say), is left alone. Every revive path (core and add-ons) uses this.
    /// </summary>
    public static void ResurrectAndDress(PlayerMobile bot)
    {
        var hadBefore = new HashSet<Item>(bot.Items.OfType<DeathRobe>());

        if (bot.Backpack is { } pack)
        {
            foreach (var robe in pack.FindItemsByType<DeathRobe>())
            {
                hadBefore.Add(robe);
            }
        }

        bot.Resurrect();

        if (!bot.Alive)
        {
            return; // A region refused it; nothing was given.
        }

        // Outfit items stay on through death; movable clothes are on the corpse. The pack stays.
        if (bot.Backpack == null)
        {
            bot.AddItem(new Backpack { Movable = false });
        }

        BotDeathRobe.TopUpBandages(bot);

        // In its death robe until it reaches its corpse: the outfit waits in the store (BotDeathRobe).
        if (BotDeathRobe.TryRobe(bot))
        {
            return;
        }

        // The robes go first, so the one on OuterTorso does not keep a robe or dress from going back on.
        for (var i = bot.Items.Count - 1; i >= 0; i--)
        {
            if (bot.Items[i] is DeathRobe robe && !hadBefore.Contains(robe))
            {
                robe.Delete();
            }
        }

        // Collected first: deleting while enumerating the pack would change it underneath.
        var given = new List<Item>();

        foreach (var robe in bot.Backpack.FindItemsByType<DeathRobe>())
        {
            if (!hadBefore.Contains(robe))
            {
                given.Add(robe);
            }
        }

        foreach (var robe in given)
        {
            robe.Delete();
        }

        BotOutfits.AfterResurrect(bot);
    }

    /// <summary>
    /// A bot that came back to life by any other means (staff [res, a player healer, an ankh, a
    /// spell): the death robe that resurrection made (created since <paramref name="diedAt"/>) goes,
    /// worn or in the pack, and missing outfit pieces come back. A death robe the bot had
    /// before it died is older, so it stays.
    /// </summary>
    internal static void AfterResurrected(PlayerMobile bot, BotProfile p, DateTime diedAt)
    {
        if (bot.Backpack == null)
        {
            bot.AddItem(new Backpack { Movable = false });
        }

        BotDeathRobe.TopUpBandages(bot);

        if (BotDeathRobe.TryRobe(bot))
        {
            return;
        }

        var robes = new List<Item>();

        foreach (var item in bot.Items)
        {
            if (item is DeathRobe && item.Created >= diedAt)
            {
                robes.Add(item);
            }
        }

        foreach (var robe in bot.Backpack.FindItemsByType<DeathRobe>())
        {
            if (robe.Created >= diedAt)
            {
                robes.Add(robe);
            }
        }

        // Before the outfit: the robe on OuterTorso would keep a robe or dress from going back on.
        foreach (var robe in robes)
        {
            robe.Delete();
        }

        BotOutfits.AfterResurrect(bot, p);
    }

    /// <summary>Plain blessed shirt, long pants and shoes on any of those layers that is empty
    /// (BotOutfits.DressPlain). Job and level outfits: BotOutfits.</summary>
    public static void DressBot(PlayerMobile body) => BotOutfits.DressPlain(body);

    /// <summary>
    /// Builds a basic human PlayerMobile. Customise freely: skills, clothes, starting gold,
    /// house deed, etc. Give each job its own skill set so crafters can actually craft.
    /// </summary>
    private static PlayerMobile CreateBody(string name, bool female)
    {
        var body = new PlayerMobile
        {
            Name = name,
            Female = female,
            Body = female ? 0x191 : 0x190,
            Race = Race.Human,
            AccessLevel = AccessLevel.Player
        };

        body.Hue = body.Race.RandomSkinHue();
        body.HairItemID = body.Race.RandomHair(female);
        body.HairHue = body.Race.RandomHairHue();

        // Without a Backpack the bot can't hold gold or items.
        body.AddItem(new Backpack { Movable = false });

        // Gold, skills and clothes are NOT set here: SpawnBot gives flat gold to plain bots,
        // BotPopulator.ApplyTemplate gives job-specific skills and gold to templated bots, and
        // SpawnBot then dresses the bot for them (BotOutfits).

        return body;
    }
}
