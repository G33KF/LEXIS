using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AleappReader.Core;

namespace AleappReader.App.ViewModels;

/// <summary>One part of a file's text (a page, sheet or slide) as extracted, with its AI translation under it when there is one.</summary>
public sealed record TextPart(string Part, string Method, string Text, string? Translation = null, string? TranslationLabel = null, bool TranslationStale = false)
{
    public string Head => (Part == "" ? Core.Loc.T("Text") : Part) + " · " + Method;
    public bool HasTranslation => Translation is not null;
}

/// <summary>One AI analysis of the item, as the AI Analysis tab lists it; <see cref="Editing"/> while the examiner corrects it.</summary>
public sealed partial class AnalysisRow(ItemAnalysis a) : ObservableObject
{
    public ItemAnalysis A { get; } = a;
    public string Head => $"{A.Kind} · {A.Result.Model} · {ValueFormatter.ShowTime(A.Result.At)}";
    public string Label => A.Result.Label;
    /// <summary>The text as shown: citations grouped into ranges (<see cref="AiText.Readable"/>).</summary>
    public string Text => AiText.Readable(A.Shown);
    public string? Revised => A.Revision?.EditedAt is { } t ? Core.Loc.T("Corrected by the examiner · {0} (the model's text is kept)", ValueFormatter.ShowTime(t)) : null;
    public string? ExcludedOn => A.Revision?.ExcludedAt is { } t ? Core.Loc.T("Excluded · {0}", ValueFormatter.ShowTime(t)) : null;
    [ObservableProperty] private bool editing;
    [ObservableProperty] private string draft = "";
}

/// <summary>"Analysis Results" (the item summary), the analyses of one kind, the group analyses that included the item (<see cref="Runs"/>),
/// or an image's saved "Check if AI Generated" (<see cref="Checks"/>).</summary>
public sealed record AnalysisGroup(string Name, IReadOnlyList<AnalysisRow> Rows, bool IsSummary = false, IReadOnlyList<GroupRunRow>? Runs = null,
                                   IReadOnlyList<Field>? Checks = null)
{
    public string Header => IsSummary || IsCheck ? Name : $"{Name} ({Runs?.Count ?? Rows.Count})";
    public bool IsRuns => Runs is not null;
    public bool IsCheck => Checks is not null;
}

/// <summary>One group analysis that included the item: kind, number, date, whether it cites the item, how many items it had.</summary>
public sealed record GroupRunRow(GroupAnalysis G)
{
    public string Text => $"{G.Result.Kind} #{G.Result.Id} · {ValueFormatter.ShowTime(G.Result.At)} · " +
                          (G.Cited ? Core.Loc.T("cited") : Core.Loc.T("read but not cited")) + " · " + Core.Loc.T("{0:N0} items", G.Items);
}

/// <summary>The details pane's Text Extraction and AI Analysis tabs: shown only when the item has content for them.</summary>
public partial class DetailsViewModel
{
    public ObservableCollection<TextPart> Texts { get; } = [];
    public ObservableCollection<AnalysisGroup> Groups { get; } = [];
    [ObservableProperty] private AnalysisGroup? group;
    /// <summary>0 Details, 1 Text Extraction, 2 AI Analysis; the tab chosen stays for the next item that has it.</summary>
    [ObservableProperty] private int tab;
    [ObservableProperty] private bool showExcluded;
    [ObservableProperty] private string summaryText = "";
    [ObservableProperty] private string summaryLabel = "";
    [ObservableProperty] private bool summaryStale;
    [ObservableProperty] private string aiStatus = "";

    List<ItemAnalysis> _analyses = [];
    List<GroupAnalysis> _runs = [];
    (string Key, string Rel)? _text; // the file whose text is shown, and its AI key
    DateTimeOffset _shownAt;
    int _wanted;
    bool _fixing;

    public bool HasTexts => Texts.Count > 0;
    public bool HasAnalyses => _analyses.Count > 0 || _runs.Count > 0 || Checked > 0;
    int Checked => _origins.Values.Count(o => o.Rows is not null);
    public string TextTabHeader => Core.Loc.T("Text Extraction ({0})", Texts.Count);
    public string AiTabHeader => Core.Loc.T("AI Analysis ({0})", _analyses.Count(a => !a.Excluded) + _runs.Count + Checked);
    public string TranslateLabel => Core.Loc.T("Translate into {0} (AI)", Settings.Current.Ai.TranslateTo);

    partial void OnTabChanged(int value) { if (!_fixing) _wanted = value; }
    partial void OnShowExcludedChanged(bool value) => FillGroups();

    /// <summary>The tab chosen when this item has it, else Details; the headers as now.</summary>
    void FixTab()
    {
        OnPropertyChanged(nameof(HasTexts));
        OnPropertyChanged(nameof(HasAnalyses));
        OnPropertyChanged(nameof(TextTabHeader));
        OnPropertyChanged(nameof(AiTabHeader));
        _fixing = true;
        Tab = _wanted == 1 && HasTexts || _wanted == 2 && HasAnalyses ? _wanted : 0;
        _fixing = false;
    }

    void ClearTabs()
    {
        Texts.Clear();
        Groups.Clear();
        _analyses = [];
        _runs = [];
        _text = null;
        (SummaryText, SummaryLabel, SummaryStale, AiStatus) = ("", "", false, "");
        _shownAt = DateTimeOffset.Now;
        FixTab();
    }

    /// <summary>The text extracted from a file of the extraction (<paramref name="rel"/>), part by part, with each part's translation.</summary>
    void ShowTexts(CaseSession s, string rel, string key)
    {
        try
        {
            var parts = TextStore.For(s).Parts(rel);
            var tr = AiText.PartTranslations(AiStore.For(s), key, parts.Select(p => (p.Part, p.Text)));
            foreach (var p in parts.Where(p => p.Text.Trim() != ""))
                Texts.Add(tr.TryGetValue(p.Part, out var t)
                    ? new TextPart(p.Part, p.Method, p.Text, t.Result.Output.Trim(), Core.Loc.T("AI translation · {0} · {1}", t.Result.Model, ValueFormatter.ShowTime(t.Result.At)), t.Stale)
                    : new TextPart(p.Part, p.Method, p.Text));
            _text = (key, rel);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { } // text base unreadable
        FixTab();
    }

    /// <summary>The item's analyses into their groups: the summary first when there are two or more, then one group per kind.</summary>
    void FillGroups()
    {
        var keep = Group?.Name;
        Groups.Clear();
        var shown = _analyses.Where(a => ShowExcluded || !a.Excluded).ToList();
        if (_analyses.Count(a => !a.Excluded) >= 2) Groups.Add(new AnalysisGroup(Core.Loc.T("Analysis Results"), [], true));
        foreach (var g in shown.GroupBy(a => a.Kind)) Groups.Add(new AnalysisGroup(g.Key, [.. g.Select(a => new AnalysisRow(a))]));
        if (_runs.Count > 0) Groups.Add(new AnalysisGroup(Core.Loc.T("Group analyses that include it"), [], Runs: [.. _runs.Select(g => new GroupRunRow(g))]));
        foreach (var o in _origins.Values.Where(o => o.Rows is not null)) Groups.Add(new AnalysisGroup(o.Name, [], Checks: o.Rows));
        Group = Groups.FirstOrDefault(g => g.Name == keep) ?? Groups.FirstOrDefault();
        FixTab();
    }

    /// <summary>Loads the item's analyses and summary; after an AI run (<paramref name="ran"/>) a new analysis of the item
    /// gets its summary written again.</summary>
    async Task LoadAnalysesAsync(bool ran = false)
    {
        if (_s is not { } s || _aiKeys.Length == 0) { FixTab(); return; }
        var (keys, shown) = (_aiKeys.Select(k => k.Key).ToList(), _shown);
        var (list, runs, sum) = await Task.Run(() =>
        {
            try
            {
                var store = AiStore.For(s);
                return (AiText.Analyses(store, keys), AiText.GroupAnalyses(store, keys),
                        store.Citing(keys[0]).Where(r => r.Kind == AiText.ItemSummary).MaxBy(r => r.Id)); // the item's own, not an attachment's
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException) { return ([], [], null); }
        });
        if (shown != _shown) return;
        _analyses = list;
        _runs = runs;
        SummaryText = sum is null ? "" : AiText.Readable(sum.Output);
        SummaryLabel = sum?.Label ?? "";
        SummaryStale = sum is not null && AiText.IsStale(sum, list);
        FillGroups();
        var included = list.Where(a => !a.Excluded).ToList();
        // written again on its own only with a model on this machine: a remote one is asked for, with Update, never by surprise
        if (ran && included.Count >= 2 && (sum is null || SummaryStale) && AiState.Instance.Text
            && Settings.Current.Ai.ProviderOf(Settings.Current.Ai.Text)?.Provider.Where != "remote"
            && included.Max(a => a.Revision?.Last ?? a.Result.At) > _shownAt) // something about this item changed while it was shown
            await WriteSummaryAsync();
    }

    /// <summary>The item summary written again from the included analyses, with the text model, sent and kept like any AI result.</summary>
    [RelayCommand]
    async Task WriteSummaryAsync()
    {
        var ai = Settings.Current.Ai;
        if (!ai.Enabled) { AiStatus = Core.Loc.T("AI is off in AI settings."); return; }
        if (_s is not { } s || ai.ProviderOf(ai.Text) is not { } p || ai.Text.Model == "") { AiStatus = Core.Loc.T("Choose a text model in AI settings."); return; }
        var used = _analyses.Where(a => !a.Excluded).ToList();
        if (used.Count == 0 || _writing) return;
        var shown = _shown;
        var item = $"{Title}\n{Subtitle}\n" + string.Join("\n", Fields.Where(f => !f.Header && !f.IsAi && f.Value != "").Take(20)
            .Select(f => $"{f.Name}: {(f.Value.Length > 300 ? f.Value[..300] + "…" : f.Value)}"));
        var prompt = AiText.ItemSummaryPrompt(item, used, ai.AnswerLanguage);
        if (!AiViewModel.Confirm(p.Provider, Core.Loc.T("The analyses of {0}", Title))) return;
        AiStatus = Core.Loc.T("Writing the summary with {0}…", ai.Text.Model);
        _writing = true;
        try
        {
            var store = AiStore.For(s);
            var keys = _aiKeys.Take(1).Select(k => k.Key).ToList();
            var all = _analyses;
            await Task.Run(async () =>
            {
                var client = ai.Client(p, s, store);
                var id = store.LogSend(p.Provider, ai.Text.Model, AiText.ItemSummary, prompt, client.Mask);
                var output = await client.Chat(ai.Text.Model, AiText.SystemIn(ai.AnswerLanguage), prompt, null, default, await client.ContextOf(ai.Text.Model, default));
                store.Save(p.Provider, ai.Text.Model, AiText.ItemSummary, AiText.PromptOf(prompt), AiText.SummaryScope(all), output, keys, [], id);
            });
            AiStatus = "";
        }
        catch (Exception e) when (e is AiException or IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException
                                       or System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            AiStatus = Core.Loc.T("Summary not written: {0}", e.Message);
            return;
        }
        finally { _writing = false; }
        if (shown == _shown) await LoadAnalysesAsync();
    }

    bool _writing; // one summary at a time: two refreshes in a row would write it twice

    /// <summary>A running AI job is working on the item shown.</summary>
    [ObservableProperty] private bool aiWorking;

    string? AiDb => _s is { } s ? AiStore.For(s).Path : null;

    public void AiBusyChanged(string db, IReadOnlySet<string> keys)
    {
        if (db == AiDb && _aiKeys.Any(k => keys.Contains(k.Key))) AiWorking = _aiKeys.Any(k => AiBusy.Has(db, k.Key));
    }

    /// <summary>A result saved about the item shown (one of its own, or one citing it) shows at once, while the job goes on.</summary>
    public void AiSaved(string db, AiResult r)
    {
        if (db == AiDb && _aiKeys.Any(k => r.Cited.Contains(k.Key) || r.Sent?.Contains(k.Key) == true)) _ = LoadAnalysesAsync(ran: r.Kind != AiText.ItemSummary);
    }

    // The message's translation written in by the examiner: what was loaded, and the result it is (or corrects).
    (CaseSession S, string Key, string Loaded, AiResult? Result)? _translation;
    readonly System.Windows.Threading.DispatcherTimer _typing = new() { Interval = TimeSpan.FromSeconds(1.5) };
    bool _loadingTranslation;

    /// <summary>The Translation field of a message's details (manual translations on): the newest translation, editable.</summary>
    [ObservableProperty] private string translationText = "";
    [ObservableProperty] private string translationBy = "";

    partial void OnTranslationTextChanged(string value)
    {
        if (_loadingTranslation) return;
        _typing.Stop();
        _typing.Tick -= Typed;
        _typing.Tick += Typed;
        _typing.Start();
    }

    void Typed(object? sender, EventArgs e) { _typing.Stop(); SaveTranslation(); }

    async Task LoadTranslationAsync(CaseSession s, string key)
    {
        var shown = _shown;
        var newest = await Task.Run(() =>
        {
            try { return AiText.RecordTranslations(AiStore.For(s), key).GetValueOrDefault(key); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException) { return default; }
        });
        if (shown != _shown) return;
        _translation = (s, key, newest.Text ?? "", newest.Result);
        _loadingTranslation = true;
        TranslationText = newest.Text ?? "";
        _loadingTranslation = false;
        TranslationBy = newest.Result?.Label ?? Core.Loc.T("No translation yet: what you write is kept as yours.");
    }

    /// <summary>Saves what the examiner wrote, once it differs from what was there: a first text as their translation; a
    /// change to a translation of this message alone as a revision of it; a change to a translation of many messages as
    /// their own translation, beside it. The AI's text is never changed.</summary>
    public void SaveTranslation()
    {
        _typing.Stop();
        if (_translation is not { } t || TranslationText.Trim() is not { Length: > 0 } text || text == t.Loaded.Trim()) return;
        try
        {
            var store = AiStore.For(t.S);
            var r = t.Result;
            if (r is { Cited.Count: 1 }) store.Revise(r.Id, AiStore.Edit, text);
            else
            {
                var lang = r is not null && AiText.LanguageOf(r) is { Length: > 0 } l ? l : Settings.Current.Ai.TranslateTo;
                r = store.Save(AiProvider.Manual, "examiner", "Translation", AiText.ManualPrompt(lang, r?.Id), Subtitle,
                               AiText.OneTranslation(t.Key, text), [t.Key], [], 0);
            }
            _translation = t with { Loaded = text, Result = r };
            TranslationBy = Core.Loc.T("Saved · {0}", r.IsManual ? r.Label : Core.Loc.T("correction by the examiner of: {0}", r.Label));
            main.RefreshTranslations();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            TranslationBy = Core.Loc.T("Not saved: {0}", e.Message);
        }
    }

    [RelayCommand]
    void OpenRun(GroupRunRow? r) { if (r is not null && _s is { } s) main.OpenAiResult(s, r.G.Result.Id); }

    [RelayCommand]
    void Correct(AnalysisRow? r)
    {
        if (r is null) return;
        r.Draft = r.A.Shown;
        r.Editing = true;
    }

    [RelayCommand] static void CancelCorrection(AnalysisRow? r) { if (r is not null) r.Editing = false; }

    [RelayCommand] Task SaveCorrection(AnalysisRow? r) => Revise(r, AiStore.Edit, r?.Draft.Trim() ?? "");
    [RelayCommand] Task Exclude(AnalysisRow? r) => Revise(r, AiStore.Exclude);
    [RelayCommand] Task Restore(AnalysisRow? r) => Revise(r, AiStore.Restore);

    async Task Revise(AnalysisRow? r, string action, string text = "")
    {
        if (r is null || _s is not { } s || action == AiStore.Edit && (text == "" || text == r.A.Shown)) { if (r is not null) r.Editing = false; return; }
        try { await Task.Run(() => AiStore.For(s).Revise(r.A.Result.Id, action, text)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { AiStatus = Core.Loc.T("Not saved: {0}", e.Message); return; }
        await LoadAnalysesAsync();
    }

    /// <summary>Every part of the file's text without an up-to-date translation, translated with the text model into the language set.</summary>
    [RelayCommand]
    async Task TranslateText()
    {
        var ai = Settings.Current.Ai;
        if (_s is not { } s || _text is not { } t) return;
        if (!ai.Enabled) { AiStatus = Core.Loc.T("AI is off in AI settings."); return; }
        if (ai.ProviderOf(ai.Text) is not { } p || ai.Text.Model == "") { AiStatus = Core.Loc.T("Choose a text model in AI settings."); return; }
        var todo = Texts.Where(x => !x.HasTranslation || x.TranslationStale).ToList();
        if (todo.Count == 0 || !AiViewModel.Confirm(p.Provider, Core.Loc.T("The text of {0}", Title))) return;
        var shown = _shown;
        try
        {
            var store = AiStore.For(s);
            var client = await Task.Run(() => ai.Client(p, s, store)); // the case's names are read once, off the window's thread
            var n = 0;
            foreach (var part in todo)
            {
                AiStatus = Core.Loc.T("Translating {0} of {1}…", ++n, todo.Count);
                var prompt = AiText.TranslateText(part.Text, ai.TranslateTo);
                await Task.Run(async () =>
                {
                    var id = store.LogSend(p.Provider, ai.Text.Model, AiText.TextTranslation, prompt, client.Mask);
                    var output = await client.Chat(ai.Text.Model, "You translate text for a forensic examiner. Only the translation.", prompt, null, default,
                                                   await client.ContextOf(ai.Text.Model, default));
                    store.Save(p.Provider, ai.Text.Model, AiText.TextTranslation, AiText.PromptOf(prompt), AiText.PartScope(part.Part, part.Text), output, [t.Key], [], id);
                });
                if (shown != _shown) return;
            }
            AiStatus = "";
        }
        catch (Exception e) when (e is AiException or IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException
                                       or System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            AiStatus = Core.Loc.T("Translation stopped: {0}", e.Message);
        }
        if (shown != _shown) return;
        Texts.Clear();
        ShowTexts(s, t.Rel, t.Key);
        await LoadAnalysesAsync(ran: true);
    }
}
