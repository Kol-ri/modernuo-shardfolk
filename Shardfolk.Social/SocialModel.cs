// =====================================================================================
//  Shardfolk.Social / SocialModel.cs
//
//  What a bot remembers about one player: a pair (bot + player serial, both names, first
//  met, last seen, how often they talked, a summary line of folded notes) and its fact
//  notes. ISocialStore is the only way in: JsonSocialStore keeps it all in social.json,
//  SqliteSocialStore in social.db with a hot cache. Game loop only, except where a store
//  says otherwise.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Server.Shardfolk;

/// <summary>What a note is about. The number is stored: add new kinds at the end only.</summary>
public enum SocialNoteKind
{
    Met,
    Traded,
    Partied,
    FoughtBeside,
    Helped,
    AttackedBy,
    Insulted,
    GaveGold,
    Resurrected,
    Healed,
    Killed,
}

public sealed class SocialNote
{
    public const int MaxText = 80;

    public DateTime At { get; set; }
    public SocialNoteKind Kind { get; set; }

    /// <summary>The fact, from the bot's side ("bought a katana from your vendor"), at most 80 characters.</summary>
    public string Text { get; set; }

    /// <summary>Where it happened ("Minoc", "Covetous"), or null.</summary>
    public string Place { get; set; }

    /// <summary>How many times the same fact happened in a row (shown as "3 times").</summary>
    public int Count { get; set; } = 1;

    public SocialNote Copy() => new() { At = At, Kind = Kind, Text = Text, Place = Place, Count = Count };

    /// <summary>
    /// 1 met/talked, 2 traded or gave gold, 3 partied, fought beside, healed or insulted, 4 helped, resurrected,
    /// attacked by or killed. Stored with each note in social.db.
    /// </summary>
    public static int Importance(SocialNoteKind kind) =>
        kind switch
        {
            SocialNoteKind.Met                                     => 1,
            SocialNoteKind.Traded or SocialNoteKind.GaveGold       => 2,
            SocialNoteKind.Partied or SocialNoteKind.FoughtBeside or
                SocialNoteKind.Healed or SocialNoteKind.Insulted   => 3,
            SocialNoteKind.Helped or SocialNoteKind.Resurrected or
                SocialNoteKind.AttackedBy or SocialNoteKind.Killed => 4,

            // Written by a newer version: kept like the others that matter.
            _                                                      => 4
        };

    /// <summary>
    /// The rank when notes compete for room: the importance, but attacks and kills outrank everything
    /// else, so that no amount of help pushes them out.
    /// </summary>
    public static int KeepRank(SocialNoteKind kind) =>
        SocialConfig.Standing && IsHostile(kind) ? 5 : Importance(kind);

    public static bool IsHostile(SocialNoteKind kind) => kind is SocialNoteKind.AttackedBy or SocialNoteKind.Killed;
}

/// <summary>Counts of notes folded into a pair's summary line (SQLite storage).</summary>
public sealed class SocialFolded
{
    public int Met { get; set; }
    public int Traded { get; set; }
    public int Partied { get; set; }
    public int FoughtBeside { get; set; }
    public int Helped { get; set; }
    public int AttackedBy { get; set; }
    public int Insulted { get; set; }
    public int GaveGold { get; set; }
    public int Resurrected { get; set; }
    public int Healed { get; set; }
    public int Killed { get; set; }
    public DateTime? Since { get; set; }

    public bool IsEmpty =>
        Met + Traded + Partied + FoughtBeside + Helped + AttackedBy + Insulted + GaveGold + Resurrected + Healed + Killed == 0;

    public void Add(SocialNoteKind kind, int count, DateTime at)
    {
        switch (kind)
        {
            case SocialNoteKind.Met:
                {
                    Met += count;
                    break;
                }
            case SocialNoteKind.Traded:
                {
                    Traded += count;
                    break;
                }
            case SocialNoteKind.Partied:
                {
                    Partied += count;
                    break;
                }
            case SocialNoteKind.FoughtBeside:
                {
                    FoughtBeside += count;
                    break;
                }
            case SocialNoteKind.Helped:
                {
                    Helped += count;
                    break;
                }
            case SocialNoteKind.AttackedBy:
                {
                    AttackedBy += count;
                    break;
                }
            case SocialNoteKind.Insulted:
                {
                    Insulted += count;
                    break;
                }
            case SocialNoteKind.GaveGold:
                {
                    GaveGold += count;
                    break;
                }
            case SocialNoteKind.Resurrected:
                {
                    Resurrected += count;
                    break;
                }
            case SocialNoteKind.Healed:
                {
                    Healed += count;
                    break;
                }
            case SocialNoteKind.Killed:
                {
                    Killed += count;
                    break;
                }
            default:
                {
                    // A kind from a newer version: not blamed on the player.
                    return;
                }
        }

        if (Since == null || at < Since)
        {
            Since = at;
        }
    }

    public SocialFolded Copy() =>
        new()
        {
            Met = Met, Traded = Traded, Partied = Partied, FoughtBeside = FoughtBeside, Helped = Helped,
            AttackedBy = AttackedBy, Insulted = Insulted, GaveGold = GaveGold, Resurrected = Resurrected, Healed = Healed,
            Killed = Killed, Since = Since
        };
}

public sealed class SocialPair
{
    public uint Bot { get; set; }
    public uint Player { get; set; }
    public string BotName { get; set; }
    public string PlayerName { get; set; }
    public DateTime FirstMet { get; set; }
    public string FirstPlace { get; set; }
    public DateTime LastSeen { get; set; }

    /// <summary>How many times the bot answered this player.</summary>
    public int Talks { get; set; }

    /// <summary>Older notes folded into counts (SQLite storage); null when nothing was folded.</summary>
    public SocialFolded Folded { get; set; }

    /// <summary>Newest last.</summary>
    public List<SocialNote> Notes { get; set; } = new();

    /// <summary>The standing record; null until it is first estimated (or with standing off).</summary>
    [JsonIgnore]
    public SocialStanding Score { get; set; }

    /// <summary><see cref="Score"/> as stored in social.json.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string Standing
    {
        get => Score?.ToText();
        set => Score = SocialStanding.Parse(value);
    }

    public SocialPair Copy()
    {
        var copy = new SocialPair
        {
            Bot = Bot, Player = Player, BotName = BotName, PlayerName = PlayerName, FirstMet = FirstMet,
            FirstPlace = FirstPlace, LastSeen = LastSeen, Talks = Talks, Folded = Folded?.Copy(), Score = Score?.Copy(),
            Notes = new List<SocialNote>(Notes.Count)
        };

        foreach (var n in Notes)
        {
            copy.Notes.Add(n.Copy());
        }

        return copy;
    }
}

/// <summary>Figures for [BotStats and [BotSocial.</summary>
public readonly record struct SocialStoreStats(
    string Mode,
    string Fallback,
    long FileBytes,
    long Pairs,
    long Notes,
    int QueueLength,
    DateTime? LastWrite,
    double LastWriteMs,
    string LastError
);

/// <summary>
/// Every read and write of the social memory. Game loop only; a store that talks to a
/// database does so on its own thread and never blocks the caller.
/// </summary>
public interface ISocialStore
{
    /// <summary>"json" or "sqlite".</summary>
    string Mode { get; }

    /// <summary>Start-up: loads or opens the store. False if it cannot be used (the caller falls back to json).</summary>
    bool Start();

    /// <summary>The pair if known now (never waits for a database), else null. Do not change it.</summary>
    SocialPair Get(uint bot, uint player);

    /// <summary>Every pair of <paramref name="bot"/> known now, most recently seen first.</summary>
    List<SocialPair> PairsOf(uint bot);

    /// <summary>
    /// Records a meeting: creates the pair (with a Met note) if new, updates names and last
    /// seen, and counts a talk if <paramref name="talked"/>.
    /// </summary>
    void Touch(uint bot, string botName, uint player, string playerName, string place, bool talked);

    /// <summary>
    /// Adds a note (creates the pair if new) and, with standing on, counts the deed it stands for
    /// (<paramref name="gold"/> = the size of a gift). The text is cut to 80 characters.
    /// </summary>
    void AddNote(uint bot, string botName, uint player, string playerName, SocialNoteKind kind, string text, string place, int gold = 0);

    /// <summary>The bot is neutral towards this player from now on; its notes stay. False if it does not know them.</summary>
    bool ResetStanding(uint bot, uint player);

    /// <summary>Forgets one player (or every player when null) for this bot. Returns how many pairs went.</summary>
    int Forget(uint bot, uint? player);

    /// <summary>The bot is gone: every pair of it goes.</summary>
    void DropBot(uint bot);

    /// <summary>
    /// The bot was created at <paramref name="created"/>: pairs first met before that belong to an
    /// earlier bot with its serial, and go. A pair with no first-met time is kept.
    /// </summary>
    void DropEarlierOwner(uint bot, DateTime created);

    /// <summary>The player character is gone or renamed: every pair with it goes.</summary>
    void DropPlayer(uint player);

    /// <summary>A player logged in: a store with a cache loads their pairs (in the background).</summary>
    void OnPlayerLogin(uint player);

    /// <summary>Called on the game loop with the world save (data copied, written off the loop).</summary>
    void OnWorldSave();

    /// <summary>Shutdown, game loop: everything written and closed before it returns.</summary>
    void Shutdown();

    SocialStoreStats Stats();
}
