namespace AleappReader.Core;

/// <summary>
/// Task 116: every readable store no result names, enriched with the AI in one run: a recipe from the structure and the facts
/// of every column, a check of it with the first 200 rows it reads, then the store read with it into the case, marked as the
/// AI's proposal until the examiner validates it (the tree, search, timeline and COE show it at once). The AI never writes a
/// value: LEXIS reads every one from the store. A run stopped or cancelled resumes where it was: a store with a recipe already
/// is not asked again (<see cref="Todo"/>), a validated or edited recipe of the same schema is read without asking.
/// </summary>
public static class UnparsedEnrich
{
    public enum Step { Ask, Apply, Skip }

    /// <summary>What a run does with a store: ask the AI when its schema has no recipe; read it with its recipe when that is
    /// not yet in the case (validated, edited, or a proposal a stopped run left); nothing for a rejected recipe, one already
    /// in the case, a store with no table to read, or one a module parsed (its deeper look is asked store by store).</summary>
    public static Step Todo(UnparsedStore st, IReadOnlyDictionary<string, string> statuses, IReadOnlySet<string> inCase)
    {
        if (!st.Readable || st.Fingerprint == "" || st.Coverage == UnparsedStores.Parsed) return Step.Skip;
        var status = statuses.GetValueOrDefault(st.Fingerprint, "");
        if (inCase.Contains(st.Path)) return Step.Skip;   // read already, here or by the computer the case comes from
        if (status == "") return Step.Ask;
        if (status == RecipeStore.Rejected) return Step.Skip;
        return status is RecipeStore.Validated or RecipeStore.Edited or RecipeStore.Proposal ? Step.Apply : Step.Skip;
    }

    /// <summary>The prompts to the text model, each logged before it leaves and its answer kept in the case's AI base; the
    /// recipes of the answers merged. One path for a single store (the view) and for the run.</summary>
    public static async Task<(Recipe? Recipe, List<string> Errors)> Ask(AiClient client, AiStore log, AiProvider provider, string model,
        int? context, string device, string kind, IEnumerable<string> prompts, CancellationToken ct, string? system = null)
    {
        var parts = new List<Recipe>();
        var errors = new List<string>();
        foreach (var prompt in prompts)
        {
            ct.ThrowIfCancellationRequested();
            var id = log.LogSend(provider, model, kind, prompt, client.Mask);
            var output = await client.Chat(model, system ?? AiText.StoreSystem, prompt, null, ct, context);
            log.Save(provider, model, kind, AiText.PromptOf(prompt), device, output, [], [], id);
            var (r, error) = Recipe.Parse(output);
            if (r is null) { errors.Add(error); log.Mark(id, AiStore.Unusable, error); } else parts.Add(r);
        }
        return (parts.Count == 0 ? null : Recipe.Merge(parts), errors);
    }

    /// <summary>What a run did with a store.</summary>
    public sealed record Outcome(UnparsedStore Store, Step Step, string Status, int Tables, long Rows, IReadOnlyList<string> Problems);

    /// <summary>One store: asked (recipe, then the check with its first rows) or read with its recipe, then kept in the case.</summary>
    public static async Task<Outcome> One(ExtractionFiles x, string aiDb, RecipeStore recipes, UnparsedStore st, Step step,
        AiClient client, AiStore log, AiProvider provider, string model, int? context, string language, CancellationToken ct)
    {
        using var opened = OpenedStore.Open(x, st.Path, st.Type)
            ?? throw new InvalidDataException(Loc.T("The store could not be read from the extraction."));
        var problems = new List<string>();
        Recipe? recipe = null;
        var status = "";
        if (step == Step.Apply)
        {
            var current = recipes.Current(st.Fingerprint);
            recipe = current is null ? null : Recipe.Parse(current.Json).Recipe?.Check(opened.Tables).Checked;
            status = current?.Status ?? "";
            // a proposal with no table to read (kept by the single-store view, or by a run before Task 123) is no recipe: asked again
            if (recipe is { Tables.Count: > 0 } || status != RecipeStore.Proposal) model = current?.Model ?? "";
            else step = Step.Ask;
        }
        if (step != Step.Apply)
        {
            var tables = opened.Tables.Where(t => t.Rows > 0).ToList();
            if (tables.Count == 0) return new(st, Step.Skip, "", 0, 0, [Loc.T("No table with rows.")]);
            var budget = AiText.CharsFor(context ?? 32_768);
            var (asked, errors) = await Ask(client, log, provider, model, context, st.Device, "Store recipe (enrich all)",
                AiText.StoreRecipePrompts(st, tables, t => AiText.TableBlock(t, opened.Facts(t), []), language, budget), ct);
            problems.AddRange(errors);
            if (asked is null) return new(st, step, "", 0, 0, problems);
            var (first, found) = asked.Check(opened.Tables);
            problems.AddRange(found);
            if (first.Tables.Count == 0)
            {
                // no table to read is no recipe: nothing kept, so the store counts as without a recipe and a later run asks again
                problems.Add(asked.Tables.Count > 0 ? Loc.T("None of the tables the AI proposed is in the store.")
                    : Loc.T("The AI proposed no table to read: {0}", asked.Notes == "" ? Loc.T("no reason given") : asked.Notes));
                return new(st, step, "", 0, 0, problems);
            }
            recipes.Add(st.Fingerprint, st.App, Path.GetFileName(st.Path), model, RecipeStore.Proposal, first);
            recipe = first;
            // the check with the rows the recipe reads: the AI sees what came out and confirms or corrects it
            var trial = first.Tables.Select(t => Recipe.Extract(opened, t, 200)).ToList();
            var (review, more) = await Ask(client, log, provider, model, context, st.Device, "Store recipe check (enrich all)",
                [AiText.StoreReviewPrompt(st, first, opened.Tables, trial, language, budget)], ct);
            problems.AddRange(more);
            if (review is not null)
            {
                var (second, again) = review.Check(opened.Tables);
                problems.AddRange(again);
                if (second.Tables.Count > 0)
                {
                    recipes.Add(st.Fingerprint, st.App, Path.GetFileName(st.Path), model, RecipeStore.Proposal, second);
                    recipe = second;
                }
            }
            status = RecipeStore.Proposal;
        }
        if (recipe is null || recipe.Tables.Count == 0) return new(st, step, status, 0, 0, problems);
        ct.ThrowIfCancellationRequested();
        // every row of every table, read with the recipe by LEXIS (the AI saw only the sample rows above)
        var kept = AiReadTables.Save(aiDb, st.Path, st.Device, st.App, status, recipe.ToJson(), model, recipe.Tables.Select(t => Recipe.Read(opened, t)));
        return new(st, step, status, kept.Count, kept.Sum(k => k.Rows), problems);
    }

    /// <summary>A join of an app: measured, and applied when its rate reached the threshold (its rows kept in the case).</summary>
    public sealed record JoinOutcome(RecipeJoin Join, JoinRate Rate, bool Applied, long Rows);

    /// <summary>The stores of an app whose tables are in the case, read with a recipe: the ones its joins can use.</summary>
    public static List<UnparsedStore> Joinable(string aiDb, IEnumerable<UnparsedStore> appStores)
    {
        var read = AiReadTables.Entries(aiDb).Where(e => !UnparsedJoins.IsJoin(e.Store)).Select(e => e.Store).ToHashSet(StringComparer.Ordinal);
        return [.. appStores.Where(s => read.Contains(s.Path)).OrderBy(s => s.Path, StringComparer.Ordinal)];
    }

    /// <summary>Spec task 4: the joins of one app's tables read into the case. Joins kept on this computer for the same
    /// schemas are used again (none when rejected); else the AI proposes them, kept as a proposal. LEXIS checks each one,
    /// measures it on every row, and keeps in the case the joined table of each join at or above the threshold, in place
    /// of the app's earlier joins. Nothing to join with fewer than two tables read.</summary>
    public static async Task<(List<JoinOutcome> Joins, List<string> Problems)> JoinApp(ExtractionFiles x, string aiDb, RecipeStore recipes,
        string app, IEnumerable<UnparsedStore> appStores, AiClient? client, AiStore? log, AiProvider? provider, string model, string language,
        double threshold, CancellationToken ct)
    {
        var problems = new List<string>();
        var stores = Joinable(aiDb, appStores);
        var entries = AiReadTables.Entries(aiDb).Where(e => stores.Any(s => s.Path == e.Store)).ToList();
        if (entries.Count < 2) return ([], problems);
        var read = entries.GroupBy(e => e.Store).ToDictionary(g => g.Key, g => Recipe.Parse(g.First().Recipe).Recipe, StringComparer.Ordinal);
        RecipeTable? Reads(string store, string table) => read.GetValueOrDefault(store)?.Tables.FirstOrDefault(t => t.Table == table);
        var opened = new List<(UnparsedStore Store, OpenedStore Opened)>();
        try
        {
            foreach (var st in stores)
                if (OpenedStore.Open(x, st.Path, st.Type) is { } o) opened.Add((st, o));
            var fp = UnparsedJoins.Fingerprint(stores);
            var current = recipes.Current(fp);
            if (current?.Status == RecipeStore.Rejected) return ([], problems);
            Recipe? joins;
            string status;
            if (current is not null) { joins = Recipe.Parse(current.Json).Recipe; status = current.Status; model = current.Model; }
            else
            {
                if (client is null || log is null) return ([], problems);
                var context = await client.ContextOf(model, ct);
                var (asked, errors) = await Ask(client, log, provider!, model, context, app, "App joins",
                    [AiText.JoinPrompt(app, opened, Reads, language, AiText.CharsFor(context ?? 32_768))], ct);
                problems.AddRange(errors);
                joins = asked;
                status = RecipeStore.Proposal;
                if (asked is not null) recipes.Add(fp, app, Loc.T("Joins"), model, status, new Recipe([], asked.Notes, Joins: asked.Joins ?? []));
            }
            var outcomes = new List<JoinOutcome>();
            var readings = new List<TableReading>();
            var applied = new List<CheckedJoin>();
            foreach (var j in UnparsedJoins.Check(joins?.Joins ?? [], opened, Reads, problems))
            {
                ct.ThrowIfCancellationRequested();
                var rate = UnparsedJoins.Measure(j);
                var ok = rate.Values > 0 && rate.Rate >= threshold;
                outcomes.Add(new(j.Join, rate, ok, 0));
                if (ok) { readings.Add(UnparsedJoins.Apply(j, Reads(j.From.Store.Path, j.From.Table.Name)!)); applied.Add(j); }
            }
            AiReadTables.Remove(aiDb, UnparsedJoins.StoreOf(app));
            if (readings.Count > 0)
            {
                var kept = AiReadTables.Save(aiDb, UnparsedJoins.StoreOf(app), string.Join("; ", applied.Select(j => j.From.Store.Device).Distinct()), app, status,
                    new Recipe([], Joins: [.. applied.Select(j => j.Join)]).ToJson(), model, readings);
                var k = 0;
                for (var i = 0; i < outcomes.Count; i++)
                    if (outcomes[i].Applied) outcomes[i] = outcomes[i] with { Rows = kept[k++].Rows };
            }
            return (outcomes, problems);
        }
        finally { foreach (var (_, o) in opened) o.Dispose(); }
    }

    /// <summary>An app of the census (Task 101): its stores, how many can be read, their rows and types, how many no module reads.</summary>
    public sealed record AppStores(string App, IReadOnlyList<UnparsedStore> Stores)
    {
        /// <summary>The view's Show all: the stores read by a module without records are listed, counted and analyzed too.</summary>
        public bool All { get; set; }
        /// <summary>A store the list shows, the counts count and an analysis reads: no module reads it, or (with
        /// <paramref name="all"/>) one read it and gave no records.</summary>
        public static bool Listed(UnparsedStore s, bool all) => s.NotRead || all && s.Coverage == UnparsedStores.ReadEmpty;
        IEnumerable<UnparsedStore> Unparsed => Stores.Where(s => Listed(s, All));
        public int Count => Unparsed.Count();
        public int Readable => Unparsed.Count(s => s.Readable);
        public int Databases => Unparsed.Count(s => s.Readable && s.Type == UnparsedStores.Sqlite);
        public long Rows => Unparsed.Sum(s => s.Rows);
        public int NotRead => Stores.Count(s => s.NotRead);
        public IReadOnlyList<string> Types => [.. Stores.Select(s => s.Type).Distinct().Order(StringComparer.Ordinal)];

        /// <summary>The stores an analysis of the app reads: every store of its data <see cref="Listed"/> (databases,
        /// preferences, property lists, JSON and XML).</summary>
        public IEnumerable<UnparsedStore> Scope => Unparsed;
    }

    /// <summary>The apps of the census by name, the stores of no app last.</summary>
    public static List<AppStores> Apps(IEnumerable<UnparsedStore> stores) =>
        [.. stores.GroupBy(s => s.App, StringComparer.OrdinalIgnoreCase).Select(g => new AppStores(g.Key, [.. g]))
                  .OrderBy(a => a.App == "").ThenBy(a => a.App, StringComparer.OrdinalIgnoreCase)];

    /// <summary>Task 138: the stores of the census an analysis of an app with no artifact of its own reads: its readable
    /// stores no module reads or read without records (the package as the census names it, case ignored).</summary>
    public static List<UnparsedStore> StoresOf(IEnumerable<UnparsedStore> census, string app) =>
        [.. census.Where(s => s.Readable && string.Equals(s.App, app, StringComparison.OrdinalIgnoreCase) && AppStores.Listed(s, true))];

    /// <summary>The stores a run goes through, app by app, with what it does with each; the skipped left out.</summary>
    public static List<(UnparsedStore Store, Step Step)> Plan(IEnumerable<UnparsedStore> stores, IReadOnlyDictionary<string, string> statuses,
        IReadOnlySet<string> inCase) =>
        [.. stores.Select(st => (st, Todo(st, statuses, inCase))).Where(p => p.Item2 != Step.Skip)
                  .OrderBy(p => p.st.App, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.st.Path, StringComparer.Ordinal)];

    /// <summary>The whole run: each store in turn, a failure noted and the run going on; cancelled, it stops (run it again to resume).</summary>
    public static async Task<List<Outcome>> Run(ExtractionFiles x, string aiDb, RecipeStore recipes, IReadOnlyList<(UnparsedStore Store, Step Step)> plan,
        AiClient client, AiStore log, AiProvider provider, string model, string language, IProgress<(int Done, Outcome? Last)>? progress,
        CancellationToken ct)
    {
        var context = await client.ContextOf(model, ct);
        var done = new List<Outcome>();
        foreach (var (st, step) in plan)
        {
            ct.ThrowIfCancellationRequested();
            Outcome o;
            try { o = await One(x, aiDb, recipes, st, step, client, log, provider, model, context, language, ct); }
            catch (Exception e) when (!ct.IsCancellationRequested && e is AiException or IOException or UnauthorizedAccessException
                                          or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException
                                          or System.Net.Http.HttpRequestException or TaskCanceledException)
            {
                o = new(st, step, "", 0, 0, [e.Message]);
            }
            done.Add(o);
            progress?.Report((done.Count, o));
        }
        return done;
    }
}
