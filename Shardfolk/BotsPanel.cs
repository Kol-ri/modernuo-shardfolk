// =====================================================================================
//  Shardfolk / BotsPanel.cs
//
//  [Bots (GameMaster): a staff panel for the Shardfolk commands, laid out like [Admin, with
//  pages down the left: Overview, Bots (and one bot), Waypoints and spawns, Roads, Stats and
//  debug, Modules (add-ons; only Administrators can switch them), Admin (Administrators only).
//
//  Every button runs the existing command through CommandSystem.Handle, so access checks,
//  command logging and replies stay with the command. Three actions on one chosen bot act by
//  serial instead (names can repeat, and the commands take a name): delete (BotManager.DeleteBot,
//  what [BotDelete does), watch (BotStats.Watch, what [BotWatch does) and go ([Go <serial>).
//  The replies a command sends while the panel runs it are captured (BotReply) and shown at
//  the top when the panel reopens on the same page.
//
//  Every response checks again that it comes from the staff member the panel was sent to and
//  that they still have the access level; Admin-only and devCommands-only buttons are not
//  drawn for others and refused if sent anyway. Deletes, retire, reset, clear, fix and the
//  stats reset go through a confirm gump that names the count. Nothing is computed on open
//  beyond what the page drawn shows; orphans and waypoint checks run only on their buttons.
// =====================================================================================

using System;
using System.Collections.Generic;
using Server.Commands;
using Server.Gumps;
using Server.Logging;
using Server.Mobiles;
using Server.Network;
using Server.Targeting;
using Server.Text;

namespace Server.Shardfolk;

public enum BotsPanelPage
{
    Overview,
    Bots,
    Bot,
    Waypoints,
    Roads,
    Stats,
    Modules,
    Admin
}

/// <summary>The two halves of the Bots page.</summary>
public enum BotsPanelTab
{
    Inspect,
    Create
}

/// <summary>What one staff member's panel shows and has typed, kept across reopenings.</summary>
public sealed class BotsPanelState
{
    public BotsPanelPage Page;
    public BotsPanelTab BotsTab = BotsPanelTab.Inspect;
    public int BotsPage;
    public int WaypointsPage;
    public int OrphansPage;

    public string FilterName = "";
    public string FilterJob = "";
    public string FilterFacet = "";

    public uint BotSerial;

    public string Job = BotPopulator.DefaultJob;

    /// <summary>The speciality a new crafter gets ("" = rolled by crafterMix).</summary>
    public string Speciality = "";
    public string Kind = BotWaypoints.Kinds[0];
    public string Facet = "";

    public string Name = "";
    public string Count = "";
    public string Radius = "";
    public string Range = "";
    public string Label = "";
    public string SpawnRadius = "";
    public string TownRadius = "";
    public bool Here;
    public bool ThisFacet;
    public bool Help;
    public bool ShowSpawns;
    public int SpawnsPage;
    public string WpFilterKind = "";
    public string WpFilterFacet = "";

    // Admin page, LLM settings view (Owner edits; the key box always starts empty).
    public bool LlmSettings;
    public bool LlmOn;
    public string LlmUrl = "";
    public string LlmModel = "";
    public string LlmKey = "";
    public string LlmTokens = "";
    public string LlmTimeout = "";
    public string LlmConcurrent = "";

    // Admin page, Uninstall section: the last Survey's lines (null until one ran) and the house box.
    public List<string> UninstallSurvey;
    public string UninstallCounts = "";
    public bool UninstallHouses;

    public List<(int Hue, string Text)> Result = new();
    public int ResultTotal;

    /// <summary>Orphan bodies from the last "Find orphans", or null.</summary>
    public List<string> Orphans;

    public void Say(int hue, string text)
    {
        Result = new List<(int, string)> { (hue, text) };
        ResultTotal = 1;
    }

    public void SetResult((List<(int Hue, string Text)> Lines, int Total) captured)
    {
        Result = captured.Lines;
        ResultTotal = captured.Total;
    }
}

public static class BotsPanelCommand
{
    public static void Configure()
    {
        CommandSystem.Register("Bots", AccessLevel.GameMaster, Bots_OnCommand);
    }

    [Usage("Bots")]
    [Description("Opens the Shardfolk staff panel: every bot command as a button.")]
    private static void Bots_OnCommand(CommandEventArgs e) => BotsPanel.DisplayTo(e.Mobile, new BotsPanelState());
}

public sealed class BotsPanel : DynamicGump
{
    private static readonly ILogger logger = LogFactory.GetLogger(typeof(BotsPanel));

    internal const int LabelHue = 0x480;
    internal const int GreenHue = 0x40;
    internal const int RedHue = 0x20;

    // Command replies: bright yellow, so they stand out from the white labels.
    internal const int ResultHue = 0x35;

    /// <summary>The panel hue for a reply hue: red stays red, green stays green, the rest is bright.</summary>
    internal static int ResultHueOf(int hue) =>
        hue switch
        {
            33 or RedHue => RedHue,
            66 or GreenHue => GreenHue,
            _ => ResultHue
        };

    private const int Width = 700;
    private const int Height = 580;
    private const int X0 = 180;
    private const int ContentWidth = Width - X0 - 15;
    private const int Rows = 12;
    private const int BotRows = 13;

    // Bots list columns (x from X0). The four buttons (30 px wide) sit centred in 50 px columns.
    private const int ButtonColumn = 40;
    private const int ButtonInset = (ButtonColumn - 30) / 2;
    private const int ColOpen = 0;
    private const int ColGo = ButtonColumn;
    private const int ColWatch = ButtonColumn * 2;
    private const int ColDelete = ButtonColumn * 3;
    private const int ColName = ButtonColumn * 4 + 5;
    private const int ColJob = ColName + 125;
    private const int ColFacet = ColJob + 85; // Room for "blacksmith": crafters show only their speciality
    private const int ColDoing = ColFacet + 65; // Room for "Travelling", up to the right edge

    // Buttons
    private const int NavBase = 1; // + (int)BotsPanelPage
    private const int Refresh = 10;
    private const int HelpToggle = 11;
    private const int FilterApply = 20;
    private const int FilterClear = 21;
    private const int BotsPrev = 22;
    private const int BotsNext = 23;
    private const int Create = 24;
    private const int Populate = 25;
    private const int Unstick = 26;
    private const int TargetBot = 27;
    private const int BotsTabCreate = 28;
    private const int BotsTabInspect = 29;
    private const int BotGo = 30;
    private const int BotWatch = 31;
    private const int BotShowLog = 32;
    private const int BotWatchOff = 33;
    private const int BotDelete = 34;
    private const int BotBack = 35;
    private const int BotRedress = 36;
    private const int BotRumoursOf = 37;
    private const int WpPrev = 40;
    private const int WpNext = 41;
    private const int WpAdd = 42;
    private const int WpClear = 43;
    private const int WpCheck = 44;
    private const int WpFix = 45;
    private const int SpawnAdd = 46;
    private const int SpawnTowns = 47;
    private const int WpAuto = 48;
    private const int RoadsInfo = 50;
    private const int RoadsRoute = 51;
    private const int RoadsTile = 52;
    private const int RoadsBuildAll = 53;
    private const int ShowWaypointList = 56;
    private const int ShowSpawnList = 57;
    private const int SpPrev = 58;
    private const int SpNext = 59;
    private const int WpFilterApply = 54;
    private const int WpFilterClear = 55;
    private const int StatsReset = 61;
    private const int OrphansFind = 62;
    private const int OrphansDelete = 63;
    private const int OrphansPrev = 64;
    private const int OrphansNext = 65;
    private const int ChatTest = 66;
    private const int RumoursList = 67;
    private const int LlmToggle = 70;
    private const int FacetDelete = 72;
    private const int FacetRetire = 73;
    private const int FacetResetPreview = 74;
    private const int FacetReset = 75;
    private const int RedressAll = 76;
    private const int LlmSettingsOpen = 77;
    private const int LlmBack = 78;
    private const int LlmSave = 79;
    private const int LlmTest = 80;
    private const int UninstallSurvey = 81;
    private const int UninstallStart = 82;
    private const int RhythmToggle = 83;
    private const int BotRowBase = 100; // + row * 4 + (0 open, 1 go, 2 watch, 3 delete)
    private const int WpRowBase = 200;  // + row
    private const int WpGoBase = 220;   // + row
    private const int SpGoBase = 240;   // + row
    private const int SpRemoveBase = 260; // + row
    private const int ModuleRowBase = 280; // + row
    private const int RoadsBuildBase = 300; // + index in Map.AllMaps
    private const int SwitchRowBase = 600; // + index in _rowSwitches

    // Switches
    private const int JobRadio = 1000;
    private const int KindRadio = 1100;
    private const int FacetRadio = 1200;
    private const int HereBox = 1300;
    private const int ThisFacetBox = 1301;
    private const int LlmEnabledBox = 1302;
    private const int UninstallHousesBox = 1303;
    private const int SpecRadio = 1400; // + 1 + index in BotCrafting.Specs; + 0 = rolled

    // Text entries
    private const int NameEntry = 1;
    private const int CountEntry = 2;
    private const int RadiusEntry = 3;
    private const int RangeEntry = 4;
    private const int LabelEntry = 5;
    private const int FilterNameEntry = 6;
    private const int FilterJobEntry = 7;
    private const int FilterFacetEntry = 8;
    private const int SpawnRadiusEntry = 9;
    private const int TownRadiusEntry = 10;
    private const int WpFilterKindEntry = 11;
    private const int WpFilterFacetEntry = 12;
    private const int LlmUrlEntry = 13; // + row: url, model, key, tokens, timeout, concurrent

    private readonly Mobile _owner;
    private readonly BotsPanelState _state;

    // What the rows drawn stand for, so a click acts on what was shown.
    private readonly uint[] _rowSerials = new uint[Math.Max(Rows, BotRows)];
    private readonly Waypoint[] _rowWaypoints = new Waypoint[Math.Max(Rows, BotRows)];
    private readonly SpawnPoint[] _rowSpawns = new SpawnPoint[Math.Max(Rows, BotRows)];
    private readonly (string Name, bool TurnOn)[] _rowModules = new (string, bool)[ModuleRows];
    private readonly string[] _rowSwitches = new string[24];

    // What this gump drew. A reply reads checkboxes and radios only from what was on screen: one that
    // was not drawn reads as off. The shared state may have changed since this gump was drawn.
    private BotsPanelPage _drawnPage;
    private bool _drawnHelp;
    private bool _drawnLlmEdit;
    private bool _drawnUninstallBox;
    private BotsPanelTab _drawnBotsTab;
    private bool _drawnSpawns;

    public override bool Singleton => true;

    private BotsPanel(Mobile owner, BotsPanelState state) : base(30, 30)
    {
        _owner = owner;
        _state = state;
    }

    internal static bool Allowed(Mobile m) =>
        m is { Deleted: false, NetState: not null } && m.AccessLevel >= AccessLevel.GameMaster;

    public static void DisplayTo(Mobile from, BotsPanelState state)
    {
        if (!Allowed(from))
        {
            return;
        }

        if (state.Page == BotsPanelPage.Admin && from.AccessLevel < AccessLevel.Administrator)
        {
            state.Page = BotsPanelPage.Overview;
        }

        from.SendGump(new BotsPanel(from, state));
    }

    // ---- Layout -------------------------------------------------------------------

    protected override void BuildLayout(ref DynamicGumpBuilder b)
    {
        b.AddPage();
        b.AddBackground(0, 0, Width, Height, 5054);
        AddBlackAlpha(ref b, 10, 10, 160, Height - 20);
        AddBlackAlpha(ref b, X0 - 5, 10, ContentWidth + 10, 120);
        AddBlackAlpha(ref b, X0 - 5, 140, ContentWidth + 10, Height - 150);

        var admin = _owner.AccessLevel >= AccessLevel.Administrator;
        _drawnPage = _state.Page;
        _drawnHelp = _state.Help;
        _drawnBotsTab = _state.BotsTab;
        _drawnSpawns = _state.ShowSpawns;
        _drawnUninstallBox = false;
        var uninstalled = BotManager.Uninstalled;

        // Nav labels must fit the 115 px between the button and the content column.
        if (!uninstalled)
        {
            NavButton(ref b, 20, BotsPanelPage.Overview, "OVERVIEW");
            NavButton(ref b, 50, BotsPanelPage.Bots, "BOTS");
            NavButton(ref b, 80, BotsPanelPage.Waypoints, "WAYPOINTS");
            NavButton(ref b, 110, BotsPanelPage.Roads, "ROADS");
            NavButton(ref b, 140, BotsPanelPage.Stats, "STATS");

            NavButton(ref b, 170, BotsPanelPage.Modules, "MODULES");

            if (admin)
            {
                NavButton(ref b, 200, BotsPanelPage.Admin, "ADMIN");
            }
        }

        b.AddButton(20, Height - 45, 4017, 4019, 0);
        b.AddLabel(55, Height - 43, LabelHue, "CLOSE");

        // Header: title and the last command's replies.
        b.AddLabel(X0, 15, GreenHue, $"Shardfolk {BotVersion.Version} - staff panel");

        if (_state.ResultTotal > _state.Result.Count)
        {
            b.AddLabel(X0 + 260, 15, LabelHue, $"(+{_state.ResultTotal - _state.Result.Count} earlier lines in your journal)");
        }

        for (var i = 0; i < _state.Result.Count; i++)
        {
            var (hue, text) = _state.Result[i];
            b.AddLabelCropped(X0, 37 + i * 18, ContentWidth, 18, ResultHueOf(hue), text);
        }

        if (uninstalled)
        {
            BuildUninstalled(ref b);
            return;
        }

        b.AddButton(Width - 45, 12, 4011, 4013, HelpToggle);
        b.AddLabel(Width - 60, 14, _state.Help ? GreenHue : LabelHue, "?");

        if (_state.Help)
        {
            b.AddHtml(X0, 150, ContentWidth, Height - 205, BotsPanelHelp.For(_state.Page, _state.BotsTab, _state.ShowSpawns), "#FFFFFF", scrollbar: true);
            Button(ref b, X0, Height - 45, HelpToggle, "Close help");
            return;
        }

        switch (_state.Page)
        {
            case BotsPanelPage.Overview:
                {
                    BuildOverview(ref b);
                    break;
                }
            case BotsPanelPage.Bots:
                {
                    BuildBots(ref b);
                    break;
                }
            case BotsPanelPage.Bot:
                {
                    BuildBot(ref b);
                    break;
                }
            case BotsPanelPage.Waypoints:
                {
                    BuildWaypoints(ref b, admin);
                    break;
                }
            case BotsPanelPage.Roads:
                {
                    BuildRoads(ref b, admin);
                    break;
                }
            case BotsPanelPage.Stats:
                {
                    BuildStats(ref b, admin);
                    break;
                }
            case BotsPanelPage.Modules:
                {
                    BuildModules(ref b, admin);
                    break;
                }
            case BotsPanelPage.Admin:
                {
                    BuildAdmin(ref b);
                    break;
                }
        }
    }

    private void NavButton(ref DynamicGumpBuilder b, int y, BotsPanelPage page, ReadOnlySpan<char> text)
    {
        var selected = _state.Page == page || page == BotsPanelPage.Bots && _state.Page == BotsPanelPage.Bot;
        b.AddButton(20, y, selected ? 4006 : 4005, 4007, NavBase + (int)page);
        b.AddLabel(55, y + 2, selected ? GreenHue : LabelHue, text);
    }

    private static void AddBlackAlpha(ref DynamicGumpBuilder b, int x, int y, int width, int height)
    {
        b.AddImageTiled(x, y, width, height, 2624);
        b.AddAlphaRegion(x, y, width, height);
    }

    private static void Button(ref DynamicGumpBuilder b, int x, int y, int id, ReadOnlySpan<char> text)
    {
        b.AddButton(x, y, 4005, 4007, id);
        b.AddLabel(x + 33, y + 2, LabelHue, text);
    }

    /// <summary>A Back button at the bottom left, with the left arrow of the list pages' previous-page button.</summary>
    private static void BackButton(ref DynamicGumpBuilder b, int id, ReadOnlySpan<char> text)
    {
        b.AddButton(X0, Height - 45, 4014, 4016, id);
        b.AddLabel(X0 + 33, Height - 43, LabelHue, text);
    }

    private static void TextField(ref DynamicGumpBuilder b, int x, int y, int width, int entryId, string text, int limit = 40)
    {
        b.AddBackground(x - 2, y - 2, width + 4, 24, 0x2486);
        b.AddTextEntryLimited(x + 2, y + 1, width - 4, 20, 0, entryId, text, limit);
    }

    private static void Label(ref DynamicGumpBuilder b, int x, int y, ReadOnlySpan<char> text) =>
        b.AddLabel(x, y, LabelHue, text);

    private void BuildOverview(ref DynamicGumpBuilder b)
    {
        // Every line is cropped to the content column: a value can always grow past it.
        var y = 150;
        var dormant = BotManager.ProfileCount - BotManager.BotCount;

        b.AddLabelCropped(
            X0, y, ContentWidth, 18, LabelHue,
            $"Bots: {BotManager.BotCount} active, {dormant} dormant; maxBots {BotConfig.MaxBots}, maxActive {BotConfig.MaxActiveBots}"
        );
        y += 22;

        var (on, off) = BotRhythm.Totals();
        b.AddLabelCropped(
            X0, y, ContentWidth, 18, BotConfig.DailyRhythm ? GreenHue : LabelHue,
            $"Daily rhythm: {(BotConfig.DailyRhythm ? "on" : "off")}; {on} online, {off} offline (share now {BotRhythm.SharePercentNow():F0}%)"
        );
        y += 22;

        b.AddLabelCropped(X0, y, ContentWidth, 18, LabelHue, "Bots per home facet (active and dormant) / autoPopulateFacets target:");
        y += 20;

        var perFacet = BotManager.BotsPerHomeFacet();
        var targets = BotPopulator.FacetTargets;

        foreach (var (facet, target) in targets)
        {
            b.AddLabelCropped(X0 + 20, y, ContentWidth - 20, 18, LabelHue, $"{facet}: {perFacet.GetValueOrDefault(facet)} / {target}");
            perFacet.Remove(facet);
            y += 18;
        }

        foreach (var (facet, n) in perFacet)
        {
            b.AddLabelCropped(X0 + 20, y, ContentWidth - 20, 18, LabelHue, $"{facet}: {n} / no target");
            y += 18;
        }

        if (targets.Count == 0 && perFacet.Count == 0)
        {
            Label(ref b, X0 + 20, y, "no bots");
            y += 18;
        }

        y += 6;
        var paused = BotConfig.PauseWhenEmpty && BotManager.PlayersOnline == 0;
        b.AddLabelCropped(X0, y, 195, 18, LabelHue, $"Players online: {BotManager.PlayersOnline}");

        if (paused)
        {
            b.AddLabelCropped(X0 + 200, y, ContentWidth - 200, 18, RedHue, "Paused: yes (no players online)");
        }
        else
        {
            Label(ref b, X0 + 200, y, "Paused: no");
        }

        y += 22;

        var backoff = BotLlm.BackoffSecondsLeft;

        if (!BotConfig.LlmEnabled)
        {
            Label(ref b, X0, y, "LLM chat: off");
        }
        else if (backoff > 0)
        {
            b.AddLabelCropped(X0, y, ContentWidth, 18, RedHue, $"LLM chat: on, backing off for {backoff} more seconds (canned lines)");
        }
        else
        {
            Label(ref b, X0, y, "LLM chat: on");
        }

        y += 22;
        b.AddLabelCropped(X0, y, ContentWidth, 18, LabelHue, BotModules.OverviewLine());
        y += 22;

        // Two lines: all four figures on one run past the content column.
        BotManager.ThinkLastMinute(out var calls, out var totalUs, out var worstSecondUs, out var worstCallUs);
        b.AddLabelCropped(X0, y, ContentWidth, 18, LabelHue, $"Think, last minute: {calls} calls, {totalUs / 1000.0:F1} ms in all");
        y += 18;
        b.AddLabelCropped(
            X0 + 20, y, ContentWidth - 20, 18, LabelHue,
            $"busiest second {worstSecondUs / 1000.0:F1} ms, slowest call {worstCallUs / 1000.0:F1} ms"
        );
        y += 22;

        if (BotStats.LastSave is { } save)
        {
            b.AddLabelCropped(
                X0, y, ContentWidth, 18, save.Written ? LabelHue : RedHue,
                $"Last bots.json save: {save.At:HH:mm:ss}, {save.Profiles} profiles, {save.LoopMs:F1} ms on the loop"
            );
        }
        else
        {
            Label(ref b, X0, y, "Last bots.json save: none since start-up");
        }

        y += 22;

        if (BotSaveCheck.Current is { } check)
        {
            // HTML, as it wraps: the whole warning has to be readable here.
            b.AddHtml(X0, y, ContentWidth, check.Detail == null ? 20 : 76, SaveCheckHtml(check), check.Red ? "#FF4040" : "#FFFFFF");
            y += check.Detail == null ? 22 : 78;
        }

        if (BotManager.ProfilesDirtySince is { } dirty)
        {
            b.AddLabelCropped(X0, y, ContentWidth, 18, LabelHue, $"Bot changes since {dirty:HH:mm:ss} wait for the next world save");
            y += 22;
        }

        if (BotProfileStore.ReadOnly)
        {
            b.AddLabelCropped(X0, y, ContentWidth, 18, RedHue, $"Read-only: {BotProfileStore.ReadOnlyReason}");
        }

        Button(ref b, X0, Height - 45, Refresh, "Refresh");
    }

    internal static string SaveCheckHtml(BotSaveCheck.Status check) =>
        check.Detail == null ? check.Text : $"{check.Text}<BR>{check.Detail}";

    private bool MatchesFilter(BotBrain brain, PlayerMobile body)
    {
        var p = brain.Profile;

        if (_state.FilterName.Length > 0 && !p.Name.Contains(_state.FilterName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (_state.FilterJob.Length > 0 && !p.Job.StartsWith(_state.FilterJob, StringComparison.OrdinalIgnoreCase) &&
            p.Speciality?.StartsWith(_state.FilterJob, StringComparison.OrdinalIgnoreCase) != true)
        {
            return false;
        }

        return _state.FilterFacet.Length == 0 ||
               BotManager.EffectiveMap(body)?.Name.StartsWith(_state.FilterFacet, StringComparison.OrdinalIgnoreCase) == true;
    }

    /// <summary>One word for the list: paused bots and add-on control count as Waiting unless fighting.</summary>
    private static string Doing(BotBrain brain, PlayerMobile body)
    {
        var activity = brain.CurrentActivity;

        return activity switch
        {
            BotActivity.Offline                      => "Offline",
            BotActivity.Dead                         => "Dead",
            _ when body?.Combatant != null           => "Fighting",
            BotActivity.FastTravel                   => "Travelling",
            BotActivity.Walking                      => "Walking",
            BotActivity.Working                      => "Working",
            BotActivity.Waiting when brain.IsChatting => "Chatting",
            _                                        => "Waiting"
        };
    }

    private const int TabY = 150;

    private static void TabButton(ref DynamicGumpBuilder b, int x, int id, bool open, ReadOnlySpan<char> text)
    {
        b.AddButton(x, TabY, open ? 4006 : 4005, 4007, id);
        b.AddLabel(x + 33, TabY + 2, open ? GreenHue : LabelHue, text);
    }

    private void BuildBots(ref DynamicGumpBuilder b)
    {
        var create = _state.BotsTab == BotsPanelTab.Create;
        TabButton(ref b, X0, BotsTabCreate, create, "Create");
        TabButton(ref b, X0 + 125, BotsTabInspect, !create, "Inspect");

        if (create)
        {
            BuildBotsCreate(ref b);
        }
        else
        {
            BuildBotsInspect(ref b);
        }
    }

    // Job and crafter role radios: 4 columns, wide enough for every name uncropped.
    private const int PickColumn = 125;
    private const int PickColumns = 4;

    private void BuildBotsCreate(ref DynamicGumpBuilder b)
    {
        Label(ref b, X0, 178, "Job");
        var jobs = BotPopulator.JobList;
        b.AddGroup(1);

        for (var i = 0; i < jobs.Length; i++)
        {
            var x = X0 + i % PickColumns * PickColumn;
            var y = 198 + i / PickColumns * 20;
            b.AddRadio(x, y, 208, 209, jobs[i].Equals(_state.Job, StringComparison.OrdinalIgnoreCase), JobRadio + i);
            b.AddLabelCropped(x + 22, y, PickColumn - 25, 18, LabelHue, jobs[i]);
        }

        var ySpec = 198 + (jobs.Length + PickColumns - 1) / PickColumns * 20 + 5;
        Label(ref b, X0, ySpec, "Crafter role (only used for crafters)");
        ySpec += 20;
        b.AddGroup(2);

        // Slot 0 is "rolled", then the specialities.
        for (var k = 0; k <= BotCrafting.Specs.Length; k++)
        {
            var x = X0 + k % PickColumns * PickColumn;
            var y = ySpec + k / PickColumns * 20;
            var name = k == 0 ? "rolled" : BotCrafting.Specs[k - 1].Name;
            var on = k == 0 ? _state.Speciality.Length == 0 : name == _state.Speciality;
            b.AddRadio(x, y, 208, 209, on, SpecRadio + k);
            b.AddLabelCropped(x + 22, y, PickColumn - 25, 18, LabelHue, name);
        }

        var yRow = ySpec + (BotCrafting.Specs.Length + PickColumns) / PickColumns * 20 + 7;

        Label(ref b, X0, yRow, "New bot");
        TextField(ref b, X0 + 55, yRow, 140, NameEntry, _state.Name);
        Button(ref b, X0 + 205, yRow - 2, Create, "Create at my feet");
        yRow += 30;

        Label(ref b, X0, yRow, "Count");
        TextField(ref b, X0 + 42, yRow, 45, CountEntry, _state.Count);
        b.AddCheckbox(X0 + 95, yRow, 210, 211, _state.Here, HereBox);
        Label(ref b, X0 + 117, yRow, "here, radius");
        TextField(ref b, X0 + 195, yRow, 35, RadiusEntry, _state.Radius);
        Button(ref b, X0 + 240, yRow - 2, Populate, "Populate");
        yRow += 30;

        Label(ref b, X0, yRow, "Fix-ups:");
        Label(ref b, X0 + 60, yRow, "Range");
        TextField(ref b, X0 + 102, yRow, 35, RangeEntry, _state.Range);
        Button(ref b, X0 + 145, yRow - 2, Unstick, "Unstick");
        Button(ref b, X0 + 260, yRow - 2, RedressAll, "Re-dress all bots");
    }

    private void BuildBotsInspect(ref DynamicGumpBuilder b)
    {
        Label(ref b, X0, 178, "Name");
        TextField(ref b, X0 + 40, 178, 90, FilterNameEntry, _state.FilterName);
        Label(ref b, X0 + 140, 178, "Job");
        TextField(ref b, X0 + 170, 178, 80, FilterJobEntry, _state.FilterJob);
        Label(ref b, X0 + 260, 178, "Facet");
        TextField(ref b, X0 + 300, 178, 70, FilterFacetEntry, _state.FilterFacet);
        Button(ref b, X0 + 380, 176, FilterApply, "Filter");
        b.AddButton(X0 + 460, 176, 4017, 4019, FilterClear);

        Button(ref b, X0, 206, TargetBot, "Target a bot");

        const int yList = 256;
        var total = 0;
        var first = _state.BotsPage * BotRows;
        var shown = 0;

        foreach (var brain in BotManager.AllBrains)
        {
            var body = brain.Body;

            if (!MatchesFilter(brain, body))
            {
                continue;
            }

            if (total >= first && shown < BotRows)
            {
                var y = yList + shown * 20;
                var id = BotRowBase + shown * 4;
                var p = brain.Profile;
                _rowSerials[shown] = p.Serial;

                b.AddButton(X0 + ColOpen + ButtonInset, y, 4011, 4013, id);
                b.AddButton(X0 + ColGo + ButtonInset, y, 4005, 4007, id + 1);
                b.AddButton(X0 + ColWatch + ButtonInset, y, 4029, 4031, id + 2);
                b.AddButton(X0 + ColDelete + ButtonInset, y, 4017, 4019, id + 3);
                b.AddLabelCropped(X0 + ColName, y + 1, ColJob - ColName - 5, 18, LabelHue, p.Name);
                b.AddLabelCropped(X0 + ColJob, y + 1, ColFacet - ColJob - 5, 18, LabelHue, BotCrafting.ShortJobLabel(p));

                if (body != null)
                {
                    b.AddLabelCropped(X0 + ColFacet, y + 1, ColDoing - ColFacet - 5, 18, LabelHue, $"{BotManager.EffectiveMap(body)}");
                }

                b.AddLabelCropped(X0 + ColDoing, y + 1, ContentWidth - ColDoing, 18, LabelHue, Doing(brain, body));
                shown++;
            }

            total++;
        }

        // Button headings are centred over their column, at the same x as the buttons below.
        b.AddHtml(X0 + ColOpen, yList - 20, ButtonColumn, 18, "Open", "#FFFFFF", align: TextAlignment.Center);
        b.AddHtml(X0 + ColGo, yList - 20, ButtonColumn, 18, "Go", "#FFFFFF", align: TextAlignment.Center);
        b.AddHtml(X0 + ColWatch, yList - 20, ButtonColumn, 18, "Watch", "#FFFFFF", align: TextAlignment.Center);
        b.AddHtml(X0 + ColDelete, yList - 20, ButtonColumn, 18, "Del", "#FFFFFF", align: TextAlignment.Center);
        Label(ref b, X0 + ColName, yList - 20, "Name");
        Label(ref b, X0 + ColJob, yList - 20, "Job");
        Label(ref b, X0 + ColFacet, yList - 20, "Facet");
        Label(ref b, X0 + ColDoing, yList - 20, "Doing");

        var pages = Math.Max(1, (total + BotRows - 1) / BotRows);
        b.AddLabel(X0 + 150, Height - 38, GreenHue, $"{total} of {BotManager.BotCount} bots, page {_state.BotsPage + 1} of {pages}");
        PageArrows(ref b, _state.BotsPage, first + BotRows < total, BotsPrev, BotsNext);
    }

    private void BuildBot(ref DynamicGumpBuilder b)
    {
        BackButton(ref b, BotBack, "Back to the list");

        if (BotManager.GetBrain(World.FindMobile((Serial)_state.BotSerial)) is not { } brain)
        {
            Label(ref b, X0, 150, "That bot is no longer running.");
            return;
        }

        var p = brain.Profile;
        var body = brain.Body;
        var y = 150;

        b.AddLabel(X0, y, GreenHue, $"{p.Name} ({BotCrafting.JobLabel(p)}), serial {(Serial)p.Serial}");
        y += 22;

        if (body != null)
        {
            if (p.Online)
            {
                b.AddLabel(X0, y, LabelHue, $"At {body.Location} on {body.Map}; home {brain.Home} on {p.HomeMap}");
            }
            else
            {
                b.AddLabel(X0, y, RedHue, $"Offline, left at {body.LogoutLocation} on {body.LogoutMap}; home {brain.Home} on {p.HomeMap}");
            }

            y += 20;
        }

        b.AddLabelCropped(X0, y, ContentWidth, 18, LabelHue, $"Doing: {brain.Activity}");
        y += 20;

        if (BotManager.AddonText(brain) is { } extra)
        {
            b.AddLabelCropped(X0, y, ContentWidth, 18, LabelHue, extra);
            y += 20;
        }

        b.AddLabelCropped(X0, y, ContentWidth, 18, LabelHue, $"Persona: {p.Persona}");
        y += 20;
        b.AddLabel(X0, y, LabelHue, $"Chattiness {p.Chattiness}, gold reserve {p.GoldReserve}, max price {p.MaxPricePerItem}");
        y +=  20;
        b.AddLabelCropped(X0, y, ContentWidth, 18, LabelHue, $"Outfit: {BotOutfits.Describe(p)}");
        y += 28;

        Button(ref b, X0, y, BotGo, "Go to it");
        var watched = BotStats.Watched == brain;

        if (watched)
        {
            Button(ref b, X0 + 130, y, BotWatchOff, "Watch off");
            Button(ref b, X0 + 260, y, BotShowLog, "Log to journal");
        }
        else
        {
            Button(ref b, X0 + 130, y, BotWatch, "Watch");
        }

        Button(ref b, X0 + 400, y, BotDelete, "Delete");
        y += 30;
        Button(ref b, X0, y, BotRedress, "Re-dress");

        if (BotConfig.Rumours)
        {
            Button(ref b, X0 + 130, y, BotRumoursOf, "Rumours");
        }

        y += 30;

        if (!watched || brain.Watch == null)
        {
            Label(ref b, X0, y, "Not watched: Watch records its next 20 decisions.");
            return;
        }

        Label(ref b, X0, y, "Last decisions (oldest first):");
        y += 20;

        var log = brain.Watch;
        var start = Math.Max(0, log.Count - (Height - 55 - y) / 18);

        if (log.Count == 0)
        {
            Label(ref b, X0 + 10, y, "(nothing yet)");
        }

        for (var i = start; i < log.Count; i++)
        {
            b.AddLabelCropped(X0 + 10, y, ContentWidth - 10, 18, LabelHue, log.Line(i));
            y += 18;
        }
    }

    private void KindPicker(ref DynamicGumpBuilder b, int y)
    {
        var kinds = BotWaypoints.Kinds;
        b.AddGroup(2);

        for (var i = 0; i < kinds.Length; i++)
        {
            var x = X0 + i * 85;
            b.AddRadio(x, y, 208, 209, kinds[i].Equals(_state.Kind, StringComparison.OrdinalIgnoreCase), KindRadio + i);
            b.AddLabel(x + 22, y, LabelHue, kinds[i]);
        }
    }

    private void BuildWaypoints(ref DynamicGumpBuilder b, bool admin)
    {
        var spawns = _state.ShowSpawns;
        TabButton(ref b, X0, ShowWaypointList, !spawns, "Waypoints");
        TabButton(ref b, X0 + 125, ShowSpawnList, spawns, "Spawns");

        if (spawns)
        {
            Label(ref b, X0, 177, "Spawn radius");
            TextField(ref b, X0 + 90, 177, 35, SpawnRadiusEntry, _state.SpawnRadius);
            Button(ref b, X0 + 135, 175, SpawnAdd, "Add spawn here");

            Label(ref b, X0, 205, "Town radius");
            TextField(ref b, X0 + 90, 205, 35, TownRadiusEntry, _state.TownRadius);
            Button(ref b, X0 + 135, 203, SpawnTowns, "Add towns");
        }
        else
        {
            KindPicker(ref b, 177);

            Label(ref b, X0, 205, "Label");
            TextField(ref b, X0 + 40, 205, 100, LabelEntry, _state.Label);
            b.AddCheckbox(X0 + 150, 205, 210, 211, _state.ThisFacet, ThisFacetBox);
            Label(ref b, X0 + 172, 205, "this facet only");
            Button(ref b, X0 + 290, 203, WpAdd, "Add waypoint here");

            Button(ref b, X0, 231, WpClear, "Clear kind");
            Button(ref b, X0 + 130, 231, WpCheck, "Check all");
            Button(ref b, X0 + 260, 231, WpFix, "Check and fix");

            if (admin)
            {
                Button(ref b, X0 + 400, 231, WpAuto, "Auto");
            }

            Label(ref b, X0, 262, "Kind");
            TextField(ref b, X0 + 33, 262, 70, WpFilterKindEntry, _state.WpFilterKind);
        }

        // The facet filter is shared by both lists.
        Label(ref b, X0 + 120, 262, "Facet");
        TextField(ref b, X0 + 160, 262, 70, WpFilterFacetEntry, _state.WpFilterFacet);
        Button(ref b, X0 + 245, 260, WpFilterApply, "Filter");
        b.AddButton(X0 + 330, 260, 4017, 4019, WpFilterClear);

        if (spawns)
        {
            BuildSpawnList(ref b);
        }
        else
        {
            BuildWaypointList(ref b);
        }
    }

    // Waypoint and spawn-point list columns (x from X0). The two buttons sit centred in theirs.
    private const int ListButtonColumn = 40;
    private const int ListButtonInset = (ListButtonColumn - 30) / 2;
    private const int ColDel = 0;
    private const int ColGoPlace = ListButtonColumn;
    private const int ColIndex = ListButtonColumn * 2 + 5;
    private const int ColKind = ColIndex + 40;
    private const int ColWpLabel = ColKind + 70;
    private const int ColWpLocation = ColWpLabel + 120;
    private const int ColWpFacet = ColWpLocation + 100;
    private const int ColSpLabel = ColIndex + 40;
    private const int ColSpLocation = ColSpLabel + 130;
    private const int ColSpFacet = ColSpLocation + 100;
    private const int ColSpRadius = ColSpFacet + 75;
    private const int ListHeadY = 287;
    private const int ListTopY = 307;

    private static void ListButtonHeadings(ref DynamicGumpBuilder b)
    {
        b.AddHtml(X0 + ColDel, ListHeadY, ListButtonColumn, 18, "Del", "#FFFFFF", align: TextAlignment.Center);
        b.AddHtml(X0 + ColGoPlace, ListHeadY, ListButtonColumn, 18, "Go", "#FFFFFF", align: TextAlignment.Center);
        Label(ref b, X0 + ColIndex, ListHeadY, "#");
    }

    /// <summary>
    /// The facet filter: the stored facet starts with the text, or it is "Both" and the text starts
    /// the name of a facet that "Both" covers.
    /// </summary>
    private static bool MatchesFacetFilter(string stored, string filter)
    {
        if (filter.Length == 0 || stored.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!BotConfig.IsBoth(stored))
        {
            return false;
        }

        foreach (var map in Map.AllMaps)
        {
            if (map != null && map.Name.StartsWith(filter, StringComparison.OrdinalIgnoreCase) && BotConfig.AppliesOn(stored, map.Name))
            {
                return true;
            }
        }

        return false;
    }

    private static void PageArrows(ref DynamicGumpBuilder b, int page, bool more, int prevId, int nextId)
    {
        if (page > 0)
        {
            b.AddButton(X0, Height - 40, 4014, 4016, prevId);
        }

        if (more)
        {
            b.AddButton(X0 + ContentWidth - 35, Height - 40, 4005, 4007, nextId);
        }
    }

    private void BuildWaypointList(ref DynamicGumpBuilder b)
    {
        ListButtonHeadings(ref b);
        Label(ref b, X0 + ColKind, ListHeadY, "Kind");
        Label(ref b, X0 + ColWpLabel, ListHeadY, "Label");
        Label(ref b, X0 + ColWpLocation, ListHeadY, "Location");
        Label(ref b, X0 + ColWpFacet, ListHeadY, "Facet");

        var all = BotWaypoints.All;
        var first = _state.WaypointsPage * Rows;
        var total = 0;
        var shown = 0;

        for (var i = 0; i < all.Count; i++)
        {
            var w = all[i];

            if (_state.WpFilterKind.Length > 0 && !w.Kind.StartsWith(_state.WpFilterKind, StringComparison.OrdinalIgnoreCase) ||
                !MatchesFacetFilter(w.Map, _state.WpFilterFacet))
            {
                continue;
            }

            if (total >= first && shown < Rows)
            {
                var y = ListTopY + shown * 19;
                _rowWaypoints[shown] = w;
                b.AddButton(X0 + ColDel + ListButtonInset, y, 4017, 4019, WpRowBase + shown);
                b.AddButton(X0 + ColGoPlace + ListButtonInset, y, 4005, 4007, WpGoBase + shown);
                b.AddLabel(X0 + ColIndex, y + 1, LabelHue, $"{i}");
                b.AddLabelCropped(X0 + ColKind, y + 1, ColWpLabel - ColKind - 5, 18, LabelHue, w.Kind);
                b.AddLabelCropped(X0 + ColWpLabel, y + 1, ColWpLocation - ColWpLabel - 5, 18, LabelHue, w.Label);
                b.AddLabelCropped(X0 + ColWpLocation, y + 1, ColWpFacet - ColWpLocation - 5, 18, LabelHue, $"{w.X},{w.Y},{w.Z}");
                b.AddLabelCropped(X0 + ColWpFacet, y + 1, ContentWidth - ColWpFacet, 18, LabelHue, w.Map);
                shown++;
            }

            total++;
        }

        var pages = Math.Max(1, (total + Rows - 1) / Rows);
        b.AddLabel(X0 + 150, Height - 38, GreenHue, $"{total} of {all.Count} waypoints, page {_state.WaypointsPage + 1} of {pages}");
        PageArrows(ref b, _state.WaypointsPage, first + Rows < total, WpPrev, WpNext);
    }

    private void BuildSpawnList(ref DynamicGumpBuilder b)
    {
        ListButtonHeadings(ref b);
        Label(ref b, X0 + ColSpLabel, ListHeadY, "Label");
        Label(ref b, X0 + ColSpLocation, ListHeadY, "Location");
        Label(ref b, X0 + ColSpFacet, ListHeadY, "Facet");
        Label(ref b, X0 + ColSpRadius, ListHeadY, "Radius");

        var all = BotPopulator.SpawnPoints;
        var first = _state.SpawnsPage * Rows;
        var total = 0;
        var shown = 0;

        for (var i = 0; i < all.Count; i++)
        {
            var sp = all[i];

            if (!MatchesFacetFilter(sp.Map, _state.WpFilterFacet))
            {
                continue;
            }

            if (total >= first && shown < Rows)
            {
                var y = ListTopY + shown * 19;
                _rowSpawns[shown] = sp;
                b.AddButton(X0 + ColDel + ListButtonInset, y, 4017, 4019, SpRemoveBase + shown);
                b.AddButton(X0 + ColGoPlace + ListButtonInset, y, 4005, 4007, SpGoBase + shown);
                b.AddLabel(X0 + ColIndex, y + 1, LabelHue, $"{i}");
                b.AddLabelCropped(X0 + ColSpLabel, y + 1, ColSpLocation - ColSpLabel - 5, 18, LabelHue, sp.Label);
                b.AddLabelCropped(X0 + ColSpLocation, y + 1, ColSpFacet - ColSpLocation - 5, 18, LabelHue, $"{sp.X},{sp.Y},{sp.Z}");
                b.AddLabelCropped(X0 + ColSpFacet, y + 1, ColSpRadius - ColSpFacet - 5, 18, LabelHue, sp.Map);
                b.AddLabel(X0 + ColSpRadius, y + 1, LabelHue, $"{sp.Radius}");
                shown++;
            }

            total++;
        }

        var pages = Math.Max(1, (total + Rows - 1) / Rows);
        b.AddLabel(X0 + 150, Height - 38, GreenHue, $"{total} of {all.Count} spawn points, page {_state.SpawnsPage + 1} of {pages}");
        PageArrows(ref b, _state.SpawnsPage, first + Rows < total, SpPrev, SpNext);
    }

    private void FacetPicker(ref DynamicGumpBuilder b, int y)
    {
        b.AddGroup(3);
        var x = X0;
        var maps = Map.AllMaps;

        for (var i = 0; i < maps.Count; i++)
        {
            var map = maps[i];

            if (map == null || map == Map.Internal)
            {
                continue;
            }

            if (x > X0 + ContentWidth - 90)
            {
                x = X0;
                y += 22;
            }

            b.AddRadio(x, y, 208, 209, map.Name.Equals(_state.Facet, StringComparison.OrdinalIgnoreCase), FacetRadio + i);
            b.AddLabel(x + 22, y, LabelHue, map.Name);
            x += 100;
        }
    }

    private static string _buildAllLabel;

    /// <summary>"Build all: Felucca, Trammel": the facets [BotRoads build with no facet builds (shardfolk.facets).</summary>
    private static string BuildAllLabel => _buildAllLabel ??= $"Build all: {string.Join(", ", BotConfig.Facets)}";

    private void BuildRoads(ref DynamicGumpBuilder b, bool admin)
    {
        b.AddLabel(X0, 150, LabelHue, $"Road graph: {(BotConfig.RoadGraph ? "on" : "off (roadGraph false)")}");

        Button(ref b, X0, 172, RoadsInfo, "Info");
        Button(ref b, X0 + 130, 172, RoadsRoute, "Route to a target");
        Button(ref b, X0 + 300, 172, RoadsTile, "Tile under me");

        var y = 205;

        // The last finished build, one line per facet; failed or skipped ones in red with the reason.
        var summary = BotRoadsBuild.LastSummary;

        if (summary.Length > 0 && BotRoadsBuild.Status == null)
        {
            b.AddLabel(X0, y, GreenHue, $"Last build, finished {BotRoadsBuild.LastSummaryAt:HH:mm:ss}:");
            y += 20;

            foreach (var (failed, text) in summary)
            {
                b.AddLabelCropped(X0 + 10, y, ContentWidth - 10, 18, failed ? RedHue : LabelHue, text);
                y += 18;
            }

            y += 8;
        }

        if (!admin)
        {
            return;
        }

        b.AddLabel(X0, y, GreenHue, "Build a road graph (Administrator). Press Build next to a facet:");
        Label(ref b, X0, y + 20, "it makes or replaces that facet's graph; progress shows at the top.");
        y += 45;

        Button(ref b, X0, y, RoadsBuildAll, BuildAllLabel);
        y += 26;

        // Two columns, so a long summary above still leaves room.
        var maps = Map.AllMaps;
        var column = 0;

        for (var i = 0; i < maps.Count; i++)
        {
            var map = maps[i];

            if (map == null || map == Map.Internal)
            {
                continue;
            }

            var x = X0 + column * 200;
            b.AddButton(x, y, 4005, 4007, RoadsBuildBase + i);
            b.AddLabel(x + 33, y + 2, LabelHue, $"Build {map.Name}");

            if (++column == 2)
            {
                column = 0;
                y += 26;
            }
        }
    }

    /// <summary>
    /// The report for the STATS box. Lines with one of the texts of shardfolk.statsHighlight are yellow, and come
    /// first once more under "To check:".
    /// </summary>
    internal static string StatsHtml(List<string> lines)
    {
        using var sb = ValueStringBuilder.Create(2048);
        var any = false;

        foreach (var line in lines)
        {
            if (!BotReply.IsHighlighted(line))
            {
                continue;
            }

            if (!any)
            {
                sb.Append("To check:<BR>");
                any = true;
            }

            sb.Append(HighlightHtml(line));
        }

        if (any)
        {
            sb.Append("<BR>");
        }

        foreach (var line in lines)
        {
            if (any && BotReply.IsHighlighted(line))
            {
                sb.Append(HighlightHtml(line));
            }
            else
            {
                sb.Append(PlainHtml(line));
                sb.Append("<BR>");
            }
        }

        return sb.ToString();
    }

    private static string HighlightHtml(string line) => $"<BASEFONT COLOR=#FFFF00>{PlainHtml(line)}<BASEFONT COLOR=#FFFFFF><BR>";

    // '<' and '>' would start HTML tags.
    private static string PlainHtml(string line) => line.Replace('<', '(').Replace('>', ')');

    private void BuildStats(ref DynamicGumpBuilder b, bool admin)
    {
        b.AddHtml(X0, 150, ContentWidth, 200, StatsHtml(BotStats.ReportLines()), "#FFFFFF", scrollbar: true);
        Button(ref b, X0, 358, StatsReset, "Reset stats");

        if (BotConfig.Rumours)
        {
            Button(ref b, X0 + 130, 358, RumoursList, "Rumours");
        }

        if (BotConfig.DevCommands)
        {
            Button(ref b, X0 + 260, 358, ChatTest, "Chat name test");
        }

        Button(ref b, X0, 388, OrphansFind, "Find orphans");

        if (admin)
        {
            Button(ref b, X0 + 130, 388, OrphansDelete, "Delete orphans");
        }

        var orphans = _state.Orphans;

        if (orphans == null)
        {
            return;
        }

        const int orphanRows = 6;
        var pages = Math.Max(1, (orphans.Count + orphanRows - 1) / orphanRows);
        _state.OrphansPage = Math.Clamp(_state.OrphansPage, 0, pages - 1);
        var first = _state.OrphansPage * orphanRows;

        b.AddLabel(X0 + 300, 390, LabelHue, $"{orphans.Count} orphans, page {_state.OrphansPage + 1} of {pages}");

        for (var row = 0; row < orphanRows && first + row < orphans.Count; row++)
        {
            b.AddLabelCropped(X0, 415 + row * 18, ContentWidth, 18, LabelHue, orphans[first + row]);
        }

        if (_state.OrphansPage > 0)
        {
            b.AddButton(X0, Height - 40, 4014, 4016, OrphansPrev);
        }

        if (first + orphanRows < orphans.Count)
        {
            b.AddButton(X0 + ContentWidth - 35, Height - 40, 4005, 4007, OrphansNext);
        }
    }

    // Modules page: the core and at most ModuleRows add-ons, two lines each, above the footer.
    private const int ModuleRows = 7;
    private const int ModuleRowHeight = 44;
    private const int ColInstalled = 155;
    private const int ColState = 255;
    private const int ColSwitch = 395;

    private void BuildModules(ref DynamicGumpBuilder b, bool admin)
    {
        var y = 150;
        ModuleRow(ref b, y, "Shardfolk (core)", true, BotModules.CoreState, BotConfig.Enabled ? GreenHue : RedHue, BotModules.CoreSummary);
        y += ModuleRowHeight;

        var all = BotModules.List();
        var shown = Math.Min(all.Count, ModuleRows);

        for (var row = 0; row < shown; row++)
        {
            var info = all[row];
            var hue = info.Pending != null ? ResultHue : info.Installed && info.Enabled ? GreenHue : LabelHue;
            ModuleRow(ref b, y, info.Name, info.Installed, info.State, hue, info.Summary);

            if (admin && info.HasSwitch)
            {
                _rowModules[row] = (info.Name, !info.Next);
                Button(ref b, X0 + ColSwitch, y, ModuleRowBase + row, info.Next ? "Disable" : "Enable");
            }

            y += ModuleRowHeight;
        }

        if (shown < all.Count)
        {
            b.AddLabel(X0, y, LabelHue, $"and {all.Count - shown} more, see [BotModules");
            y += 20;
        }

        Label(ref b, X0, Height - 43, ModulesNote(BuildSwitches(ref b, y, admin)));
    }

    internal static string ModulesNote(bool switches) =>
        switches
            ? "Saved to modernuo.json. Modules: at the next restart. Switches under them: at once."
            : "Changes are saved to modernuo.json and apply at the next restart.";

    // Add-ons' own switches (IBotAddon.Switches), two to a row under the modules, as many as fit. False if none is shown.
    private bool BuildSwitches(ref DynamicGumpBuilder b, int y, bool admin)
    {
        var top = y;
        const int half = ContentWidth / 2;
        const int bottom = Height - 48;
        var id = 0;

        foreach (var addon in BotAddons.All)
        {
            if (addon.Switches() is not { Rows.Count: > 0 } group || y + 40 > bottom)
            {
                continue;
            }

            b.AddLabelCropped(X0, y, ContentWidth, 18, LabelHue, group.Title);
            y += 20;

            for (var i = 0; i < group.Rows.Count; i++)
            {
                var row = group.Rows[i];
                var x = X0 + i % 2 * half;
                var hue = row.On ? GreenHue : LabelHue;

                if (admin && row.Command != null && id < _rowSwitches.Length)
                {
                    _rowSwitches[id] = row.Command;
                    b.AddButton(x, y, 4005, 4007, SwitchRowBase + id++);
                }

                b.AddLabelCropped(x + 33, y + 2, half - 38, 18, hue, $"{row.Label}: {row.State}");

                if (i % 2 == 0 && i < group.Rows.Count - 1)
                {
                    continue;
                }

                y += 22;

                if (y + 20 > bottom)
                {
                    break;
                }
            }
        }

        return y > top;
    }

    private static void ModuleRow(ref DynamicGumpBuilder b, int y, string name, bool installed, string state, int stateHue, string summary)
    {
        b.AddLabelCropped(X0, y + 2, ColInstalled - 5, 18, LabelHue, name);

        if (installed)
        {
            Label(ref b, X0 + ColInstalled, y + 2, "Installed");
            b.AddLabelCropped(X0 + ColState, y + 2, ContentWidth - ColState, 18, stateHue, state);
        }
        else
        {
            Label(ref b, X0 + ColInstalled, y + 2, state);
        }

        b.AddLabelCropped(X0 + 15, y + 20, ContentWidth - 15, 18, LabelHue, summary);
    }

    private bool ConfirmModule(Mobile from, string name, bool turnOn)
    {
        if (name == null)
        {
            _state.Say(RedHue, "That add-on has no switch.");
            return false;
        }

        BotsConfirmGump.DisplayTo(from, _state, AccessLevel.Administrator, ModuleConfirmText(name, turnOn), ModuleYes(name, turnOn));
        return true;
    }

    internal static string ModuleConfirmText(string name, bool turnOn) =>
        $"Switch {name} {(turnOn ? "on" : "off")}? The choice is saved to modernuo.json (a copy is kept in Backups/Shardfolk first) " +
        "and takes effect after a restart; until then nothing changes.";

    internal static Action<Mobile> ModuleYes(string name, bool turnOn) =>
        m => Command(m, $"BotModules {name} {(turnOn ? "on" : "off")}");

    private void BuildAdmin(ref DynamicGumpBuilder b)
    {
        if (_state.LlmSettings)
        {
            BuildLlmSettings(ref b);
            return;
        }

        Button(ref b, X0, 160, LlmToggle, "LLM");
        Button(ref b, X0, 184, LlmSettingsOpen, "LLM settings");
        var backoff = BotLlm.BackoffSecondsLeft;

        if (!BotConfig.LlmEnabled)
        {
            Label(ref b, X0 + 80, 162, "Status: Off (until restart)");
        }
        else if (backoff > 0)
        {
            b.AddLabel(X0 + 80, 162, RedHue, $"Status: On, but backing off for {backoff} more seconds (canned lines meanwhile)");
        }
        else
        {
            b.AddLabel(X0 + 80, 162, GreenHue, "Status: On (until restart)");
        }

        Button(ref b, X0, 208, RhythmToggle, "Daily rhythm");
        var (online, offline) = BotRhythm.Totals();
        b.AddLabel(
            X0 + 125, 210, BotConfig.DailyRhythm ? GreenHue : LabelHue,
            $"Status: {(BotConfig.DailyRhythm ? "On" : "Off")} (until restart); {online} online, {offline} offline"
        );
        b.AddLabel(X0 + 33, 228, LabelHue, $"shardfolk.dailyRhythm in modernuo.json ({(BotConfig.DailyRhythmSetting ? "on" : "off")}) sets it for good.");

        Button(ref b, X0, 254, FacetDelete, "Delete every bot on my facet");
        b.AddLabel(X0 + 250, 256, LabelHue, $"Your facet: {_owner.Map}");

        Label(ref b, X0, 284, "Facet to retire or reset:");
        FacetPicker(ref b, 306);
        Button(ref b, X0, 358, FacetRetire, "Retire");
        Button(ref b, X0 + 130, 358, FacetResetPreview, "Reset: preview");
        Button(ref b, X0 + 300, 358, FacetReset, "Reset");
        Label(ref b, X0, 390, "Retire: deletes the facet's bots, waypoints and spawn points.");
        Label(ref b, X0, 408, "Reset: rebuilds waypoints and spawn points of a replaced map; bots are kept.");

        BuildUninstallSection(ref b);
    }

    // Uninstall: survey lines (2 summary lines, then at most 2 for house owners) end at y 554,
    // inside the content box (bottom at Height - 10).
    private const int UninstallY = 432;
    private const int UninstallOwnerLines = 2;
    private const int UninstallFacetsShown = 6;

    private void BuildUninstallSection(ref DynamicGumpBuilder b)
    {
        var s = _state;
        b.AddLabel(X0, UninstallY, RedHue, "Uninstall Shardfolk");
        Label(ref b, X0 + 150, UninstallY, "Deletes every bot, before the module is removed.");

        var y = UninstallY + 22;
        Button(ref b, X0, y, UninstallSurvey, "Survey");
        b.AddCheckbox(X0 + 105, y + 2, 210, 211, s.UninstallHouses, UninstallHousesBox);
        Label(ref b, X0 + 130, y + 2, "Also delete bots that own houses");
        _drawnUninstallBox = true;

        if (s.UninstallSurvey == null)
        {
            return;
        }

        b.AddButton(X0 + 380, y, 4005, 4007, UninstallStart);
        b.AddLabel(X0 + 413, y + 2, RedHue, "Uninstall");

        y += 28;

        foreach (var line in s.UninstallSurvey)
        {
            b.AddLabelCropped(X0, y, ContentWidth, 18, LabelHue, line);
            y += 18;
        }
    }

    /// <summary>
    /// The [Bots panel's Survey: refused (and says why) like [BotUninstall, else keeps the lines
    /// to show and counts as the report Uninstall must follow within 2 minutes.
    /// </summary>
    internal static bool SurveyUninstall(Mobile from, BotsPanelState s)
    {
        if (BotUninstall.WhyRefused() is { } refusal)
        {
            s.UninstallSurvey = null;
            s.Say(RedHue, refusal);
            return false;
        }

        var survey = BotUninstall.Look();
        s.UninstallSurvey = UninstallLines(survey);
        s.UninstallCounts =
            $"{survey.Bots} bots, {survey.Orphans.Count} orphan bodies, {survey.Markers} road markers and {survey.HouseOwners.Count} bots that own a house";
        BotUninstall.NoteReport(from);
        s.Say(LabelHue, $"Survey: {s.UninstallCounts}. Press Uninstall within 2 minutes, or survey again.");
        return true;
    }

    /// <summary>The survey as panel lines, long lists cut short with "and N more, see [BotUninstall".</summary>
    internal static List<string> UninstallLines(BotUninstall.Survey survey)
    {
        var facets = new List<string>(UninstallFacetsShown + 1);

        foreach (var (facet, count) in survey.BotsPerFacet)
        {
            if (facets.Count == UninstallFacetsShown)
            {
                facets.Add($"and {survey.BotsPerFacet.Count - UninstallFacetsShown} more facets, see [BotUninstall");
                break;
            }

            facets.Add($"{facet} {count}");
        }

        var owners = survey.HouseOwners;
        var lines = new List<string>(2 + UninstallOwnerLines)
        {
            facets.Count > 0 ? $"{survey.Bots} bots: {string.Join(", ", facets)}" : "0 bots",
            $"{survey.Orphans.Count} orphan bodies, {survey.Markers} road markers, {owners.Count} bots that own a house{(owners.Count > 0 ? ":" : "")}"
        };

        // All owners if they fit, else one fewer and a line saying how many more.
        var shown = owners.Count <= UninstallOwnerLines ? owners.Count : UninstallOwnerLines - 1;

        for (var i = 0; i < shown; i++)
        {
            lines.Add($"  {BotUninstall.Describe(owners[i])}");
        }

        if (shown < owners.Count)
        {
            lines.Add($"  and {owners.Count - shown} more, see [BotUninstall");
        }

        return lines;
    }

    private bool ConfirmUninstall(Mobile from)
    {
        var s = _state;

        if (BotUninstall.WhyRefused() is { } refusal)
        {
            s.UninstallSurvey = null;
            s.Say(RedHue, refusal);
            return false;
        }

        if (s.UninstallSurvey == null)
        {
            s.Say(RedHue, "Press Survey first.");
            return false;
        }

        BotsConfirmGump.DisplayTo(
            from, s, AccessLevel.Administrator, UninstallConfirmText(s.UninstallCounts, s.UninstallHouses), UninstallYes(s, s.UninstallHouses),
            UninstallConfirmHeight
        );

        return true;
    }

    private const int UninstallConfirmHeight = 270;

    internal static string UninstallConfirmText(string counts, bool houses) =>
        $"Uninstall Shardfolk? The survey found {counts}. This deletes every bot, orphan body and road marker" +
        (houses
            ? ", bots that own a house too (their houses are left without an owner)"
            : "; bots that own a house are kept and stand still") +
        ", turns shardfolk.enabled off in modernuo.json (a copy is kept in Backups/Shardfolk first) and saves the world. " +
        "No bots can be made again until a restart with Shardfolk enabled. Then stop the server and follow docs/install.md, \"Uninstall\".";

    /// <summary>The confirm gump's Yes: the same path as [BotUninstall confirm [houses]. A refusal (the survey is over 2 minutes old) hides Uninstall until the next survey.</summary>
    internal static Action<Mobile> UninstallYes(BotsPanelState s, bool houses) =>
        m =>
        {
            if (BotUninstall.Confirm(m, houses) == null)
            {
                s.UninstallSurvey = null;
            }
        };

    // After [BotUninstall confirm: the only thing the panel shows until restart.
    private static void BuildUninstalled(ref DynamicGumpBuilder b)
    {
        b.AddLabel(X0, 160, RedHue, "Shardfolk is uninstalled");
        b.AddHtml(
            X0, 190, ContentWidth, 300,
            "Every bot, orphan body and road marker was deleted (bots that own a house were kept unless you chose to " +
            "delete them), shardfolk.enabled is off in modernuo.json and the world was saved. No bots are created until " +
            "a restart.<BR><BR>Next:<BR>1. Stop the server.<BR>2. Reverse the patches you applied.<BR>3. Remove the module, and " +
            "anything your shard added for it.<BR>4. Rebuild and start the server.<BR><BR>See docs/install.md, " +
            "\"Uninstall\", for the commands.",
            "#FFFFFF"
        );
    }

    // The LLM connection settings: Owners edit them, Administrators only see them (key masked).
    private void BuildLlmSettings(ref DynamicGumpBuilder b)
    {
        var s = _state;
        var owner = _owner.AccessLevel >= AccessLevel.Owner;
        _drawnLlmEdit = owner;

        BackButton(ref b, LlmBack, "Back");
        b.AddLabel(X0, 162, GreenHue, owner ? "LLM settings (you can edit them)" : "LLM settings (read-only: changing them needs Owner)");

        var rows = new[] { "Base URL", "Model", "API key", "Max tokens", "Timeout (s)", "Max concurrent" };
        var y = 195;

        if (owner)
        {
            b.AddCheckbox(X0, y, 210, 211, s.LlmOn, LlmEnabledBox);
            Label(ref b, X0 + 25, y, "LLM chat enabled");
            y += 28;

            var values = new[] { s.LlmUrl, s.LlmModel, "", s.LlmTokens, s.LlmTimeout, s.LlmConcurrent };
            var widths = new[] { 360, 200, 300, 60, 60, 60 };
            var limits = new[] { BotLlmSettings.MaxUrlLength, BotLlmSettings.MaxModelLength, BotLlmSettings.MaxKeyLength, 5, 4, 3 };

            for (var i = 0; i < rows.Length; i++)
            {
                Label(ref b, X0, y + 1, rows[i]);
                TextField(ref b, X0 + 115, y, widths[i], LlmUrlEntry + i, values[i], limits[i]);

                if (i == 2)
                {
                    b.AddLabelCropped(
                        X0 + 425, y + 1, ContentWidth - 425, 18, LabelHue,
                        $"{BotLlmSettings.MaskKey(BotConfig.LlmApiKey)}"
                    );
                }

                y += 28;
            }

            Label(ref b, X0, y, "Key: empty keeps it, - clears it; stored in plain text in modernuo.json.");
            y += 26;
            Button(ref b, X0, y, LlmSave, "Save");

            // The note sits next to Save on two lines: one is wider than the column.
            var cut = BotLlmSettings.SaveNote.IndexOf("; ", StringComparison.Ordinal);
            b.AddLabel(X0 + 90, y - 6, LabelHue, BotLlmSettings.SaveNote.AsSpan(0, cut + 1));
            b.AddLabel(X0 + 90, y + 12, LabelHue, BotLlmSettings.SaveNote.AsSpan(cut + 2));
            y += 34;
        }
        else
        {
            var c = BotLlmSettings.Current;
            var values = new[]
            {
                c.BaseUrl, c.Model, BotLlmSettings.MaskKey(c.ApiKey), $"{c.MaxTokens}", $"{c.TimeoutSeconds}", $"{c.MaxConcurrent}"
            };

            b.AddLabel(X0, y, LabelHue, $"LLM chat enabled: {(c.Enabled ? "yes" : "no")}");
            y += 24;

            for (var i = 0; i < rows.Length; i++)
            {
                Label(ref b, X0, y, rows[i]);
                b.AddLabelCropped(X0 + 115, y, ContentWidth - 115, 18, LabelHue, values[i]);
                y += 24;
            }

            y += 10;
        }

        Button(ref b, X0, y, LlmTest, "Test");
        Label(ref b, X0 + 90, y + 2, BotLlm.Testing ? "Testing..." : "One tiny request on the values above, before saving; nothing is saved.");
    }

    // ---- Response -----------------------------------------------------------------

    public override void OnResponse(NetState sender, in RelayInfo info)
    {
        var from = sender.Mobile;

        if (from != _owner || !Allowed(from) || info.ButtonID == 0)
        {
            return;
        }

        ReadInputs(info);

        if (Act(from, info.ButtonID))
        {
            DisplayTo(from, _state);
        }
    }

    private void ReadInputs(in RelayInfo info)
    {
        // A text box that was not drawn keeps its value (Entry), but a checkbox or radio that was not
        // drawn reads as off: read those only from the page and tab this gump showed, never under the help.
        if (_drawnHelp)
        {
            return;
        }

        var s = _state;

        switch (_drawnPage)
        {
            case BotsPanelPage.Bots:
                {
                    s.FilterName = Entry(info, FilterNameEntry, s.FilterName);
                    s.FilterJob = Entry(info, FilterJobEntry, s.FilterJob);
                    s.FilterFacet = Entry(info, FilterFacetEntry, s.FilterFacet);
                    s.Name = Entry(info, NameEntry, s.Name);
                    s.Count = Entry(info, CountEntry, s.Count);
                    s.Radius = Entry(info, RadiusEntry, s.Radius);
                    s.Range = Entry(info, RangeEntry, s.Range);

                    if (_drawnBotsTab != BotsPanelTab.Create)
                    {
                        break;
                    }

                    s.Here = info.IsSwitched(HereBox);

                    var jobs = BotPopulator.JobList;

                    for (var i = 0; i < jobs.Length; i++)
                    {
                        if (info.IsSwitched(JobRadio + i))
                        {
                            s.Job = jobs[i];
                        }
                    }

                    if (info.IsSwitched(SpecRadio))
                    {
                        s.Speciality = "";
                    }

                    for (var i = 0; i < BotCrafting.Specs.Length; i++)
                    {
                        if (info.IsSwitched(SpecRadio + 1 + i))
                        {
                            s.Speciality = BotCrafting.Specs[i].Name;
                        }
                    }

                    break;
                }
            case BotsPanelPage.Waypoints:
                {
                    s.Label = Entry(info, LabelEntry, s.Label);
                    s.SpawnRadius = Entry(info, SpawnRadiusEntry, s.SpawnRadius);
                    s.TownRadius = Entry(info, TownRadiusEntry, s.TownRadius);
                    s.WpFilterKind = Entry(info, WpFilterKindEntry, s.WpFilterKind);
                    s.WpFilterFacet = Entry(info, WpFilterFacetEntry, s.WpFilterFacet);

                    if (_drawnSpawns)
                    {
                        break;
                    }

                    s.ThisFacet = info.IsSwitched(ThisFacetBox);

                    var kinds = BotWaypoints.Kinds;

                    for (var i = 0; i < kinds.Length; i++)
                    {
                        if (info.IsSwitched(KindRadio + i))
                        {
                            s.Kind = kinds[i];
                        }
                    }

                    break;
                }
            case BotsPanelPage.Admin when s.LlmSettings:
                {
                    if (_drawnLlmEdit)
                    {
                        s.LlmOn = info.IsSwitched(LlmEnabledBox);
                        s.LlmUrl = Entry(info, LlmUrlEntry, s.LlmUrl);
                        s.LlmModel = Entry(info, LlmUrlEntry + 1, s.LlmModel);
                        s.LlmKey = Entry(info, LlmUrlEntry + 2, "");
                        s.LlmTokens = Entry(info, LlmUrlEntry + 3, s.LlmTokens);
                        s.LlmTimeout = Entry(info, LlmUrlEntry + 4, s.LlmTimeout);
                        s.LlmConcurrent = Entry(info, LlmUrlEntry + 5, s.LlmConcurrent);
                    }

                    break;
                }
            case BotsPanelPage.Admin:
                {
                    if (_drawnUninstallBox)
                    {
                        s.UninstallHouses = info.IsSwitched(UninstallHousesBox);
                    }

                    var maps = Map.AllMaps;

                    for (var i = 0; i < maps.Count; i++)
                    {
                        if (info.IsSwitched(FacetRadio + i) && maps[i] != null && maps[i] != Map.Internal)
                        {
                            s.Facet = maps[i].Name;
                        }
                    }

                    break;
                }
        }
    }

    private static string Entry(in RelayInfo info, int id, string old) => info.GetTextEntry(id)?.Trim() ?? old;

    /// <summary>Runs the button; false if something else (a target cursor, a confirm gump) reopens the panel.</summary>
    private bool Act(Mobile from, int id)
    {
        var s = _state;
        var admin = from.AccessLevel >= AccessLevel.Administrator;

        // Uninstalled: the panel only shows that, and a button from a panel drawn before does nothing.
        if (BotManager.Uninstalled)
        {
            return true;
        }

        if (id >= NavBase && id <= NavBase + (int)BotsPanelPage.Admin)
        {
            var page = (BotsPanelPage)(id - NavBase);

            if (page == BotsPanelPage.Admin && !admin)
            {
                s.Say(RedHue, "The Admin page needs Administrator access.");
                return true;
            }

            s.Page = page;
            s.Help = false;
            s.Result = new List<(int, string)>();
            s.ResultTotal = 0;
            return true;
        }

        if (id == HelpToggle)
        {
            s.Help = !s.Help;
            return true;
        }

        if (id >= BotRowBase && id < BotRowBase + BotRows * 4)
        {
            var row = (id - BotRowBase) / 4;
            var serial = _rowSerials[row];

            switch ((id - BotRowBase) % 4)
            {
                case 0:
                    {
                        s.BotSerial = serial;
                        s.Page = BotsPanelPage.Bot;
                        return true;
                    }
                case 1:
                    {
                        GoTo(from, serial);
                        return true;
                    }
                case 2:
                    {
                        Watch(from, serial);
                        return true;
                    }
                default:
                    {
                        return !ConfirmDelete(from, serial);
                    }
            }
        }

        if (id >= WpRowBase && id < WpRowBase + Rows)
        {
            return !ConfirmRemoveWaypoint(from, _rowWaypoints[id - WpRowBase]);
        }

        if (id >= WpGoBase && id < WpGoBase + Rows)
        {
            if (_rowWaypoints[id - WpGoBase] is { } wp)
            {
                GoToPlace(from, wp.Map, wp.Location, $"waypoint {wp.Kind} '{wp.Label}'");
            }

            return true;
        }

        if (id >= SpGoBase && id < SpGoBase + Rows)
        {
            if (_rowSpawns[id - SpGoBase] is { } sp)
            {
                GoToPlace(from, sp.Map, new Point3D(sp.X, sp.Y, sp.Z), $"spawn point '{sp.Label}'");
            }

            return true;
        }

        if (id >= SpRemoveBase && id < SpRemoveBase + Rows)
        {
            return !ConfirmRemoveSpawn(from, _rowSpawns[id - SpRemoveBase]);
        }

        if (id >= ModuleRowBase && id < ModuleRowBase + ModuleRows)
        {
            if (!admin)
            {
                s.Say(RedHue, "Switching an add-on needs Administrator access.");
                return true;
            }

            var (name, turnOn) = _rowModules[id - ModuleRowBase];
            return !ConfirmModule(from, name, turnOn);
        }

        if (id >= SwitchRowBase && id < SwitchRowBase + _rowSwitches.Length)
        {
            if (!admin)
            {
                s.Say(RedHue, "That switch needs Administrator access.");
            }
            else if (_rowSwitches[id - SwitchRowBase] is { } command)
            {
                Run(from, command);
            }

            return true;
        }

        if (id >= RoadsBuildBase && id < RoadsBuildBase + Map.AllMaps.Count)
        {
            if (!admin)
            {
                s.Say(RedHue, "Building a road graph needs Administrator access.");
                return true;
            }

            if (Map.AllMaps[id - RoadsBuildBase] is { } map && map != Map.Internal)
            {
                StartRoadBuild(from, $"BotRoads build {map.Name}");
            }

            return true;
        }

        switch (id)
        {
            case Refresh:
                {
                    return true;
                }
            case FilterApply:
                {
                    s.BotsPage = 0;
                    return true;
                }
            case FilterClear:
                {
                    s.FilterName = s.FilterJob = s.FilterFacet = "";
                    s.BotsPage = 0;
                    return true;
                }
            case BotsPrev:
                {
                    s.BotsPage = Math.Max(0, s.BotsPage - 1);
                    return true;
                }
            case BotsNext:
                {
                    s.BotsPage++;
                    return true;
                }
            case Create:
                {
                    if (TryBotName(s.Name, out var name))
                    {
                        var spec = s.Job.Equals("crafter", StringComparison.OrdinalIgnoreCase) && s.Speciality.Length > 0 ? " " + s.Speciality : "";
                        Run(from, $"BotCreate \"{name}\" {s.Job}{spec}");
                        ClearBotBoxes();
                    }

                    return true;
                }
            case Populate:
                {
                    if (!TryNumber(s.Count, "count", false, out var count))
                    {
                        return true;
                    }

                    if (count < 1)
                    {
                        s.Say(RedHue, "The count must be 1 or more.");
                        return true;
                    }

                    if (!s.Here)
                    {
                        Run(from, $"BotPopulate {count}");
                        ClearBotBoxes();
                    }
                    else if (TryNumber(s.Radius, "radius", true, out var radius))
                    {
                        Run(from, radius == int.MinValue ? $"BotPopulate {count} here" : $"BotPopulate {count} here {radius}");
                        ClearBotBoxes();
                    }

                    return true;
                }
            case Unstick:
                {
                    if (RunWithOptionalNumber(from, "BotUnstick", s.Range, "range"))
                    {
                        ClearBotBoxes();
                    }

                    return true;
                }
            case TargetBot:
                {
                    from.SendMessage("Target a bot.");
                    from.Target = new BotsPanelTarget(s);
                    return false;
                }
            case BotGo:
                {
                    GoTo(from, s.BotSerial);
                    return true;
                }
            case BotWatch:
                {
                    Watch(from, s.BotSerial);
                    return true;
                }
            case BotShowLog:
                {
                    Run(from, "BotWatch");
                    return true;
                }
            case BotWatchOff:
                {
                    Run(from, "BotWatch off");
                    return true;
                }
            case BotDelete:
                {
                    return !ConfirmDelete(from, s.BotSerial);
                }
            case BotRumoursOf:
                {
                    if (BrainOf(s.BotSerial) is { } knower)
                    {
                        // On this exact bot: names can repeat.
                        s.SetResult(BotReply.Capture(from, () => BotRumourCommands.Show(from, knower)));
                    }

                    return true;
                }
            case RumoursList:
                {
                    Run(from, "BotRumours");
                    return true;
                }
            case BotRedress:
                {
                    if (BrainOf(s.BotSerial) is { } redressed)
                    {
                        // On this exact bot: names can repeat.
                        s.SetResult(BotReply.Capture(from, () => BotOutfits.RedressNow(from, redressed)));
                    }
                    else
                    {
                        s.Say(RedHue, "That bot is no longer running.");
                    }

                    return true;
                }
            case BotBack:
                {
                    s.Page = BotsPanelPage.Bots;
                    s.BotsTab = BotsPanelTab.Inspect;
                    return true;
                }
            case BotsTabCreate:
                {
                    s.BotsTab = BotsPanelTab.Create;
                    return true;
                }
            case BotsTabInspect:
                {
                    s.BotsTab = BotsPanelTab.Inspect;
                    return true;
                }
            case WpPrev:
                {
                    s.WaypointsPage = Math.Max(0, s.WaypointsPage - 1);
                    return true;
                }
            case WpNext:
                {
                    s.WaypointsPage++;
                    return true;
                }
            case WpAdd:
                {
                    AddWaypoint(from);
                    return true;
                }
            case WpClear:
                {
                    return !ConfirmClearKind(from);
                }
            case WpCheck:
                {
                    Run(from, "BotCheckWaypoints");
                    return true;
                }
            case WpFix:
                {
                    return !ConfirmFix(from);
                }
            case SpawnAdd:
                {
                    RunWithOptionalNumber(from, "BotAddSpawn", s.SpawnRadius, "spawn radius");
                    return true;
                }
            case SpawnTowns:
                {
                    RunWithOptionalNumber(from, "BotAddTownSpawns", s.TownRadius, "town radius");
                    return true;
                }
            case WpAuto when admin:
                {
                    Run(from, "BotAutoWaypoints");
                    return true;
                }
            case RoadsInfo:
                {
                    Run(from, "BotRoads info");
                    return true;
                }
            case RoadsRoute:
                {
                    Run(from, "BotRoads route");
                    return true;
                }
            case RoadsTile:
                {
                    Run(from, "BotRoads tile");
                    return true;
                }
            case RoadsBuildAll when admin:
                {
                    StartRoadBuild(from, "BotRoads build");
                    return true;
                }
            case WpFilterApply:
                {
                    s.WaypointsPage = s.SpawnsPage = 0;
                    return true;
                }
            case WpFilterClear:
                {
                    s.WpFilterKind = s.WpFilterFacet = "";
                    s.WaypointsPage = s.SpawnsPage = 0;
                    return true;
                }
            case ShowWaypointList:
                {
                    s.ShowSpawns = false;
                    return true;
                }
            case ShowSpawnList:
                {
                    s.ShowSpawns = true;
                    return true;
                }
            case SpPrev:
                {
                    s.SpawnsPage = Math.Max(0, s.SpawnsPage - 1);
                    return true;
                }
            case SpNext:
                {
                    s.SpawnsPage++;
                    return true;
                }
            case StatsReset:
                {
                    BotsConfirmGump.DisplayTo(
                        from, s, AccessLevel.GameMaster,
                        "Clear every Shardfolk stats counter, both the last 60 minutes and since start-up?",
                        m => Command(m, "BotStats reset")
                    );
                    return false;
                }
            case OrphansFind:
                {
                    var found = BotOrphans.FindAll();
                    s.Orphans = new List<string>(found.Count);

                    foreach (var m in found)
                    {
                        s.Orphans.Add(BotOrphans.Describe(m));
                    }

                    s.OrphansPage = 0;
                    s.Say(found.Count > 0 ? RedHue : GreenHue, $"{found.Count} orphan bot bodies.");
                    return true;
                }
            case OrphansDelete when admin:
                {
                    return !ConfirmDeleteOrphans(from);
                }
            case OrphansPrev:
                {
                    s.OrphansPage = Math.Max(0, s.OrphansPage - 1);
                    return true;
                }
            case OrphansNext:
                {
                    s.OrphansPage++;
                    return true;
                }
            case ChatTest when BotConfig.DevCommands:
                {
                    Run(from, "BotChatTest");
                    return true;
                }
            case LlmSettingsOpen when admin:
                {
                    var c = BotLlmSettings.Current;
                    s.LlmSettings = true;
                    s.LlmOn = c.Enabled;
                    s.LlmUrl = c.BaseUrl;
                    s.LlmModel = c.Model;
                    s.LlmKey = "";
                    s.LlmTokens = $"{c.MaxTokens}";
                    s.LlmTimeout = $"{c.TimeoutSeconds}";
                    s.LlmConcurrent = $"{c.MaxConcurrent}";
                    return true;
                }
            case LlmBack:
                {
                    s.LlmSettings = false;
                    s.LlmKey = "";
                    return true;
                }
            case LlmSave when admin:
                {
                    var key = s.LlmKey;
                    s.LlmKey = "";

                    if (from.AccessLevel < AccessLevel.Owner)
                    {
                        s.Say(RedHue, "Only an Owner can change the LLM settings.");
                        return true;
                    }

                    var refused = BotLlmSettings.TryParse(
                        s.LlmOn, s.LlmUrl, s.LlmModel, key, s.LlmTokens, s.LlmTimeout, s.LlmConcurrent,
                        BotConfig.LlmApiKey, out var next
                    );

                    if (refused != null)
                    {
                        s.Say(RedHue, $"Not saved: {refused}");
                        return true;
                    }

                    var (ok, message, backup) = BotLlmSettings.Save(from, next);
                    s.Say(ok ? GreenHue : RedHue, message);
                    from.SendMessage(ok ? 0x40 : 0x22, message);

                    if (backup != null)
                    {
                        s.Result.Add((GreenHue, $"Backup: {backup}"));
                        s.ResultTotal = s.Result.Count;
                        from.SendMessage(0x40, $"Backup of modernuo.json: {backup}");
                    }

                    if (ok)
                    {
                        s.LlmUrl = BotConfig.LlmBaseUrl;
                    }

                    return true;
                }
            case LlmTest when admin:
                {
                    // An Owner tests what the form holds, before saving; others test the saved settings.
                    LlmSettings form = null;
                    var testKey = s.LlmKey;
                    s.LlmKey = "";

                    if (from.AccessLevel >= AccessLevel.Owner && s.LlmSettings)
                    {
                        var refused = BotLlmSettings.TryParse(
                            s.LlmOn, s.LlmUrl, s.LlmModel, testKey, s.LlmTokens, s.LlmTimeout, s.LlmConcurrent,
                            BotConfig.LlmApiKey, out form
                        );

                        if (refused != null)
                        {
                            s.Say(RedHue, $"Not tested: {refused}");
                            return true;
                        }
                    }

                    var testUrl = form?.BaseUrl ?? BotConfig.LlmBaseUrl;
                    var started = BotLlm.Test(form, (ok, text) =>
                    {
                        s.Say(ok ? GreenHue : RedHue, $"LLM test of {testUrl}: {text} (nothing saved)");
                        from.SendMessage(ok ? 0x40 : 0x22, $"LLM test of {testUrl}: {text} (nothing saved)");

                        // Only redraw a panel still open on the LLM settings: never pop it up.
                        if (s.Page == BotsPanelPage.Admin && s.LlmSettings && !s.Help && from.HasGump<BotsPanel>())
                        {
                            DisplayTo(from, s);
                        }
                    });

                    if (started)
                    {
                        s.Say(LabelHue, $"LLM test: asking {testUrl} ...");
                    }
                    else
                    {
                        s.Say(LabelHue, "LLM test: one is already running.");
                    }
                    return true;
                }
            case LlmToggle when admin:
                {
                    Run(from, BotConfig.LlmEnabled ? "BotLlm off" : "BotLlm on");
                    return true;
                }
            case RhythmToggle when admin:
                {
                    Run(from, BotConfig.DailyRhythm ? "BotRhythm off" : "BotRhythm on");
                    return true;
                }
            case FacetDelete when admin:
                {
                    return !ConfirmDeleteFacet(from);
                }
            case FacetRetire when admin:
                {
                    return !ConfirmRetire(from);
                }
            case FacetResetPreview when admin:
                {
                    if (HasFacet())
                    {
                        Run(from, $"BotResetFacet {s.Facet}");
                    }

                    return true;
                }
            case FacetReset when admin:
                {
                    return !ConfirmReset(from);
                }
            case UninstallSurvey when admin:
                {
                    SurveyUninstall(from, s);
                    return true;
                }
            case UninstallStart when admin:
                {
                    return !ConfirmUninstall(from);
                }
            case RedressAll:
                {
                    return !ConfirmRedressAll(from);
                }
            default:
                {
                    s.Say(RedHue, "That button is not available to you.");
                    return true;
                }
        }
    }

    // ---- Actions ------------------------------------------------------------------

    private void Run(Mobile from, string line) => Run(from, _state, line);

    /// <summary>Runs a command as if <paramref name="from"/> typed it. Inside a capture (a confirm gump's Yes).</summary>
    internal static void Command(Mobile from, string line) => CommandSystem.Handle(from, $"{CommandSystem.Prefix}{line}");

    /// <summary>Runs a command as if <paramref name="from"/> typed it, keeping its replies for the panel.</summary>
    internal static void Run(Mobile from, BotsPanelState s, string line)
    {
        s.SetResult(BotReply.Capture(from, () => CommandSystem.Handle(from, $"{CommandSystem.Prefix}{line}")));

        if (s.ResultTotal == 0)
        {
            s.Say(LabelHue, $"[{line}: done (see your journal).");
        }
    }

    /// <summary>Runs the command with the number if one was typed; false (and says why) if it is not a number.</summary>
    private bool RunWithOptionalNumber(Mobile from, string command, string text, string what)
    {
        if (!TryNumber(text, what, true, out var n))
        {
            return false;
        }

        Run(from, n == int.MinValue ? command : $"{command} {n}");
        return true;
    }

    /// <summary>After a Bots page command ran: empty the boxes, so the next press does not repeat it by accident.</summary>
    private void ClearBotBoxes()
    {
        _state.Name = _state.Count = _state.Radius = _state.Range = "";
        _state.Here = false;
    }

    /// <summary>
    /// The New bot box: blank means a made-up name ("random"); otherwise a first and a last name,
    /// checked as [BotCreate checks it (in use by a bot or player character, digits, job last name).
    /// </summary>
    private bool TryBotName(string text, out string name)
    {
        name = text.Trim();

        if (name.Length == 0)
        {
            name = "random";
            return true;
        }

        if (name.Contains('"'))
        {
            _state.Say(RedHue, "The bot name must be without quotes.");
            return false;
        }

        var problem = BotNames.CheckNewName(name, BotNames.PlayerCharacterNames());

        if (problem != BotNames.NameProblem.None)
        {
            _state.Say(RedHue, BotNames.Explain(problem, name));
            return false;
        }

        return true;
    }

    /// <summary>A one-word argument, as the commands read one: no spaces (they would split it) and no quotes.</summary>
    private bool TryWord(string text, string what, out string word)
    {
        word = text.Trim();

        if (word.Length == 0)
        {
            _state.Say(RedHue, $"Enter a {what}.");
            return false;
        }

        foreach (var c in word)
        {
            if (char.IsWhiteSpace(c) || c == '"')
            {
                _state.Say(RedHue, $"The {what} must be one word, without quotes.");
                return false;
            }
        }

        return true;
    }

    /// <summary>A whole number; an empty optional box gives int.MinValue (leave the argument out).</summary>
    private bool TryNumber(string text, string what, bool optional, out int value)
    {
        value = int.MinValue;

        if (text.Length == 0)
        {
            if (optional)
            {
                return true;
            }

            _state.Say(RedHue, $"Enter a {what}.");
            return false;
        }

        if (int.TryParse(text, out value))
        {
            return true;
        }

        value = int.MinValue;
        _state.Say(RedHue, $"The {what} must be a whole number.");
        return false;
    }

    private bool HasFacet()
    {
        if (_state.Facet.Length > 0)
        {
            return true;
        }

        _state.Say(RedHue, "Pick a facet first.");
        return false;
    }

    private void AddWaypoint(Mobile from)
    {
        var s = _state;
        var label = "";

        if (s.Label.Length > 0 && !TryWord(s.Label, "label", out label))
        {
            return;
        }

        // The command reads "this" only as the third word, so it needs a label before it.
        if (s.ThisFacet && label.Length == 0)
        {
            s.Say(RedHue, "Enter a label to add a waypoint for this facet only.");
            return;
        }

        if (label.Length == 0)
        {
            Run(from, $"BotAddWaypoint {s.Kind}");
        }
        else if (s.ThisFacet)
        {
            Run(from, $"BotAddWaypoint {s.Kind} {label} this");
        }
        else
        {
            Run(from, $"BotAddWaypoint {s.Kind} {label}");
        }
    }

    private static BotBrain BrainOf(uint serial) => BotManager.GetBrain(World.FindMobile((Serial)serial));

    private void GoTo(Mobile from, uint serial)
    {
        if (BrainOf(serial)?.Body is not { } body)
        {
            _state.Say(RedHue, "That bot is no longer running.");
            return;
        }

        Run(from, $"Go {body.Serial}");
        _state.Say(LabelHue, $"Went to {body.Name} at {body.Location} on {body.Map}.");
    }

    /// <summary>
    /// Goes to a waypoint or spawn point. On your facet this is [Go x y z; the command only moves
    /// within your facet, so a place on another one is reached by moving you there directly (logged).
    /// "Both" means your facet if it is Felucca or Trammel, else the first listed facet it applies on.
    /// </summary>
    private void GoToPlace(Mobile from, string stored, Point3D p, string what)
    {
        Map map = null;

        if (from.Map != null && from.Map != Map.Internal && BotConfig.AppliesOn(stored, from.Map.Name))
        {
            map = from.Map;
        }
        else
        {
            foreach (var name in BotConfig.Facets)
            {
                if (BotConfig.AppliesOn(stored, name) && Map.TryParse(name, null, out var m) && m != null && m != Map.Internal)
                {
                    map = m;
                    break;
                }
            }

            if (map == null && Map.TryParse(stored, null, out var named) && named != null && named != Map.Internal)
            {
                map = named;
            }
        }

        if (map == null)
        {
            _state.Say(RedHue, $"No facet to go to for '{stored}'.");
            return;
        }

        if (map == from.Map)
        {
            Run(from, $"Go {p.X} {p.Y} {p.Z}");
        }
        else
        {
            from.MoveToWorld(p, map);
            logger.Information("{Staff} went to {Place} at {Location} on {Map} from the [Bots panel", from.Name, what, p, map);
        }

        _state.Say(LabelHue, $"Went to {what} at {p} on {map}.");
    }

    // ---- Road graph builds ----------------------------------------------------------

    // One build runs at a time (BotRoadsBuild queues facets), so one watcher is enough.
    private static TimerExecutionToken _roadsWatch;
    private static Mobile _roadsWatcher;
    private static BotsPanelState _roadsState;

    /// <summary>Starts a build and, while it runs, refreshes the Roads page with its progress every 3 seconds.</summary>
    private void StartRoadBuild(Mobile from, string line)
    {
        Run(from, line);

        if (BotRoadsBuild.Status == null)
        {
            return;
        }

        _roadsWatch.Cancel();
        _roadsWatcher = from;
        _roadsState = _state;
        Timer.StartTimer(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3), RoadsTick, out _roadsWatch);
    }

    private static void RoadsTick()
    {
        var from = _roadsWatcher;
        var s = _roadsState;
        var status = BotRoadsBuild.Status;

        if (from == null || !Allowed(from))
        {
            StopRoadsWatch();
            return;
        }

        if (status != null)
        {
            s.Say(GreenHue, $"Building road graph: {status}");
        }
        else
        {
            var summary = BotRoadsBuild.LastSummary;
            var failed = 0;

            foreach (var (bad, _) in summary)
            {
                if (bad)
                {
                    failed++;
                }
            }

            s.Say(
                failed > 0 ? RedHue : GreenHue,
                failed > 0
                    ? $"Road graph build finished: {summary.Length} facets, {failed} failed or skipped (listed below)."
                    : $"Road graph build finished: {summary.Length} facets done (listed below)."
            );
            StopRoadsWatch();
        }

        // Only redraw a panel that is open on the Roads page: never pop it up or switch pages.
        if (s.Page == BotsPanelPage.Roads && !s.Help && from.HasGump<BotsPanel>())
        {
            DisplayTo(from, s);
        }
    }

    private static void StopRoadsWatch()
    {
        _roadsWatch.Cancel();
        _roadsWatcher = null;
        _roadsState = null;
    }

    private void Watch(Mobile from, uint serial)
    {
        if (BrainOf(serial) is not { } brain)
        {
            _state.Say(RedHue, "That bot is no longer running.");
            return;
        }

        _state.SetResult(
            BotReply.Capture(
                from,
                () =>
                {
                    BotStats.Watch(brain);
                    BotReply.Send(from, $"Watching {brain.Profile.Name}. Use [BotWatch to see its last 20 decisions, [BotWatch off to stop.");
                }
            )
        );
    }

    // ---- Confirmations (each returns true if the confirm gump is open) ---------------

    private bool ConfirmDelete(Mobile from, uint serial)
    {
        if (BrainOf(serial) is not { } brain)
        {
            _state.Say(RedHue, "That bot is no longer running.");
            return false;
        }

        var p = brain.Profile;
        var s = _state;

        BotsConfirmGump.DisplayTo(
            from, s, AccessLevel.GameMaster,
            $"Delete 1 bot: {p.Name} ({p.Job}), serial {(Serial)serial}, with its body and profile?",
            m =>
            {
                if (BrainOf(serial) is not { } still || still.Profile != p)
                {
                    BotReply.Send(m, 33, "That bot is no longer running; nothing deleted.");
                    return;
                }

                if (BotManager.RefuseWhileReadOnly(m))
                {
                    return;
                }

                BotManager.DeleteBot(serial);
                logger.Information("{Staff} deleted bot {Name} ({Serial}) from the [Bots panel", m.Name, p.Name, (Serial)serial);
                BotReply.Send(m, $"Deleted {p.Name}.");

                if (s.Page == BotsPanelPage.Bot)
                {
                    s.Page = BotsPanelPage.Bots;
                }
            }
        );

        return true;
    }

    private bool ConfirmRemoveWaypoint(Mobile from, Waypoint wp)
    {
        var index = wp == null ? -1 : BotWaypoints.All.IndexOf(wp);

        if (index < 0)
        {
            _state.Say(RedHue, "That waypoint is gone.");
            return false;
        }

        var s = _state;

        BotsConfirmGump.DisplayTo(
            from, s, AccessLevel.GameMaster,
            $"Remove 1 waypoint: {BotWaypoints.Describe(index)}?",
            m =>
            {
                // The list may have changed while the confirm was open: find it again.
                var now = BotWaypoints.All.IndexOf(wp);

                if (now < 0)
                {
                    BotReply.Send(m, 33, "That waypoint is gone; nothing removed.");
                    return;
                }

                Command(m, $"BotRemoveWaypoint {now}");
            }
        );

        return true;
    }

    // No command removes one spawn point; the panel edits the list the way the spawn commands do.
    private bool ConfirmRemoveSpawn(Mobile from, SpawnPoint sp)
    {
        var index = sp == null ? -1 : BotPopulator.SpawnPoints.IndexOf(sp);

        if (index < 0)
        {
            _state.Say(RedHue, "That spawn point is gone.");
            return false;
        }

        BotsConfirmGump.DisplayTo(
            from, _state, AccessLevel.GameMaster,
            $"Remove 1 spawn point: {index}: ({sp.X},{sp.Y},{sp.Z}) {sp.Map}, radius {sp.Radius} '{sp.Label}'?",
            m =>
            {
                if (!BotPopulator.SpawnPoints.Remove(sp))
                {
                    BotReply.Send(m, 33, "That spawn point is gone; nothing removed.");
                    return;
                }

                BotPopulator.SaveSpawnPoints();
                logger.Information(
                    "{Staff} removed spawn point ({X},{Y},{Z}) {Map} from the [Bots panel",
                    m.Name, sp.X, sp.Y, sp.Z, sp.Map
                );
                BotReply.Send(m, $"Removed spawn point ({sp.X},{sp.Y},{sp.Z}) {sp.Map}. {BotPopulator.SpawnPoints.Count} left.");
            }
        );

        return true;
    }

    private bool ConfirmClearKind(Mobile from)
    {
        var s = _state;
        var kind = s.Kind;
        var count = 0;

        foreach (var w in BotWaypoints.All)
        {
            if (w.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase))
            {
                count++;
            }
        }

        if (count == 0)
        {
            s.Say(LabelHue, $"There are no {kind} waypoints.");
            return false;
        }

        BotsConfirmGump.DisplayTo(
            from, s, AccessLevel.GameMaster,
            $"Remove all {count} {kind} waypoints, on every facet?",
            m => Command(m, $"BotClearWaypoints {kind}")
        );

        return true;
    }

    private bool ConfirmFix(Mobile from)
    {
        var s = _state;
        var bad = BotWaypoints.FindUnusable(from).Count;

        if (bad == 0)
        {
            s.Say(GreenHue, $"All {BotWaypoints.All.Count} waypoints are usable.");
            return false;
        }

        BotsConfirmGump.DisplayTo(
            from, s, AccessLevel.GameMaster,
            $"{bad} of {BotWaypoints.All.Count} waypoints fail the check. Remove them, or limit a 'Both' one to the facet where it works?",
            m => Command(m, "BotCheckWaypoints fix")
        );

        return true;
    }

    private bool ConfirmDeleteOrphans(Mobile from)
    {
        var s = _state;
        var orphans = BotOrphans.FindAll();

        if (orphans.Count == 0)
        {
            s.Say(GreenHue, "There are no orphan bot bodies.");
            return false;
        }

        if (BotOrphans.WhyNeverDelete(orphans) is { } never)
        {
            s.Say(RedHue, $"These may not be real orphans and will not be deleted: {never}.");
            return false;
        }

        var guard = BotOrphans.WhyGuardRefuses(orphans);

        BotsConfirmGump.DisplayTo(
            from, s, AccessLevel.Administrator, DeleteOrphansText(orphans.Count, BotOrphans.Summary(orphans), guard),
            m =>
            {
                s.Orphans = null;
                Command(m, guard == null ? "BotOrphans delete" : "BotOrphans delete force");
            },
            guard == null ? BotsConfirmGump.DefaultHeight : DeleteOrphansForceHeight
        );

        return true;
    }

    private const int DeleteOrphansForceHeight = 250;

    /// <summary>The Delete orphans confirm text: the count and facets, and the guard's warning when it refuses.</summary>
    internal static string DeleteOrphansText(int count, string summary, string guard) =>
        guard == null
            ? $"Delete {count} orphan bot bodies ({summary})? Any that own a house are kept."
            : $"Delete {count} orphan bot bodies ({summary})? The safety guard refuses: {guard}. " +
              "Delete them anyway only if you know bots.json is right (for example, bots deleted just before an unsaved " +
              "stop). Any that own a house are kept, and the log records who did it.";

    private bool ConfirmDeleteFacet(Mobile from)
    {
        var s = _state;
        var map = from.Map;

        if (map == null || map == Map.Internal)
        {
            s.Say(RedHue, "You must be on a facet.");
            return false;
        }

        var count = BotManager.BotsOnFacet(map).Count;

        BotsConfirmGump.DisplayTo(
            from, s, AccessLevel.Administrator,
            $"Delete all {count} bots (active and dormant) on {map}? Waypoints and spawn points are kept.",
            m =>
            {
                // The command acts on the facet you stand on.
                if (m.Map != map)
                {
                    BotReply.Send(m, 33, $"You are no longer on {map}; nothing deleted.");
                    return;
                }

                Command(m, "BotDeleteFacet confirm");
            }
        );

        return true;
    }

    private bool ConfirmRetire(Mobile from)
    {
        if (!HasFacet())
        {
            return false;
        }

        var s = _state;
        var facet = s.Facet;
        var (bots, waypoints, spawns) = BotManager.RetireCounts(facet);
        var other = BotConfig.OtherBothFacet(facet);

        BotsConfirmGump.DisplayTo(
            from, s, AccessLevel.Administrator,
            other == null
                ? $"Retire {facet}: delete {bots} bots, {waypoints} waypoints and {spawns} spawn points?"
                : $"Retire {facet}: delete {bots} bots, {waypoints} waypoints and {spawns} spawn points? 'Both' entries become {other} only.",
            m => Command(m, $"BotRetireFacet {facet}")
        );

        return true;
    }

    private bool ConfirmRedressAll(Mobile from)
    {
        var n = BotManager.ProfileCount;
        var how = BotConfig.Outfits ? "for its job and level" : "in plain clothes (shardfolk.outfits is off)";

        BotsConfirmGump.DisplayTo(
            from, _state, AccessLevel.GameMaster,
            $"Re-dress all {n} bots, each {how}, when no player can see it? Only outfit items are replaced.",
            m => Command(m, "BotOutfit all")
        );

        return true;
    }

    private bool ConfirmReset(Mobile from)
    {
        if (!HasFacet())
        {
            return false;
        }

        var s = _state;
        var facet = s.Facet;
        var bots = BotManager.BotsPerHomeFacet().GetValueOrDefault(facet);

        BotsConfirmGump.DisplayTo(
            from, s, AccessLevel.Administrator,
            $"Reset {facet}: rebuild its waypoints and spawn points from the map and move its {bots} bots to the new towns? Bots are kept.",
            m => Command(m, $"BotResetFacet {facet} confirm")
        );

        return true;
    }
}

/// <summary>Yes/No for a destructive panel action. Yes runs it (access checked again), then the panel reopens.</summary>
public sealed class BotsConfirmGump : DynamicGump
{
    private readonly Mobile _owner;
    private readonly BotsPanelState _state;
    private readonly AccessLevel _level;
    private readonly string _text;
    private readonly Action<Mobile> _onYes;
    private readonly int _height;

    internal const int DefaultHeight = 180;

    public override bool Singleton => true;

    private BotsConfirmGump(Mobile owner, BotsPanelState state, AccessLevel level, string text, Action<Mobile> onYes, int height) : base(120, 120)
    {
        _owner = owner;
        _state = state;
        _level = level;
        _text = text;
        _onYes = onYes;
        _height = height;
    }

    /// <summary><paramref name="height"/>: taller for a longer text (the default fits about 5 lines).</summary>
    internal static void DisplayTo(Mobile from, BotsPanelState state, AccessLevel level, string text, Action<Mobile> onYes, int height = DefaultHeight)
    {
        if (!BotsPanel.Allowed(from) || from.AccessLevel < level)
        {
            return;
        }

        from.SendGump(new BotsConfirmGump(from, state, level, text, onYes, Math.Max(height, DefaultHeight)));
    }

    protected override void BuildLayout(ref DynamicGumpBuilder b)
    {
        b.AddPage();
        var h = _height;
        b.AddBackground(0, 0, 420, h, 5054);
        b.AddImageTiled(10, 10, 400, h - 20, 2624);
        b.AddAlphaRegion(10, 10, 400, h - 20);
        b.AddLabel(20, 18, BotsPanel.RedHue, "Are you sure?");

        using var sb = ValueStringBuilder.Create(256);

        foreach (var c in _text)
        {
            sb.Append(
                c switch
                {
                    '<' => '(',
                    '>' => ')',
                    _   => c
                }
            );
        }

        b.AddHtml(20, 45, 380, h - 100, sb.AsSpan(), "#FFFFFF");
        b.AddButton(20, h - 45, 4023, 4025, 1);
        b.AddLabel(55, h - 43, BotsPanel.LabelHue, "Yes");
        b.AddButton(300, h - 45, 4017, 4019, 2);
        b.AddLabel(335, h - 43, BotsPanel.LabelHue, "No");
    }

    public override void OnResponse(NetState sender, in RelayInfo info)
    {
        var from = sender.Mobile;

        if (from != _owner || !BotsPanel.Allowed(from))
        {
            return;
        }

        if (info.ButtonID != 1)
        {
            _state.Say(BotsPanel.LabelHue, "Cancelled; nothing changed.");
        }
        else if (from.AccessLevel < _level)
        {
            _state.Say(BotsPanel.RedHue, $"That needs {_level} access.");
        }
        else
        {
            _state.SetResult(BotReply.Capture(from, () => _onYes(from)));

            if (_state.ResultTotal == 0)
            {
                _state.Say(BotsPanel.LabelHue, "Done (see your journal).");
            }
        }

        BotsPanel.DisplayTo(from, _state);
    }
}

/// <summary>"Target a bot": opens that bot's page, or says politely that it isn't one.</summary>
public sealed class BotsPanelTarget : Target
{
    private readonly BotsPanelState _state;

    public BotsPanelTarget(BotsPanelState state) : base(-1, false, TargetFlags.None) => _state = state;

    protected override void OnTarget(Mobile from, object targeted)
    {
        if (!BotsPanel.Allowed(from))
        {
            return;
        }

        if (targeted is Mobile m && BotManager.GetBrain(m) is { } brain)
        {
            _state.BotSerial = brain.Profile.Serial;
            _state.Page = BotsPanelPage.Bot;
            _state.Say(BotsPanel.LabelHue, $"Selected {brain.Profile.Name}.");
        }
        else if (targeted is Mobile other)
        {
            _state.Say(BotsPanel.RedHue, $"Sorry, {other.Name} isn't a running Shardfolk bot. Press \"Target a bot\" to try again.");
        }
        else
        {
            _state.Say(BotsPanel.RedHue, "Sorry, that isn't a Shardfolk bot. Press \"Target a bot\" to try again.");
        }

        BotsPanel.DisplayTo(from, _state);
    }

    protected override void OnTargetCancel(Mobile from, TargetCancelType cancelType)
    {
        if (cancelType == TargetCancelType.Canceled && BotsPanel.Allowed(from))
        {
            BotsPanel.DisplayTo(from, _state);
        }
    }
}
