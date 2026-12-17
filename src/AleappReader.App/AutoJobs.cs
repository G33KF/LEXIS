using System.IO;
using System.Security.Cryptography;
using AleappReader.App.ViewModels;
using AleappReader.Core;

namespace AleappReader.App;

/// <summary>
/// What runs by itself when a case opens, each only when chosen in Settings or in the processing window (Task 102): the
/// transcription of the audio not yet transcribed, by whisper.cpp on this machine, and the OCR, by Tesseract, of the
/// pictures and PDFs not yet read. Neither redoes what is there; both stop when the report closes.
/// </summary>
public static class AutoJobs
{
    static AiSettings Ai => Settings.Current.Ai;

    /// <summary>Why whisper.cpp cannot transcribe in the background, or null when it is set up with its model. Only
    /// whisper.cpp: another engine may be off this machine, and that is confirmed each time, never by itself.</summary>
    public static string? WhisperProblem()
    {
        if (!Ai.Enabled) return Core.Loc.T("AI is off in AI settings.");
        if (Ai.Transcription.Provider != AiSettings.WhisperName || Ai.ProviderOf(Ai.Transcription) is not { } p)
            return Core.Loc.T("Whisper (whisper.cpp) is not set up: AI settings › Engines › whisper.cpp › Set up.");
        if (!File.Exists(p.Address)) return Core.Loc.T("Whisper (whisper.cpp) is not configured: {0} is not there.", p.Address);
        var model = Ai.Transcription.Model.Trim();
        if (model == "") return Core.Loc.T("Whisper (whisper.cpp) has no model chosen in AI settings.");
        return File.Exists(model) || WhisperCpp.ModelFolders(p.Address).Any(d => File.Exists(Path.Combine(d, model))) ? null
            : Core.Loc.T("Model {0} not found beside whisper-cli.", model);
    }

    static Task _last = Task.CompletedTask, _lastCensus = Task.CompletedTask;
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CaseSession, Task<List<UnparsedStore>?>> Censuses = new();

    /// <summary>Queues what is chosen for a report just opened, after the reports opened before it (one whisper or
    /// Tesseract at a time), and the census of its stores when it has none, after the censuses of the reports opened before
    /// it (one full scan at a time). Called on the UI thread; the work runs in the background.</summary>
    public static void Start(MainViewModel main, CaseSession s)
    {
        var census = Census(_lastCensus, main, s);
        _lastCensus = census.ContinueWith(static _ => { }, TaskScheduler.Default); // the order only: the list is not kept alive
        Censuses.AddOrUpdate(s, census);
        _last = Run(_last, main, s);
        // the statistics over every record, worked out once and kept with the report: ready when their views open (a failure
        // is said by the view that shows them)
        foreach (var t in new Task[] { Statistics.Of(s), Statistics.UserEvents(s) })
            _ = t.ContinueWith(static x => _ = x.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>The census started when the report opened (its stores, null when none was made); null when none started.</summary>
    public static Task<List<UnparsedStore>?>? CensusOf(CaseSession s) => Censuses.TryGetValue(s, out var t) ? t : null;

    /// <summary>The census of a report opened without one of the current version (an older report, or one made before every
    /// store was listed with its coverage), when its extraction is reachable: what the modules do not read is known from the
    /// first evaluation, in AI analysis › Unparsed data analysis. A failure is said and logged, never a stop of the opening:
    /// the task never faults.</summary>
    static async Task<List<UnparsedStore>?> Census(Task before, MainViewModel main, CaseSession s)
    {
        await before;   // never faults either
        try
        {
            var ct = s.Closing;
            if (!await Task.Run(() => UnparsedStores.Saved(s) is not { Version: >= UnparsedStores.InventoryVersion } && s.Extraction is not null, ct)) return null;
            main.Status = Core.Loc.T("Census of the stores no module reads");
            var found = await Task.Run(() => UnparsedStores.Census(s, null, ct), ct);
            if (found is not null) main.Status = UnparsedStores.Summary(found);
            return found;
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return null; } // the report closed
        catch (Exception e) // nothing the examiner asked for now: said and logged, never a crash of the open case
        {
            main.Status = Core.Loc.T("Census of the stores no module reads not made: {0}", e.Message);
            ErrorLog.Write("Background census", s.RootDir, e);
            return null;
        }
    }

    static async Task Run(Task before, MainViewModel main, CaseSession s)
    {
        await before;
        try
        {
            if (Settings.Current.BackgroundTranscription && WhisperProblem() is null) await Transcribe(main, s);
            if (Settings.Current.Ocr.AutoOcr) await Ocr(main, s);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { } // the report closed
        catch (Exception e) // nothing the examiner asked for now: said and logged, never a crash of the open case
        {
            main.Status = Core.Loc.T("Background job stopped: {0}", e.Message);
            ErrorLog.Write("Background job", s.RootDir, e);
        }
    }

    static async Task Transcribe(MainViewModel main, CaseSession s)
    {
        var ct = s.Closing;
        var p = Ai.ProviderOf(Ai.Transcription)!;
        var model = Ai.Transcription.Model.Trim();
        var store = AiStore.For(s);
        var audio = await Task.Run(() =>
        {
            using var con = s.OpenDb();
            var all = new MediaResolver(s).All(con, int.MaxValue).Where(m => m.Kind == "audio" && m.Exists).ToList();
            // a file is transcribed once, whichever of its records the transcription cites (any engine, any model)
            var cited = store.Results("Transcription").SelectMany(r => r.Cited).ToHashSet(StringComparer.Ordinal);
            var done = all.Where(m => cited.Contains(AiText.Key("media", m.RefId))).Select(File).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return all.Where(m => !done.Contains(File(m))).DistinctBy(File, StringComparer.OrdinalIgnoreCase).ToList();
        }, ct);
        if (audio.Count == 0) return;
        var client = Ai.Client(p, s, store);
        var folders = SilkAudio.Folders(s);
        int n = 0, failed = 0;
        foreach (var m in audio)
        {
            ct.ThrowIfCancellationRequested();
            main.Status = Core.Loc.T("Background transcription: audio {0:N0} of {1:N0}…", ++n, audio.Count);
            using var busy = AiBusy.Mark(store.Path, [AiText.Key("media", m.RefId)]);
            try
            {
                var (bytes, name, silk) = await Task.Run(() => SilkAudio.ForTranscription(m, m.AudioFolders ?? folders), ct);
                var sendId = store.LogSend(p.Provider, model, "Transcription",
                    $"audio {name} ({bytes.Length:N0} bytes, sha256 {Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()})" +
                    (silk is null ? "" : $", decoded from SILK {m.Name} (sha256 {silk}) by {SilkAudio.Decoder}"));
                var (text, lang) = await client.Transcribe(model, name, bytes, ct);
                store.Save(p.Provider, model, "Transcription", "Speech to text", $"{m.Name} {AiText.Key("media", m.RefId)}",
                           (text == "" ? "(no speech recognised)" : text) + (lang is null ? "" : $"\n\nLanguage: {lang}"), [AiText.Key("media", m.RefId)], [], sendId);
                store.MarkDone($"transcribe|{p.Name}|{model}|{m.RefId}");
            }
            catch (Exception e) when (e is AiException or IOException or InvalidDataException or UnauthorizedAccessException)
            {
                failed++; // tried again at the next opening: nothing was saved for it
                ErrorLog.Write("Background transcription", $"{s.RootDir} · {m.Name}", e);
            }
        }
        main.Status = Core.Loc.T("Background transcription: {0:N0} audio file(s) transcribed", audio.Count - failed) +
                      (failed > 0 ? Core.Loc.T("; {0:N0} could not be (LEXIS-errors.log), tried again at the next opening", failed) : "") + ".";
        main.RefreshAiViews();

        static string File(MediaRef m) => m.ExtractionPath ?? m.FullPath ?? m.RefId;
    }

    static async Task Ocr(MainViewModel main, CaseSession s)
    {
        var ct = s.Closing;
        var maxBytes = Settings.Current.Ocr.MaxMegabytes * (1L << 20);
        var files = await Task.Run(() =>
        {
            if (s.Extraction is not { } x) return [];
            // read already by an OCR, whichever engine, and unchanged since (same size)
            var read = TextStore.For(s).Files(_ => true).Where(f => f.Method.Contains("OCR", StringComparison.Ordinal))
                .Select(f => (f.Path, f.Size)).ToHashSet();
            return x.Files().Where(f => f.Size <= maxBytes && !f.Path.Contains(ExtractionFiles.Inside) && !read.Contains(f)
                                        && (RawFiles.Category(f.Path, "") == RawFiles.Pictures || f.Path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)))
                .Select(f => (Key: f.Path, File: (Func<string?>)(() => ct.IsCancellationRequested ? null : x.CopyOut(f.Path)))).ToList();
        }, ct);
        ct.ThrowIfCancellationRequested();
        await OcrJobs.Run(main, s, files, OcrJobs.Engine.Tesseract);
    }
}
