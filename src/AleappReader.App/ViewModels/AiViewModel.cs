using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AleappReader.Core;

namespace AleappReader.App.ViewModels;

/// <summary>What the AI is asked about: records (null ids: every record of the artifact) and media.</summary>
/// <summary><paramref name="About"/>: what the records are, from the case data (a chat's name, app, account, participants).</summary>
/// <summary>What the AI is given; <paramref name="Keys"/>: the item the data shown is about ([table#row], [media#id]), so its
/// explanation lands in that item's AI Analysis.</summary>
/// <summary>A record of an AI result as the AI window lists it: <see cref="Cited"/> by it, or only sent to it.</summary>
public sealed record AiRecordLine(string Key, string Text, bool Cited);

/// <param name="Device">The whole device (Tools › AI analysis), not a selection: its text is shown in the examiner's language
/// and the explanation of every value, made for a selection, is not offered (Task 150).</param>
public sealed record AiScope(string Text, IReadOnlyList<AiSelection> Records, IReadOnlyList<MediaRef> Media, string About = "",
                             IReadOnlyList<string>? Keys = null, string? Device = null);

/// <summary>The AI window of one case: summary, questions, translation and thematic review of records; image
/// classification and audio transcription; questions to the Claude CLI. Each answer is labelled and kept in the case's
/// AI base with its citations, each send in its log; nothing here writes to the evidence, the tags or the notes.</summary>
public partial class AiViewModel : ObservableObject
{
    static readonly string[] VisionMimes = ["image/jpeg", "image/png", "image/gif", "image/webp"];
    readonly MainViewModel _main;
    readonly CaseSession _s;
    readonly AiScope _scope;
    readonly AiStore _store;
    CancellationTokenSource? _cts;
    static AiSettings Ai => Settings.Current.Ai;

    public string ScopeText => _scope.Text;
    /// <summary>What the window works on, as the header says it: the whole device in the examiner's language, else the selection.</summary>
    public string ScopeShown => Core.Loc.T("Data analyzed: {0}", _scope.Device is { } d
        ? Core.Loc.T("the whole device {0}: every message of its {1:N0} chat artifacts and its {2:N0} media files", d, _scope.Records.Count, _scope.Media.Count)
        : _scope.Text);
    public bool IsDevice => _scope.Device is not null;
    /// <summary>The explanation of every value is for records chosen: on the whole device it would send every chat's columns.</summary>
    public bool CanExplain => HasRecords && !IsDevice;
    public string StoreText => Core.Loc.T("AI base and send log of this case: {0}", _store.Path);
    public bool HasRecords => _scope.Records.Count > 0;
    public bool CanTranslate => _scope.Records.Any(x => MacroCategories.Written(x.Artifact));
    public bool CanSummarize => MacroCategories.Summarizable([.. _scope.Records.Select(x => x.Artifact)]);
    public IReadOnlyList<MediaRef> Images { get; private set; } = [];
    public IReadOnlyList<MediaRef> Audio { get; private set; } = [];
    public bool HasImages => Images.Count > 0;
    public bool HasAudio => Audio.Count > 0;
    public IReadOnlyList<MediaRef> Videos { get; private set; } = [];
    public bool HasVideos => Videos.Count > 0;
    public string VideosText => Videos.Count == 1 ? Core.Loc.T("Analyze {0:N0} video: frames and audio", Videos.Count) : Core.Loc.T("Analyze {0:N0} videos: frames and audio", Videos.Count);
    public string VideoModel => Describe(Ai.VideoRole);
    public string ImagesText => Core.Loc.T("Classify {0:N0} images", Images.Count);
    public string AudioText => Core.Loc.T("Transcribe {0:N0} audio files", Audio.Count);
    public bool ClaudeAllowed => Ai.ClaudeExplores;
    public string TextModel => Describe(Ai.Text);
    public string VisionModel => Describe(Ai.Vision);
    public string TranscriptionModel => Describe(Ai.Transcription);
    public IReadOnlyList<AiTheme> Themes => Ai.Themes;

    [ObservableProperty] private AiTheme? theme;
    [ObservableProperty] private string question = "";
    [ObservableProperty] private string language = Ai.TranslateTo;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Idle))] private bool busy;
    [ObservableProperty] private string status = "";
    public bool Idle => !Busy;

    public ObservableCollection<AiResult> Results { get; } = [];
    const string AllKinds = /*choice*/"All results";
    /// <summary>The kinds of result in the AI base (summary, explanation, question…), to show one only.</summary>
    public ObservableCollection<string> Kinds { get; } = [AllKinds];
    [ObservableProperty] private string kindFilter = AllKinds;
    partial void OnKindFilterChanged(string value) => Reload();
    public ObservableCollection<AiSend> Sends { get; } = [];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelected), nameof(UnknownText), nameof(SelectedRecords))] private AiResult? selected;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(CancelSendCommand))] private AiSend? selectedSend;
    public bool HasSelected => Selected is not null;
    public string EmptyText => Results.Count > 0 ? Core.Loc.T("Choose a result on the left.") : Core.Loc.T("No AI results for this case yet. Each answer is kept here with its prompt and citations.");
    public bool HasNothing => !HasRecords && !HasImages && !HasAudio && !HasVideos && !ClaudeAllowed && !HasData;
    /// <summary>Data shown without records behind it (a field of the details, a file of the extraction), to explain.</summary>
    public bool HasData => _scope.About != "" && !HasRecords;
    public string SkippedText => _media.Count(m => m.IsImage) - Images.Count is > 0 and var k
        ? Core.Loc.T("{0:N0} images left out: not copied out of the extraction yet, or not JPEG, PNG, GIF or WebP.", k) : "";
    public static string Caveat => Core.Loc.T("AI output · review aid, not a finding: check every cited record before relying on it.");
    /// <summary>The selected result's records: those it cites, numbered in citation order, then those it was sent and did not cite.</summary>
    public IReadOnlyList<AiRecordLine> SelectedRecords => Selected is not { } r ? [] :
        [.. r.Cited.Select((k, i) => new AiRecordLine(k, $"{i + 1}. {Describe(k)}", true)),
         .. (r.Sent ?? []).Except(r.Cited).Select(k => new AiRecordLine(k, Core.Loc.T("{0} · read, not cited", Describe(k)), false))];

    string Describe(string key)
    {
        var body = key.Trim('[', ']');
        var i = body.LastIndexOf('#');
        return i > 0 && _s.Manifest.Artifacts.FirstOrDefault(a => a.TableName == body[..i]) is { } art ? $"{art.Name} #{body[(i + 1)..]}" : key;
    }

    public string UnknownText => Selected is { Unknown.Count: > 0 } r
        ? Core.Loc.T("Cites {0} record(s) that were not sent to it, so not from the case as given: {1}", r.Unknown.Count, string.Join(" ", r.Unknown)) : "";

    public AiViewModel(MainViewModel main, CaseSession s, AiScope scope)
    {
        (_main, _s, _scope, _store) = (main, s, scope, AiStore.For(s));
        if (Settings.Current.Ai.Enabled) _ = Task.Run(() => { try { Pseudonymizer.For(s, _store); } catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or AiException) { } }); // read the names before the first request asks
        SetMedia(scope.Media);
        theme = Themes.FirstOrDefault();
        Reload();
    }

    /// <summary>The scope's files and, once a summary looked, those its records point to.</summary>
    List<MediaRef> _media = [];

    void SetMedia(IEnumerable<MediaRef> media)
    {
        var all = _media = media.DistinctBy(m => m.RefId).ToList();
        Images = all.Where(m => m.IsImage && m.Exists && VisionMimes.Contains(Mime(m))).ToList();
        Audio = all.Where(m => m.Kind == "audio" && m.Exists).ToList();
        Videos = all.Where(m => m.Kind == "video" && m.Exists).ToList();
        foreach (var p in new[] { nameof(Images), nameof(Audio), nameof(Videos), nameof(HasImages), nameof(HasAudio), nameof(HasVideos), nameof(ImagesText), nameof(AudioText), nameof(VideosText), nameof(SkippedText) })
            OnPropertyChanged(p);
    }

    static string Mime(MediaRef m) => m.MimeType is { Length: > 0 } t ? t.ToLowerInvariant() : Path.GetExtension(m.FullPath ?? m.Name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".gif" => "image/gif", ".webp" => "image/webp", _ => "",
    };

    static string Describe(AiRole r) => Ai.ProviderOf(r) is { } p && r.Model != ""
        ? $"{r.Model} · {p.Name} · {p.Provider.WhereText}" : Core.Loc.T("not set (AI settings)");

    void Reload()
    {
        Results.Clear();
        var all = _store.Results();
        foreach (var k in all.Select(r => r.Kind).Distinct().Order()) if (!Kinds.Contains(k)) Kinds.Add(k);
        foreach (var r in all.Where(r => KindFilter == AllKinds || r.Kind == KindFilter)) Results.Add(r);
        OnPropertyChanged(nameof(EmptyText));
        ReloadSends();
    }

    /// <summary>The send log fed as sends are logged and answered, while the window is open (Task 153).</summary>
    public void WatchSends(bool on)
    {
        if (on) AiStore.SendChanged += OnSendChanged; else AiStore.SendChanged -= OnSendChanged;
    }

    bool _sendsQueued;   // a run logs many sends: one reload at a time

    void OnSendChanged(string db)
    {
        if (!string.Equals(db, _store.Path, StringComparison.OrdinalIgnoreCase) || _sendsQueued) return;
        _sendsQueued = true;
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => { _sendsQueued = false; ReloadSends(); });
    }

    void ReloadSends()
    {
        var keep = SelectedSend?.Id;
        Sends.Clear();
        foreach (var x in _store.Sends().Reverse()) Sends.Add(x);
        SelectedSend = Sends.FirstOrDefault(x => x.Id == keep);
        CancelSendCommand.NotifyCanExecuteChanged();
    }

    bool CanCancelSend => SelectedSend is { } x && _store.IsWaiting(x.Id);

    /// <summary>The selected request, still waiting for its answer, cancelled: its job gets an error for it.</summary>
    [RelayCommand(CanExecute = nameof(CanCancelSend))]
    void CancelSend() => _store.Cancel(SelectedSend!.Id);

    /// <summary>Selects a saved result, all kinds shown.</summary>
    public void ShowResult(long id)
    {
        KindFilter = AllKinds;
        Selected = Results.FirstOrDefault(x => x.Id == id);
    }

    /// <summary>A new result selected; the kind filter goes back to all when it would hide it.</summary>
    void Show(AiResult res)
    {
        if (KindFilter != AllKinds && res.Kind != KindFilter) KindFilter = AllKinds;
        Reload();
        Selected = Results.FirstOrDefault(x => x.Id == res.Id);
    }

    /// <summary>The client and model of a job, or null with the reason in the status.</summary>
    (AiClient Client, AiProvider Provider, string Model)? Role(AiRole r, string job)
    {
        if (!Ai.Enabled) { Status = Core.Loc.T("AI is off in AI settings."); return null; }
        if (Ai.ProviderOf(r) is not { } p || r.Model == "") { Status = Core.Loc.T("Choose a {0} model in AI settings.", job); return null; }
        return (Ai.Client(p, _s, _store), p.Provider, r.Model);
    }

    /// <summary>A provider outside this machine and your network is named and confirmed before anything is sent.</summary>
    internal static bool Confirm(AiProvider p, string what) =>
        p.Where != "remote" || MessageBox.Show(Application.Current.MainWindow,
            Core.Loc.T("{0} ({1}) is not on this machine or your network.\n\n{2} will be sent to it and logged.\n\nSend?", p.Name, p.Address, what),
            Core.Loc.T("AI · data leaves your network"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    /// <summary>Pseudonymization is on for this job, but pictures and sound cannot be pseudonymized: said and confirmed
    /// before they go.</summary>
    internal static bool ConfirmUnmaskable(AiClient c, string what) => c.Mask is null || MessageBox.Show(Application.Current.MainWindow,
        Core.Loc.T("Pseudonymization is on, but {0} cannot be pseudonymized: faces, names, numbers and writing in the pictures, and the voices, go to {1} as they are.\n\nSend them anyway?", what, c.Provider.Name),
        Core.Loc.T("AI · not pseudonymized"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    /// <summary>Runs one job; the items it works on (<paramref name="on"/>, else the records in scope) are marked as worked
    /// on in every view until it ends, however it ends.</summary>
    async Task Run(Func<CancellationToken, Task> job, IEnumerable<MediaRef>? on = null)
    {
        if (!Ai.Enabled) { Status = Core.Loc.T("AI is off in AI settings."); return; }
        _cts = CancellationTokenSource.CreateLinkedTokenSource(_s.Closing); // closing the report stops its AI jobs (Task 102, 144)
        Busy = true;
        IDisposable? marked = null;
        try
        {
            marked = AiBusy.Mark(_store.Path, on is not null ? [.. on.Select(m => AiText.Key("media", m.RefId))]
                : await Task.Run(() => _scope.Records.SelectMany(x => AiText.RowIds(_s, x).Select(id => AiText.Key(x.Artifact.TableName, id)))
                                       .Concat(_scope.Keys ?? []).ToList()));
            await job(_cts.Token);
        }
        catch (OperationCanceledException) { Status = Core.Loc.T("Stopped. Finished batches are kept; running it again resumes."); }
        catch (Exception e) when (e is AiException or IOException or UnauthorizedAccessException or InvalidOperationException or UriFormatException
                                       or Microsoft.Data.Sqlite.SqliteException or System.ComponentModel.Win32Exception)
        {
            Status = Core.Loc.T("Failed: {0}", e.Message);
            _stopped = true; // a complete analysis or a summary stops at the step that failed: no later "Done" covers it
        }
        finally
        {
            marked?.Dispose();
            Busy = false;
            _cts.Dispose();
            _cts = null;
            Reload();
            _main.RefreshAiViews();
        }
    }

    [RelayCommand] void Cancel() { _stopped = true; _cts?.Cancel(); }

    /// <summary>A complete analysis is running: its steps were confirmed together at its start.</summary>
    bool _started, _stopped;
    /// <summary>Why the complete analysis went on without the audio, written into its result.</summary>
    string? _audioLeftOut;

    /// <summary>💀 The categories to analyse and the objective are chosen in a small window; the analysis then runs in an
    /// AI window of its own, over every record and media file of those categories.</summary>
    [RelayCommand]
    async Task CompleteAnalysis()
    {
        if (!Ai.Enabled) { Status = Core.Loc.T("AI is off in AI settings."); return; }
        if (Views.CompleteAnalysisWindow.Ask(_s, Question.Trim()) is not { } req) return;
        Status = Core.Loc.T("Reading the media of those categories…");
        var media = req.Describe || req.Transcribe || req.Videos ? await Task.Run(() => MediaOf(req.Artifacts)) : [];
        Status = "";
        var groups = string.Join(", ", req.Artifacts.Select(MacroCategories.Of).Distinct().Select(m => m.Name));
        var scope = new AiScope($"Complete analysis · {req.Artifacts.Count:N0} artifacts ({groups}) · objective: {req.Objective}",
                                [.. req.Artifacts.Select(a => new AiSelection(a))], media);
        if (_main.OpenAi(_s, scope) is { } vm) await vm.Analyze(req);
    }

    /// <summary>The files the records of these artifacts point to, once each.</summary>
    List<MediaRef> MediaOf(IEnumerable<ArtifactInfo> artifacts)
    {
        using var con = _s.OpenDb();
        var resolver = new MediaResolver(_s);
        var list = new List<MediaRef>();
        foreach (var a in artifacts.Where(a => a.Columns.Any(c => c.IsMedia)))
            try
            {
                var cols = ArtifactQuery.ExistingColumns(con, a);
                var idx = Enumerable.Range(0, cols.Count).Where(i => cols[i].IsMedia).ToList();
                foreach (var row in ArtifactQuery.All(con, a))
                    foreach (var i in idx) list.AddRange(resolver.Resolve(con, row.Values[i]));
            }
            catch (Microsoft.Data.Sqlite.SqliteException) { } // table missing from a partial case
        return [.. list.DistinctBy(m => m.RefId)];
    }

    /// <summary>The complete analysis: what was asked first (translation, image description, transcription: each record's
    /// and file's own result shows in its details), then the records that bear on the objective picked batch by batch, then
    /// a cited report over them and the media analyses; or, when asked, Claude explores the case through LEXIS's tools.</summary>
    public async Task Analyze(Views.CompleteAnalysisRequest req)
    {
        Question = req.Objective;
        var r = req.Claude ? null : Role(Ai.AnalysisRole, Core.Loc.T("text"));
        if (!req.Claude && r is null) return;
        var records = await Task.Run(() => _scope.Records.Sum(x => (long)AiText.RowIds(_s, x).Count));
        var steps = new List<string>();
        if (req.Translate) steps.Add(Core.Loc.T("translate {0:N0} records into {1}", records, Ai.TranslateTo));
        if (req.Describe && HasImages) steps.Add(Core.Loc.T("describe {0:N0} pictures and read their text", Images.Count));
        // audio no engine here can transcribe: said now, and the analysis goes on without it only if the examiner agrees
        var audioWhy = _audioLeftOut = req.Transcribe && HasAudio ? AudioProblem() : null;
        if (audioWhy is not null && !SkipAudio(audioWhy)) return;
        var transcribe = req.Transcribe && HasAudio && audioWhy is null;
        if (transcribe) steps.Add(Core.Loc.T("transcribe {0:N0} audio files", Audio.Count));
        else if (audioWhy is not null) steps.Add(Core.Loc.T("{0:N0} audio files left out, not processed: {1}", Audio.Count, audioWhy));
        if (req.Videos && HasVideos) steps.Add(Core.Loc.T("analyse {0:N0} videos: frames and audio", Videos.Count));
        steps.Add(req.Claude ? Core.Loc.T("Claude CLI explores the case and writes the report (leaves this machine)")
                             : Core.Loc.T("read {0:N0} records in about {1:N0} requests, keep those that bear on the objective, write the report", records, (records + Ai.MaxRecordsPerRequest - 1) / Math.Max(1, Ai.MaxRecordsPerRequest)));
        if (MessageBox.Show(Application.Current.MainWindow,
                Core.Loc.T("Complete analysis of {0}", ScopeText) + "\n\n" + string.Join("\n", steps.Select((x, i) => $"{i + 1}. {x}")) + "\n\n" +
                Core.Loc.T("It can take long. Stopped, it resumes where it left off. Start?"),
                Core.Loc.T("AI · complete analysis"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        // every record in scope goes to the text model: a server outside your network is named and confirmed first
        if (r is { } text && !Confirm(text.Provider, ScopeText)) return;
        _started = true;
        _stopped = false;
        try
        {
            if (req.Translate) { Language = Ai.TranslateTo; await TranslateRecords(skipDone: true); }
            if (!_stopped && req.Describe && HasImages) await DescribeImages();
            if (!_stopped && transcribe) await Transcribe();
            if (!_stopped && req.Videos && HasVideos) await AnalyseVideos();
            if (_stopped) return;
            var web = req.Web ? await WebReference("The complete analysis", [WebLookup.Clean(req.Objective)]) : "";
            if (req.Claude)
            {
                await Run(ct => ClaudeExplore("Complete analysis", AiText.Analyze(req.Objective, "", Ai.AnswerLanguage, web).Split("\n\nRECORDS")[0] +
                    $"\n\nAnalyse the tables: {string.Join(", ", _scope.Records.Select(x => x.Artifact.TableName))}; read them all through the lexis tools.", ct));
                return;
            }
            await Run(async ct =>
            {
                var context = await r!.Value.Client.ContextOf(r.Value.Model, ct);
                var (hits, resumed, tooLong) = await Triage("Complete analysis: " + req.Objective,
                    "- anything that helps answer the objective: facts, people, accounts, places, times, amounts, plans, contradictions",
                    r.Value, context, await Batches(ct), ct);
                var picked = hits.Where(h => h.Known).Select(h => h.Cite.Trim('[', ']')).Select(c => (Table: c[..c.LastIndexOf('#')], Id: long.Parse(c[(c.LastIndexOf('#') + 1)..])))
                    .GroupBy(x => x.Table).Select(g => new AiSelection(_scope.Records.First(s => s.Artifact.TableName == g.Key).Artifact, [.. g.Select(x => x.Id)])).ToList();
                var (media, mediaKeys) = MediaAnalyses(AiText.Budget(context, 0) / 3);
                if (picked.Count == 0 && media == "")
                {
                    Status = Core.Loc.T("No record bears on the objective") + (tooLong > 0 ? "; " + Core.Loc.T("{0:N0} records too long, not read", tooLong) : "") + ".";
                    _store.Save(r.Value.Provider, r.Value.Model, "Complete analysis", "Objective: " + req.Objective, ScopeText, AiText.NotInRecords, [], [], 0);
                    return;
                }
                Status = Core.Loc.T("{0:N0} records bear on the objective: writing the report…", hits.Count(h => h.Known));
                var system = AiText.SystemIn(Ai.AnswerLanguage);
                var translations = await Task.Run(Translations, ct);
                var x = await Task.Run(() => AiSteps.Run(_s, r.Value.Client, r.Value.Model, system, picked,
                    t => AiText.Analyze(req.Objective, t, Ai.AnswerLanguage, web, media), true, Math.Max(1, Ai.MaxRecordsPerRequest), context,
                    (step, text) => _store.LogSend(r.Value.Provider, r.Value.Model, "Complete analysis" + step, text, r.Value.Client.Mask),
                    st => Application.Current.Dispatcher.Invoke(() => Status = st), ct, alsoSent: mediaKeys, translations: translations), ct);
                var res = _store.Save(r.Value.Provider, r.Value.Model, "Complete analysis", "Objective: " + req.Objective,
                    $"{ScopeText} ({hits.Count(h => h.Known):N0} relevant records of {records:N0}" + (resumed > 0 ? $", {resumed:N0} batches resumed" : "") + ")" +
                    (_audioLeftOut is { } why ? $"; {Audio.Count:N0} audio files not transcribed: {why}" : ""),
                    x.Output, x.Known, x.Unknown, x.Steps == 1 ? x.SendId : 0, x.Sent);
                Status = (x.Uncited > 0 ? Core.Loc.T("{0:N0} lines have no source and are marked NO SOURCE.", x.Uncited) + " " : "") +
                         (tooLong > 0 ? Core.Loc.T("{0:N0} records too long were not read.", tooLong) + " " : "") + Core.Loc.T("Done. Review aid, not a finding.");
                Show(res);
            });
        }
        finally { _started = false; }
    }

    /// <summary>What the AI already read in the scope's pictures and audio, newest of each, one line per file
    /// ("[media#id] (kind) text"), within <paramref name="budget"/> characters; and their keys.</summary>
    (string Text, List<string> Keys) MediaAnalyses(int budget)
    {
        var sb = new StringBuilder();
        var used = new List<string>();
        foreach (var (k, said) in MediaRead())
        {
            var line = $"{k} {said}";
            if (sb.Length + line.Length > budget) break; // ponytail: newest first until full, no relevance pass
            sb.AppendLine(line);
            used.Add(k);
        }
        return (sb.ToString().TrimEnd(), used);
    }

    /// <summary>By [media#id], newest first, what the AI already read in each of the scope's files: "(kind) text".</summary>
    List<(string Key, string Said)> MediaRead()
    {
        var keys = _media.Select(m => AiText.Key("media", m.RefId)).ToHashSet();
        var list = new List<(string, string)>();
        foreach (var x in _store.MediaResults())
            foreach (var k in x.Cited.Where(keys.Contains))
                if (keys.Remove(k)) // the newest of each file only
                    list.Add((k, $"({x.Kind.Replace(" item", "")}) {AiText.Said(x).Replace(k, "").Replace('\n', ' ').Trim()}"));
        return list;
    }

    /// <summary>By record key, the files each of the scope's records points to (a chat message's attachments).</summary>
    Dictionary<string, List<MediaRef>> RecordFiles()
    {
        var files = new Dictionary<string, List<MediaRef>>(StringComparer.Ordinal);
        using var con = _s.OpenDb();
        var resolver = new MediaResolver(_s);
        foreach (var sel in _scope.Records.Where(x => x.Artifact.Columns.Any(c => c.IsMedia)))
            try
            {
                var cols = ArtifactQuery.ExistingColumns(con, sel.Artifact);
                var idx = Enumerable.Range(0, cols.Count).Where(i => cols[i].IsMedia).ToList();
                foreach (var row in ArtifactQuery.All(con, sel.Artifact, sel.Filter, sel.Ids, sel.ColumnFilters))
                    if (idx.SelectMany(i => resolver.Resolve(con, row.Values[i])).ToList() is { Count: > 0 } m)
                        files[AiText.Key(sel.Artifact.TableName, row.RowId)] = m;
            }
            catch (Microsoft.Data.Sqlite.SqliteException) { } // table missing from a partial case
        return files;
    }

    /// <summary>By record key, what the AI read in the files the record points to: it goes with the record as one more field.</summary>
    static Dictionary<string, string> AttachmentNotes(Dictionary<string, List<MediaRef>> files, IReadOnlyDictionary<string, string> read) =>
        files.Select(x => (x.Key, Said: x.Value.Select(m => read.GetValueOrDefault(AiText.Key("media", m.RefId))).OfType<string>().Distinct().ToList()))
             .Where(x => x.Said.Count > 0).ToDictionary(x => x.Key, x => string.Join(" | ", x.Said), StringComparer.Ordinal);

    [RelayCommand]
    void OpenSettings()
    {
        _main.OpenAiSettingsCommand.Execute(null);
        OnPropertyChanged(string.Empty); // models, roles and the Claude section as now set
    }

    /// <summary>A request over the records in scope, answered with citations, in steps of at most the records set in AI
    /// settings (fewer when the model's context is smaller). <paramref name="rolling"/>: each step sends the answer so far
    /// with the next records and gets it back updated (summary, question); else each step is answered on its own and the
    /// parts are joined (translation).</summary>
    /// <summary><paramref name="translated"/>: each record goes with its newest translation. <paramref name="records"/>:
    /// these instead of the scope's.</summary>
    Task Ask(string kind, Func<string, string> prompt, bool rolling = true, int carry = 0, bool allColumns = false,
             IReadOnlyDictionary<string, string>? notes = null, string head = "", bool translated = false,
             IReadOnlyList<AiSelection>? records = null) => Run(async ct =>
    {
        if (Role(Ai.Text, Core.Loc.T("text")) is not { } r) return;
        if (!Confirm(r.Provider, ScopeText)) return;
        Status = Core.Loc.T("Reading the records…");
        var system = AiText.SystemIn(Ai.AnswerLanguage);
        var context = await r.Client.ContextOf(r.Model, ct);
        var max = Math.Max(1, Ai.MaxRecordsPerRequest);
        var pending = (records ?? _scope.Records).ToList();
        var translations = translated ? await Task.Run(Translations, ct) : null;
        var total = await Task.Run(() => pending.Sum(x => (long)AiText.RowIds(_s, x).Count), ct);
        if (total == 0) { Status = Core.Loc.T("No records to send."); return; }
        var steps = (total + max - 1) / max;
        if (steps > 10 && !_started && MessageBox.Show(Application.Current.MainWindow,
                Core.Loc.T("{0:N0} records at most {1:N0} per request: about {2:N0} requests to {3}. It can take long.\n\nStart?", total, max, steps, r.Model),
                Core.Loc.T("AI · {0}", kind), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var x = await Task.Run(() => AiSteps.Run(_s, r.Client, r.Model, system, pending, prompt, rolling, max, context,
            (step, text) => _store.LogSend(r.Provider, r.Model, kind + step, text, r.Client.Mask),
            st => Application.Current.Dispatcher.Invoke(() => Status = st), ct, carry, allColumns, parallel: Ai.ParallelRequests, notes: notes,
            translations: translations), ct);
        if (x.Steps == 0) { Status = Core.Loc.T("No record fits one request of this model."); return; }
        var scope = ScopeText + (x.Steps > 1 ? $" ({x.Sent.Count:N0} records in {x.Steps} steps of at most {max})" : "") +
                    (x.TooLong > 0 ? $" ({x.TooLong:N0} records too long for the model, not sent)" : "");
        var res = _store.Save(r.Provider, r.Model, kind, AiText.PromptOf(x.LastUser), scope, head == "" ? x.Output : head + "\n\n" + x.Output,
                              // one record sent: the answer is about it, cited or not, and shows in its details
                              x.Known.Count == 0 && x.Sent.Count == 1 ? [.. x.Sent] : x.Known, x.Unknown, x.Steps == 1 ? x.SendId : 0, x.Sent);
        Status = (x.Uncited > 0 ? Core.Loc.T("{0:N0} lines have no source and are marked NO SOURCE.", x.Uncited) + " " : "") +
                 (x.TooLong > 0 ? Core.Loc.T("{0:N0} records too long for the model were not sent.", x.TooLong) + " " : "") + Core.Loc.T("Done.");
        Show(res);
    });

    /// <summary>A summary of the records with what their pictures and audio show: files the AI has not read yet are read
    /// first when the examiner agrees and a model is set for them; each record then carries what was read in its files.</summary>
    [RelayCommand]
    async Task Summarize()
    {
        if (!Ai.Enabled) { Status = Core.Loc.T("AI is off in AI settings."); return; }
        // the files the records point to count too: a chat's pictures, voice notes and videos
        var files = await Task.Run(RecordFiles);
        SetMedia([.. _media, .. files.Values.SelectMany(x => x)]);
        var read = MediaRead().ToDictionary(x => x.Key, x => x.Said);
        bool Unread(MediaRef m) => !read.ContainsKey(AiText.Key("media", m.RefId));
        var images = Ai.Ready(Ai.Vision) ? Images.Count(Unread) : 0;
        var audio = AudioProblem() is null ? Audio.Count(Unread) : 0;
        var videos = Ai.Ready(Ai.VideoRole) ? Videos.Count(Unread) : 0;
        if (images + audio + videos > 0)
        {
            var what = string.Join(", ", new[] { images > 0 ? Core.Loc.T("{0:N0} pictures", images) : "", audio > 0 ? Core.Loc.T("{0:N0} audio files", audio) : "",
                                                 videos > 0 ? Core.Loc.T("{0:N0} videos", videos) : "" }.Where(w => w != ""));
            var a = MessageBox.Show(Application.Current.MainWindow,
                Core.Loc.T("{0} of these records have not been read by the AI yet.", what) + "\n\n" +
                Core.Loc.T("Read them first, so the summary tells what they show or say?") + "\n\n" +
                Core.Loc.T("Yes: read them, then summarise.   No: summarise the text and the files already read."),
                Core.Loc.T("AI · summary"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (a == MessageBoxResult.Cancel) return;
            if (a == MessageBoxResult.Yes)
            {
                _stopped = false;
                if (images > 0) await DescribeImages();
                if (!_stopped && audio > 0) await Transcribe();
                if (!_stopped && videos > 0) await AnalyseVideos();
                if (_stopped) return;
                read = MediaRead().ToDictionary(x => x.Key, x => x.Said);
            }
        }
        var notes = AttachmentNotes(files, read);
        await Ask("Summary", t => AiText.Summarize(t, Ai.AnswerLanguage, _scope.About), notes: notes, translated: true,
                  head: _scope.About == "" ? "" : AiText.CaseDataHead + "\n" + _scope.About);
    }

    /// <summary>Every column of each record, technical ones included, explained; shown in each record's details. With the
    /// web lookup on, what the data format means is first searched online (format words only, shown and confirmed).</summary>
    [RelayCommand]
    async Task Explain()
    {
        var web = Ai.Enabled && (Ai.ExplainWebLookup || WebSearch) ? await WebReference("Explain", await Task.Run(() =>
        {
            using var con = _s.OpenDb();
            return WebLookup.Queries(_scope.Records.Select(x => x.Artifact).Distinct()
                .Select(a => (a, ArtifactQuery.ExistingColumns(con, a).Where(c => !c.IsMedia).Select(c => c.Display))));
        })) : "";
        await Ask("Explanation", t => AiText.Explain(t, Ai.AnswerLanguage, web), rolling: false, allColumns: true);
    }

    /// <summary>Data shown that is not a record (the scope's <see cref="AiScope.About"/>: a file of the extraction, a
    /// field with its item) explained in one request. Nothing to cite: the result says what was sent.</summary>
    [RelayCommand]
    Task ExplainData() => Run(async ct =>
    {
        if (_scope.About == "") { Status = Core.Loc.T("Nothing to explain."); return; }
        if (Role(Ai.Text, Core.Loc.T("text")) is not { } r) return;
        if (!Confirm(r.Provider, ScopeText)) return;
        var prompt = AiText.ExplainData(_scope.About, Ai.AnswerLanguage);
        var context = await r.Client.ContextOf(r.Model, ct);
        var id = _store.LogSend(r.Provider, r.Model, "Explanation", prompt, r.Client.Mask);
        Status = Core.Loc.T("Waiting for {0}…", r.Model);
        var output = await r.Client.Chat(r.Model, AiText.SystemIn(Ai.AnswerLanguage), prompt, null, ct, context);
        var res = _store.Save(r.Provider, r.Model, "Explanation", AiText.PromptOf(prompt), ScopeText, output, _scope.Keys ?? [], [], id);
        Status = Core.Loc.T("Done. Review aid, not a finding.");
        Show(res);
    });

    /// <summary>Questions and Explain may search the web first (shown and confirmed each time).</summary>
    [ObservableProperty] private bool webSearch;

    static readonly System.Net.Http.HttpClient Web = new() { Timeout = TimeSpan.FromSeconds(20), DefaultRequestHeaders = { { "User-Agent", "Mozilla/5.0 LEXIS" } } };

    /// <summary>Search results for <paramref name="queries"/>, after the examiner sees exactly what will be searched;
    /// empty when declined or nothing to search. Each search is logged with the sends.</summary>
    async Task<string> WebReference(string purpose, IReadOnlyList<string> queries)
    {
        if (queries.Count == 0) return "";
        var url = Ai.WebSearchUrl;
        if (MessageBox.Show(Application.Current.MainWindow,
                Core.Loc.T("{0} will search the web ({1}) for:", purpose, new Uri(url.Replace("{q}", "")).Host) + "\n\n" + string.Join("\n", queries.Select(q => "• " + q)) + "\n\n" +
                Core.Loc.T("Only these words leave this machine (words with digits or @ are already dropped). The searches are logged.") + "\n\n" +
                Core.Loc.T("Search? (No: go on without the web)"),
                Core.Loc.T("AI · web search"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return "";
        Status = Core.Loc.T("Searching the web…");
        // ponytail: the send log takes a provider; the search engine is logged as one, its kind unused
        _store.LogSend(new AiProvider("Web search", AiKind.OpenAi, url), "", purpose + ": web search", string.Join("\n", queries));
        return await WebLookup.Reference(Web, url, queries, CancellationToken.None);
    }

    [RelayCommand]
    async Task AskQuestion()
    {
        if (Question.Trim() == "") { Status = Core.Loc.T("Write the question first."); return; }
        var q = Question.Trim();
        var web = Ai.Enabled && WebSearch ? await WebReference("The question", [WebLookup.Clean(q)]) : "";
        await Ask("Question", t => AiText.Ask(q, t, Ai.AnswerLanguage, web), rolling: false, translated: true); // each part answers from its own records: no drift
    }

    /// <summary>Each record's newest translation as the examiner left it, by key.</summary>
    Dictionary<string, string> Translations() => AiText.RecordTranslations(_store).ToDictionary(x => x.Key, x => x.Value.Text);

    /// <summary>Translates what is chosen, also what has a translation already: the new one becomes the newest, the earlier kept.</summary>
    [RelayCommand]
    Task Translate() => TranslateRecords(skipDone: false);

    /// <summary><paramref name="skipDone"/>: records whose newest translation is into this language are not sent again.</summary>
    async Task TranslateRecords(bool skipDone)
    {
        var lang = Language.Trim() is { Length: > 0 } l ? l : "English";
        IReadOnlyList<AiSelection>? records = null;
        long skipped = 0;
        if (skipDone)
        {
            (records, skipped) = await Task.Run(() =>
            {
                var done = AiText.RecordTranslations(_store).Where(x => string.Equals(x.Value.Language, lang, StringComparison.OrdinalIgnoreCase))
                    .Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
                var all = _scope.Records.Select(x => (Sel: x, Ids: AiText.RowIds(_s, x))).ToList();
                var left = all.Select(x => x.Sel with { Ids = [.. x.Ids.Where(id => !done.Contains(AiText.Key(x.Sel.Artifact.TableName, id)))] }).ToList();
                return ((IReadOnlyList<AiSelection>)[.. left.Where(x => x.Ids!.Count > 0)], all.Sum(x => (long)x.Ids.Count) - left.Sum(x => (long)x.Ids!.Count));
            });
            if (records.Count == 0) { Status = Core.Loc.T("{0:N0} records already translated, not sent again.", skipped); return; }
        }
        // each step carries the last 10 messages of the one before with their translation: the thread goes on
        await Ask("Translation", t => AiText.Translate(lang, t), rolling: false, carry: 10, records: records);
        if (skipped > 0) Status = Core.Loc.T("{0:N0} records already translated, not sent again.", skipped) + " " + Status;
    }

    static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..12];

    /// <summary>Each item through <paramref name="job"/>, at most the parallel requests of AI settings at once. Started on
    /// the UI thread, every job comes back to it after each await: only the requests overlap, the store, the status and
    /// the lists are touched by one thread. The first failure stops the others and is the one thrown.</summary>
    static async Task Each<T>(IEnumerable<T> items, CancellationToken ct, Func<T, CancellationToken, Task> job)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var gate = new SemaphoreSlim(Math.Max(1, Ai.ParallelRequests));
        var all = Task.WhenAll(items.Select(async x =>
        {
            await gate.WaitAsync(stop.Token);
            try { await job(x, stop.Token); }
            catch { stop.Cancel(); throw; }
            finally { gate.Release(); }
        }).ToList());
        try { await all; }
        catch when (all.Exception?.InnerExceptions.FirstOrDefault(e => e is not OperationCanceledException) is { } first)
        { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(first); }
    }

    /// <summary>The records in batches, each marked done once answered, so a stopped review resumes (a batch is known by
    /// its exact rows); a batch over the size limit is halved. Then one result with every candidate of this run's batches.</summary>
    [RelayCommand]
    Task ThematicReview() => Run(async ct =>
    {
        if (Theme is not { } t) { Status = Core.Loc.T("Add a theme in AI settings."); return; }
        if (Role(Ai.AnalysisRole, Core.Loc.T("text")) is not { } r) return;
        Status = Core.Loc.T("Reading the records…");
        var context = await r.Client.ContextOf(r.Model, ct);
        var batches = await Batches(ct);
        var records = batches.Sum(b => b.Ids.Length);
        if (records == 0) { Status = Core.Loc.T("No records to send."); return; }
        var what = Core.Loc.T("{0:N0} records in {1:N0} requests to {2} ({3}, {4})", records, batches.Count, r.Model, r.Provider.Name, r.Provider.WhereText);
        if (r.Provider.Where == "remote" ? !Confirm(r.Provider, what)
            : batches.Count > 200 && MessageBox.Show(Application.Current.MainWindow, Core.Loc.T("The thematic review will send {0}. It can take long; stopped, it resumes.\n\nStart?", what),
                  Core.Loc.T("AI · thematic review"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var (all, resumed, tooLong) = await Triage(t.Name, t.Indicators, r, context, batches, ct);
        var output2 = all.Count == 0 ? "No candidates." : string.Join("\n", all.Select(h => $"{h.Cite} {h.Reason}" + (h.Known ? "" : "   (NOT A RECORD SENT)")));
        if (tooLong > 0) output2 += $"\n\n{tooLong:N0} records too long for one request were not reviewed.";
        var res = _store.Save(r.Provider, r.Model, "Thematic review", $"Theme: {t.Name}\nIndicators:\n{t.Indicators}", $"{t.Name} · {ScopeText}", output2,
                              [.. all.Where(h => h.Known).Select(h => h.Cite)], [.. all.Where(h => !h.Known).Select(h => h.Cite)], 0);
        Status = Core.Loc.T("{0:N0} candidates to check", all.Count(h => h.Known)) + (resumed > 0 ? " (" + Core.Loc.T("{0:N0} batches resumed from an earlier run", resumed) + ")" : "") +
                 (tooLong > 0 ? "; " + Core.Loc.T("{0:N0} records too long, not reviewed", tooLong) : "") + ". " + Core.Loc.T("Review aid, not a finding.");
        Show(res);
    });

    /// <summary>The records in scope in batches of at most the records per request set in AI settings.</summary>
    async Task<Queue<(ArtifactInfo Artifact, long[] Ids)>> Batches(CancellationToken ct)
    {
        var batch = Math.Max(1, Ai.MaxRecordsPerRequest);
        return new(await Task.Run(() => _scope.Records.SelectMany(x => AiText.RowIds(_s, x).Chunk(batch).Select(ids => (x.Artifact, ids))).ToList(), ct));
    }

    /// <summary>The records that match the indicators, batch by batch, each marked done once answered, so a stopped run
    /// resumes (a batch is known by its exact rows); a batch over the size limit is halved.</summary>
    async Task<(List<ThemeHit> Hits, int Resumed, int TooLong)> Triage(string name, string indicators,
        (AiClient Client, AiProvider Provider, string Model) r, int? context, Queue<(ArtifactInfo Artifact, long[] Ids)> batches, CancellationToken ct)
    {
        var prefix = $"theme|{Hash(name + "\n" + indicators)}|{r.Provider.Name}|{r.Model}|";
        var done = await Task.Run(() => _store.DoneKeys(prefix), ct); // halves of an earlier run are in it too
        var runKeys = new HashSet<string>();
        int n = 0, resumed = 0, tooLong = 0, total = batches.Count;
        // in rounds: a batch too long comes back as two halves for the next round
        while (batches.Count > 0)
        {
            var round = batches.ToList();
            batches.Clear();
            await Each(round, ct, async (b, ct) =>
            {
                var (a, ids) = b;
                var key = $"{prefix}{a.TableName}|{Hash(string.Join(",", ids))}";
                n++;
                if (done.Contains(key)) { resumed++; runKeys.Add(key); return; }
                Status = Core.Loc.T("Batch {0:N0} of {1:N0}", n, total) + " · " + a.Name;
                var (text, keys, omitted) = await Task.Run(() => AiText.Records(_s, [new AiSelection(a, ids)],
                    AiText.Budget(context, AiText.Theme(name, indicators, "", Ai.AnswerLanguage).Length + 2_000), ct), ct);
                if (omitted > 0)
                {
                    if (ids.Length > 1) { batches.Enqueue((a, ids[..(ids.Length / 2)])); batches.Enqueue((a, ids[(ids.Length / 2)..])); total++; }
                    else tooLong++;
                    return;
                }
                runKeys.Add(key);
                if (keys.Count == 0) { _store.MarkDone(key); return; }
                var user = AiText.Theme(name, indicators, text, Ai.AnswerLanguage);
                var sendId = _store.LogSend(r.Provider, r.Model, "Thematic review: " + name, user, r.Client.Mask);
                var output = await r.Client.Chat(r.Model, AiText.SystemIn(Ai.AnswerLanguage), user, null, ct, context);
                var hits = AiText.ParseTheme(output, keys);
                _store.Save(r.Provider, r.Model, "Thematic review item", AiText.PromptOf(user), key, output,
                            [.. hits.Where(h => h.Known).Select(h => h.Cite).Distinct()], [.. hits.Where(h => !h.Known).Select(h => h.Cite).Distinct()], sendId);
                _store.MarkDone(key);
            });
        }
        var items = _store.Results("Thematic review item").Where(x => runKeys.Contains(x.Scope)).ToList();
        return ([.. items.SelectMany(x => AiText.ParseTheme(x.Output, x.Cited.ToHashSet())).DistinctBy(h => h.Cite)], resumed, tooLong);
    }

    [RelayCommand] Task ClassifyImages() => Look("Image classification", AiText.Vision(Ai.VisionCategories, Ai.AnswerLanguage), Hash(Ai.VisionCategories), true);

    /// <summary>A description of each image and its text (OCR), as written and translated.</summary>
    [RelayCommand] Task DescribeImages() => Look("Image description", AiText.Describe(Ai.AnswerLanguage), "describe|" + Hash(Ai.AnswerLanguage), false);

    /// <summary>Task 141: each image's AI origin indicators read from its bytes (<see cref="ImageOrigin"/>), sent with the
    /// image to the vision model for a second opinion that raises, lowers or keeps each grade by one step at most.</summary>
    [RelayCommand]
    Task ImageOrigins() => Look("Image origin", ImageOriginOpinion.Prompt(new(ImageOrigin.Grade.None, ImageOrigin.Grade.None, []), Ai.AnswerLanguage),
        "origin|" + Hash(ImageOriginOpinion.System + ImageOriginOpinion.Prompt(new(ImageOrigin.Grade.None, ImageOrigin.Grade.None, []), Ai.AnswerLanguage)), false,
        // a rendering for display (a HEIC as JPEG) is seen by the model, its indicators are the device file's (Task 144)
        (m, bytes) =>
        {
            if ((m.RenderedFrom is null ? ImageOrigin.Of(bytes) : _s.ReadOriginal(m, f => ImageOrigin.Of(f))) is not { } o) return null;
            _store.SaveImageOrigin(AiText.Key("media", m.RefId), o); // the indicators this opinion is given on
            return (ImageOriginOpinion.Prompt(o, Ai.AnswerLanguage), ImageOriginOpinion.System, (head, answer) => ImageOriginOpinion.Text(head, o, ImageOriginOpinion.Parse(answer)));
        },
        n => Core.Loc.T("{0:N0} images assessed", n));

    /// <summary>Each image to the vision model with <paramref name="prompt"/>, one item each (done items are skipped,
    /// so a stopped run resumes), then one result over them all. <paramref name="per"/>: the prompt, system and the text
    /// saved from the answer of one image, from its bytes (null: not an image it can read, saved as such).</summary>
    Task Look(string kind, string prompt, string tag, bool oneLine,
        Func<MediaRef, byte[], (string Prompt, string System, Func<string, string, string> Finish)?>? per = null, Func<int, string>? doneText = null) => Run(async ct =>
    {
        if (Role(Ai.Vision, Core.Loc.T("vision")) is not { } r) return;
        var images = Core.Loc.T("{0:N0} images", Images.Count);
        if (!Confirm(r.Provider, images) || !ConfirmUnmaskable(r.Client, images)) return;
        var prefix = $"vision|{r.Provider.Name}|{r.Model}|{tag}|";
        var context = await r.Client.ContextOf(r.Model, ct);
        var done = await Task.Run(() => _store.DoneKeys(prefix), ct);
        int n = 0, missing = 0;
        await Each(Images, ct, async (m, ct) =>
        {
            n++;
            var key = prefix + m.RefId;
            if (done.Contains(key)) return;
            // over what one request takes: not read, not sent; marked so a rerun does not read it, and counted below
            if (m.Size > 20_000_000) { _store.MarkDone(key); return; }
            Status = Core.Loc.T("Image {0:N0} of {1:N0}", n, Images.Count);
            var bytes = await Task.Run(m.ReadAllBytes, ct);
            var img = new AiImage(m.Name, Mime(m), bytes);
            var head = $"{AiText.Key("media", m.RefId)} {m.Name}";
            var job = per is null ? null : await Task.Run(() => per(m, bytes), ct);
            if (per is not null && job is null)
            {
                // a rendering whose device file is not there: not sent, not marked, so a run with the extraction sends it
                if (m.RenderedFrom is not null) { missing++; return; }
                _store.Save(r.Provider, r.Model, kind + " item", prompt, key, $"{head}: not read as an image, not sent", [AiText.Key("media", m.RefId)], [], 0);
                _store.MarkDone(key);
                return;
            }
            var ask = job?.Prompt ?? prompt;
            var sendId = _store.LogSend(r.Provider, r.Model, kind, ask + "\n" + img.Describe(), r.Client.Mask);
            var output = await r.Client.Chat(r.Model, job?.System ?? "You describe images for a forensic examiner. Only what is visible.", ask, [img], ct, context);
            _store.Save(r.Provider, r.Model, kind + " item", ask, key,
                        job is { } jb ? jb.Finish(head, output) : oneLine ? $"{head}: {output.Replace('\n', ' ')}" : $"{head}\n{output.Trim()}",
                        [AiText.Key("media", m.RefId)], [], sendId);
            _store.MarkDone(key);
        });
        var refs = Images.Select(m => prefix + m.RefId).ToHashSet();
        var items = _store.Results(kind + " item").Where(x => refs.Contains(x.Scope)).OrderBy(x => x.Output).ToList();
        // done without a result: over 20 MB, in this run or an earlier one; said, never dropped silently
        var notSent = Images.Count - items.Select(x => x.Scope).Distinct().Count() - missing;
        var res = _store.Save(r.Provider, r.Model, kind, prompt,
                              $"{items.Count:N0} images · {ScopeText}" + (notSent > 0 ? $" ({notSent:N0} images over 20 MB not sent)" : ""),
                              string.Join(oneLine ? "\n" : "\n\n", items.Select(x => x.Output)), [.. items.SelectMany(x => x.Cited)], [], 0);
        Status = (notSent > 0 ? Core.Loc.T("{0:N0} images over 20 MB were not sent.", notSent) + " " : "") +
                 (missing > 0 ? Core.Loc.T("{0:N0} pictures shown from a conversion were not sent: the device file they were made from was not found.", missing) + " " : "") +
                 (doneText?.Invoke(items.Count) ?? (oneLine ? Core.Loc.T("{0:N0} images classified", items.Count) : Core.Loc.T("{0:N0} images described", items.Count))) +
                 ". " + Core.Loc.T("Review aid, not a finding.");
        Show(res);
    }, Images);

    static readonly TimeSpan MaxVideoAudio = TimeSpan.FromHours(1); // ponytail: one request per video; chunk the audio if longer videos matter

    /// <summary>Each video read by LEXIS's ffmpeg: frames spaced as set in AI settings, each described by the video model,
    /// and its audio track transcribed; one result per video, a timeline by time, with the frames sent and their SHA-256.
    /// The frames and the audio are written to a temporary folder, deleted after; the video is only read.</summary>
    [RelayCommand]
    Task AnalyseVideos() => Run(async ct =>
    {
        if (Role(Ai.VideoRole, Core.Loc.T("vision (or video)")) is not { } r) return;
        if (WhisperCpp.BundledFfmpeg is not { } ff) { Status = Core.Loc.T("LEXIS's ffmpeg could not be written to this computer."); return; }
        var speech = Ai.VideoTranscribe && AudioProblem() is null ? Role(Ai.Transcription, Core.Loc.T("transcription")) : null;
        var pictures = Core.Loc.T("Frames of {0:N0} videos", Videos.Count);
        if (!Confirm(r.Provider, pictures) || !ConfirmUnmaskable(r.Client, pictures)) return;
        var sound = Core.Loc.T("The audio of {0:N0} videos", Videos.Count);
        if (speech is { } sp && (!Confirm(sp.Provider, sound) || !ConfirmUnmaskable(sp.Client, sound))) speech = null;
        var context = await r.Client.ContextOf(r.Model, ct);
        var every = Ai.VideoByPercent ? $"every {Ai.VideoPercent} %" : $"every {Ai.VideoSeconds} s";
        int n = 0, done = 0, resumed = 0;
        AiResult? last = null;
        var left = new List<string>();
        // a video is known by the model, the frames taken and the audio model: run again, those done are not sent again
        var prefix = $"video|{r.Provider.Name}|{r.Model}|{every}|{Ai.VideoMaxFrames}|{speech?.Model ?? ""}|";
        foreach (var m in Videos)
        {
            n++;
            if (_store.IsDone(prefix + m.RefId)) { resumed++; continue; }
            var at =Core.Loc.T("Video {0:N0} of {1:N0}", n, Videos.Count);
            var work = Core.TempWork.NewFolder("lexis-video-");
            try
            {
                Status = Core.Loc.T("{0}: reading it", at);
                var file = await Task.Run(m.LocalFile, ct);
                // "Duration: N/A" (a recording never finalised, much WebM): one frame at its start, and its audio
                var d = await VideoFrames.DurationOf(ff, file, ct) ?? TimeSpan.Zero;
                var (times, capped) = VideoFrames.Times(d, Ai.VideoByPercent ? Ai.VideoPercent : null, Ai.VideoSeconds, Ai.VideoMaxFrames);
                var frames = await VideoFrames.Extract(ff, file, times, work.FullName, ct);
                if (frames.Count == 0 && speech is null) { Status = Core.Loc.T("{0}: ffmpeg could not take a frame from it.", m.Name); continue; } // with audio: transcribed alone
                var seen = new List<(TimeSpan, string)>();
                var sent = new List<string>();
                long sendId = 0;
                foreach (var (t, jpg) in frames)
                {
                    Status = Core.Loc.T("{0}: frame {1} of {2}", at, seen.Count + 1, frames.Count);
                    var bytes = await File.ReadAllBytesAsync(jpg, ct);
                    var img = new AiImage($"{m.Name} at {VideoFrames.Clock(t)}", "image/jpeg", bytes);
                    var prompt = VideoFrames.Prompt(t, Ai.AnswerLanguage);
                    sendId = _store.LogSend(r.Provider, r.Model, "Video frame", prompt + "\n" + img.Describe(), r.Client.Mask);
                    seen.Add((t, await r.Client.Chat(r.Model, "You describe video frames for a forensic examiner. Only what is visible.", prompt, [img], ct, context)));
                    sent.Add($"{VideoFrames.Clock(t)} sha256 {Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()}");
                }
                IReadOnlyList<(TimeSpan, string)> said = [];
                var heard = "";
                if (speech is not null && d > MaxVideoAudio)
                    heard = $"\n\nAudio not transcribed: the video is longer than {MaxVideoAudio.TotalMinutes:N0} minutes; transcribe its audio on its own.";
                else if (speech is { } s)
                {
                    Status = Core.Loc.T("{0}: transcribing its audio", at);
                    try
                    {
                        var wav = Path.Combine(work.FullName, "audio.wav");
                        await WhisperCpp.ToWav(ff, file, wav, ct);
                        var bytes = await File.ReadAllBytesAsync(wav, ct);
                        _store.LogSend(s.Provider, s.Model, "Transcription",
                            $"audio track of {m.Name} as WAV ({bytes.Length:N0} bytes, sha256 {Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()})");
                        var tr = await s.Client.Transcribe(s.Model, "audio.wav", bytes, ct);
                        said = tr.Segments.Count > 0 ? tr.Segments : tr.Text == "" ? [] : [(TimeSpan.Zero, tr.Text)];
                        heard = tr.Text == "" ? "\n\nAudio: no speech recognised." : tr.Language is { } l ? $"\n\nLanguage of the speech: {l}" : "";
                    }
                    catch (AiException e) { heard = $"\n\nAudio not transcribed: {e.Message}"; }
                }
                var key = AiText.Key("media", m.RefId);
                var output = $"{key} {m.Name}\n{VideoFrames.Timeline(seen, said)}{heard}\n\n" +
                             $"{AiText.FramesSent.TrimStart('\n')}{frames.Count} of {times.Count}{(capped ? $", at most {Ai.VideoMaxFrames}, picked evenly" : "")}):\n{string.Join("\n", sent)}";
                last = _store.Save(r.Provider, r.Model, "Video analysis", VideoFrames.Prompt(frames.Count > 0 ? frames[0].At : TimeSpan.Zero, Ai.AnswerLanguage),
                                   $"{m.Name} · {frames.Count} frames {every} · {VideoFrames.Clock(d)}", output, [key], [], frames.Count == 1 ? sendId : 0);
                done++;
                _store.MarkDone(prefix + m.RefId);
            }
            finally
            {
                // the frames and the audio are copies of evidence: a folder still held (ffmpeg, an antivirus) is said, and swept at the next start
                if (!await TempWork.Delete(work)) left.Add(work.FullName);
            }
        }
        var kept = left.Count == 0 ? "" : " " + Core.Loc.T("Temporary frames and audio could not be deleted yet ({0}); LEXIS deletes them at its next start.", string.Join(", ", left));
        var again = resumed > 0 ? " " + Core.Loc.T("{0:N0} videos analysed in an earlier run, not sent again.", resumed) : "";
        if (last is null) { if (again + kept != "") Status = (again + kept).Trim(); return; }
        Status = Core.Loc.T("{0:N0} of {1:N0} videos analyzed.", done, n) + again + " " + Core.Loc.T("Review aid, not a finding.") + kept;
        Show(last);
    }, Videos);

    /// <summary>Why the audio cannot be transcribed with the engine chosen for it, or null when it can be tried.</summary>
    static string? AudioProblem()
    {
        var (p, model) = (Ai.ProviderOf(Ai.Transcription), Ai.Transcription.Model);
        if (Ai.Transcription.Provider == AiSettings.WhisperName)
            return p is null ? Core.Loc.T("Whisper (whisper.cpp) is not set up: AI settings › Engines › whisper.cpp › Set up.")
                 : !File.Exists(p.Address) ? Core.Loc.T("Whisper (whisper.cpp) is not configured: {0} is not there.", p.Address)
                 : model == "" ? Core.Loc.T("Whisper (whisper.cpp) has no model chosen in AI settings.") : null;
        if (p is null || model == "") return Core.Loc.T("No engine is chosen for audio in AI settings.");
        return p.Kind is AiKind.Ollama or AiKind.ClaudeCli || p.Name == AiSettingsViewModel.LmStudioName
            ? Core.Loc.T("The model chosen for audio ({0} on {1}) does not process audio: it runs chat models only.", model, p.Name) : null;
    }

    /// <summary>Asked when the audio cannot be transcribed: go on without it, or stop.</summary>
    bool SkipAudio(string why) => MessageBox.Show(Application.Current.MainWindow,
        why + "\n\n" + Core.Loc.T("Continue without the {0:N0} audio files? They will not be processed.", Audio.Count),
        Core.Loc.T("AI · audio"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    [RelayCommand]
    Task Transcribe() => Run(async ct =>
    {
        var why = AudioProblem();
        if ((why is null ? Role(Ai.Transcription, Core.Loc.T("transcription")) : null) is not { } r)
        {
            why ??= Core.Loc.T("No engine is chosen for audio in AI settings.");
            if (_started) { if (!SkipAudio(why)) _stopped = true; _audioLeftOut = why; Status = Core.Loc.T("{0:N0} audio files not transcribed: {1}", Audio.Count, why); return; }
            var a = MessageBox.Show(Application.Current.MainWindow,
                why + "\n\n" + Core.Loc.T("Whisper (whisper.cpp) runs on this machine: set it up under AI settings › Engines › whisper.cpp.") + "\n\n" +
                Core.Loc.T("Yes: open AI settings.   No: open the whisper.cpp download page."),
                Core.Loc.T("Transcription"), MessageBoxButton.YesNoCancel, MessageBoxImage.Information);
            if (a == MessageBoxResult.Yes) _main.OpenAiSettingsCommand.Execute(null);
            else if (a == MessageBoxResult.No) Process.Start(new ProcessStartInfo(WhisperCpp.Downloads) { UseShellExecute = true });
            Status = Core.Loc.T("Transcription: {0}", why);
            return;
        }
        var audio = Core.Loc.T("{0:N0} audio files", Audio.Count);
        if (!Confirm(r.Provider, audio) || !ConfirmUnmaskable(r.Client, audio)) return;
        var folders = SilkAudio.Folders(_s);
        int n = 0, skipped = 0;
        var done = await Task.Run(() => _store.DoneKeys($"transcribe|{r.Provider.Name}|{r.Model}|"), ct);
        string? noTranscription = null;
        try
        {
            await Each(Audio, ct, async (m, ct) =>
            {
                n++;
                var key = $"transcribe|{r.Provider.Name}|{r.Model}|{m.RefId}";
                if (done.Contains(key)) return;
                Status = Core.Loc.T("Audio {0:N0} of {1:N0}", n, Audio.Count);
                // SILK (WeChat, QQ) goes as the WAV kept with the case: no engine reads SILK itself. An empty or unreadable file
                // is skipped and the others go on (from Alessio Ferrara's fork, github.com/Medvjed80/LEXIS); not marked done,
                // so it is tried again next time
                byte[] bytes; string name; string? silk;
                try { (bytes, name, silk) = await Task.Run(() => SilkAudio.ForTranscription(m, m.AudioFolders ?? folders), ct); }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    skipped++;
                    ErrorLog.Write("Transcription", m.Name, e);
                    return;
                }
                var sendId = _store.LogSend(r.Provider, r.Model, "Transcription",
                    $"audio {name} ({bytes.Length:N0} bytes, sha256 {Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()})" +
                    (silk is null ? "" : $", decoded from SILK {m.Name} (sha256 {silk}) by {SilkAudio.Decoder}"));
                string text; string? lang;
                try { (text, lang) = await r.Client.Transcribe(r.Model, name, bytes, ct); }
                catch (AiException e) when (_started && e.Message == AiClient.NoTranscription)
                {
                    noTranscription = e.Message;
                    throw new OperationCanceledException(); // the others stop: asked once below
                }
                catch (AiException e) when (e.Message == AiClient.EmptyAudio) { skipped++; ErrorLog.Write("Transcription", m.Name, e); return; }
                _store.Save(r.Provider, r.Model, "Transcription", "Speech to text", $"{m.Name} {AiText.Key("media", m.RefId)}",
                            (text == "" ? "(no speech recognised)" : text) + (lang is null ? "" : $"\n\nLanguage: {lang}"), [AiText.Key("media", m.RefId)], [], sendId);
                _store.MarkDone(key);
            });
        }
        catch (OperationCanceledException) when (noTranscription is { } left)
        {
            if (!SkipAudio(left)) _stopped = true;
            _audioLeftOut = left;
            Status = Core.Loc.T("Audio not transcribed: {0}", left);
            return;
        }
        Status = Core.Loc.T("Done.") + (skipped > 0 ? " " + Core.Loc.T("{0:N0} audio file(s) skipped: empty or unreadable (LEXIS-errors.log).", skipped) : "");
    }, Audio);

    /// <summary>Claude CLI, only when allowed in settings and confirmed now: it reads the case through LEXIS's read-only
    /// tools, and what it reads goes to Anthropic. Citations count as known when a tool answer of this run held them.</summary>
    [RelayCommand]
    Task AskClaude()
    {
        if (Question.Trim() == "") { Status = Core.Loc.T("Write the question first."); return Task.CompletedTask; }
        return Run(ct => ClaudeExplore("Claude CLI", "Question: " + Question.Trim(), ct));
    }

    async Task ClaudeExplore(string kind, string task, CancellationToken ct)
    {
        if (!Ai.ClaudeExplores) { Status = Core.Loc.T("Choose the Claude CLI for the text job in AI settings."); return; }
        if (Environment.ProcessPath is not { } self) { Status = Core.Loc.T("Cannot find this program's path for the MCP server."); return; }
        var claude = new AiProvider("Claude CLI", AiKind.ClaudeCli, Ai.ClaudePath);
        var device = _main.DeviceOf(_s)?.Label;
        if (MessageBox.Show(Application.Current.MainWindow,
                Core.Loc.T("Claude CLI will read {0} through LEXIS's read-only tools: search, records, tables, timeline and the media list (not the media files). It can read any record of the case, not only the selection.", device ?? Core.Loc.T("this case")) + "\n\n" +
                Core.Loc.T("Everything it reads is sent to Anthropic and leaves this machine. Every tool answer is logged in the case's AI log.") + "\n\n" +
                (Ai.PseudoClaude ? Core.Loc.T("Names, phone numbers, e-mail addresses, IBANs and the case's identifiers go as placeholders (PERSON_1, PHONE_2…), given back in the answer.")
                                 : Core.Loc.T("Pseudonymization is off: names, numbers and addresses go as they are.")) + "\n\n" + Core.Loc.T("Run it now?"),
                Core.Loc.T("Claude CLI · data leaves this machine"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var prompt = AiText.SystemIn(Ai.AnswerLanguage) + "\n\nThe case is reached only through the lexis tools." +
                     (HasRecords ? $"\nThe examiner is looking at: {ScopeText} (tables {string.Join(", ", _scope.Records.Select(x => x.Artifact.TableName))})." : "") +
                     "\n\n" + task;
        var run = Guid.NewGuid().ToString("N");
        var mask = Ai.PseudoClaude ? await Task.Run(() => Pseudonymizer.For(_s, _store), ct) : null;
        if (mask is not null) prompt += "\n\n" + Pseudonymizer.Instruction.Trim();
        var sendId = _store.LogSend(claude, "claude", $"Claude CLI prompt {run}", prompt, mask);
        Status = Core.Loc.T("Claude is reading the case…");
        string[] mcp = ["--mcp", _s.ManifestPath, "--ai-db", _store.Path, "--run", run, .. mask is null ? Array.Empty<string>() : ["--mask"]];
        var output = await ClaudeCli.Run(Ai.ClaudePath, mask?.Mask(prompt) ?? prompt, self, mcp, ct, Ai.AnalysisRole.Model);
        if (mask is not null) output = mask.Restore(output); // with the placeholders the MCP server gave, read from the base
        var read = string.Join("\n", _store.Sends().Where(x => x.Purpose.StartsWith(McpServer.Purpose(run))).Select(x => x.Sent));
        var (_, cites) = AiText.Check(output, new HashSet<string>());
        output = AiText.MarkUncited(output, cites.Where(read.Contains).ToHashSet());
        var res = _store.Save(claude, "claude", kind, AiText.PromptOf(task), ScopeText, output,
                              [.. cites.Where(read.Contains)], [.. cites.Where(c => !read.Contains(c))], sendId);
        Status = Core.Loc.T("Done.");
        Show(res);
    }

    /// <summary>Opens a cited record (or shows a cited media file in the details).</summary>
    [RelayCommand]
    void OpenCite(string? cite)
    {
        if (cite is null || cite.Length < 4) return;
        var body = cite.Trim('[', ']');
        var i = body.LastIndexOf('#');
        if (i <= 0) return;
        var (table, row) = (body[..i], body[(i + 1)..]);
        if (table == "media")
        {
            if (_media.FirstOrDefault(m => m.RefId == row) is { } m) _main.Details.ShowMedia(m, session: _s);
            return;
        }
        if (_s.Manifest.Artifacts.FirstOrDefault(a => a.TableName == table) is { } art && long.TryParse(row, out var id))
            _main.NavigateTo(art, selectRowId: id);
    }

    /// <summary>The selected result as a document of its own, HTML, Word or PDF: citations numbered, the sources at the end.
    /// Logged in the session's exports with the file's SHA-256.</summary>
    [RelayCommand]
    async Task ExportResult()
    {
        if (Selected is not { } r) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = Core.Loc.T("HTML report") + " (*.html)|*.html|Word (*.docx)|*.docx|PDF (*.pdf)|*.pdf",
            FileName = HtmlReportExporter.SafeName($"AI {r.Kind} {r.Id}"),
        };
        if (dlg.ShowDialog() != true) return;
        var (path, ext) = (dlg.FileName, Path.GetExtension(dlg.FileName).ToLowerInvariant());
        string? work = null;
        try
        {
            Status = Core.Loc.T("Exporting…");
            var x = await Task.Run(() => AiResultExporter.Build(_s, r));
            if (ext == ".docx") await Task.Run(() => AiResultExporter.WriteDocx(path, x));
            else if (ext == ".pdf")
            {
                work = Directory.CreateDirectory(Path.Combine(Core.TempWork.Root, "LEXIS print " + Guid.NewGuid().ToString("N"))).FullName;
                var html = Path.Combine(work, "result.html");
                await Task.Run(() => AiResultExporter.WriteHtml(html, _s, x));
                await Views.MediaViewer.PrintPdf(html, path);
            }
            else await Task.Run(() => AiResultExporter.WriteHtml(path, _s, x));
            var sha = await Task.Run(() => { using var f = File.OpenRead(path); return Convert.ToHexStringLower(SHA256.HashData(f)); });
            ExportLog.Add($"AI result #{r.Id}: {r.Kind} ({ext.TrimStart('.').ToUpperInvariant()})", path, "SHA-256 " + sha, _s);
            Status = Core.Loc.T("Exported {0}", path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException
                                      or Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Status = Core.Loc.T("Not exported: {0}", e.Message);
        }
        finally
        {
            if (work is not null) try { Directory.Delete(work, true); } catch (IOException) { } // a temp copy of the page only
        }
    }

    [RelayCommand]
    void CopyResult()
    {
        if (Selected is not { } r) return;
        Clipboard.SetText($"{r.Label}\n{Caveat}\n" + Core.Loc.T("Prompt: {0}", r.Prompt) + "\n" + Core.Loc.T("Scope: {0}", r.Scope) + $"\n\n{r.Output}" +
                          (r.Unknown.Count > 0 ? "\n\n" + Core.Loc.T("Citations not among the records sent: {0}", string.Join(" ", r.Unknown)) : ""));
    }
}
