// =====================================================================================
//  Shardfolk / BotProfile.cs
//
//  A BotProfile is the "soul" of a bot: who it is, how it talks, what it wants.
//  The *body* is a normal PlayerMobile in the world (saved by ModernUO as usual).
//  The profile lives in a JSON file next to your shard so you can edit it by hand
//  while the server is stopped, and so ModernUO's save format is not touched at all.
//
//  File:  <Distribution>/Data/Shardfolk/bots.json
//
//  To add your own fields: add a property here, that's it. System.Text.Json will
//  read/write it automatically. Missing fields in old files just take the default.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Server.Logging;

namespace Server.Shardfolk;

public class BotProfile
{
    // ---- Identity -----------------------------------------------------------------

    /// <summary>Raw serial of the PlayerMobile body. 0 = not spawned yet.</summary>
    public uint Serial { get; set; }

    public string Name { get; set; } = "Test Bot";

    /// <summary>
    /// Free text that is pasted into the LLM prompt. This is where the realism comes from.
    /// Example: "A grumpy dwarven blacksmith from Minoc. Short sentences. Hates mages.
    /// Talks like an old UO player, no emojis, no modern slang."
    /// </summary>
    public string Persona { get; set; } = "A friendly adventurer. Uses 90's slang.";

    // ---- Behaviour knobs ---------------------------------------------------------

    /// <summary>What the bot does when it has nothing urgent. Used by BotBrain.PickNextActivity.
    /// Ideas: "crafter", "miner", "adventurer", "merchant", "socialite", "builder".</summary>
    public string Job { get; set; } = "adventurer";

    /// <summary>0-100. Chance (per eligible chance to speak) that the bot talks up.</summary>
    public int Chattiness { get; set; } = 70;

    /// <summary>The bot tries to stay above this much gold before it goes shopping.</summary>
    public int GoldReserve { get; set; } = 500;

    /// <summary>Item type names the bot is happy to buy from player vendors
    /// (whole words of the item's type name, e.g. "PlateChest", "Spellbook"; "Hat" matches
    /// WideBrimHat but not Hatchet).</summary>
    public List<string> WantList { get; set; } = new();

    /// <summary>The most a bot will pay for any one item from a player vendor.</summary>
    public int MaxPricePerItem { get; set; } = 5000;

    /// <summary>Where the bot "lives". Set by the manager to the spawn point.</summary>
    public int HomeX { get; set; }
    public int HomeY { get; set; }
    public int HomeZ { get; set; }
    private string _homeMap;

    /// <summary>The home facet's name; a profile without one uses BotConfig.DefaultFacet,
    /// looked up when read because profiles can be built before the maps exist.</summary>
    public string HomeMap
    {
        get => _homeMap ?? BotConfig.DefaultFacet.Name;
        set => _homeMap = value;
    }

    // ---- Memory (fed to the LLM so conversations feel continuous) ----------------

    /// <summary>Short rolling notes, e.g. "Met Dave near Britain bank, he sold me a mace".
    /// Capped by BotConfig.MaxMemoryNotes. Newest last.</summary>
    public List<string> Memory { get; set; } = new();

    // ---- Outfit and level (BotOutfits, BotLevels) ------------------------------------

    /// <summary>The outfit pass this bot has had (BotOutfits.CurrentVersion); 0 = never dressed by level.</summary>
    public int OutfitVersion { get; set; }

    /// <summary>The level rolled at creation or at the one-time re-roll (0 novice .. 3 master);
    /// -1 = never rolled. Kept so a later version can move the main skill to another skill.</summary>
    public int OutfitLevel { get; set; } = -1;

    /// <summary>The main skill of that roll (e.g. "Blacksmith", "Macing"), or null.</summary>
    public string MainSkill { get; set; }

    /// <summary>A crafter's speciality (BotCrafting: "blacksmith", "tailor", "carpenter", "tinker", "bowyer");
    /// null = a crafter from before specialities, which works as a blacksmith until its one-time upgrade.</summary>
    public string Speciality { get; set; }

    /// <summary>Its speciality was checked once for an NPC selling its tool within maxWorkDistance
    /// (BotCrafting.CheckToolSeller); a crafter rolled with that rule is checked from the start.</summary>
    public bool SpecialityChecked { get; set; }

    /// <summary>Goods and materials of another trade (from before its speciality, or before a trade
    /// change) were sold or banked once (BotJobs.PlanLeftovers); a trade change clears it.</summary>
    public bool LeftoversCleared { get; set; }

    /// <summary>Gold a crafter spent on materials it loses on (practise, a material that does not pay)
    /// since <see cref="PractiseSince"/>: at most crafterPractiseGold a day (BotCrafting.PractiseGoldLeft),
    /// kept across restarts.</summary>
    public int PractiseSpent { get; set; }

    /// <summary>When the day <see cref="PractiseSpent"/> counts for began (UTC); default = not yet.</summary>
    public DateTime PractiseSince { get; set; }

    /// <summary>The level the bot is dressed (or being re-geared) for; -1 = job clothes.</summary>
    public int OutfitTier { get; set; } = -1;

    /// <summary>Pieces the bot still has to buy for its tier, most wanted first (item type names).</summary>
    public List<string> OutfitWanted { get; set; } = new();

    /// <summary>The Str the outfit (or wanted list) was chosen for: a stronger bot can wear more; 0 = unknown.</summary>
    public int OutfitStr { get; set; }

    // ---- Danger (BotDanger) ----------------------------------------------------------

    /// <summary>Waypoints this bot avoids since it died there, each "map x y z until" (until in UTC
    /// ticks). Expired entries are dropped when next read; older profiles load with none.</summary>
    public List<string> Dangers { get; set; } = new();

    // ---- Daily rhythm (BotRhythm) -----------------------------------------------------

    /// <summary>When this bot plays (BotRhythm: "early", "evening", "night"); null until first assigned.</summary>
    public string PlayStyle { get; set; }

    /// <summary>False while logged out by the daily rhythm: the body waits on the internal map.</summary>
    public bool Online { get; set; } = true;

    /// <summary>Where it logged out (the body's LogoutLocation and LogoutMap, also kept here).</summary>
    public int LogoutX { get; set; }

    public int LogoutY { get; set; }

    public int LogoutZ { get; set; }

    public string LogoutMap { get; set; }

    // ---- Dormant (BotManager, shardfolk.maxActive) ------------------------------------

    /// <summary>True while the body is blessed only because the bot is dormant: waking it ends the
    /// blessing. Stays false for a body staff had blessed already.</summary>
    public bool BlessedWhileDormant { get; set; }

    // ---- Personality (BotTraits; rolled and used by an add-on such as Shardfolk.Mind) ----------

    /// <summary>0 grumpy .. 100 friendly; 50 = neutral (also for profiles saved before traits).</summary>
    public int Warmth { get; set; } = BotTraits.NeutralValue;

    /// <summary>0 generous .. 100 greedy; 50 = neutral.</summary>
    public int Greed { get; set; } = BotTraits.NeutralValue;

    /// <summary>0 cautious .. 100 brave; 50 = neutral.</summary>
    public int Nerve { get; set; } = BotTraits.NeutralValue;

    /// <summary>True once an add-on has rolled Warmth, Greed and Nerve for this bot.</summary>
    public bool TraitsRolled { get; set; }

    // ---- Add-ons -----------------------------------------------------------------------

    /// <summary>What add-ons keep with this bot, one text each in its own format, by add-on name; null when none does.
    /// Use <see cref="GetAddonData"/> and <see cref="SetAddonData"/>. An add-on that is gone leaves its text alone.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string> AddonData { get; set; }

    /// <summary>What <paramref name="addon"/> keeps with this bot, or null.</summary>
    public string GetAddonData(string addon) => AddonData?.GetValueOrDefault(addon);

    /// <summary>
    /// Keeps <paramref name="data"/> with this bot for <paramref name="addon"/>, or with null or "" nothing. Written
    /// to bots.json with the next world save, in step with the bodies.
    /// </summary>
    public void SetAddonData(string addon, string data)
    {
        if (string.IsNullOrEmpty(data))
        {
            if (AddonData?.Remove(addon) == true && AddonData.Count == 0)
            {
                AddonData = null;
            }

            return;
        }

        (AddonData ??= new Dictionary<string, string>())[addon] = data;
    }

    /// <summary>Adds a note as the newest; the same note already held (trimmed, case ignored)
    /// moves to the newest place instead of being added twice.</summary>
    public void Remember(string note)
    {
        for (var i = Memory.Count - 1; i >= 0; i--)
        {
            if (SameNote(Memory[i], note))
            {
                Memory.RemoveAt(i);
                break;
            }
        }

        Memory.Add(note);
        while (Memory.Count > BotConfig.MaxMemoryNotes)
        {
            Memory.RemoveAt(0);
        }
    }

    /// <summary>Collapses identical notes, keeping each note's newest occurrence in its place and
    /// the order of the rest. For profiles saved before <see cref="Remember"/> deduplicated.
    /// Returns how many notes were removed.</summary>
    public int MergeRepeatedMemory()
    {
        if (Memory == null)
        {
            return 0;
        }

        var removed = 0;

        for (var i = Memory.Count - 1; i > 0; i--)
        {
            for (var j = i - 1; j >= 0; j--)
            {
                if (SameNote(Memory[j], Memory[i]))
                {
                    Memory.RemoveAt(j);
                    i--; // The kept note moved down one place.
                    removed++;
                }
            }
        }

        return removed;
    }

    internal static bool SameNote(string a, string b) =>
        a == null || b == null
            ? a == b
            : a.AsSpan().Trim().Equals(b.AsSpan().Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>A new copy for a world-save write; see <see cref="CopyInto"/>.</summary>
    public BotProfile CopyForSave()
    {
        var copy = new BotProfile();
        CopyInto(copy);
        return copy;
    }

    /// <summary>
    /// Overwrites <paramref name="copy"/> with every stored property of this profile, for a
    /// world-save write, on the game thread. The copy keeps its own lists (refilled, not
    /// shared), so the writer thread can serialize it while the loop changes this profile,
    /// and a copy reused from the last save allocates nothing. HomeMap is resolved here, since
    /// its default reads BotConfig.DefaultFacet. A new stored property must be copied here
    /// too: BotProfileStoreTests fails until it is.
    /// </summary>
    public void CopyInto(BotProfile copy)
    {
        copy.Serial = Serial;
        copy.Name = Name;
        copy.Persona = Persona;
        copy.Job = Job;
        copy.Chattiness = Chattiness;
        copy.GoldReserve = GoldReserve;
        copy.MaxPricePerItem = MaxPricePerItem;
        copy.HomeX = HomeX;
        copy.HomeY = HomeY;
        copy.HomeZ = HomeZ;
        copy._homeMap = HomeMap;
        copy.OutfitVersion = OutfitVersion;
        copy.OutfitLevel = OutfitLevel;
        copy.MainSkill = MainSkill;
        copy.Speciality = Speciality;
        copy.SpecialityChecked = SpecialityChecked;
        copy.LeftoversCleared = LeftoversCleared;
        copy.PractiseSpent = PractiseSpent;
        copy.PractiseSince = PractiseSince;
        copy.OutfitTier = OutfitTier;
        copy.OutfitStr = OutfitStr;
        Refill(copy.OutfitWanted ??= new List<string>(), OutfitWanted);
        Refill(copy.WantList ??= new List<string>(), WantList);
        Refill(copy.Memory ??= new List<string>(), Memory);
        copy.PlayStyle = PlayStyle;
        copy.Online = Online;
        copy.LogoutX = LogoutX;
        copy.LogoutY = LogoutY;
        copy.LogoutZ = LogoutZ;
        copy.LogoutMap = LogoutMap;
        copy.BlessedWhileDormant = BlessedWhileDormant;
        copy.Warmth = Warmth;
        copy.Greed = Greed;
        copy.Nerve = Nerve;
        copy.TraitsRolled = TraitsRolled;
        Refill(copy.Dangers ??= new List<string>(), Dangers);

        if (AddonData is not { Count: > 0 })
        {
            copy.AddonData = null;
            return;
        }

        (copy.AddonData ??= new Dictionary<string, string>()).Clear();

        foreach (var (addon, data) in AddonData)
        {
            copy.AddonData[addon] = data;
        }
    }

    private static void Refill(List<string> into, List<string> from)
    {
        into.Clear();

        if (from != null)
        {
            into.AddRange(from);
        }
    }

    // ---- Player-vendor spending (not saved: a restart starts a fresh hour) -------

    private const long SpendWindowMs = 60 * 60 * 1000L;

    // Fields, not properties, so bots.json never stores them. _spendWindowStart is a
    // Core.TickCount set by the first purchase of a window; it is meaningful only while
    // _spentThisWindow is above zero.
    private long _spendWindowStart;
    private int _spentThisWindow;

    private bool SpendWindowOver(long now) => _spentThisWindow == 0 || now - _spendWindowStart >= SpendWindowMs;

    /// <summary>Gold this bot may still spend at player vendors this hour; int.MaxValue when
    /// <paramref name="perHour"/> is 0 (no limit).</summary>
    public int SpendLeftThisHour(long now, int perHour)
    {
        if (perHour <= 0)
        {
            return int.MaxValue;
        }

        return SpendWindowOver(now) ? perHour : Math.Max(0, perHour - _spentThisWindow);
    }

    /// <summary>Counts a player-vendor purchase against this hour's limit.</summary>
    public void RecordSpend(long now, int amount)
    {
        if (amount <= 0)
        {
            return;
        }

        if (SpendWindowOver(now))
        {
            _spendWindowStart = now;
            _spentThisWindow = 0;
        }

        _spentThisWindow = (int)Math.Min(int.MaxValue, (long)_spentThisWindow + amount);
    }
}

/// <summary>
/// Reads and writes bots.json. Load runs on the game thread. At a world
/// save, Serialize and WriteSnapshot run on the world-save writer thread, on
/// profile copies the loop made (BotProfile.CopyForSave).
///
/// A save (BotSaveWriter) writes bots.json.tmp, flushes it to disk, then swaps it in with File.Replace,
/// which keeps the previous file as bots.json.bak: a crash, kill or full disk mid-write
/// cannot leave a truncated bots.json, as long as the file system renames atomically. If
/// bots.json cannot be read, Load falls back to bots.json.bak. If neither can be read the
/// store goes read-only: nothing is written, so a broken file is never overwritten by a
/// near-empty list of new bots.
/// </summary>
public static class BotProfileStore
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotProfileStore));

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    internal static string FilePath => Path.Combine(ShardfolkPaths.DataDir, "bots.json");
    private static string BakPath => FilePath + ".bak";
    private static string TmpPath => FilePath + ".tmp";

    /// <summary>Where the per-world-save snapshots go (Distribution/Backups/Shardfolk).</summary>
    public static string SnapshotDir => ShardfolkPaths.BackupDir;

    /// <summary>True if the last Load could read neither bots.json nor bots.json.bak.</summary>
    public static bool LoadFailed { get; private set; }

    /// <summary>True when the profiles cannot be trusted; every write is then refused.</summary>
    public static bool ReadOnly { get; private set; }

    public static string ReadOnlyReason { get; private set; }

    /// <summary>True if neither bots.json nor bots.json.bak exists (a fresh install, or deleted).</summary>
    public static bool NoFile => !File.Exists(FilePath) && !File.Exists(BakPath);

    /// <summary>The file the profiles were read from, as it was on disk: for BotSaveCheck.</summary>
    internal sealed record LoadedFile(string Name, byte[] Bytes, DateTime WrittenAt, int Count);

    private static LoadedFile _loaded;

    /// <summary>What the last Load read, once (it holds the whole file); null if it read nothing.</summary>
    internal static LoadedFile TakeLoaded()
    {
        var loaded = _loaded;
        _loaded = null;
        return loaded;
    }

    public static List<BotProfile> Load()
    {
        _loaded = null;
        LoadFailed = false;
        ReadOnly = false;
        ReadOnlyReason = null;

        var exists = File.Exists(FilePath);

        if (exists && TryRead(FilePath, out var profiles))
        {
            return profiles;
        }

        if (exists)
        {
            KeepBrokenCopy();
        }

        if (File.Exists(BakPath) && TryRead(BakPath, out var previous))
        {
            logger.Warning(
                "Shardfolk: bots.json {State}; loaded the previous version, bots.json.bak ({Count} profiles)",
                exists ? "could not be read" : "is missing",
                previous.Count
            );

            // Put the good copy back as bots.json now; otherwise the next save would make the
            // broken file the new .bak. (The broken one was kept as .broken-<time> above.)
            try
            {
                File.Copy(BakPath, TmpPath, true);
                File.Move(TmpPath, FilePath, true);
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Shardfolk: could not restore bots.json from bots.json.bak");
            }

            return previous;
        }

        if (exists)
        {
            LoadFailed = true;
            EnterReadOnly("bots.json could not be read and there is no readable bots.json.bak");
        }

        return new List<BotProfile>();
    }

    /// <summary>Stops every write until the next start-up, and says how to recover.</summary>
    public static void EnterReadOnly(string reason)
    {
        ReadOnly = true;
        ReadOnlyReason = reason;
        logger.Error(
            "Shardfolk: READ-ONLY: {Reason}. No bots run and bots.json is not written, so nothing is " +
            "overwritten. Stop the server, restore Data/Shardfolk/bots.json from the Shardfolk folder in the world save " +
            "(Saves, or once the world has been saved again the newest folder in ModernUO's Backups/Automatic that has one) " +
            "or from the snapshot in Backups/Shardfolk that matches the world you run, or repair it, then start again.",
            reason
        );
    }

    /// <summary>bots.json text for <paramref name="profiles"/>. Reads only the profiles given: call it on copies off the loop.</summary>
    public static string Serialize(IReadOnlyList<BotProfile> profiles) => JsonSerializer.Serialize(profiles, Options);

    /// <summary>Profiles from bots.json text; null if it holds no list.</summary>
    public static List<BotProfile> Deserialize(string json) => JsonSerializer.Deserialize<List<BotProfile>>(json, Options);

    /// <summary>
    /// Writes one snapshot as Backups/Shardfolk/bots-yyyy-MM-dd-HH-mm-ss.json and keeps only
    /// the newest <paramref name="keep"/>. Runs on the world-save writer thread: touches files
    /// only, never game state.
    /// </summary>
    public static void WriteSnapshot(string json, DateTime at, int keep)
    {
        try
        {
            Directory.CreateDirectory(SnapshotDir);
            var path = Path.Combine(SnapshotDir, $"bots-{at:yyyy-MM-dd-HH-mm-ss}.json");
            BotSaveWriter.WriteDurably(path + ".tmp", json);
            File.Move(path + ".tmp", path, true);

            var all = Directory.GetFiles(SnapshotDir, "bots-*.json");
            Array.Sort(all, StringComparer.Ordinal); // The timestamp in the name sorts oldest first.

            for (var i = 0; i < all.Length - keep; i++)
            {
                File.Delete(all[i]);
            }
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk: could not write a profile snapshot in {Dir}", SnapshotDir);
        }
    }

    private static bool TryRead(string path, out List<BotProfile> profiles)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);

            // A reader, as File.ReadAllText has: a file saved by an editor may start with a byte order mark.
            using var reader = new StreamReader(new MemoryStream(bytes));
            profiles = Deserialize(reader.ReadToEnd());

            if (profiles != null)
            {
                _loaded = new LoadedFile(Path.GetFileName(path), bytes, File.GetLastWriteTimeUtc(path), profiles.Count);
                return true;
            }

            logger.Error("Could not read {Path}: it holds no profile list", path);
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Could not read {Path}", path);
        }

        profiles = null;
        return false;
    }

    /// <summary>Keeps the unreadable bots.json for inspection; it is never deleted.</summary>
    private static void KeepBrokenCopy()
    {
        var copy = $"{FilePath}.broken-{DateTime.Now:yyyy-MM-dd-HH-mm-ss}";

        try
        {
            File.Copy(FilePath, copy, true);
            logger.Error("Shardfolk: the unreadable bots.json was copied to {Copy}", copy);
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Shardfolk: could not copy the unreadable bots.json to {Copy}", copy);
        }
    }

}
