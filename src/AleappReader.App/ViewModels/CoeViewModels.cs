using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AleappReader.Core;
using AleappReader.Core.Coe;
using Microsoft.Data.Sqlite;

namespace AleappReader.App.ViewModels;

/// <summary>The tab a new COE on an element opens in at once, while every record of every device is searched for it: what is
/// searched, the time passing, Cancel; the reason stays here when nothing dated is found. The COE's own tab replaces it.</summary>
public sealed partial class CoeSearchViewModel(string title, CancellationTokenSource cts) : ObservableObject
{
    public string Title => title;
    [ObservableProperty] private string text = "";
    [ObservableProperty] private bool busy = true;
    [RelayCommand] void Cancel() { if (Busy) cts.Cancel(); }
}

public sealed record CoeRow(CoeSummary Summary)
{
    public string Title => Summary.Title;
    public string Created => ValueFormatter.ShowTime(Summary.Created);
    public int Versions => Summary.Versions;
}

/// <summary>One kind in the configuration window: three radio buttons; the choice waits for Apply, which makes one version.</summary>
public sealed class CoeKindRow(CoeLane lane, string kind, CoeTier tier, bool firstOfLane, bool proposedHidden = false)
{
    /// <summary>The AI proposal shown would hide this kind (struck through until approved or left).</summary>
    public bool ProposedHidden => proposedHidden;
    public CoeLane LaneId => lane;
    public string Lane => CoeViewModel.LaneText(lane);
    public string Kind => kind;
    public string KindText => CoeViewModel.KindText(lane, kind);
    public bool FirstOfLane => firstOfLane;
    public CoeTier Tier { get; private set; } = tier;
    public bool IsPrimary { get => Tier == CoeTier.Primary; set { if (value) Tier = CoeTier.Primary; } }
    public bool IsSecondary { get => Tier == CoeTier.Secondary; set { if (value) Tier = CoeTier.Secondary; } }
    public bool IsHidden { get => Tier == CoeTier.Hidden; set { if (value) Tier = CoeTier.Hidden; } }
}

/// <summary>"Configure COE…": the types and the rules of the version shown, changed here and applied together as one version.</summary>
public sealed partial class CoeConfigViewModel(CoeViewModel owner, IReadOnlyList<CoeKindRow> kinds, CoeRulesForm rules, bool joint) : ObservableObject
{
    public IReadOnlyList<CoeKindRow> KindRows => kinds;
    public CoeRulesForm Rules => rules;
    /// <summary>The rules between phones are shown only for a COE of more than one device.</summary>
    public bool IsJoint => joint;
    [ObservableProperty] private string status = "";
    public event Action? RequestClose;

    [RelayCommand]
    void Apply()
    {
        if (owner.Configure([.. kinds.Select(k => ((k.LaneId, k.Kind), k.Tier))], rules) is { } error) Status = error;
        else RequestClose?.Invoke();
    }

    /// <summary>The tiers and rules chosen here become the examiner's default: version 1 of every new COE starts from them
    /// (spec §5). No version is made: it is a setting of LEXIS, not a change of this COE.</summary>
    [RelayCommand]
    void UseTiersAsDefault()
    {
        CoeRuleSet set;
        try { set = rules.ToRuleSet(); }
        catch (ArgumentException e) { Status = e.Message; return; }
        var catalogue = new CoeLayout();   // only what differs from the catalogue, as a version's own tiers
        Settings.Current.CoeTiers = kinds.Where(k => catalogue.TierOf(k.LaneId, k.Kind) != k.Tier)
            .ToDictionary(k => CoeLayout.KeyOf(k.LaneId, k.Kind), k => k.Tier);
        Settings.Current.CoeRules = set == CoeRuleSet.Default ? null : set;
        Settings.Current.Save();
        Status = Core.Loc.T("New COEs start from these types and rules (types set: {0}).", Settings.Current.CoeTiers.Count);
    }
}

/// <summary>The Rules panel's fields; Apply turns them into a CoeRuleSet (a version when a value changed). The numbers are
/// text read by CoeRuleSet.ParseSeconds/ParseMeters: the binding's en-US converter would read "1,5" as 15 without a word.</summary>
public sealed class CoeRulesForm(CoeRuleSet r)
{
    public bool SameParty { get; set; } = r.SameParty;
    public bool DeletedButLogged { get; set; } = r.DeletedButLogged;
    public bool SamePlace { get; set; } = r.SamePlace;
    public bool Sequence { get; set; } = r.Sequence;
    public bool SameMedia { get; set; } = r.SameMedia;
    public bool CausedBy { get; set; } = r.CausedBy;
    public string DeletedButLoggedSeconds { get; set; } = r.DeletedButLoggedSeconds.ToString(CultureInfo.InvariantCulture);
    public string SamePlaceMeters { get; set; } = r.SamePlaceMeters.ToString(CultureInfo.InvariantCulture);
    public string SamePlaceSeconds { get; set; } = r.SamePlaceSeconds.ToString(CultureInfo.InvariantCulture);
    public string SequenceSeconds { get; set; } = r.SequenceSeconds.ToString(CultureInfo.InvariantCulture);
    public string CausedBySeconds { get; set; } = r.CausedBySeconds.ToString(CultureInfo.InvariantCulture);
    public bool OtherSide { get; set; } = r.OtherSide;
    public string OtherSideSeconds { get; set; } = r.OtherSideSeconds.ToString(CultureInfo.InvariantCulture);
    public bool CoPresent { get; set; } = r.CoPresent;
    public string CoPresentMeters { get; set; } = r.CoPresentMeters.ToString(CultureInfo.InvariantCulture);
    public string CoPresentSeconds { get; set; } = r.CoPresentSeconds.ToString(CultureInfo.InvariantCulture);
    public string EpisodeGapSeconds { get; set; } = r.EpisodeGapSeconds.ToString(CultureInfo.InvariantCulture);
    public string StayMeters { get; set; } = r.StayMeters.ToString(CultureInfo.InvariantCulture);
    public string SupportBeforeSeconds { get; set; } = r.SupportBeforeSeconds.ToString(CultureInfo.InvariantCulture);
    public string NotificationSeconds { get; set; } = r.NotificationSeconds.ToString(CultureInfo.InvariantCulture);
    public string PositionSeconds { get; set; } = r.PositionSeconds.ToString(CultureInfo.InvariantCulture);
    public bool CommonParty { get; set; } = r.CommonParty;
    public bool SameAppOtherParties { get; set; } = r.SameAppOtherParties;

    public CoeRuleSet ToRuleSet() => new(SameParty: SameParty, DeletedButLogged: DeletedButLogged, SamePlace: SamePlace, Sequence: Sequence,
        SameMedia: SameMedia, CausedBy: CausedBy, DeletedButLoggedSeconds: CoeRuleSet.ParseSeconds(DeletedButLoggedSeconds),
        SamePlaceMeters: CoeRuleSet.ParseMeters(SamePlaceMeters), SamePlaceSeconds: CoeRuleSet.ParseSeconds(SamePlaceSeconds),
        SequenceSeconds: CoeRuleSet.ParseSeconds(SequenceSeconds), CausedBySeconds: CoeRuleSet.ParseSeconds(CausedBySeconds),
        OtherSide: OtherSide, OtherSideSeconds: CoeRuleSet.ParseSeconds(OtherSideSeconds),
        CoPresent: CoPresent, CoPresentMeters: CoeRuleSet.ParseMeters(CoPresentMeters), CoPresentSeconds: CoeRuleSet.ParseSeconds(CoPresentSeconds),
        EpisodeGapSeconds: CoeRuleSet.ParseSeconds(EpisodeGapSeconds), StayMeters: CoeRuleSet.ParseMeters(StayMeters),
        SupportBeforeSeconds: CoeRuleSet.ParseSeconds(SupportBeforeSeconds), NotificationSeconds: CoeRuleSet.ParseSeconds(NotificationSeconds),
        PositionSeconds: CoeRuleSet.ParseSeconds(PositionSeconds), CommonParty: CommonParty, SameAppOtherParties: SameAppOtherParties);
}

/// <summary>A line of the Versions panel.</summary>
public sealed record CoeVersionRow(CoeVersionNode Node, bool IsCurrent)
{
    public string Name => Node.Name;
    public string Origin => CoeViewModel.OriginText(Node.Version.Origin);
    /// <summary>v1 has no change: its stored text ("Default") is shown in the language of the interface.</summary>
    public string Change => Node.Version.ParentId is null && Node.Version.Origin == "default" ? CoeViewModel.OriginText("default") : Node.Version.Change;
    public string When => ValueFormatter.ShowTime(Node.Version.At);
    public bool IsProposal => Node.Version.IsProposal;
    public bool InBranch => Node.BranchLevel > 0;
    // ponytail: indented by branch, not by depth (the depth is the number in the name): a linear chain stays in one column;
    // capped at 8 nested branches so the text keeps its width in the 380 px panel
    public Thickness Indent => new(Math.Min(Node.BranchLevel, 8) * 14, 0, 0, 0);
}

/// <summary>One point of the AI review as shown: its words, and under it the records it cites (<see cref="CoeSourceRow"/>).</summary>
public sealed record CoePointRow(string Text, bool Heading, IReadOnlyList<CoeSourceRow> Sources);

/// <summary>A record a point cites: its key, and the device, artifact and row the examiner reads.</summary>
public sealed record CoeSourceRow(string Key, string Label);

/// <summary>A row of the Summary as shown: its time, its source (device, artifact and row) and the key a click selects ("" for none).</summary>
/// <summary>The thumbnails of the images the Summary's similar-image rows show (Task 84), by device and media reference.</summary>
static class CoeThumbs
{
    public static Dictionary<(int, string), System.Windows.Media.ImageSource> Of(IReadOnlyList<CoeSynopsisRow> rows, IReadOnlyList<CaseSession> sessions)
    {
        var want = rows.Select(r => r.Image).OfType<CoeImage>().SelectMany(i => new[] { (i.AnchorDevice, i.AnchorRefId), (i.Device, i.RefId) }).ToHashSet();
        var found = new Dictionary<(int, string), System.Windows.Media.ImageSource>();
        foreach (var d in want.Select(w => w.Item1).Distinct().Where(d => d >= 0 && d < sessions.Count))
        {
            using var con = sessions[d].OpenDb();
            foreach (var m in new MediaResolver(sessions[d]).All(con, int.MaxValue).Where(m => want.Contains((d, m.RefId))))
                if (!found.ContainsKey((d, m.RefId)) && GalleryViewModel.Thumb(sessions[d], m, 160) is { } img) found[(d, m.RefId)] = img;
        }
        return found;
    }
}

public sealed record CoeSynopsisLine(CoeSynopsisRole Role, string Text, string When, string Source, string Key, bool Inferred, string Right = "")
{
    /// <summary>A visually similar image (Task 84): the anchor's thumbnail and the similar one, side by side; null otherwise.</summary>
    public System.Windows.Media.ImageSource? AnchorThumb { get; init; }
    public System.Windows.Media.ImageSource? SimilarThumb { get; init; }
    public bool HasThumbs => AnchorThumb is not null || SimilarThumb is not null;
}

/// <summary>One item of an AI proposal, numbered as CoeProposal.Items; checked items are approved.</summary>
public sealed class CoeProposalRow(int index, string text)
{
    public int Index => index;
    public string Text => text;
    public bool On { get; set; } = true;
}

/// <summary>Where COEs are saved and which devices they read: one device (its sidecar; a COE's devices are ["0"]) or a saved
/// investigation case (the .lexiscase, or where LexisCase.StorePath puts the case's data; a COE's devices are report paths).</summary>
public sealed record CoeScope(CoeStore Store, Device? Device, OpenCase? Case)
{
    public static CoeScope Of(Device d) => new(CoeStore.For(d.Session), d, null);
    public static CoeScope Of(OpenCase c) => new(CoeStore.ForCase(c.File), null, c);

    /// <summary>The devices a new COE reads: the device, or the case's in the case's order.</summary>
    public IReadOnlyList<Device> Devices => Case?.Devices ?? [Device!];
    /// <summary>What a new COE saves as its devices.</summary>
    public IReadOnlyList<string> Paths => Case is null ? ["0"] : [.. Case.Devices.Select(d => d.Path)];

    /// <summary>A saved COE's devices in its own order (the case's order may have changed since); a report no longer in the case
    /// throws, naming it.</summary>
    public IReadOnlyList<Device> Resolve(IReadOnlyList<string> paths) => Case is not { } c ? [Device!]
        : [.. paths.Select(p => c.Devices.FirstOrDefault(d => d.Path != "" && MainViewModel.SamePath(d.Path, p))
            ?? throw new InvalidDataException(Core.Loc.T("The report {0} of this COE is no longer in the case.", p)))];

    /// <summary>The store can be read: a device's, a case's kept apart (its folder is not writable), or the case file in format 2.
    /// A format 1 case file is converted (with consent) before its first COE.</summary>
    public bool Readable => Case is not { } c || LexisCase.StorePath(c.File) != Path.GetFullPath(c.File) || File.Exists(c.File) && LexisCase.FormatOf(c.File) == 2;

    /// <summary>The scope of the COE's AI answers: a case COE's apart, as a device COE of the case's first device may have the same id.</summary>
    public string AiPrefix(long coeId) => Case is null ? $"coe:{coeId}/" : $"coe:case:{coeId}/";
}

/// <summary>The COEs saved for a device or a case, and a new COE anchored on a period, an instant (read with Around minutes on
/// each side) or an element, in the display time zone as the Timeline (CoeDocument.ParsePeriod). Create says what is missing
/// before it runs, and why it refused under the form.</summary>
public partial class CoeListViewModel : ObservableObject
{
    readonly MainViewModel _main;
    readonly CoeScope _scope;
    public ObservableCollection<CoeRow> Rows { get; } = [];
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(OpenCommand), nameof(DeleteCommand))] private CoeRow? selected;

    /// <summary>What the new COE is anchored on: 0 a period, 1 an instant, 2 an element.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsPeriod), nameof(IsInstant), nameof(IsElement), nameof(Missing), nameof(Reads))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))] private int mode;
    public bool IsPeriod { get => Mode == 0; set { if (value) Mode = 0; } }
    public bool IsInstant { get => Mode == 1; set { if (value) Mode = 1; } }
    public bool IsElement { get => Mode == 2; set { if (value) Mode = 2; } }

    // dd/MM/yyyy HH:mm:ss, typed or picked (DateTimeBox: a day alone is 00:00:00 in Start, 23:59:59 in End)
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Missing))] [NotifyCanExecuteChangedFor(nameof(CreateCommand))] private string start = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Missing))] [NotifyCanExecuteChangedFor(nameof(CreateCommand))] private string end = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Missing))] [NotifyCanExecuteChangedFor(nameof(CreateCommand))] private string instant = "";
    [ObservableProperty] private string around = "15";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Missing))] [NotifyCanExecuteChangedFor(nameof(CreateCommand), nameof(SearchElementCommand))] private string element = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Missing))] [NotifyCanExecuteChangedFor(nameof(CreateCommand))] private bool withinPeriod;
    /// <summary>Task 112: how an element followed in the whole extraction is divided when its dated records are beyond the cap:
    /// 0 by number of records, 1 by week, 2 by month (each part a version, Previous / Next in the COE).</summary>
    [ObservableProperty] private int partBy;
    /// <summary>Why the last Create was refused, shown under the form.</summary>
    [ObservableProperty] private string error = "";
    /// <summary>Why the form was filled in for the examiner (a record with no time), shown above it.</summary>
    [ObservableProperty] private string hint = "";

    /// <summary>The form on an element to follow in a period still to choose.</summary>
    public void Prefill(string element, string hint)
    {
        Mode = 2;
        Element = element;
        WithinPeriod = true;
        (Error, Hint) = ("", hint);
    }

    /// <summary>What Create still needs, "" when it can run: the button's tooltip and the line under the form.</summary>
    public string Missing => Mode switch
    {
        0 when Start.Trim() == "" => Core.Loc.T("Choose when the period starts."),
        0 when End.Trim() == "" => Core.Loc.T("Choose when the period ends."),
        1 when Instant.Trim() == "" => Core.Loc.T("Choose the instant."),
        2 when Element.Trim() == "" => Core.Loc.T("Write the element to follow."),
        2 when WithinPeriod && (Start.Trim() == "" || End.Trim() == "") => Core.Loc.T("Choose the period to follow it in."),
        _ => "",
    };

    /// <summary>What the new COE will read, in one line.</summary>
    public string Reads => Mode switch
    {
        0 => Core.Loc.T("Reads every event between the two times."),
        1 => Core.Loc.T("Reads the minutes before and after the instant."),
        _ => Core.Loc.T("Follows every record that names the element, each with the minutes around it."),
    };

    public CoeListViewModel(MainViewModel main, CoeScope scope)
    {
        _main = main;
        _scope = scope;
        Refresh();
    }

    public void Refresh()
    {
        Rows.Clear();
        try { if (_scope.Readable) foreach (var c in _scope.Store.List()) Rows.Add(new CoeRow(c)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or SqliteException)
        { _main.Status = Core.Loc.T("Could not read the COE list: {0}", e.Message); }
    }

    bool CanCreate => Missing == "";

    /// <summary>A new COE on the anchor chosen. An element (a text, app:name, a place) is followed on every device of the
    /// scope; with "Only in the period", in its records dated between Start and End.</summary>
    [RelayCommand(CanExecute = nameof(CanCreate))]
    async Task Create()
    {
        Error = "";
        try
        {
            switch (Mode)
            {
                case 0:
                {
                    var (f, t, _, shown) = CoeDocument.ParsePeriod(Start, End, "");
                    _main.OpenCoeOnPeriod(_scope, f, t, shown);
                    break;
                }
                case 1:
                {
                    var (f, t, a, shown) = CoeDocument.ParsePeriod(Instant, "", Around);
                    _main.OpenCoeOnPeriod(_scope, f, t, shown, a, a);
                    break;
                }
                default:
                {
                    CoeAnchor? period = null;
                    if (WithinPeriod)
                    {
                        var (f, t, _, shown) = CoeDocument.ParsePeriod(Start, End, "");
                        period = CoeAnchorMatch.OfPeriod(f, t, shown);
                    }
                    await _main.OpenCoeOnElement(_scope, Element, period: period, partBy: (CoePartBy)PartBy);
                    break;
                }
            }
        }
        catch (ArgumentException e) { Error = e.Message; }
    }

    bool HasElement => Element.Trim() != "";

    /// <summary>A precise element is picked in the data, not typed: the Search finds the records that name what was written,
    /// and "Open COE on this record" on a result anchors the COE on that record.</summary>
    [RelayCommand(CanExecute = nameof(HasElement))]
    void SearchElement() => _main.SearchFor(Element, _scope.Devices);

    bool HasSelection => Selected is not null;

    /// <summary>Opens the COE selected in the list (also a double click on its row) in its own tab, at its newest version.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    void Open()
    {
        if (Selected is { } r) OpenRow(r);
    }

    /// <summary>The Open button on a row of the list.</summary>
    [RelayCommand]
    void OpenRow(CoeRow? r)
    {
        if (r is not null) _main.ShowCoe(_scope, r.Summary.Id, r.Title);
    }

    /// <summary>Task 180: deletes the COE selected (also its row's menu), asked first: its versions, saved events and AI answers go,
    /// the log of what was sent to the AI stays.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    void Delete() => DeleteRow(Selected);

    [RelayCommand]
    void DeleteRow(CoeRow? r)
    {
        if (r is null) return;
        var s = r.Summary;
        if (MessageBox.Show(Application.Current.MainWindow,
                Core.Loc.T("Delete the COE \"{0}\" with its {1} versions? Its saved data and its AI answers are deleted too. The log of what was sent to the AI stays. This cannot be undone.", s.Title, s.Versions),
                Core.Loc.T("Delete COE"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            _main.CloseCoe(_scope, s.Id);
            var bases = _scope.Store.Delete(s.Id).ToList();
            try { bases.Add(AiStore.For(_scope.Resolve(s.Devices)[0].Session).Path); }
            catch (InvalidDataException) { }   // a report no longer in the case: only the bases its versions named are cleaned
            foreach (var db in bases.Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists))
                new AiStore(db).DeleteResults(_scope.AiPrefix(s.Id));
            _main.Status = Core.Loc.T("COE \"{0}\" deleted.", s.Title);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or SqliteException)
        { _main.Status = Core.Loc.T("Could not delete the COE: {0}", e.Message); }
        _main.RefreshCoeLists();
    }
}

/// <summary>An open COE: the events and links of its current version, drawn by CoeCanvas. Every change goes through Doc (a new version).</summary>
public partial class CoeViewModel : ObservableObject
{
    const int ClusterSeconds = 60, ChatLimit = 50000;
    readonly MainViewModel _main;
    readonly CoeScope _scope;
    readonly IReadOnlyList<Device> _devices;
    readonly string _title;
    int _load;
    CancellationTokenSource? _cts;
    string _focusKey = "";
    CoeGraph? _collected;
    bool _rebuild;   // the next load collects from the report and replaces the saved events
    /// <summary>Task 180: the report changed after the saved events were collected; "" when not.</summary>
    [ObservableProperty] private string reportChanged = "";
    /// <summary>The devices' reports are on disk: a portable case's media folder changes at each opening, so its events are not saved.</summary>
    bool Keeps => _devices.All(d => d.Session.PackagePath is null);

    /// <summary>Task 180: collects the COE again from the report as it is now, replacing the saved events; a child version says so.</summary>
    [RelayCommand]
    void Rebuild()
    {
        if (MessageBox.Show(Application.Current.MainWindow,
                Core.Loc.T("The saved data of this COE will be replaced with those of the report as it is now. The AI answers already saved keep the data they were given."),
                Core.Loc.T("Rebuild"), MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        var before = Doc.Current.Id;
        _rebuild = true;   // read by the load that the new version starts
        Change(() => Doc.Rebuilt(DateTime.Now.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)));
        if (Doc.Current.Id == before) _rebuild = false;   // no version written: nothing to rebuild for
    }
    Dictionary<CoeRef, IReadOnlyList<CoeEvent>> _clusterOf = new();
    Dictionary<CoeLane, IReadOnlyList<CoeEvent>> _lanes = new();

    public CoeDocument Doc { get; }
    public CoeGraph? Graph { get; private set; }
    public IReadOnlyList<CoeLink> Links { get; private set; } = [];
    /// <summary>The Story of the graph shown (spec 2026-11-10 §3-§5): people, steps, supports; null while collecting or after an error.</summary>
    public CoeStory? Story { get; private set; }
    /// <summary>The details pane of the analysis window: its own, so a click there does not change the main window's pane.</summary>
    public DetailsViewModel Details { get; }

    /// <summary>"Open the chain of events analysis" (spec 2026-11-10 §2): the only way the analysis window opens.</summary>
    [RelayCommand]
    void OpenAnalysis() => Views.CoeWindow.Show(this);
    /// <summary>The anchors of the version shown, for the summary in the centre.</summary>
    public string Anchor => string.Join("; ", Doc.Current.Focus.Anchors.Select(a => a.Shown));
    /// <summary>The summary's line on the Story: steps by kind, then the user steps by outcome ("" while collecting).</summary>
    public string StorySummary => Story is null ? "" : StoryLine(StorySteps);
    static string StoryLine(IReadOnlyList<CoeStep> steps) =>
        Core.Loc.T("{0} steps: {1} conversations, {2} files, {3} device uses, {4} places", steps.Count,
            steps.Count(x => x.Kind == CoeStepKind.Conversation), steps.Count(x => x.Kind == CoeStepKind.File),
            steps.Count(x => x.Kind == CoeStepKind.DeviceUse), steps.Count(x => x.Kind == CoeStepKind.Place))
        + " · " + Core.Loc.T("{0} confirmed, {1} without technical confirmation, {2} contradicted",
            steps.Count(x => x.IsUser && x.Outcome == CoeOutcome.Supported), steps.Count(x => x.IsUser && x.Outcome == CoeOutcome.NotSupported),
            steps.Count(x => x.IsUser && x.Outcome == CoeOutcome.Contradicted))
        // the reader with no forensic training reads "0 confirmed" as "false": say what a confirmation is
        + (steps.Any(x => x.IsUser) && !steps.Any(x => x.IsUser && x.Outcome == CoeOutcome.Supported)
            ? "\n" + Core.Loc.T("Confirmed means that a technical record of the same phone (unlock, notification, system log, position) falls close to the step. None does here: that does not make the steps false, the phone simply kept no such record.")
            : "");
    /// <summary>A COE on a file, an element, a place or an app: the Story shows the steps tied to it (CoeStep.Tied), the rest on request.</summary>
    public bool LimitsStory => Graph?.Element is not null;
    /// <summary>Task 112: an element in the whole extraction beyond the cap is read a part at a time, each part a version.</summary>
    public bool HasParts => Graph?.Element is { Parts: > 1 };
    public string PartText => Graph?.Element is { Parts: > 1 } el ? Core.Loc.T("Part {0} of {1} ({2})", el.Part + 1, el.Parts, el.PartLabel) : "";

    [RelayCommand]
    void PreviousPart() { if (Graph?.Element is { Part: > 0 } el) Change(() => Doc.SetPart(el.Part - 1)); }

    [RelayCommand]
    void NextPart() { if (Graph?.Element is { Parts: > 1 } el && el.Part < el.Parts - 1) Change(() => Doc.SetPart(el.Part + 1)); }
    [ObservableProperty] private bool showUnrelated;
    partial void OnShowUnrelatedChanged(bool value) { OnPropertyChanged(nameof(StorySummary)); GraphChanged?.Invoke(); }
    public IReadOnlyList<CoeStep> StorySteps => Story is not { } s ? [] : !LimitsStory || ShowUnrelated ? s.Steps : [.. s.Steps.Where(x => x.Tied)];
    /// <summary>The bands of technical events between steps: with the Story limited to the element they would be activity of no step shown.</summary>
    public IReadOnlyList<CoeContext> StoryContext => Story is not { } s || LimitsStory && !ShowUnrelated ? [] : s.Context;
    /// <summary>The people of the steps shown, the devices first.</summary>
    public IReadOnlyList<CoePerson> StoryPeople => Story is not { } s ? [] : [.. s.People.Where(p => p.Device >= 0 || StorySteps.Any(x => x.People.Contains(p.Key)))];
    public string UnrelatedText => Story is { } s && LimitsStory
        ? Core.Loc.T("Show also the other activity in the same period ({0}), not tied to the element", s.Steps.Count(x => !x.Tied)) : "";
    public string WindowsText => LimitsStory ? Core.Loc.T("The Story reads {0} min before and {1} min after each record that names the element; the cards shown hold that record or an event tied to it.",
        Doc.Current.Focus.Before / 60, Doc.Current.Focus.After / 60) : "";
    /// <summary>The person whose chip was clicked in the Story: the cards without them are dimmed (both parts of the Story read it).</summary>
    public static readonly IReadOnlySet<string> NoFocus = new HashSet<string>();
    /// <summary>The people whose chips are on in the Story (Task 60): their steps stand out; none on = all.</summary>
    [ObservableProperty] private IReadOnlySet<string> storyFocus = NoFocus;
    partial void OnStoryFocusChanged(IReadOnlySet<string> value) => GraphChanged?.Invoke();
    /// <summary>The Summary (segnalazioni Task 44): the anchor told in plain sentences, each with its time and source.</summary>
    public IReadOnlyList<CoeSynopsisLine> Synopsis { get; private set; } = [];
    /// <summary>A COE on a file: how the file came to be and where it went (CoeProvenance), on top of its Story.</summary>
    public IReadOnlyList<CoeSynopsisLine> StoryOrigin { get; private set; } = [];

    /// <summary>The title the examiner gave the COE: the analysis window's title.</summary>
    public string Title => _title != "" ? _title : Core.Loc.T("Chain of Events");
    /// <summary>The picture of each party of the Story (spec 2026-11-10 §11): its profile photo in the chat app, else its contact's.</summary>
    public IReadOnlyDictionary<string, System.Windows.Media.ImageSource> Photos => _photos;
    readonly Dictionary<string, System.Windows.Media.ImageSource> _photos = [];
    readonly HashSet<string> _photoTried = [];
    public TimeZoneInfo Zone { get; private set; } = TimeZoneInfo.Utc;
    /// <summary>The visible part of the time axis: zoom and pan are navigation, never a version.</summary>
    public CoeViewport? Viewport { get; private set; }
    /// <summary>Per segment, the technical (Hidden) events: the canvas badge shows or hides them.</summary>
    public IReadOnlyList<(CoeSegment Segment, int Count)> Technical { get; private set; } = [];
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(ExplainCommand))] [NotifyCanExecuteChangedFor(nameof(FileRecordsCommand))] private CoeEvent? selected;
    [ObservableProperty] private bool busy;
    [ObservableProperty] private string info = "";
    [ObservableProperty] private bool showTechnical;
    // text read by CoeDocument.ParseMinutes at Apply (as CoeRulesForm): a long binding keeps the last value it could convert
    [ObservableProperty] private string beforeMinutes = "";
    [ObservableProperty] private string afterMinutes = "";
    /// <summary>The clock tolerance of the header (spec §7, D3): the window of R6 in seconds, also in the Rules panel; shown
    /// with two devices or more, where the clocks of the phones can differ.</summary>
    [ObservableProperty] private string clockTolerance = "";
    public bool ManyDevices => _devices.Count > 1;

    [RelayCommand]
    void ApplyTolerance() => Change(() => Doc.SetRules((Doc.Layout.Rules ?? CoeRuleSet.Default) with { OtherSideSeconds = CoeRuleSet.ParseSeconds(ClockTolerance) }));

    public IReadOnlyList<TimeZoneInfo> Zones { get; } =
        new[] { TimeZoneInfo.Utc, ValueFormatter.Zone }.Concat(TimeZoneInfo.GetSystemTimeZones()).DistinctBy(z => z.Id).ToList();

    public TimeZoneInfo? SelectedZone
    {
        get => Zones.FirstOrDefault(z => z.Id == Doc.Current.Zone);
        set { if (value is not null && value.Id != Doc.Current.Zone) Change(() => Doc.SetZone(value.Id)); }
    }

    /// <summary>The header's anchor: the element and, after it, the period that limits it.</summary>
    public string AnchorText => string.Join(" · ", Doc.Current.Focus.Anchors.Select(a => a.Shown));
    public string VersionText =>
        $"{Doc.Tree.First(x => x.Version.Id == Doc.Current.Id).Name} · {OriginText(Doc.Current.Origin)} · {ValueFormatter.ShowTime(Doc.Current.At)}";
    /// <summary>The version shown already has children: a change from it starts a branch.</summary>
    public bool StartsBranch => Doc.Versions.Any(v => v.ParentId == Doc.Current.Id);

    public static string OriginText(string origin) => origin switch
    {
        "user" => Core.Loc.T("Examiner"),
        "ai" => Core.Loc.T("AI"),
        _ => Core.Loc.T("Default"),
    };

    [RelayCommand]
    void ApplyWindow() => Change(() => Doc.SetWindow(CoeDocument.ParseMinutes(BeforeMinutes) * 60, CoeDocument.ParseMinutes(AfterMinutes) * 60));

    [RelayCommand]
    void Preset(string minutes)
    {
        BeforeMinutes = AfterMinutes = minutes;
        ApplyWindow();
    }
    public event Action? GraphChanged;

    /// <summary>"Configure COE…": the catalogue's device kinds and the kinds collected in the other lanes, lane by lane, and the
    /// rules of the version shown, in a window; its Apply makes one version.</summary>
    [RelayCommand]
    void ConfigureCoe()
    {
        var kinds = CoeKinds.All.Select(k => (k.Lane, k.Kind))
            .Concat(Graph?.Events.Where(e => e.Lane != CoeLane.Device).Select(e => (e.Lane, e.Kind)) ?? Enumerable.Empty<(CoeLane, string)>())
            .Distinct().OrderBy(x => x.Lane).ToList();
        var proposed = ProposalShown?.HideKinds?.Select(k => (k.Lane, k.Kind)).ToHashSet() ?? [];
        var rows = kinds.Select((x, i) => new CoeKindRow(x.Lane, x.Kind, Doc.Layout.TierOf(x.Lane, x.Kind), i == 0 || kinds[i - 1].Lane != x.Lane,
            proposed.Contains(x))).ToList();
        var vm = new CoeConfigViewModel(this, rows, new CoeRulesForm(Doc.Layout.Rules ?? CoeRuleSet.Default), IsJoint);
        new Views.CoeConfigWindow { DataContext = vm, Owner = Application.Current.MainWindow }.ShowDialog();
    }

    /// <summary>The configuration window's Apply: null when done (a version, or nothing changed), else the message to show there.</summary>
    public string? Configure(IReadOnlyList<((CoeLane, string), CoeTier)> tiers, CoeRulesForm rules)
    {
        try
        {
            if (Doc.Configure(tiers, rules.ToRuleSet())) { Changed(); _main.RefreshCoeLists(); }
            return null;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or InvalidDataException
            or SqliteException or InvalidOperationException)
        {
            return e.Message;
        }
    }

    public IReadOnlyList<CoeVersionRow> VersionRows => Doc.Tree.Select(x => new CoeVersionRow(x, x.Version.Id == Doc.Current.Id)).ToList();

    /// <summary>Shows another version: looking, not changing.</summary>
    [RelayCommand]
    void OpenVersion(CoeVersionRow? row)
    {
        if (row is null) return;
        try
        {
            Doc.Open(row.Node.Version.Id);
            Changed();
        }
        catch (Exception e) when (e is InvalidDataException or SqliteException) { Status = e.Message; }
    }

    /// <summary>The COE's devices, in its order (CoeRef.Device indexes them).</summary>
    public IReadOnlyList<Device> Devices => _devices;
    /// <summary>Two or more devices: the header lists them, the canvas rings each event in its device's colour, R6 and R7 apply.</summary>
    public bool IsJoint => _devices.Count > 1;
    /// <summary>A device's COE whose device is in a saved case with other devices: it can be copied into a case COE.</summary>
    public bool CanPromote => _scope.Case is null && _main.CaseOf(_devices[0].Session) is { IsDefault: false, Devices.Count: > 1 };

    /// <summary>"Add the other devices of the case": a case COE starting from the version shown; this COE is not changed.</summary>
    [RelayCommand]
    void Promote() => _main.PromoteCoe(_scope, Doc, Doc.Tree.First(x => x.Version.Id == Doc.Current.Id).Name, _title);

    /// <summary>Set by the canvas drawing this COE: saves the drawing as it is on screen as a PNG (false: not laid out yet).</summary>
    public Func<string, bool>? SavePicture { get; set; }

    /// <summary>The version shown as a page (spec §11, P8): what was read, the AI accounts of the versions gone through, the events
    /// with their keys, the links, what was left out and why, the versions; the drawing as a PNG of the same name beside it.
    /// Logged in the session's exports with the SHA-256 of both files.</summary>
    [RelayCommand]
    async Task Export()
    {
        if (Graph is not { } g) { Status = Core.Loc.T("Nothing to export: the events of this version are not collected."); return; }
        var name = _title != "" ? _title : Anchor;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = Core.Loc.T("HTML report") + " (*.html)|*.html",
            FileName = HtmlReportExporter.SafeName($"COE {(name.Length > 60 ? name[..60] : name)} {Doc.Name}"),
        };
        if (dlg.ShowDialog() != true) return;
        var path = dlg.FileName;
        var png = Path.ChangeExtension(path, ".png");
        if (string.Equals(png, path, StringComparison.OrdinalIgnoreCase)) png = path + ".png";   // the page itself was named .png
        try
        {
            Status = Core.Loc.T("Exporting…");
            var drawn = SavePicture?.Invoke(png) == true;   // on this thread: it is the canvas that draws
            var page = new CoePage(_title, [.. _devices.Select(d => (d.Shown, d.Session))], CoeExport.PathOf(Doc), Doc.Layout, Doc.Exclusions, g, Links, Zone, Story);
            static string Sha(string file) { using var f = File.OpenRead(file); return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(f)); }
            var hashes = await Task.Run(() =>
            {
                CoeExport.WriteHtml(path, page, drawn ? png : null);
                return "SHA-256 " + Sha(path) + (drawn ? " · " + Path.GetFileName(png) + " SHA-256 " + Sha(png) : "");
            });
            ExportLog.Add($"COE {name} · {page.Versions[^1].Name} (HTML{(drawn ? " + PNG" : "")})", path, hashes, IsJoint ? null : _devices[0].Session);
            Status = Core.Loc.T("Exported {0}", path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException or InvalidOperationException)
        {
            Status = Core.Loc.T("Not exported: {0}", e.Message);
        }
    }

    public CoeViewModel(MainViewModel main, CoeScope scope, long coeId)
    {
        _main = main;
        Details = new DetailsViewModel(main);
        _scope = scope;
        var saved = scope.Store.List().FirstOrDefault(c => c.Id == coeId);
        _title = saved?.Title ?? "";
        _devices = scope.Resolve(saved?.Devices ?? scope.Paths);
        Doc = new CoeDocument(scope.Store, coeId);
        Changed();
    }

    /// <summary>The current version changed (a new one, or another one opened): the bindings read again and the graph is rebuilt.</summary>
    void Changed()
    {
        Refill();
        _ = ReloadAsync();
    }

    /// <summary>The header and Rules fields from the current version: what was typed and not applied goes back to the version's values.</summary>
    void Refill()
    {
        (BeforeMinutes, AfterMinutes) = ((Doc.Current.Focus.Before / 60).ToString(CultureInfo.InvariantCulture),
            (Doc.Current.Focus.After / 60).ToString(CultureInfo.InvariantCulture));
        ClockTolerance = (Doc.Layout.Rules ?? CoeRuleSet.Default).OtherSideSeconds.ToString(CultureInfo.InvariantCulture);
        FillReview();
        CompareText = "";
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Runs a change of the document: a new version is shown; no change, or an error, leaves the current one (the panels read it again).</summary>
    void Change(Func<bool> change)
    {
        try
        {
            if (change()) { Changed(); _main.RefreshCoeLists(); return; }   // the list's Versions column
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or InvalidDataException or TimeZoneNotFoundException
            or SqliteException or InvalidOperationException)
        {
            Status = e.Message;
        }
        Refill();
    }


    /// <summary>Collects again when the focus, the zone (the labels' times) or the tiers (the lane cap counts what is not Hidden)
    /// changed; exclusions and rules apply to the events already collected.</summary>
    async Task ReloadAsync()
    {
        var n = ++_load;
        _cts?.Cancel();                                    // the collection still running for an older focus stops
        var ct = (_cts = new CancellationTokenSource()).Token;
        Busy = true;
        Info = Core.Loc.T("Collecting the events…");
        try
        {
            var v = Doc.Current;
            var layout = Doc.Layout;
            string? note = null;
            TimeZoneInfo zone;
            try { zone = Zones.FirstOrDefault(z => z.Id == v.Zone) ?? TimeZoneInfo.FindSystemTimeZoneById(v.Zone); }   // Zones: the display zone too, even one made up
            catch (TimeZoneNotFoundException) { zone = TimeZoneInfo.Utc; note = Core.Loc.T("Zone {0} is not on this computer: times in UTC.", v.Zone); }
            var tiers = layout.Tiers is null ? "" : string.Join(",", layout.Tiers.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"{t.Key}={t.Value}"));
            var rules = layout.Rules ?? CoeRuleSet.Default;
            var key = JsonSerializer.Serialize(v.Focus, CoeStore.Json) + "|" + zone.Id + "|" + tiers + "|" + rules.SameAppOtherParties;
            var sessions = _devices.Select(d => d.Session).ToList();
            CoeGraph collected;
            var changed = "";
            if (key == _focusKey && _collected is not null && !_rebuild) collected = _collected;
            else
            {
                // Task 180: the events saved when the COE was built, unless Rebuild asked for the report as it is now
                var rebuild = _rebuild;
                var keeps = Keeps;
                var (got, basis, now, fresh) = await Task.Run(() =>
                {
                    var now = keeps ? CoeStore.SourceOf(sessions) : "";
                    if (!keeps) return (CoeCollector.Collect(sessions, v.Focus, ct, CoeCollector.LaneCap, zone, layout.TierOf, rules.SameAppOtherParties), "", "", true);
                    CoeSnapshot? saved = null;
                    string? last = null;
                    try
                    {
                        if (!rebuild) saved = _scope.Store.Snapshot(Doc.CoeId, key);
                        if (saved is null && !rebuild) last = _scope.Store.LastSource(Doc.CoeId);
                    }
                    catch (Exception e) when (e is InvalidDataException or SqliteException) { }   // saved events that no longer read: collected again and replaced
                    if (saved is not null) return (saved.Graph, saved.Source, now, false);
                    var got = CoeCollector.Collect(sessions, v.Focus, ct, CoeCollector.LaneCap, zone, layout.TierOf, rules.SameAppOtherParties);
                    // a view first read after the report changed is compared with the report the COE was built on
                    var basis = last ?? now;
                    try { _scope.Store.SaveSnapshot(Doc.CoeId, key, basis, got); }
                    catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException or ArgumentException) { }   // shown anyway; collected again next time
                    return (got, basis, now, true);
                }, ct);
                if (rebuild && n == _load) _rebuild = false;   // a Rebuild cut by a newer load stays asked for
                collected = got;
                if (CoeStore.ReportChanged(basis, now) is { } at)
                {
                    var when = CoeLinker.When(new DateTimeOffset(at).ToUnixTimeSeconds(), zone)[..16];
                    changed = fresh
                        ? Core.Loc.T("The report changed on {0}, after this COE was built: this view was read from the report as it is now, the other views and the AI answers from the report of then.", when)
                        : Core.Loc.T("The report changed on {0}, after this COE was built: the COE shows the data of then.", when);
                }
            }
            if (n != _load) return;
            if (!ReferenceEquals(collected, _collected)) ReportChanged = changed;
            _collected = collected;
            _focusKey = key;
            var excluded = Doc.Exclusions.Select(e => (e.Device, e.TableName, e.RowId)).ToHashSet();
            var g = collected with { Events = collected.Events.Where(e => !excluded.Contains((e.Ref.Device, e.Ref.TableName, e.Ref.RowId))).ToList() };
            var exclusions = Doc.Exclusions;
            // the phones by model and name, the labels now after them (a device can be renamed)
            IReadOnlyList<string> names = await Task.Run(() => _devices.Select(d => d.Shown).ToList(), ct);
            var named = collected with { Names = names };
            var links = await Task.Run(() => CoeLinker.Link(named, rules, zone, exclusions, ct), ct);   // on the collected graph: excluded is hidden, not absent
            if (n != _load) return;
            links = [.. links, .. AiLinks(collected, layout)];
            var story = await Task.Run(() => CoeStoryBuilder.Build(g, links, rules, named.Names, zone), ct);
            if (n != _load) return;
            Graph = g;
            Links = links;
            if (!ReferenceEquals(Story, story))
            {
                // Task 50 B: the Story opens on the persons of the focus approved in this version, when the Story has them
                var focus = (layout.Focus ?? []).Select(f => CoeStoryBuilder.PersonOf(g, f.PartyIn(g))).Where(k => story.People.Any(p => p.Key == k)).ToHashSet();
                StoryFocus = focus.Count > 0 ? focus : NoFocus;
            }
            Story = story;
            var rows = CoeSynopsis.Build(g, story, e => TierOf(e) != CoeTier.Hidden, zone);
            var devs = _devices.Select(d => d.Session).ToList();
            var thumbs = await Task.Run(() => CoeThumbs.Of(rows, devs), ct);
            if (n != _load) return;
            Synopsis = [.. rows.Select(r => new CoeSynopsisLine(r.Role, r.Text,
                r.Epoch is { } t ? CoeLinker.When(t, zone)[..16] : "", r.Ref is { } at ? RefText(at) : "", r.Ref is { } k ? CoeReview.KeyOf(k) : "", r.Inferred, r.Right)
                { AnchorThumb = r.Image is { } im ? thumbs.GetValueOrDefault((im.AnchorDevice, im.AnchorRefId)) : null,
                  SimilarThumb = r.Image is { } im2 ? thumbs.GetValueOrDefault((im2.Device, im2.RefId)) : null })];
            OnPropertyChanged(nameof(Synopsis));
            StoryOrigin = [.. (g.Element?.Origin ?? []).Select(f => new CoeSynopsisLine(f.IsHeading ? CoeSynopsisRole.Group : CoeSynopsisRole.Fact, f.Text,
                f.Epoch is { } t ? CoeLinker.When(t, zone)[..16] : "", "", f.Ref is { } k ? CoeReview.KeyOf(k) : "", false))];
            OnPropertyChanged(nameof(StoryOrigin));
            OnPropertyChanged(nameof(LimitsStory));
            OnPropertyChanged(nameof(HasParts));
            OnPropertyChanged(nameof(PartText));
            OnPropertyChanged(nameof(UnrelatedText));
            OnPropertyChanged(nameof(WindowsText));
            OnPropertyChanged(nameof(StorySummary));
            OnPropertyChanged(nameof(Anchor));
            Zone = zone;
            // an element has no period: the halo goes to what is close to one of the times of the records that name it
            _anchorTimes = g.Period is null ? [.. g.Events.Where(e => e.IsAnchor).SelectMany(e => e.OtherTimes.Prepend(e.Epoch)).Order()] : [];
            OnPropertyChanged(nameof(UndatedRows));
            OnPropertyChanged(nameof(UndatedHead));
            if (Viewport is null || !Viewport.Segments.SequenceEqual(g.Segments)) Viewport = new CoeViewport(g.Segments);
            Info = (note is null ? "" : note + " ") + Core.Loc.T("{0} events, {1} links", g.Events.Count, links.Count);
            Arrange();
            _ = LoadPhotosAsync(g);
        }
        catch (OperationCanceledException) { }               // a newer load took over
        // any exception: the task is not awaited (Changed), so one left out of a list would be lost with Info stuck on "Collecting…";
        // the graph of the previous version goes, not to be read (and excluded from) under this version's header
        catch (Exception e) when (n == _load)
        {
            Info = e.Message;
            Graph = null;
            Links = [];
            Story = null;
            Synopsis = StoryOrigin = [];
            OnPropertyChanged(nameof(Synopsis));
            OnPropertyChanged(nameof(StoryOrigin));
            OnPropertyChanged(nameof(StorySummary));
            OnPropertyChanged(nameof(UndatedRows));
            OnPropertyChanged(nameof(UndatedHead));
            Technical = [];
            _lanes = [];
            _clusterOf = [];
            GraphChanged?.Invoke();
        }
        finally
        {
            if (n == _load) Busy = false;
        }
    }

    /// <summary>What the canvas draws: per lane the events shown in time order (Hidden ones only on request), the groups, the badge counts.</summary>
    void Arrange()
    {
        if (Graph is not { } g) return;
        // the anchor and the events tied to it are drawn whatever their kind's tier (a Web History record anchor is 'other', Hidden)
        // network/battery/usage statistics (thousands of 2 h buckets): alone only when a user event of the same app falls in the bucket,
        // the rest grouped by run of buckets (user, 30/11)
        var linked = CoeClusters.LinkedBulk(g.Events, e => TierOf(e) != CoeTier.Hidden);
        bool Single(CoeEvent e) => e.IsAnchor || IsHighlighted(e) || linked.Contains(e.Ref);
        bool Shown(CoeEvent e) => ShowTechnical || Single(e) || TierOf(e) != CoeTier.Hidden;
        var shown = g.Events.Where(Shown).ToList();
        _lanes = shown.GroupBy(e => e.Lane).ToDictionary(x => x.Key, x => (IReadOnlyList<CoeEvent>)x.OrderBy(e => e.Epoch).ToList());
        // the anchor, the highlighted and the linked statistics are never inside a closed group: their glyph and gold ring stay visible
        _clusterOf = CoeClusters.Of(shown.Where(e => !Single(e)).ToList(), ClusterSeconds).Where(c => c.Count > 1)
            .SelectMany(c => c.Select(e => (e.Ref, Group: c))).ToDictionary(x => x.Ref, x => x.Group);
        var hidden = g.Events.Where(e => !Single(e) && TierOf(e) == CoeTier.Hidden).Select(e => e.Epoch).Order().ToList();
        var technical = new List<(CoeSegment Segment, int Count)>();
        var i = 0;
        foreach (var sg in g.Segments)   // disjoint, in time order: one pass over the times (an element has thousands of segments)
        {
            while (i < hidden.Count && hidden[i] < sg.From) i++;
            var first = i;
            while (i < hidden.Count && hidden[i] <= sg.To) i++;
            if (i > first) technical.Add((sg, i - first));
        }
        Technical = technical;
        GraphChanged?.Invoke();
    }

    partial void OnShowTechnicalChanged(bool value) => Arrange();

    public IReadOnlyList<CoeEvent> LaneEvents(CoeLane lane) => _lanes.TryGetValue(lane, out var l) ? l : Array.Empty<CoeEvent>();
    /// <summary>The group of same-kind events close in time the event is in (null: alone): one circle with the count, listed at the
    /// side when clicked.</summary>
    public IReadOnlyList<CoeEvent>? ClusterOf(CoeEvent e) => _clusterOf.GetValueOrDefault(e.Ref);

    // Task 85: a group, on the lanes or in the graph, does not open on the drawing: its events are listed at the side, in time order
    [ObservableProperty] private string listTitle = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasList))] private IReadOnlyList<CoeListRow> listRows = [];
    [ObservableProperty] private CoeListRow? listSelected;
    public bool HasList => ListRows.Count > 0;

    /// <summary>A group's events in the list at the side: navigation, no version.</summary>
    public void ShowList(IReadOnlyList<CoeEvent> events)
    {
        if (events.Count == 0) return;
        var e = events[0];
        ListTitle = (IsJoint && e.Ref.Device < Devices.Count ? Devices[e.Ref.Device].Shown + " · " : "") + Core.Loc.T("{0}: {1} events", KindText(e.Lane, e.Kind), events.Count);
        ListRows = CoeNets.List(events, [.. Devices.Select(d => d.Shown)], Zone);
    }

    /// <summary>"Records of this file" (Task 19): every record of the COE holding the file of the event selected, on any phone,
    /// in the list at the side by time, each opening in the details.</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedEvent))]
    void FileRecords()
    {
        if (Selected is not { } e || Graph is not { } g) return;
        var same = CoeNets.SameFile(e, g.Events, Links);
        if (same.Count == 0) { Status = Core.Loc.T("The event selected names no file."); return; }
        ListTitle = Core.Loc.T("Records of this file: {0}", same.Count);
        ListRows = CoeNets.List(same, [.. Devices.Select(d => d.Shown)], Zone);
    }

    partial void OnListSelectedChanged(CoeListRow? value) { if (value is not null) Select(value.Event); }
    [RelayCommand] void CloseList() => ListRows = [];
    [RelayCommand] void OpenListed(CoeListRow? row) { if (row is not null) Open(row.Event); }

    /// <summary>Device kinds: the version's tier, else the catalogue's. Kinds of the other lanes: Primary unless the version set one.</summary>
    public CoeTier TierOf(CoeEvent e) => Doc.Layout.TierOf(e.Lane, e.Kind);

    /// <summary>Drawn with the gold ring: tied to the record anchor by the collector, or highlighted in the version.</summary>
    public bool IsHighlighted(CoeEvent e) => e.Highlighted || IsMarked(e)
        || ProposalShown?.Highlight?.Any(h => CoeLayout.Same(h.Ref, e.Ref)) == true;   // previewed: the gold ring of the proposal
    /// <summary>The AI proposal shown would hide it (a record or its kind): drawn faded until approved or left.</summary>
    public bool IsProposedHidden(CoeEvent e) => ProposalShown is { } p
        && (p.Hide?.Any(h => CoeLayout.Same(h.Ref, e.Ref)) == true || p.HideKinds?.Any(k => k.Lane == e.Lane && k.Kind == e.Kind) == true);
    /// <summary>Highlighted in the version (the only highlight "Remove highlight" can take away).</summary>
    public bool IsMarked(CoeEvent e) => Doc.Layout.Marks(e.Ref);
    /// <summary>Close to the anchor's event: inside the Period, or for a record anchor (an instant) within <see cref="NearSeconds"/> of it
    /// (spec §5: "a ridosso di un evento dell'ancoraggio").</summary>
    public bool InPeriod(CoeEvent e) => Graph?.Period is { } p
        ? (p.From == p.To ? Math.Abs(e.Epoch - p.From) <= NearSeconds : e.Epoch >= p.From && e.Epoch <= p.To)
        : NearAnchor(e.Epoch);
    public const long NearSeconds = 60;
    long[] _anchorTimes = [];   // a COE on an element or a file: the times of the records that name it, sorted

    bool NearAnchor(long t)
    {
        var i = Array.BinarySearch(_anchorTimes, t);
        if (i >= 0) return true;
        i = ~i;   // the first anchor time after t
        return i < _anchorTimes.Length && _anchorTimes[i] - t <= NearSeconds || i > 0 && t - _anchorTimes[i - 1] <= NearSeconds;
    }

    /// <summary>A COE on an element, a file, a place or an app: the records found for it that hold no time. They are on no
    /// lane: listed under the canvas, a click shows the record in the details pane.</summary>
    public IReadOnlyList<CoeSourceRow> UndatedRows => Graph?.Element is { } el
        ? [.. el.Undated.Select(u => new CoeSourceRow(CoeReview.KeyOf(u.Ref), RefText(u.Ref) + (u.Label == "" ? "" : " · " + u.Label)))] : [];
    /// <summary>The heading of that list ("": nothing to list), with those left out beyond the cap.</summary>
    public string UndatedHead => Graph?.Element is not { Undated.Count: > 0 } el ? ""
        : Core.Loc.T("Records with no date found for {0}: {1}", string.Join("; ", Doc.Current.Focus.Anchors
            .Where(a => CoeAnchorMatch.IsElement(a.Kind)).Select(a => a.Shown)), el.Undated.Count + el.UndatedLeft)
            + (el.UndatedLeft > 0 ? " · " + Core.Loc.T("the first {0} are listed", el.Undated.Count) : "");

    /// <summary>A kind as the Types panel and the tooltip show it (CoeKinds.KindText, also used by the link explanations).</summary>
    public static string KindText(CoeLane lane, string kind) => CoeKinds.KindText(lane, kind);

    public static string LaneText(CoeLane lane) => CoeKinds.LaneText(lane);

    /// <summary>The device the event is on.</summary>
    /// <summary>The pictures of the communications' parties not looked up yet, from the records of the device holding the party's first
    /// event: the chat app's profile photo, else the contact's (ChatViewModel.LoadPeopleAsync). A party with neither keeps its initial.</summary>
    async Task LoadPhotosAsync(CoeGraph g)
    {
        var wanted = g.Events.Where(e => e.Lane == CoeLane.Communications && e.Party != "" && _photoTried.Add(e.Party)
            && e.Ref.Device >= 0 && e.Ref.Device < _devices.Count).ToList();
        if (wanted.Count == 0) return;
        var found = await Task.Run(() =>
        {
            var pics = new Dictionary<string, System.Windows.Media.ImageSource>();
            foreach (var table in wanted.GroupBy(e => (e.Ref.Device, e.Ref.TableName)))
            {
                var s = _devices[table.Key.Device].Session;
                if (s.Manifest.Artifacts.FirstOrDefault(a => a.TableName == table.Key.TableName) is not { } chat) continue;
                try
                {
                    using var con = s.OpenDb();
                    var dir = new ContactDirectory(con, s, chat);
                    var photos = new ProfilePhotos(con, s, chat.Category);
                    foreach (var e in table)
                    {
                        var id = e.Party.StartsWith("tel:", StringComparison.Ordinal) ? e.Party[4..] : e.Party[(e.Party.IndexOf('|') + 1)..];
                        var pic = photos.FindParty(e.App, e.Party)?.Picture ?? dir.Find(id)?.Picture;
                        if (pic is not null && GalleryViewModel.Thumb(s, pic, 96) is { } img) pics[e.Party] = img;
                    }
                }
                catch (SqliteException) { }   // contacts unreadable: the parties keep their initials
            }
            return pics;
        });
        foreach (var (party, img) in found) _photos[party] = img;
        if (found.Count > 0) GraphChanged?.Invoke();
    }

    CaseSession? SessionOf(CoeEvent e) => SessionOf(e.Ref);
    CaseSession? SessionOf(CoeRef r) => r.Device >= 0 && r.Device < _devices.Count ? _devices[r.Device].Session : null;
    ArtifactInfo? ArtifactOf(CoeEvent e) => ArtifactOf(e.Ref);
    ArtifactInfo? ArtifactOf(CoeRef r) => SessionOf(r)?.Manifest.Artifacts.FirstOrDefault(a => a.TableName == r.TableName);

    /// <summary>Click on an event: its record in the details pane.</summary>
    public void Select(CoeEvent e)
    {
        Selected = e;
        if (ArtifactOf(e) is { } a)
        {
            Details.ShowRecord(SessionOf(e)!, a, e.Ref.RowId);
            Details.AddNotes(Core.Loc.T("AI in the COE"), NotesOf(e), ReviewHead);
        }
        GraphChanged?.Invoke();
    }

    /// <summary>Double-click: a communication opens its chat, a position the map centred on it, anything else (a photo with a
    /// GPS position too) its details.</summary>
    public void Open(CoeEvent e)
    {
        if (ArtifactOf(e) is not { } a) return;
        if (e.Lane == CoeLane.Communications && a.Conversation is not null) _ = OpenChat(e);
        else if (e.Lane == CoeLane.Positions && e.Where is { } w) _main.NavigateToMap(a, w);
        else Select(e);
    }


    /// <summary>The one chat the communication is in, as its own chat tab (the chat list is built as the artifact view builds it).</summary>
    public async Task OpenChat(CoeEvent e)
    {
        if (ArtifactOf(e) is not { Conversation: not null } a) { Select(e); return; }
        try
        {
            var s = SessionOf(e)!;
            var set = await Task.Run(() => { using var con = s.OpenDb(); return ConversationBuilder.Build(con, s, a, ChatLimit); });
            if (set.Conversations.FirstOrDefault(c => c.Messages.Any(m => m.RowId == e.Ref.RowId)) is { } chat)
                _main.OpenChat(new ChatViewModel(_main, s, a, chat, set.Columns, set.Truncated));
            else Status = Core.Loc.T("The chat of this record is not among the first {0:N0} messages of {1}.", ChatLimit, a.Name);
        }
        catch (Exception x) { Status = Core.Loc.T("Could not read {0}: {1}", a.Name, x.Message); }   // not awaited by its callers: nothing is lost
    }

    /// <summary>"Exclude…": the reason is required and saved with the new version; an empty one excludes nothing.</summary>
    public void Exclude(CoeEvent e, string why)
    {
        if (string.IsNullOrWhiteSpace(why)) { Status = Core.Loc.T("No reason given: nothing was excluded."); return; }
        Change(() => Doc.Exclude(e.Ref, LabelOf(e), why));
    }

    public void Highlight(CoeEvent e) => Change(() => Doc.Highlight(e.Ref, LabelOf(e)));

    public void OpenCoeOn(CoeEvent e)
    {
        if (ArtifactOf(e) is { } a) _main.OpenCoeOnRecord(_scope, SessionOf(e)!, a, e.Ref.RowId);
    }

    /// <summary>"Open COE on this place": a new COE, in this COE's scope, on the records with a position close to the event's.</summary>
    public void OpenCoeOnPlace(GeoPoint at) => _ = _main.OpenCoeOnPlace(_scope, at.Lat, at.Lon);

    /// <summary>The app a COE on an app can follow from the event: the package a device event names, else the app of the
    /// event's artifact ("" when it is of none: a call log, a system table).</summary>
    public string AppOf(CoeEvent e) =>
        e.App != "" && CoeKinds.PackageIn(e.App) == e.App ? e.App : ArtifactOf(e) is { } a ? CrossDevice.AppOf(a) ?? "" : "";

    /// <summary>"Open COE on the app …": a new COE, in this COE's scope, on the app's records.</summary>
    public void OpenCoeOnApp(string app) => _ = _main.OpenCoeOnElement(_scope, "app:" + app);

    /// <summary>Double-click on the time axis: a new COE on the part of the axis on screen, in this COE's zone (its label too).</summary>
    public void OpenCoeOnView()
    {
        if (Viewport is { } vp)
            _main.OpenCoeOnPeriod(_scope, vp.From, vp.To, $"{CoeLinker.When(vp.From, Zone)} → {CoeLinker.When(vp.To, Zone)} {Zone.Id}", zone: Doc.Current.Zone);
    }

    string LabelOf(CoeEvent e) => $"{ArtifactOf(e)?.Name ?? e.Ref.TableName} #{e.Ref.RowId}";

    // ---- AI review (spec §8; docs/superpowers/plans/2026-11-10-coe-p6-ai-review.md) ----
    CancellationTokenSource? _aiCts;
    [ObservableProperty] private bool reviewing;
    /// <summary>Beside "AI review" while a request runs: which one and where it is (loading the model, waiting, which part); "" otherwise.</summary>
    [ObservableProperty] private string running = "";
    string _job = "";
    (int Part, int Parts)? _allParts;   // "Review all parts": the part of the COE being reviewed

    /// <summary>A step of the request running: in the status bar, and beside "AI review" with the request's name.</summary>
    void Step(string text)
    {
        Status = text;
        Running = Core.Loc.T("In progress: {0}", _job) + " · " + text;
    }

    /// <summary>The last message on this COE, shown at the foot of its window (the main window's status bar is behind it) and
    /// in the main window's.</summary>
    [ObservableProperty] private string status = "";
    partial void OnStatusChanged(string value) => _main.Status = value;
    /// <summary>The account of the review of this version, or of its nearest ancestor reviewed, as revised by the examiner ("": none).</summary>
    public string ReviewText { get; private set; } = "";
    public string ReviewHead { get; private set; } = "";
    public bool HasReview => ReviewText != "";
    /// <summary>The review shown as points, each with the records it cites under it: a click selects the event.</summary>
    public IReadOnlyList<CoePointRow> Points { get; private set; } = [];
    public IReadOnlyList<CoeProposalRow> ProposalRows { get; private set; } = [];
    /// <summary>The proposal of the version shown, previewed on the canvas until approved (null: not a proposal).</summary>
    public CoeProposal? ProposalShown => Doc.Current.IsProposal ? Doc.Layout.Proposal : null;
    /// <summary>P6: the lanes from the top on the canvas: those of the proposal shown (a preview), else the version's.</summary>
    public IReadOnlyList<CoeLane> LanesShown => ProposalShown?.LaneOrder?.Lanes ?? Doc.Layout.LaneOrder;
    public bool IsProposal => ProposalShown is not null;
    public string Caveat => AiViewModel.Caveat;

    /// <summary>The links the AI proposed: approved (the version's AiLinks) and, in a proposal, those to approve; drawn on the events
    /// collected now (same device, table and row), left out when an end is not among them.</summary>
    static IEnumerable<CoeLink> AiLinks(CoeGraph g, CoeLayout layout)
    {
        var at = g.Events.GroupBy(e => (e.Ref.Device, e.Ref.TableName, e.Ref.RowId)).ToDictionary(x => x.Key, x => x.First().Ref);
        IEnumerable<(CoeRef A, CoeRef B, string Reason)> Ends(IEnumerable<CoeProposedLink>? ls) =>
            from l in ls ?? []
            let a = at.GetValueOrDefault((l.From.Device, l.From.TableName, l.From.RowId))
            let b = at.GetValueOrDefault((l.To.Device, l.To.TableName, l.To.RowId))
            where a is not null && b is not null
            select (a, b, l.Reason);
        return Ends(layout.AiLinks).Select(x => new CoeLink(x.A, x.B, CoeLinkKind.AiProposed, "AI", Core.Loc.T("Approved, proposed by the AI: {0}", x.Reason), null, null))
            .Concat(Ends(layout.Proposal?.Links).Select(x =>
                new CoeLink(x.A, x.B, CoeLinkKind.AiProposed, "AI?", Core.Loc.T("Proposed by the AI, not approved: {0}", x.Reason), null, null)));
    }

    /// <summary>The examiner's question or request to the AI on the COE shown (spec §9).</summary>
    [ObservableProperty] private string request = "";

    /// <summary>What the AI is asked on a COE (Task 181): its account (Describe), which events matter with a reorganization
    /// (Review), a reorganization the examiner asks for, or the answer to a question from every record of the window.</summary>
    enum AiJob { Describe, Review, Reorganize, Question }

    [RelayCommand]
    Task Review() => Ask(AiJob.Review, null);

    /// <summary>"Explain the COE with AI" (Task 181): the account of the COE under fixed headings, no reorganization.</summary>
    [RelayCommand]
    Task Describe() => Ask(AiJob.Describe, null);

    /// <summary>How the AI reads a COE too large for one request (Task 181), kept in AI settings.</summary>
    public IReadOnlyList<CoeAiMode> AiModes { get; } = [CoeAiMode.Quick, CoeAiMode.Thorough, CoeAiMode.Continuous];
    public CoeAiMode AiMode
    {
        get => Settings.Current.Ai.CoeAiMode;
        set { Settings.Current.Ai.CoeAiMode = value; Settings.Current.Save(); OnPropertyChanged(); }
    }

    (AiJob Job, string? Request, CoeSegment? Window)? _lastAsk;   // "Run again": the last job, asked anew past its saved answer

    /// <summary>"Run again" (Task 181): the last job that found its saved answer, sent to the AI anew.</summary>
    [RelayCommand]
    Task RunAgain() => _lastAsk is var (job, request, window) ? Ask(job, request, window, anew: true) : Task.CompletedTask;
    [ObservableProperty] private bool canRunAgain;

    int _reviewsSaved;

    /// <summary>Task 112, "Review all parts": one AI review per part, from the first, each saved in the part's own version;
    /// asked once for all, it stops at the first review not saved (stopped, failed, refused).</summary>
    [RelayCommand]
    async Task ReviewAllParts()
    {
        if (Graph?.Element is not { Parts: > 1 } el) { await Review(); return; }
        var ai = Settings.Current.Ai;
        if (!ai.Enabled || ai.ProviderOf(ai.CoeRole) is not { } p) { await Review(); return; }   // Ask says what is missing
        if (!AiViewModel.Confirm(p.Provider, Core.Loc.T("The Chain of Events {0}, all its {1} parts (one review each)", Doc.Name, el.Parts))) return;
        for (var i = 0; i < el.Parts; i++)
        {
            try { Doc.SetPart(i); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or SqliteException) { Status = e.Message; return; }
            Refill();
            _main.RefreshCoeLists();
            await ReloadAsync();
            var saved = _reviewsSaved;
            _allParts = (i + 1, el.Parts);
            try { await Ask(AiJob.Review, null, confirmed: true); }
            finally { _allParts = null; }
            if (_reviewsSaved == saved) return;
        }
        Status = Core.Loc.T("All {0} parts reviewed, each in its own version. Review aid, not a finding.", el.Parts);
    }

    /// <summary>"Ask the AI": the question typed, answered from every record of the COE, each statement with its sources.</summary>
    [RelayCommand]
    Task AskAi() => Typed(AiJob.Question);

    /// <summary>"Reorganize with AI": the request typed, answered with a reorganization to approve.</summary>
    [RelayCommand]
    Task Reorganize() => Typed(AiJob.Reorganize);

    /// <summary>"Explain in the context of the COE" (Task 50): the event selected in the Lanes, the Story or the Graph, asked as a
    /// question from every record of the window, so its answer is cited, checked and kept as the other answers.</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedEvent))]
    Task Explain() => Selected is { } e ? Ask(AiJob.Question, AiText.CoeExplain(CoeReview.KeyOf(e.Ref))) : Task.CompletedTask;
    bool HasSelectedEvent() => Selected is not null;

    /// <summary>Task 112, step 3, "Explain the links to the anchor": one line per group of events by how they tie to the anchor
    /// (link and rule, same contact, same file, only time), cited, from every record of the window.</summary>
    [RelayCommand]
    Task ExplainLinks() => Ask(AiJob.Question, AiText.CoeLinksToAnchor());

    /// <summary>Task 112, step 5: a COE on several subjects, "Each subject in each phase".</summary>
    public bool HasSubjects => Doc.Current.Focus.Anchors.Count(a => a.Kind == CoeAnchorKind.Subject) > 1;

    [RelayCommand]
    Task SubjectsByPhase() => Ask(AiJob.Question, AiText.CoeSubjectsByPhase());

    /// <summary>Task 112, right click on an event, "Before and after": only the events of the minutes around it are sent; the
    /// minutes from AI settings, asked each time when set so there.</summary>
    public Task AskAround(CoeEvent e)
    {
        var ai = Settings.Current.Ai;
        var minutes = ai.CoeAroundMinutes;
        if (ai.CoeAroundAsk)
        {
            var typed = Views.InputWindow.Ask(Core.Loc.T("Before and after"), Core.Loc.T("Minutes before and after the event:"),
                minutes.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (typed is null) return Task.CompletedTask;
            if (!int.TryParse(typed.Trim(), out minutes) || minutes < 1) { Status = Core.Loc.T("Write the minutes as a number."); return Task.CompletedTask; }
        }
        var span = Math.Min(minutes, 10_080) * 60L;
        return Ask(AiJob.Question, AiText.CoeAround(CoeReview.KeyOf(e.Ref), minutes), new CoeSegment(e.Epoch - span, e.Epoch + span));
    }

    /// <summary>Task 112, right click on an event: where it comes from, and how it is tied to the anchor.</summary>
    public Task AskOrigin(CoeEvent e) => Ask(AiJob.Question, AiText.CoeOrigin(CoeReview.KeyOf(e.Ref)));
    public Task AskTies(CoeEvent e) => Ask(AiJob.Question, AiText.CoeTies(CoeReview.KeyOf(e.Ref)));
    public Task AskExplain(CoeEvent e) => Ask(AiJob.Question, AiText.CoeExplain(CoeReview.KeyOf(e.Ref)));

    Task Typed(AiJob job)
    {
        if (Request.Trim() != "") return Ask(job, Request.Trim());
        Status = Core.Loc.T("Write what to ask the AI about this COE.");
        return Task.CompletedTask;
    }

    /// <summary>Sends the COE to the text model of AI settings (pseudonymized as every AI job, a remote provider confirmed, the
    /// send logged). A review or a request sends the COE as shown, and the reorganization proposed becomes a child version to
    /// approve; a question sends every record of the window with all its fields, and its answer is kept with a child version.
    /// The account is an AI result of device 0. Too large for the model: sent in parts, each with the answer so far.</summary>
    async Task Ask(AiJob job, string? request, CoeSegment? window = null, bool confirmed = false, bool anew = false)
    {
        // one request at a time on a COE: a second one is said, not dropped in silence
        if (Reviewing) { Status = Core.Loc.T("An AI request is already in progress on this COE: wait for it, or stop it."); return; }
        CanRunAgain = false;
        var ai = Settings.Current.Ai;
        if (!ai.Enabled) { Status = Core.Loc.T("AI is off in AI settings."); return; }
        var role = ai.CoeRole;   // Task 115: the COE's own model, else the text model
        if (ai.ProviderOf(role) is not { } p || role.Model.Trim() == "") { Status = Core.Loc.T("Choose a {0} model in AI settings.", Core.Loc.T("text")); return; }
        if (Graph is not { } g || Busy) { Status = Core.Loc.T("Wait for the events to be collected."); return; }
        var (model, version, name) = (role.Model, Doc.Current.Id, Doc.Name);
        IReadOnlyList<CoeLink> plain = [.. Links.Where(l => l.Kind != CoeLinkKind.AiProposed)];
        IReadOnlyList<string> labels = [.. _devices.Select(d => d.Shown)];   // read when the events were collected
        var (story, layout, zone) = (Story, Doc.Layout, Zone);
        var question = job == AiJob.Question;
        var artifacts = _devices.Select(d => d.Session.Manifest.Artifacts.GroupBy(a => a.TableName).ToDictionary(x => x.Key, x => x.First().Name)).ToList();
        string SourceOf(CoeRef r) => r.Device >= 0 && r.Device < artifacts.Count ? artifacts[r.Device].GetValueOrDefault(r.TableName, "") : "";
        var sent = CoeReview.Serialize(g, plain, layout, labels, zone, story, full: question, artifact: SourceOf, excluded: Doc.Exclusions.Count, window: window);
        if (window is not null && sent.Keys.Count == 0) { Status = Core.Loc.T("No event in the minutes around this one."); return; }
        var store = AiStore.For(_devices[0].Session);
        var kind = job switch { AiJob.Describe => "COE description", AiJob.Review => "COE review", AiJob.Reorganize => "COE request", _ => "COE question" };
        var mode = ai.CoeAiMode;
        var scope = _scope.AiPrefix(Doc.CoeId) + name;
        // Task 181: the same job on the same events, in the same mode, to the same model: its saved answer, unless asked again
        var sha = AiStore.InputSha(kind, mode.ToString(), request ?? "", ai.AnswerLanguage, sent.Text);
        try
        {
            if (!anew && store.SavedAnswer(scope, kind, model, sha) is { } old
                && Doc.Versions.FirstOrDefault(v => v.AiResultId == old.Id && v.AiDb == store.Path) is { } saved)
            {
                Doc.Open(saved.Id);
                Changed();
                _main.RefreshCoeLists();
                (_lastAsk, CanRunAgain) = ((job, request, window), true);
                _reviewsSaved++;   // "Review all parts" goes on to the next part
                Status = Core.Loc.T("Saved answer of {0} ({1}): the same events, mode and model. Run again to ask the AI anew.", ValueFormatter.FormatTime(old.At), old.Model);
                return;
            }
        }
        catch (SqliteException e) { Status = Core.Loc.T("Failed: {0}", e.Message); return; }
        var perChar = store.SecondsPerChar(model);
        var estimate = perChar is { } spc ? " " + Core.Loc.T("About {0:N0} minutes from the last answers of this model.", Math.Max(1, spc * sent.Text.Length / 60)) : "";
        if (!confirmed && !AiViewModel.Confirm(p.Provider, Core.Loc.T("The Chain of Events {0} ({1} events)", name, sent.Keys.Count) + estimate)) return;
        var ct = (_aiCts = new CancellationTokenSource()).Token;
        Reviewing = true;
        _job = job switch
        {
            AiJob.Review => _allParts is var (part, parts) ? Core.Loc.T("review of part {0} of {1}", part, parts) : Core.Loc.T("review of the COE"),
            AiJob.Describe => Core.Loc.T("description of the COE"),
            AiJob.Reorganize => Core.Loc.T("reorganization request"),
            _ => Core.Loc.T("question to the AI"),
        };
        Step(Core.Loc.T("Connecting to {0}…", model));
        try
        {
            var sessions = _devices.Select(d => d.Session).ToList();
            var client = await Task.Run(() => ai.Client(p, sessions, store), ct);
            var context = await client.ContextOf(model, ct);
            var plainText = job is AiJob.Question or AiJob.Describe;   // no reorganization in the answer
            string Prompt(string events) => job switch
            {
                AiJob.Describe => AiText.CoeDescribe(events, ai.AnswerLanguage),
                AiJob.Review => AiText.CoeReview(events, ai.AnswerLanguage),
                AiJob.Reorganize => AiText.CoeRequest(events, request!, ai.AnswerLanguage),
                _ => AiText.CoeAsk(events, request!, ai.AnswerLanguage),
            };
            var prompt = Prompt(sent.Text);
            if (context is null || context < AiText.ContextFor(prompt.Length))
            {
                // LM Studio: the model (re)loaded with the context the whole COE and its answer need (up to the model's maximum),
                // not with LM Studio's default nor a smaller one left loaded. ponytail: no cap from the machine's memory; LM Studio refusing the load is the cap
                Step(Core.Loc.T("Loading {0}…", model));
                context = await client.LoadWith(model, AiText.ContextFor(prompt.Length), ct) ?? context;
            }
            // what the loaded model takes with room left for its answer (CharsFor: the inverse of ContextFor). Too large still: in
            // parts, each with the answer so far (ponytail: half of a request for the part, half for that answer)
            var room = context is { } loaded ? AiText.CharsFor(loaded) : 60_000;
            string TextOf(string a) => plainText ? a : CoeReview.Split(a).Text;
            if (prompt.Length > room && mode != CoeAiMode.Continuous)
            {
                await Sliced();
                return;
            }
            IReadOnlyList<string> parts = prompt.Length <= room ? [sent.Text]
                : CoeReview.Parts(sent.Text, Math.Max(2_000, (room - Prompt("").Length) / 2));
            prompt = Prompt(parts[0]);
            var keys = sent.Keys.Keys.ToHashSet(StringComparer.Ordinal);
            long sendId = 0;   // the first send's: the result's
            var lastSent = 0;
            // one request: part i of ps, alone (a first request) or with the answer so far to update. Every part leaves, every part is logged
            async Task<string> Send(IReadOnlyList<string> ps, int i, string soFar)
            {
                var sending = soFar == "" ? Prompt(ps[i]) : AiText.CoeContinue(prompt, soFar, ps[i], json: !plainText);
                lastSent = sending.Length;
                var id = store.LogSend(p.Provider, model, kind, sending, client.Mask);
                if (i == 0) sendId = id;
                Step(ps.Count == 1 ? Core.Loc.T("Waiting for {0}…", model) : Core.Loc.T("Waiting for {0}: part {1} of {2}…", model, i + 1, ps.Count));
                return AiText.CoeHeadingsIn(await client.Chat(model, AiText.SystemIn(ai.AnswerLanguage), sending, null, ct, context), ai.AnswerLanguage);
            }
            // a part refused, or cut even with all the context the model takes (Chat reloaded it), goes again in smaller ones; an
            // answer that no longer fits with another part is closed and a new one started: never an answer left half or lost
            CoeAnswers got;
            try { got = await CoeReview.InParts(parts, Send, TextOf, keys); }
            catch (AiException e) when (AiText.ContextRefused(e.Message))   // one line alone too large for the model, nothing answered
            {
                var (needs, has) = (AiText.ContextFor(lastSent), context?.ToString("N0") ?? "?");
                Status = question
                    ? Core.Loc.T("{0} refused the COE: it needs a context of about {1:N0} tokens and the model has {2}. Load the model with a larger context, or narrow Before and After, then ask again.", model, needs, has)
                    : Core.Loc.T("{0} refused the COE: it needs a context of about {1:N0} tokens and the model has {2}. Load the model with a larger context, or hide types or narrow Before and After, then review again.", model, needs, has);
                return;
            }
            var (n, cut) = (got.Answers.Count, got.Cut);
            var answer = n == 1 ? got.Answers[0] : "";
            // several answers: each under its number, their reorganizations merged into one (Task 181)
            var (text, json) = n > 1
                ? (string.Join("\n\n", got.Answers.Select((a, k) => Core.Loc.T("Answer {0} of {1}:", k + 1, n) + "\n" + TextOf(a))),
                   plainText ? null : JsonArray(got.Answers.Select(a => CoeReview.Split(a).Json)))
                : plainText ? (answer, (string?)null) : CoeReview.Split(answer);
            // lines with no source, or with a time none of their sources holds: asked once more, as every AI answer here; taken
            // only when it leaves fewer of them, keeps every record cited and (a review) still has its reorganization. In parts
            // or cut: not asked, it would not fit
            var (free, wrong) = (AiText.Uncited(text, keys), CoeReview.WrongTimes(text, sent, request));
            CoeProposal? merged = null;
            if (n > 1 && !plainText) merged = Merge(got.Answers.Select(a => (CoeReview.Split(a).Json, sent)));
            if (got.Parts == 1 && !cut && free.Count + wrong.Count > 0
                && AiText.CiteAgain(prompt, answer, free, wrong) is { } again && again.Length <= room)
            {
                store.LogSend(p.Provider, model, kind + " (sources asked again)", again, client.Mask);
                Step(Core.Loc.T("Waiting for {0}: sources asked again…", model));
                string second;
                try { second = await client.Chat(model, AiText.SystemIn(ai.AnswerLanguage), again, null, ct, context); }
                catch (Exception stop) when (stop is AiException or OperationCanceledException) { second = AiText.Cut; }   // the first answer stands, also when Stop ends this second request
                var (text2, json2) = plainText ? (second, (string?)null) : CoeReview.Split(second);
                if (!AiText.IsCut(second)
                    && AiText.Uncited(text2, keys).Count + CoeReview.WrongTimes(text2, sent, request).Count < free.Count + wrong.Count
                    && CoeReview.Lost(text, text2, keys).Count == 0 && (json is null || json2 is not null))
                    (text, json) = (text2, json2);
            }
            text = CoeReview.WithKept(text, CoeReview.Lost(string.Join("\n", got.Kept), text, keys));   // those the last answer cites again are not repeated
            var cutNote = cut ? " " + Core.Loc.T("The answer was cut off: the model's context was full; what it covers may be incomplete.") : "";
            Finish(text, json, merged, sent, keys, AiText.CoeReviewTask(prompt), sendId, n, cut, cutNote,
                n > 1 ? " " + Core.Loc.T("The COE was answered in {0} separate answers: an answer and a further part no longer fitted the model's context together.", n) : "", many: n > 1,
                reusable: true);

            // Quick or Thorough (Task 181): the COE in time slices, each answered alone, then a short synthesis; the
            // reorganizations merged without the AI
            async Task Sliced()
            {
                var quick = mode == CoeAiMode.Quick;
                var events = CoeReview.Selected(g, layout, story, question).Where(e => window is null || e.Epoch >= window.From && e.Epoch <= window.To).ToList();
                List<long> anchors = [.. events.Where(e => e.IsAnchor).Select(e => e.Epoch)];
                if (g.Period is { } period) anchors.AddRange([period.From, period.To]);
                var first = events.Count > 0 ? events[0].Epoch : 0;
                var cache = new Dictionary<CoeSegment, CoeSent>();
                CoeSent SliceOf(CoeSegment s) => cache.TryGetValue(s, out var c) ? c : cache[s] =
                    CoeReview.Serialize(g, plain, layout, labels, zone, story, full: question, artifact: SourceOf, excluded: Doc.Exclusions.Count, window: s,
                        condensed: quick && !question, overview: anchors.Count == 0 ? s.From == first : anchors.Any(a => a >= s.From && a <= s.To));
                var plan = CoeSlices.Plan(events, anchors, zone, s => Prompt(SliceOf(s).Text).Length + 512, room);
                // shortcut: the estimate counts the whole text; Quick sends less, so it is an upper bound
                var minutes = perChar is { } k ? Core.Loc.T(", about {0:N0} minutes in all", Math.Max(1, k * sent.Text.Length / 60)) : "";
                var limit = AiText.CoeSliceLimit(job switch
                {
                    AiJob.Describe => "describe", AiJob.Review => "review", AiJob.Reorganize => "reorganize", _ => "answer the question with",
                });
                var asking = job switch
                {
                    AiJob.Describe => "the account of the chain", AiJob.Review => "which events matter and which do not",
                    AiJob.Reorganize => "what was reorganized and why", _ => "the answer to the examiner's question",
                };
                long sendId = 0;
                async Task<string> Chat(string sending, int slice, int slices)
                {
                    var id = store.LogSend(p.Provider, model, kind + (slice == 0 ? " (synthesis)" : " (slice)"), sending, client.Mask);
                    if (sendId == 0) sendId = id;
                    Step(slice == 0 ? Core.Loc.T("Waiting for {0}: synthesis of {1} slices…", model, slices)
                                    : Core.Loc.T("Waiting for {0}: slice {1} of {2}{3}…", model, slice, slices, minutes));
                    return AiText.CoeHeadingsIn(await client.Chat(model, AiText.SystemIn(ai.AnswerLanguage), sending, null, ct, context), ai.AnswerLanguage);
                }
                var got = await CoeSlices.Ask(plan, [.. events.Select(e => e.Epoch)], SliceOf, Prompt, room, limit, zone, Chat,
                    answers => AiText.CoeSynthesis(asking, [.. answers.Select(TextOf)], question ? request : null, ai.AnswerLanguage));
                if (got.Slices.Count == 0) { Status = Core.Loc.T("Failed: {0}", got.Failed ?? ""); return; }
                var n = got.Slices.Count;
                string SliceHead(CoeSliceAnswer s, int i) =>
                    Core.Loc.T("Slice {0} of {1}, {2} - {3}:", i + 1, n, CoeLinker.When(s.Window.From, zone), CoeLinker.When(s.Window.To, zone));
                var text = (got.Synthesis is { } syn ? Core.Loc.T("Synthesis:") + "\n" + syn.Trim() + "\n\n"
                            : got.SynthesisCut ? Core.Loc.T("Synthesis cut: the slice answers follow.") + "\n\n" : "")
                    + string.Join("\n\n", got.Slices.Select((s, i) => (n > 1 ? SliceHead(s, i) + "\n" : "") + TextOf(s.Answer).Trim()));
                var all = CoeSlices.Union([.. got.Slices.Select(s => s.Sent)]);
                var json = plainText ? null : JsonArray(got.Slices.Select(s => CoeReview.Split(s.Answer).Json));
                var merged = plainText ? null : Merge(got.Slices.Select(s => (CoeReview.Split(s.Answer).Json, s.Sent)));
                var cut = got.Slices.Any(s => AiText.IsCut(s.Answer));
                var cutNote = cut ? " " + Core.Loc.T("The answer was cut off: the model's context was full; what it covers may be incomplete.") : "";
                var failed = got.Failed is { } why ? " " + Core.Loc.T("{0} slices were NOT read: the model failed ({1}). Ask again to read them.", got.Left, why) : "";
                Finish(text, json, merged, all, all.Keys.Keys.ToHashSet(StringComparer.Ordinal), AiText.CoeReviewTask(Prompt("")), sendId, 1, cut, cutNote,
                    " " + Core.Loc.T("The COE was read in {0} time slices ({1}).", n, quick ? Core.Loc.T("Quick") : Core.Loc.T("Thorough")) + failed, many: true,
                    reusable: got.Failed is null);
            }

            // the reorganizations of several answers made one (Task 181): a JSON outside the schema is dropped, its reason kept
            CoeProposal? Merge(IEnumerable<(string? Json, CoeSent Sent)> answers)
            {
                var parts = new List<(CoeProposal, IReadOnlySet<(CoeLane, string)>)>();
                var dropped = new List<string>();
                foreach (var (json, s) in answers)
                    if (json is not null)
                        try { parts.Add((CoeReview.Parse(json, s), s.Kinds)); }
                        catch (FormatException e) { dropped.Add(e.Message); }
                if (parts.Count == 0) return null;
                var whenOf = g.Events.ToDictionary(e => e.Ref, e => e.Epoch);
                var m = CoeMerge.Proposals(parts, r => whenOf.GetValueOrDefault(r));
                return dropped.Count == 0 ? m : m with { Dropped = [.. m.Dropped, .. dropped] };
            }

            // the answer checked, kept and offered as a version: what every way of asking ends with
            void Finish(string text, string? json, CoeProposal? merged, CoeSent sent, HashSet<string> keys, string task, long sendId, int n, bool cut, string cutNote, string howNote,
                        bool many, bool reusable)
            {
            var (known, unknown) = AiText.Check(text, keys);
            var output = CoeReview.MarkTimes(AiText.MarkUncited(text, keys), sent, request) + (json is null ? "" : "\n\n" + CoeReview.Marker + "\n" + json);   // the JSON as received
            // an answer cut off, or with slices not read, is kept but never reused in place of a new request
            var res = store.Save(p.Provider, model, kind, task, scope, output, known, unknown, sendId, keys, cut || !reusable ? null : sha);
            if (plainText)
            {
                Doc.Open(version);   // the version asked about, if another one was opened meanwhile
                Doc.Propose(null, question ? Core.Loc.T("AI answer to a question on {0}", name) : Core.Loc.T("AI description of {0}", name), request, res.Id, store.Path);
                Changed();
                _main.RefreshCoeLists();
                Status = Core.Loc.T("Done. Review aid, not a finding.") + cutNote + howNote;
                return;
            }
            CoeProposal? proposal = merged;
            string? why = null;
            if (merged is null)
                if (json is null) why = cut ? Core.Loc.T("the answer was cut off: the model's context was full") : Core.Loc.T("the answer has no reorganization");
                else if (many) why = Core.Loc.T("no answer has a reorganization in the schema");
                else
                    try { proposal = CoeReview.Parse(json, sent); }
                    catch (FormatException e) { why = e.Message; }
            var count = proposal?.Items.Count ?? 0;
            var change = job == AiJob.Review
                ? count > 0 ? Core.Loc.T("AI review of {0}: {1} proposals", name, count)
                : why is null ? Core.Loc.T("AI review of {0}: nothing to reorganize", name)
                : Core.Loc.T("AI review of {0}: reorganization discarded ({1})", name, why)
                : count > 0 ? Core.Loc.T("AI request on {0}: {1} proposals", name, count)
                : why is null ? Core.Loc.T("AI request on {0}: nothing to reorganize", name)
                : Core.Loc.T("AI request on {0}: reorganization discarded ({1})", name, why);
            Doc.Open(version);   // the version reviewed, if another one was opened meanwhile
            Doc.Propose(proposal, change, request, res.Id, store.Path);
            _reviewsSaved++;
            Changed();
            _main.RefreshCoeLists();
            Status = (why is null ? Core.Loc.T("Done. Review aid, not a finding.") : Core.Loc.T("Done; the reorganization was discarded: {0}", why))
                + (json is null && n == 1 ? "" : cutNote)   // one answer with no reorganization: the cut is the reason already given
                + howNote
                + (proposal is { Dropped.Count: > 0 } d ? " " + Core.Loc.T("{0} entries of the reorganization dropped: {1}", d.Dropped.Count, string.Join("; ", d.Dropped)) : "");
            }
        }
        catch (OperationCanceledException) { Status = Core.Loc.T("Stopped: nothing was saved."); }
        catch (Exception e) when (e is AiException or IOException or UnauthorizedAccessException or InvalidOperationException or UriFormatException
                                       or SqliteException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            Status = Core.Loc.T("Failed: {0}", e.Message);
        }
        finally
        {
            Reviewing = false;
            Running = "";
            _aiCts = null;
        }
    }

    /// <summary>The reorganizations of several answers as received, one JSON array; null when none has one.</summary>
    static string? JsonArray(IEnumerable<string?> jsons) =>
        jsons.OfType<string>().ToList() is { Count: > 0 } l ? "[" + string.Join(",\n", l) + "]" : null;

    [RelayCommand]
    void StopReview() => _aiCts?.Cancel();

    /// <summary>The checked items of the proposal shown, applied in a child version of the examiner.</summary>
    [RelayCommand]
    void Approve() => Change(() => Doc.Approve(ProposalRows.Where(r => r.On).Select(r => r.Index).ToHashSet()));

    [RelayCommand]
    void SelectCited(string? key)
    {
        if (string.IsNullOrEmpty(key)) return;   // a heading or a note of the Summary
        if (Graph?.Events.FirstOrDefault(e => CoeReview.KeyOf(e.Ref) == key) is { } e) Select(e);
        // a record with no date that names the element: on no lane, its fields in the details pane
        else if (Graph?.Element?.Undated.FirstOrDefault(x => CoeReview.KeyOf(x.Ref) == key) is { } u && ArtifactOf(u.Ref) is { } a)
        {
            Selected = null;
            Details.ShowRecord(SessionOf(u.Ref)!, a, u.Ref.RowId);
            GraphChanged?.Invoke();
        }
        else Status = Core.Loc.T("{0} is not among the events of this version.", key ?? "");
    }

    /// <summary>The review shown: of the version or of its nearest ancestor with one (after an approval the account stays), as revised
    /// by the examiner in the AI view; and the items of the proposal shown.</summary>
    void FillReview()
    {
        var p = ProposalShown;
        int h = p?.Highlight?.Count ?? 0;
        ProposalRows = p is null ? [] : [.. p.Items.Select((x, i) => new CoeProposalRow(i, x switch
        {
            CoeProposedRecord r when i < h => Core.Loc.T("Highlight {0}: {1}", RefText(r.Ref), r.Reason),
            CoeProposedRecord r => Core.Loc.T("Leave out {0}: {1}", RefText(r.Ref), r.Reason),
            CoeProposedKind k => Core.Loc.T("Hide the type {0} · {1}: {2}", LaneText(k.Lane), KindText(k.Lane, k.Kind), k.Reason),
            CoeProposedLink l => Core.Loc.T("Link {0} → {1}: {2}", RefText(l.From), RefText(l.To), l.Reason),
            CoeProposedEpisode e => Core.Loc.T("Episode «{0}» ({1} records): {2}",e.Title, e.Refs.Count, e.Reason),
            CoeProposedFocus f => f.Party != "" ? Core.Loc.T("Follow in the Story the person of {0}: {1}", RefText(f.Ref), f.Reason)
                : Core.Loc.T("Focus on {0}, its group open in the Graph: {1}", RefText(f.Ref), f.Reason),
            CoeProposedCheck c => Core.Loc.T("Check, {0}: {1} – {2}", CheckText(c.Kind), string.Join(", ", c.Refs.Select(RefText)), c.Reason),
            CoeProposedLanes o => Core.Loc.T("Lanes from the top: {0} (shown on the canvas): {1}", string.Join(", ", o.Lanes.Select(LaneText)), o.Reason),
            _ => x.ToString() ?? "",
        }))];
        // Task 50 B: the episodes and data checks approved in this version, on top of the Summary with their records
        CoeSourceRow[] Sources(IEnumerable<CoeRef> refs) => [.. refs.Select(r => new CoeSourceRow(CoeReview.KeyOf(r), RefText(r)))];
        Findings = [.. (Doc.Layout.Episodes ?? []).Select(e => new CoePointRow(Core.Loc.T("Episode «{0}»: {1}",e.Title, e.Reason), false, Sources(e.Refs))),
            .. (Doc.Layout.Checks ?? []).Select(c => new CoePointRow(Core.Loc.T("To check, {0}: {1}", CheckText(c.Kind), c.Reason), false, Sources(c.Refs)))];
        (ReviewText, ReviewHead) = ("", "");
        var (cited, unknown) = LoadReview();
        // a key the AI wrote that is no record sent is shown as such: never read as a source
        // the step codes the AI was sent ("S31 · E1") read as "Step 31"
        CoePointRow Row(AiPoint x) => new(CoeStoryText.PlainSteps(x.Text), x.Heading,
            [.. x.Keys.Select(k => new CoeSourceRow(k, unknown.Contains(k) ? Core.Loc.T("⚠ not among the records sent: {0}", KeyText(k)) : KeyText(k)))]);
        var all = AiText.Points(ReviewText, cited);
        Points = [.. all.Select(Row)];
        // Task 50: a review (not a request or a question) also describes each Story step and opens the Summary with its key findings
        var review = _aiKind is "COE review" or "COE description";   // the headings are the description's (Task 181), and older reviews'
        StepTexts = review ? CoeReview.StepTexts(all) : new Dictionary<int, AiPoint>();
        LaneTexts = review ? CoeReview.LaneTexts(all) : new Dictionary<CoeLane, AiPoint>();
        ReviewPoints = review ? all : [];
        EventNotes = CoeReview.Notes(all.Select(x => x with { Text = CoeStoryText.PlainSteps(x.Text) }));
        Opening = review ? [.. CoeReview.Opening(all).Select(Row)] : [];
    }

    /// <summary>The review's description of each Story step, by its number (drawn under the step when it cites its records).</summary>
    public IReadOnlyDictionary<int, AiPoint> StepTexts { get; private set; } = new Dictionary<int, AiPoint>();
    /// <summary>The review's description of each lane (drawn at the top of the lane when it cites its events).</summary>
    public IReadOnlyDictionary<CoeLane, AiPoint> LaneTexts { get; private set; } = new Dictionary<CoeLane, AiPoint>();
    /// <summary>The AI notes of each event (Task 112): the points of the answer shown (review, question or request) that cite it, by key.</summary>
    public IReadOnlyDictionary<string, List<string>> EventNotes { get; private set; } = new Dictionary<string, List<string>>();
    /// <summary>"Show AI notes": the notes drawn on the events and in their tooltips and details.</summary>
    [ObservableProperty] private bool showAiNotes = true;
    partial void OnShowAiNotesChanged(bool value) => GraphChanged?.Invoke();
    /// <summary>The event's AI notes when they are shown, else none.</summary>
    public IReadOnlyList<string> NotesOf(CoeEvent e) => ShowAiNotes && EventNotes.TryGetValue(CoeReview.KeyOf(e.Ref), out var n) ? n : [];
    /// <summary>The notes as tooltip lines: three at most, then how many more.</summary>
    public string NotesText(CoeEvent e) => NotesOf(e) is { Count: > 0 } n
        ? "\n" + string.Join("\n", n.Take(3).Select(x => "AI: " + x)) + (n.Count > 3 ? "\n" + Core.Loc.T("… and {0} more", n.Count - 3) : "") : "";
    /// <summary>The review's points: what it says of a group of the Graph is read from them.</summary>
    public IReadOnlyList<AiPoint> ReviewPoints { get; private set; } = [];
    /// <summary>The review's key findings, on top of the Summary.</summary>
    public IReadOnlyList<CoePointRow> Opening { get; private set; } = [];
    public bool HasOpening => Opening.Count > 0;
    /// <summary>The episodes and data checks approved in this version (Task 50 B), each with its records.</summary>
    public IReadOnlyList<CoePointRow> Findings { get; private set; } = [];
    public bool HasFindings => Findings.Count > 0;
    /// <summary>The episodes drawn on the lanes: those approved, and those of the proposal shown (a preview).</summary>
    public IReadOnlyList<CoeProposedEpisode> Episodes => [.. Doc.Layout.Episodes ?? [], .. ProposalShown?.Episodes ?? []];
    /// <summary>The focus of the Graph: that of the proposal shown (a preview, it would replace it), else the one approved.</summary>
    public IReadOnlyList<CoeProposedFocus> FocusShown => ProposalShown?.Focus is { Count: > 0 } f ? f : Doc.Layout.Focus ?? [];
    static string CheckText(CoeCheckKind kind) => kind switch
    {
        CoeCheckKind.Duplicate => Core.Loc.T("the same fact in more sources"),
        CoeCheckKind.TimesDisagree => Core.Loc.T("times that disagree"),
        _ => Core.Loc.T("no technical record confirms it"),
    };
    string _aiKind = "";   // the kind of the AI result shown (LoadReview)

    /// <summary>Sets ReviewText and ReviewHead; the keys the review cites, and those among them that are no record sent
    /// (none when there is no review to show). A review, a request or a question: whichever the version's AI result is.</summary>
    (HashSet<string> Cited, HashSet<string> Unknown) LoadReview()
    {
        _aiKind = "";
        var byId = Doc.Versions.ToDictionary(v => v.Id);
        var v = Doc.Current;
        while (v.AiResultId is null && v.ParentId is { } up && byId.TryGetValue(up, out var parent)) v = parent;
        if (v.AiResultId is null || v.AiDb is null) return ([], []);
        var of = Doc.Tree.First(x => x.Version.Id == v.Id).Name;
        try
        {
            if (CoeReview.ResultOf(v) is not ({ } res, var rev))
            {
                ReviewText = Core.Loc.T("The AI review of {0} is not in its AI base any more.", of);
                return ([], []);
            }
            var asked = res.Kind == "COE question";
            ReviewHead = res.Label + (v.Id == Doc.Current.Id ? "" : " · " + Core.Loc.T("review of {0}", of))
                + (v.Request is not { } q ? "" : " · " + (asked ? Core.Loc.T("question: {0}", q) : Core.Loc.T("request: {0}", q)));
            if (rev?.Excluded == true) { ReviewText = Core.Loc.T("The examiner excluded this AI review."); return ([], []); }
            ReviewText = CoeReview.AccountOf(res, rev);
            _aiKind = res.Kind;
            return (res.Cited.Concat(res.Unknown).ToHashSet(StringComparer.Ordinal), res.Unknown.ToHashSet(StringComparer.Ordinal));
        }
        catch (SqliteException e) { ReviewText = e.Message; return ([], []); }
    }

    /// <summary>The version to compare with the one shown, and what changes from one to the other (spec §9).</summary>
    [ObservableProperty] private CoeVersionRow? compareWith;
    public string CompareText { get; private set; } = "";
    public bool HasCompare => CompareText != "";

    [RelayCommand]
    void Compare()
    {
        if (CompareWith is not { } row) { Status = Core.Loc.T("Choose the version to compare with."); return; }
        try
        {
            var lines = Doc.Compare(row.Node.Version.Id, RefText);
            CompareText = Core.Loc.T("From {0} to {1}:", Doc.Name, row.Name) + "\n" + (lines.Count == 0
                ? Core.Loc.T("No differences: the two versions draw the same events in the same way.") : string.Join("\n", lines));
        }
        catch (Exception e) when (e is InvalidDataException or SqliteException) { CompareText = e.Message; }
        OnPropertyChanged(nameof(CompareText));
        OnPropertyChanged(nameof(HasCompare));
    }

    /// <summary>A record of the proposal as the examiner reads it: its device (joint COE), artifact and row.</summary>
    string RefText(CoeRef r) => RefText(r.Device, r.TableName, r.RowId.ToString(CultureInfo.InvariantCulture));

    string RefText(int device, string table, string row)
    {
        var d = device >= 0 && device < _devices.Count ? _devices[device] : null;
        var name = d?.Session.Manifest.Artifacts.FirstOrDefault(a => a.TableName == table)?.Name ?? table;
        return (IsJoint && d is not null ? d.Label + " · " : "") + $"{name} #{row}";
    }

    /// <summary>A key the AI cited ([table#row], [d1.table#row]: <see cref="CoeReview.KeyOf"/>) as the examiner reads it.</summary>
    string KeyText(string key)
    {
        var k = key.Trim('[', ']');
        if (k.LastIndexOf('#') is not (> 0 and var hash)) return k;
        var (table, row) = (k[..hash], k[(hash + 1)..]);
        var device = 0;
        if (table.StartsWith('d') && table.IndexOf('.') is > 1 and var dot && int.TryParse(table[1..dot], CultureInfo.InvariantCulture, out var n))
            (device, table) = (n, table[(dot + 1)..]);
        return RefText(device, table, row);
    }
}
