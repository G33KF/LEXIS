using System.Text.Json.Nodes;

namespace AleappReader.Core.Tests;

public sealed class AiTests : IDisposable
{
    readonly SyntheticCase _c = new();
    readonly string _db = Path.Combine(Path.GetTempPath(), "AleappReaderTests", Guid.NewGuid().ToString("N") + "-ai.db");
    public void Dispose() { _c.Dispose(); try { File.Delete(_db); } catch (IOException) { } }

    [Fact]
    public void Task115_the_exploration_passes_the_chosen_model_only_when_one_is_chosen()
    {
        Assert.Empty(ClaudeCli.RunModel(null));
        Assert.Empty(ClaudeCli.RunModel("  "));
        Assert.Equal(["--model", "sonnet"], ClaudeCli.RunModel(" sonnet "));
    }

    [Theory]
    [InlineData("http://localhost:11434", "local")]
    [InlineData("http://127.0.0.1:1234/v1", "local")]
    [InlineData("http://[::1]:1234/v1", "local")]
    [InlineData("http://192.168.1.20:11434", "LAN")]
    [InlineData("http://10.0.0.5:1234/v1", "LAN")]
    [InlineData("http://172.20.0.5:1234/v1", "LAN")]
    [InlineData("http://gpu-box:11434", "LAN")]
    [InlineData("http://172.32.0.5:1234/v1", "remote")]
    [InlineData("https://api.openai.com/v1", "remote")]
    [InlineData("not a url", "remote")]
    public void Provider_location_is_judged_from_the_address(string address, string where) =>
        Assert.Equal(where, new AiProvider("x", AiKind.OpenAi, address).Where);

    [Theory] // from Alessio Ferrara's fork (github.com/Medvjed80/LEXIS)
    [InlineData("http://localhost:11434", false)]
    [InlineData("http://192.168.1.20:11434", false)]
    [InlineData("http://gpu-box:11434", false)]
    [InlineData("https://api.openai.com/v1", false)]
    [InlineData("http://api.example.com/v1", true)]
    [InlineData("http://172.32.0.5:1234/v1", true)]
    public void AiProvider_plain_http_is_refused_only_outside_the_network(string address, bool refused) =>
        Assert.Equal(refused, AiProvider.IsPlainHttpOutside(address));

    /// <summary>Live check against a local model server, only when LEXIS_AI_URL and LEXIS_AI_MODEL are set
    /// (e.g. http://localhost:1235/v1 and google/gemma-4-e2b); synthetic records only.</summary>
    [Fact]
    public async Task Live_local_model_summarises_and_reviews_with_citations()
    {
        if (Environment.GetEnvironmentVariable("LEXIS_AI_URL") is not { Length: > 0 } url ||
            Environment.GetEnvironmentVariable("LEXIS_AI_MODEL") is not { Length: > 0 } model) return;
        using var s = CaseSession.Open(_c.Report);
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var client = new AiClient(new AiProvider("live", AiKind.OpenAi, url), null);
        Assert.Contains(await client.Models(), m => m.Id == model);
        var (text, keys, _) = AiText.Records(s, [new AiSelection(chat)]);

        var sys = AiText.SystemIn("Italian");
        // Two records a step: the second step carries the summary of the first two with the next two.
        var context = await client.ContextOf(model);
        var listed = (await client.Models()).Single(m => m.Id == model);
        Assert.True(context is >= 4096, $"context {context}");
        Assert.Equal(listed.Context ?? 4096, context); // the list and the fresh query agree
        var x = await AiSteps.Run(s, client, model, sys, [new AiSelection(chat)], t => AiText.Summarize(t, "Italian"), rolling: true, max: 2, context, (_, _) => 0);
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "lexis-live-ai.txt"),
            $"SUMMARY ({x.Steps} steps, context {context}, uncited {x.Uncited})\n{x.Output}\nknown {string.Join(" ", x.Known)} | unknown {string.Join(" ", x.Unknown)}\n");
        Assert.Equal(2, x.Steps);
        Assert.Equal(4, x.Sent.Count);
        Assert.True(x.Known.Count >= 3, $"cited {x.Known.Count} of 4");
        Assert.Equal(0, x.Uncited);

        var none = await client.Chat(model, sys, AiText.Ask("Which bank account received money?", text, "Italian"), null);
        // Not asserted: whether a model admits the records do not answer is the model's quality, recorded for the examiner.
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "lexis-live-ai.txt"),
            $"UNANSWERABLE (expected \"Not in the records\": {none.Contains("Not in the records")})\n{none}\n");

        var theme = await client.Chat(model, sys, AiText.Theme("Remote code execution", "- spreadsheet formulas that run commands", text, "Italian"), null);
        var hits = AiText.ParseTheme(theme, keys);
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "lexis-live-ai.txt"),
            $"THEME\n{theme}\nhits {string.Join(" ", hits.Select(h => h.Cite + (h.Known ? "" : "?")))}\n");
        Assert.Contains(hits, h => h.Cite == "[get_chat#2]" && h.Known);
    }

    [Fact]
    public void Every_line_of_an_answer_must_cite_a_record_sent()
    {
        var sent = new HashSet<string> { "[get_chat#1]", "[get_chat#2]" };
        const string answer = "- 10:00 A greets B [get_chat#1]\n- B plans to meet at noon\n- see get_chat#2\n\nPeople:\n- A [get_chat#9]\nNot in the records.\n---";
        Assert.Equal(["- B plans to meet at noon", "- A [get_chat#9]"], AiText.Uncited(answer, sent));
        var marked = AiText.MarkUncited(answer, sent).Split('\n');
        Assert.Equal("⚠ NO SOURCE · - B plans to meet at noon", marked[1]);
        Assert.Equal("People:", marked[4]);
        Assert.Contains("These lines of your answer have no record key:\n- B plans", AiText.CiteAgain("Q", answer, AiText.Uncited(answer, sent)));
        Assert.Equal(["[get_chat#2]", "[get_chat#1]"], AiText.Check("B (acc1) [get_chat#2, get_chat#1]; [C# code]", sent).Known);
        Assert.Empty(AiText.Uncited("* B [get_chat#2; get_chat#1]", sent));
    }

    [Fact]
    public void Translations_are_read_back_by_record_the_newest_first_and_only_for_records_sent()
    {
        AiResult R(long id, string output, params string[] cited) =>
            new(id, DateTimeOffset.UnixEpoch, "Translation", "LM Studio", "local", "m", "", "", output, cited, []);
        var t = AiText.Translations([
            R(2, "[get_chat#1] Hello again\n⚠ NO SOURCE · [get_chat#2] free text\n[get_chat#9] not sent", "[get_chat#1]"),
            R(1, "[get_chat#1] Hello\n- [get_chat#2]: See you at noon", "[get_chat#1]", "[get_chat#2]"),
        ]);
        Assert.Equal("Hello again", t["[get_chat#1]"]);
        Assert.Equal("See you at noon", t["[get_chat#2]"]);
        Assert.False(t.ContainsKey("[get_chat#9]"));
        Assert.Contains("exactly as written", AiText.Describe("Italiano"));
    }

    [Fact]
    public void Complete_analysis_cites_media_analyses_given_in_the_prompt()
    {
        var p = AiText.Analyze("who paid?", "{\"key\":\"[chat#1]\"}", "English", media: "[media#a1] (Transcription) pay me");
        Assert.Contains("Objective of the examiner: who paid?", p);
        Assert.Contains("MEDIA ANALYSES", p);
        var sent = new HashSet<string> { "[chat#1]", "[media#a1]" };
        Assert.Empty(AiText.Uncited("Answer:\nAnna paid [chat#1]\n- the voice note asks for it [media#a1]", sent));
        Assert.Equal(["[chat#1]", "[media#a1]"], AiText.Check("x [chat#1] y [media#a1]", sent).Known);
    }

    [Fact]
    public void Notes_of_one_item_are_the_latest_of_each_kind_and_only_its_own()
    {
        AiResult R(long id, string kind, string output, params string[] cited) =>
            new(id, DateTimeOffset.UnixEpoch, kind, "LM Studio", "local", "m", "", "", output, cited, []);
        var notes = AiText.Notes([
            R(4, "Image description item", "[media#7] a.jpg\nDescription: a receipt\nText: TOTAL 5\nTranslation: NONE", "[media#7]"),
            R(3, "Explanation", "[get_chat#1] What it is: a message\n[get_chat#1] flag: read\n[get_chat#2] other record", "[get_chat#1]", "[get_chat#2]"),
            R(2, "Translation", "[get_chat#1] Hello", "[get_chat#1]"),
            R(1, "Translation", "[get_chat#1] older", "[get_chat#1]"),
            R(0, "Summary", "all of it [get_chat#1]", "[get_chat#1]"),
        ], "[get_chat#1]");
        Assert.Equal([("Explanation", "What it is: a message\nflag: read"), ("Translation", "Hello")], notes.Select(n => (n.Name, n.Text)));
        var image = AiText.Notes([R(4, "Image description item", "[media#7] a.jpg\nDescription: a receipt\nText: TOTAL 5\nTranslation: NONE", "[media#7]")], "[media#7]");
        Assert.Equal([("Description", "a receipt"), ("Text in the image (OCR)", "TOTAL 5")], image.Select(n => (n.Name, n.Text)));
    }

    [Fact]
    public void Claude_cli_is_always_remote() =>
        Assert.Equal("remote", new AiProvider("Claude", AiKind.ClaudeCli, "http://localhost").Where);

    [Fact]
    public void Records_carry_their_citation_keys_and_citations_are_checked_against_them()
    {
        using var s = CaseSession.Open(_c.Report);
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var (text, keys, omitted) = AiText.Records(s, [new AiSelection(chat, [1L, 3L])]);
        Assert.Equal(0, omitted);
        Assert.Equal(["[get_chat#1]", "[get_chat#3]"], keys.Order());
        // JSON Lines: each line a JSON object with its key and its fields by name
        var first = JsonNode.Parse(text.Split('\n')[0])!;
        Assert.Equal(("[get_chat#1]", "Chat Messages"), ((string?)first["key"], (string?)first["artifact"]));
        Assert.Contains("photo pair", (string?)JsonNode.Parse(text.Split('\n')[1])!["Body"]);

        // text in any script goes as written, not as \u escapes; the answer's language is said before and after the records
        var p = AiText.Summarize("""{"key":"[get_chat#1]","Body":"明天见"}""", "Italian");
        Assert.Contains("明天见", p);
        Assert.EndsWith("then answer in Italian. Headings and labels too are written in Italian, never left in the language of this " +
            "request. Words quoted from a record stay as written there.", p);
        Assert.Contains("ANSWER SO FAR", AiText.Continue(p, "- x [get_chat#1]", "{}"));
        Assert.EndsWith("Words quoted from a record stay as written there.", AiText.Continue(p, "- x [get_chat#1]", "{}"));
        Assert.DoesNotContain("明天见", AiText.PromptOf(p));
        Assert.Contains("match by meaning", AiText.Theme("Drugs", "- prices", "{}", "Italian"));
        // a COE heading left in English is written in the answer language; a heading inside a sentence, or another language, stays
        Assert.Equal("Risposta:\n- x\n**Risultati chiave:**\n## Lacune e limiti:\n- the Evidence: x",
            AiText.CoeHeadingsIn("Answer:\n- x\n**Key findings:**\n## Gaps and limits:\n- the Evidence: x", "Italiano"));
        Assert.Equal("Constats clés:", AiText.CoeHeadingsIn("Key findings:", "French"));
        Assert.Equal("Answer:", AiText.CoeHeadingsIn("Answer:", "Spanish"));
        // every heading CoeReview asks for (qwen3.5-4b left Steps and Lanes in English, 2026-11-30); a lane's own point stays
        Assert.Equal("Passaggi:\n- S1: x\nCorsie:\n- Device: x", AiText.CoeHeadingsIn("Steps:\n- S1: x\nLanes:\n- Device: x", "Italian"));

        var (known, unknown) = AiText.Check("A greets B [get_chat#1]; then [get_chat#2] and [get_chat#1] again.", keys);
        Assert.Equal(["[get_chat#1]"], known);
        Assert.Equal(["[get_chat#2]"], unknown); // not sent: invented
    }

    [Fact]
    public void A_record_carries_what_the_ai_read_in_its_attachments_and_the_summary_asks_for_them()
    {
        using var s = CaseSession.Open(_c.Report);
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var (text, _, _) = AiText.Records(s, [new AiSelection(chat, [1L, 3L])], notes: new Dictionary<string, string> { ["[get_chat#3]"] = "(Image description) a red car" });
        var lines = text.Split('\n');
        Assert.Null(JsonNode.Parse(lines[0])![AiText.AttachmentField]);
        Assert.Equal("(Image description) a red car", (string?)JsonNode.Parse(lines[1])![AiText.AttachmentField]);
        var p = AiText.Summarize(text, "English");
        Assert.Contains("Media:", p);
        Assert.Contains(AiText.AttachmentField, p);
        Assert.DoesNotContain("keep every point", AiText.Continue(p, "- x [get_chat#1]", "{}"));
    }

    [Fact]
    public void A_chat_summary_says_which_chat_it_is_about()
    {
        var c = new ConversationItem { Key = "123@g.us", Label = "Family", Account = "+391110000001", AccountName = "Owner A" };
        c.Messages.AddRange([
            new MessageItem { RowId = 1, Raw = [], IsSent = true, Time = "2025-03-01 10:00" },
            new MessageItem { RowId = 2, Raw = [], Sender = "Anna", SenderId = "+392220000002", Time = "2025-03-02 11:00" },
            new MessageItem { RowId = 3, Raw = [], Sender = "Anna", SenderId = "+392220000002", Time = "2025-03-05 09:00" }]);
        var a = new ArtifactInfo { Name = "WhatsApp - Messages", TableName = "wa", Category = "WhatsApp", Columns = [] };
        var head = AiText.ChatHeader(c, a, c.Messages[1..]);
        Assert.Contains("Chat: Family · Group · ID 123@g.us", head);
        Assert.Contains("App: WhatsApp - Messages (WhatsApp)", head);
        Assert.Contains("Device account (the user's side): Owner A (+391110000001)", head);
        Assert.Contains("- Anna (+392220000002): 2 messages", head);
        Assert.Contains("Messages summarised: 2 of 3 (0 sent, 2 received), 2025-03-02 11:00 → 2025-03-05 09:00", head);
        var p = AiText.Summarize("{}", "English", head);
        Assert.Contains("Chat: Family", AiText.PromptOf(p)); // carried to every step of a long chat
    }

    [Fact]
    public void Records_beyond_the_budget_are_counted_not_sent()
    {
        using var s = CaseSession.Open(_c.Report);
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var (_, keys, omitted) = AiText.Records(s, [new AiSelection(chat, [1L, 2L, 3L, 4L])], budget: 150);
        Assert.Equal(4, keys.Count + omitted);
        Assert.True(omitted > 0);
        var (_, all, rest) = AiText.Records(s, [new AiSelection(chat), new AiSelection(chat, [1L, 2L])], budget: 150);
        Assert.Equal(6, all.Count + rest); // the whole table counted, and the second selection past the budget too
    }

    [Fact]
    public void Selection_without_ids_follows_the_view_filter()
    {
        using var s = CaseSession.Open(_c.Report);
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        Assert.Equal([1L, 2L, 3L, 4L], AiText.RowIds(s, new AiSelection(chat)));
        Assert.Equal([4L], AiText.RowIds(s, new AiSelection(chat, Filter: "June")));
        var (_, keys, _) = AiText.Records(s, [new AiSelection(chat, Filter: "June")]);
        Assert.Equal(["[get_chat#4]"], keys);
    }

    [Fact]
    public void Theme_reply_lines_become_hits_marked_known_or_not()
    {
        var sent = new HashSet<string> { "[get_chat#1]", "[get_chat#2]" };
        var hits = AiText.ParseTheme("- [get_chat#2] — price talk: \"50 a piece\"\nNONE of the others\n[get_chat#9]: made up\ntext [get_chat#1] mid-line", sent);
        Assert.Equal(2, hits.Count);
        Assert.Equal(("[get_chat#2]", "price talk: \"50 a piece\"", true), (hits[0].Cite, hits[0].Reason, hits[0].Known));
        Assert.False(hits[1].Known);
        // brackets dropped (as gemma-4-e2b does): counted when it is a key sent, plain text otherwise
        var bare = AiText.ParseTheme("get_chat#1, greeting\nother#5 not a record\nC# code", sent);
        Assert.Equal(("[get_chat#1]", "greeting", true), (bare.Single().Cite, bare.Single().Reason, bare.Single().Known));
        Assert.Equal(["[get_chat#2]"], AiText.Check("as get_chat#2 says; see issue#7", sent).Known);
    }

    [Fact]
    public void Task181_a_saved_answer_is_found_by_scope_kind_model_and_input_and_the_estimate_comes_from_the_answered_sends()
    {
        var store = new AiStore(_db);
        var p = new AiProvider("lm", AiKind.OpenAi, "http://localhost:1/v1");
        var sha = AiStore.InputSha("COE review", "Quick", "", "events");
        Assert.NotEqual(sha, AiStore.InputSha("COE review", "Thorough", "", "events"));
        Assert.Null(store.SecondsPerChar("gemma"));
        var send = store.LogSend(p, "gemma", "COE review", "events");
        store.Mark(send, AiStore.Answered, "");
        var saved = store.Save(p, "gemma", "COE review", "task", "coe:1/A", "- x [chat#1]", ["[chat#1]"], [], send, inputSha: sha);
        store.Save(p, "gemma", "COE review", "task", "coe:1/A", "older, other input", [], [], send);
        Assert.Equal(saved.Id, store.SavedAnswer("coe:1/A", "COE review", "gemma", sha)?.Id);
        Assert.Null(store.SavedAnswer("coe:1/A", "COE review", "qwen", sha));        // another model: asked again
        Assert.Null(store.SavedAnswer("coe:2/A", "COE review", "gemma", sha));       // another COE
        Assert.Null(store.SavedAnswer("coe:1/A", "COE description", "gemma", sha));  // another job
        Assert.True(store.SecondsPerChar("gemma") >= 0);
        Assert.Null(store.SecondsPerChar("qwen"));
    }

    [Fact]
    public void Store_keeps_sends_results_and_resume_marks()
    {
        var store = new AiStore(_db);
        var p = new AiProvider("LM Studio", AiKind.OpenAi, "http://localhost:1234/v1");
        Assert.Empty(store.Results());
        var send = store.LogSend(p, "qwen", "Summarize", "[get_chat#1] …");
        var r = store.Save(p, "qwen", "Summary", "Summarise", "2 records of Chat Messages", "Hi [get_chat#1]", ["[get_chat#1]"], [], send);
        Assert.Equal("local", store.Sends().Single().Where);
        var back = store.Results().Single();
        Assert.Equal((r.Id, "qwen", "Summary", "local"), (back.Id, back.Model, back.Kind, back.Where));
        Assert.Equal(["[get_chat#1]"], back.Cited);
        Assert.StartsWith("AI-generated · qwen · LM Studio (local)", back.Label);
        Assert.False(store.IsDone("theme|x|1"));
        store.MarkDone("theme|x|1");
        Assert.True(store.IsDone("theme|x|1"));
    }

    [Fact]
    public void Image_categories_come_from_the_newest_classification_not_excluded_and_on_the_list()
    {
        var store = new AiStore(_db);
        var p = new AiProvider("LM Studio", AiKind.OpenAi, "http://localhost:1234/v1");
        long Item(int n, string output) =>
            store.Save(p, "gemma", "Image classification item", "classify", $"vision|x|{n}", $"[media#{n}] {output}", [$"[media#{n}]"], [], 0).Id;
        Item(1, "a.jpg: weapons; 0.9; a gun");
        Item(1, "a.jpg: Cash or payment cards; 0.8; notes");   // newer: replaces the older answer
        Item(2, "b: c.jpg: **Drugs**; 0.7; powder");           // a name holding ": ", the model's bold
        Item(3, "d.jpg: people; 0.9; two persons");
        Item(3, "d.jpg: a cat; 0.9; a cat");                   // newer, off the list: no category, the older one not used
        Item(4, "e.jpg: vehicles; 0.6; a car");
        store.Revise(Item(4, "e.jpg: weapons; 0.5; unsure"), AiStore.Exclude); // excluded by the examiner
        store.Revise(Item(5, "f.jpg: other; 0.4; ?"), AiStore.Edit, "[media#5] f.jpg: documents; 1; read by the examiner");
        var c = store.ImageCategories("weapons, drugs, cash or payment cards, vehicles, people, documents, other");
        Assert.Equal(new Dictionary<string, string>
        {
            ["[media#1]"] = "cash or payment cards", ["[media#2]"] = "drugs", ["[media#4]"] = "vehicles", ["[media#5]"] = "documents",
        }, c);
        Assert.Equal(["weapons", "drugs"], AiText.CategoryList(" weapons ,drugs,, Weapons"));
    }

    [Fact]
    public async Task Mcp_server_answers_the_protocol_and_logs_every_tool_answer()
    {
        using var s = CaseSession.Open(_c.Report);
        var store = new AiStore(_db);
        var mcp = new McpServer(s, store, "run1");
        var input = string.Join("\n",
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"search","arguments":{"query":"June"}}}""",
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"read_record","arguments":{"table":"get_chat","row":2}}}""",
            """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"read_record","arguments":{"table":"nope","row":1}}}""",
            """{"jsonrpc":"2.0","id":6,"method":"bogus"}""",
            "not json",
            """[1,2]""",
            """{"jsonrpc":"2.0","id":7,"method":42}""",
            """{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":{"x":1}}}""");
        var output = new StringWriter();
        await mcp.Run(new StringReader(input), output);
        var replies = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonNode.Parse(l)!).ToList();

        Assert.Equal(10, replies.Count); // the notification gets none; malformed messages get an error, the server goes on
        Assert.Equal(-32700, (int)replies[7]["error"]!["code"]!);
        Assert.Equal(-32601, (int)replies[8]["error"]!["code"]!);
        Assert.Equal(-32603, (int)replies[9]["error"]!["code"]!);
        Assert.Equal(2, store.Sends().Count(x => x.Purpose.StartsWith(McpServer.Purpose("run1")))); // the error answer is not "read"
        Assert.Equal("lexis", (string?)replies[0]["result"]!["serverInfo"]!["name"]);
        Assert.Contains("search", replies[1]["result"]!["tools"]!.AsArray().Select(t => (string?)t!["name"]));
        Assert.Contains("""{"key":"[get_chat#4]","artifact":"Chat Messages",""", (string?)replies[2]["result"]!["content"]![0]!["text"]);
        Assert.Contains("Body: =cmd|calc", (string?)replies[3]["result"]!["content"]![0]!["text"]); // read_record: one field a line
        Assert.True((bool)replies[4]["result"]!["isError"]!);
        Assert.Equal(-32601, (int)replies[5]["error"]!["code"]!);
        Assert.Equal(-32700, (int)replies[6]["error"]!["code"]!);
        Assert.Equal(3, store.Sends().Count); // three tool answers left the machine
        Assert.All(store.Sends(), x => Assert.Equal("remote", x.Where));
    }

    [Fact]
    public void Mcp_lists_the_chats_of_a_chat_artifact_and_reads_one_in_order()
    {
        using var s = CaseSession.Open(_c.Report);
        var mcp = new McpServer(s, new AiStore(_db), "run1");
        string Call(string name, string args) => (string)mcp.Handle("tools/call", JsonNode.Parse($$"""{"name":"{{name}}","arguments":{{args}}}"""))["content"]![0]!["text"]!;

        var chats = Call("list_chats", """{"table":"get_chat"}""");
        Assert.Contains("\n1 · ", "\n" + chats);
        Assert.Matches(@"· (Private|Group) · .*\d+ messages", chats);
        var chat = Call("read_chat", """{"table":"get_chat","chat":"1","limit":2}""");
        Assert.StartsWith("# ", chat);
        Assert.Contains("[get_chat#", chat);
        Assert.Equal(3, chat.Split('\n').Length); // header and two messages
        Assert.Contains("No chat zz", Call("read_chat", """{"table":"get_chat","chat":"zz"}"""));
        Assert.Contains("not a chat artifact", Call("list_chats", $$"""{"table":"{{s.Manifest.Artifacts.First(a => a.Conversation is null).TableName}}"}"""));
    }

    [Fact]
    public void Task167_mcp_reads_what_the_case_holds_beyond_the_report_tables()
    {
        using var s = CaseSession.Open(_c.Report);
        var store = new AiStore(_db);
        var p = new AiProvider("LM Studio", AiKind.OpenAi, "http://localhost:1234/v1");
        var t = store.Save(p, "whisper", "Transcription", "transcribe", "voice.opus", "meet at the harbour", [], [], 0);
        store.Save(p, "gemma", "Image description item", "describe", "vision|x|1", "[media#1] a red car", ["[media#1]"], [], 0);
        TextStore.For(s).Save(new TextFile("private/var/mobile/notes.pdf", 10, "00", "Documents", "pdf", TextStore.HasText, 1, "PdfPig"),
                              [("page 1", "the harbour at noon")]);
        s.Tags.Set("get_chat", 2, "Evidence", "check this");
        var mcp = new McpServer(s, store, "run1");
        string Call(string name, string args) => (string)mcp.Handle("tools/call", JsonNode.Parse($$"""{"name":"{{name}}","arguments":{{args}}}"""))["content"]![0]!["text"]!;

        var found = Call("search", """{"query":"harbour"}""");
        Assert.Contains("private/var/mobile/notes.pdf · page 1 · ", found);
        Assert.Contains($"[ai#{t.Id}] Transcription · ", found);
        Assert.Equal("# private/var/mobile/notes.pdf\n[page 1 · PdfPig] the harbour at noon", Call("read_text", """{"file":"private/var/mobile/notes.pdf"}"""));
        Assert.EndsWith("\nmeet at the harbour", Call("read_text", $$"""{"ai":{{t.Id}}}"""));
        var list = Call("list_ai_results", "{}");
        Assert.Contains($"[ai#{t.Id}] Transcription", list);
        Assert.Contains("Image description item: 1 results", list);
        Assert.Contains("a red car", Call("read_text", $$"""{"ai":{{store.Results("Image description item").Single().Id}}}"""));
        Assert.Contains("[get_chat#2] Evidence · note: check this", Call("list_tags", "{}"));
        Assert.StartsWith("artifacts: ", Call("case_info", "{}"));
        Assert.Contains("No text read for", Call("read_text", """{"file":"nope"}"""));
        Assert.Equal(McpServer.Names.Order(), ClaudeCli.AllowedTools.Select(x => x["mcp__lexis__".Length..]).Order());
    }

    [Fact]
    public async Task Mcp_for_another_program_shows_a_table_structure_and_logs_as_that_client()
    {
        using var s = CaseSession.Open(_c.Report);
        var store = new AiStore(_db);
        var run = McpServer.ExternalRun + "1";
        var output = new StringWriter();
        await new McpServer(s, store, run).Run(new StringReader(
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"describe_table","arguments":{"table":"get_chat"}}}"""), output);
        var text = (string?)JsonNode.Parse(output.ToString())!["result"]!["content"]![0]!["text"];
        Assert.StartsWith("get_chat · Chat Messages", text);
        Assert.Contains("columns:\n- ", text);
        Assert.Contains("\nchat: thread by ", text);
        Assert.DoesNotContain("=cmd|calc", text); // structure only, no record
        var send = Assert.Single(store.Sends());
        Assert.Equal(("MCP client (other program)", "remote"), (send.Provider, send.Where)); // its model may be anywhere
        Assert.StartsWith(McpServer.Purpose(run), send.Purpose);

        var cfg = JsonNode.Parse(McpServer.Config("lexis.exe", ["--mcp", "m", "--run", run], true))!;
        Assert.Equal("lexis.exe", (string?)cfg["mcpServers"]!["lexis"]!["command"]);
        Assert.Equal(run, (string?)cfg["mcpServers"]!["lexis"]!["args"]![3]);
    }

    [Fact]
    public async Task Mcp_inside_lexis_answers_on_loopback_with_the_token_and_through_the_bridge()
    {
        using var s = CaseSession.Open(_c.Report);
        var store = new AiStore(_db);
        McpServer? current = null;
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var server = new McpHttpServer(() => current, port, "t0ken");
        using var http = new HttpClient();
        const string call = """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"list_artifacts","arguments":{}}}""";
        StringContent Body(string b) => new(b, System.Text.Encoding.UTF8, "application/json");

        // no case open: the server starts and says so
        var idle = JsonNode.Parse(await (await http.PostAsync(server.Url, Body(call))).Content.ReadAsStringAsync())!;
        Assert.Equal(McpServer.NoCase, (string?)idle["result"]!["content"]![0]!["text"]);
        Assert.True((bool)idle["result"]!["isError"]!);

        current = new McpServer(s, store, McpServer.ExternalRun + "h");
        var ok = JsonNode.Parse(await (await http.PostAsync(server.Url, Body(call))).Content.ReadAsStringAsync())!;
        Assert.Equal(7, (int)ok["id"]!);
        Assert.Contains("get_chat", (string?)ok["result"]!["content"]![0]!["text"]);
        Assert.Single(store.Sends());

        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.PostAsync($"http://127.0.0.1:{port}/mcp/wrong", Body(call))).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Accepted,
            (await http.PostAsync(server.Url, Body("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""))).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.MethodNotAllowed, (await http.GetAsync(server.Url)).StatusCode);
        var page = new HttpRequestMessage(HttpMethod.Post, server.Url) { Content = Body(call) };
        page.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await http.SendAsync(page)).StatusCode);
        Assert.Single(store.Sends()); // none of those read anything

        // the bridge: stdio in, the open LEXIS answers; a notification gets nothing back
        var output = new StringWriter();
        await McpHttpServer.Bridge(new StringReader(call + "\n" + """{"jsonrpc":"2.0","method":"notifications/initialized"}"""), output, server.Url);
        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("get_chat", (string?)JsonNode.Parse(Assert.Single(lines))!["result"]!["content"]![0]!["text"]);

        // LEXIS closed: the bridge says so as an error answer
        server.Dispose();
        output = new StringWriter();
        await McpHttpServer.Bridge(new StringReader(call), output, server.Url);
        Assert.Contains("LEXIS is not open", (string?)JsonNode.Parse(output.ToString())!["error"]!["message"]);
    }

    [Fact]
    public void Adding_lexis_to_a_client_keeps_its_other_servers_and_the_file_as_it_was()
    {
        var file = Path.Combine(Path.GetDirectoryName(_db)!, "client-" + Guid.NewGuid().ToString("N"), "mcp.json");
        Assert.Null(McpClients.Add(file, McpClients.UrlEntry("http://127.0.0.1:1/mcp/a"))); // no file yet: made
        Assert.Equal("http://127.0.0.1:1/mcp/a", (string?)McpClients.Entry(file)!["url"]);

        const string before = """{"theme":"dark","mcpServers":{"other":{"command":"x"}}}""";
        File.WriteAllText(file, before);
        var backup = McpClients.Add(file, McpClients.BridgeEntry("C:\\LEXIS.exe"));
        McpClients.Add(file, McpClients.BridgeEntry("C:\\LEXIS2.exe")); // again: the backup stays the first one
        Assert.Equal(before, File.ReadAllText(backup!));
        var now = JsonNode.Parse(File.ReadAllText(file))!;
        Assert.Equal("dark", (string?)now["theme"]);
        Assert.Equal("x", (string?)now["mcpServers"]!["other"]!["command"]);
        Assert.Equal("--mcp-bridge", (string?)now["mcpServers"]!["lexis"]!["args"]![0]);
        Assert.Equal("C:\\LEXIS2.exe", (string?)now["mcpServers"]!["lexis"]!["command"]);

        File.WriteAllText(file, "not json");
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => McpClients.Add(file, McpClients.UrlEntry("u")));
        Assert.Equal("not json", File.ReadAllText(file));
    }

    [Fact]
    public void Ai_base_sits_beside_the_case_and_mcp_logs_nowhere_else()
    {
        using var s = CaseSession.Open(_c.Report);
        var own = AiStore.For(s).Path;
        Assert.Equal(Path.Combine(s.RootDir, AiStore.FileName), own);
        Assert.True(AiStore.Allowed(s, own));
        Assert.True(AiStore.Allowed(s, Path.Combine(AiStore.Folder, "other.db")));
        Assert.False(AiStore.Allowed(s, Path.Combine(s.RootDir, "evidence.db")));
        Assert.False(AiStore.Allowed(s, Path.Combine(AiStore.Folder, "..", "x.db")));
        Assert.False(AiStore.Allowed(s, Path.Combine(AiStore.Folder, "x.txt")));
    }

    [Fact]
    public void Mcp_timeline_keeps_the_dates_asked()
    {
        using var s = CaseSession.Open(_c.Report);
        var mcp = new McpServer(s, new AiStore(_db));
        var r = mcp.Handle("tools/call", JsonNode.Parse("""{"name":"timeline","arguments":{"from":"2024-05-01T10:00:30Z","to":"2024-05-01T10:01:30Z"}}"""));
        var text = (string)r["content"]![0]!["text"]!;
        Assert.Contains("[get_chat#2]", text);
        Assert.DoesNotContain("[get_chat#1]", text);
        Assert.DoesNotContain("[get_chat#3]", text);
    }

    [Theory]
    [InlineData("415 Unsupported Media Type: ", true)]
    [InlineData("200 OK: {\"error\":\"Unexpected endpoint or method. (POST /v1/audio/transcriptions)\"}", true)]
    [InlineData("404 Not Found: ", true)]
    [InlineData("400 Bad Request: response_format", false)]
    public void A_chat_server_without_speech_to_text_is_named_as_such(string error, bool none) =>
        Assert.Equal(none, AiClient.NoSpeechEndpoint(error));

    /// <summary>A stand-in whisper-cli (a batch file) that writes the JSON whisper.cpp writes for -oj -of.</summary>
    [Fact]
    public async Task Whisper_cpp_transcribes_a_copy_and_reads_text_and_language()
    {
        var dir = Directory.CreateTempSubdirectory("lexis-whisper-test-");
        try
        {
            var exe = Path.Combine(dir.FullName, "whisper-cli.cmd");
            File.WriteAllText(exe, "@echo off\r\n:loop\r\nif \"%~1\"==\"\" goto end\r\nif \"%~1\"==\"-of\" set OUT=%~2\r\nshift\r\ngoto loop\r\n:end\r\n" +
                                   "> \"%OUT%.json\" echo {\"result\":{\"language\":\"it\"},\"transcription\":[{\"text\":\" first \"},{\"text\":\"second\"}]}\r\n");
            Assert.Throws<AiException>(() => WhisperCpp.Models(exe)); // no model yet
            File.WriteAllBytes(Path.Combine(dir.FullName, "ggml-tiny.bin"), [0]);
            Assert.Equal("ggml-tiny.bin", Assert.Single(WhisperCpp.Models(exe)).Id);

            var client = new AiClient(new AiProvider("whisper.cpp", AiKind.WhisperCpp, exe), null);
            Assert.Equal("local", new AiProvider("whisper.cpp", AiKind.WhisperCpp, exe).Where);
            var (text, lang) = await client.Transcribe("ggml-tiny.bin", "voice.wav", [1, 2, 3]);
            Assert.Equal(("first second", "it"), (text, lang));
            await Assert.ThrowsAsync<AiException>(() => client.Chat("ggml-tiny.bin", "s", "u"));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    public async Task Independent_steps_go_at_most_parallel_at_once_and_keep_their_order(int parallel, int peak)
    {
        using var s = CaseSession.Open(_c.Report);
        var chat = s.Manifest.Artifacts.Single(a => a.TableName == "get_chat");
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        using var http = new System.Net.HttpListener { Prefixes = { $"http://127.0.0.1:{port}/" } };
        http.Start();
        int now = 0, most = 0;
        // a model that answers each record of the request after a pause, citing it
        _ = Task.Run(async () =>
        {
            while (http.IsListening)
            {
                System.Net.HttpListenerContext ctx;
                try { ctx = await http.GetContextAsync(); } catch (Exception e) when (e is System.Net.HttpListenerException or ObjectDisposedException) { return; }
                _ = Task.Run(async () =>
                {
                    var body = await new StreamReader(ctx.Request.InputStream).ReadToEndAsync();
                    var n = Interlocked.Increment(ref now);
                    lock (http) most = Math.Max(most, n);
                    await Task.Delay(200);
                    Interlocked.Decrement(ref now);
                    var cites = System.Text.RegularExpressions.Regex.Matches(body, @"\[get_chat#\d+\]").Select(m => m.Value).Distinct();
                    var reply = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["content"] = string.Join("\n", cites.Select(c => $"{c} seen")) } }) };
                    var bytes = System.Text.Encoding.UTF8.GetBytes(reply.ToJsonString());
                    ctx.Response.ContentType = "application/json";
                    await ctx.Response.OutputStream.WriteAsync(bytes);
                    ctx.Response.Close();
                });
            }
        });
        var client = new AiClient(new AiProvider("fake", AiKind.OpenAi, $"http://127.0.0.1:{port}"), null);
        var x = await AiSteps.Run(s, client, "m", "sys", [new AiSelection(chat)], t => "Answer.\n" + t, rolling: false, max: 1, null, (_, _) => 0, parallel: parallel);

        Assert.Equal(peak, most);
        Assert.True(x.Steps >= 3, $"{x.Steps} steps");
        Assert.Equal(0, x.Uncited);
        var parts = x.Output.Split("Part ").Skip(1).ToList();
        Assert.Equal(x.Steps, parts.Count);
        var first = parts.Select(p => int.Parse(System.Text.RegularExpressions.Regex.Match(p, @"#(\d+)\]").Groups[1].Value)).ToList();
        Assert.Equal(first.Order(), first); // the parts in the order of the records, whichever answer came first
    }

    [Fact]
    public async Task Ollama_is_asked_not_to_think()
    {
        // from Alessio Ferrara's fork (github.com/Medvjed80/LEXIS): a thinking model spent the context on reasoning
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        using var http = new System.Net.HttpListener { Prefixes = { $"http://127.0.0.1:{port}/" } };
        http.Start();
        var sent = new TaskCompletionSource<(string Path, string Body)>();
        _ = Task.Run(async () =>
        {
            var ctx = await http.GetContextAsync();
            sent.TrySetResult((ctx.Request.Url!.AbsolutePath, await new StreamReader(ctx.Request.InputStream).ReadToEndAsync()));
            var bytes = System.Text.Encoding.UTF8.GetBytes("""{"message":{"content":"ok"},"done_reason":"stop"}""");
            ctx.Response.ContentType = "application/json";
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        });
        var client = new AiClient(new AiProvider("ollama", AiKind.Ollama, $"http://127.0.0.1:{port}"), null);
        Assert.Equal("ok", await client.Chat("m", "sys", "hello"));
        var (path, body) = await sent.Task;
        Assert.Equal("/api/chat", path);
        Assert.False((bool)JsonNode.Parse(body)!["think"]!);
    }

    [Theory]
    [InlineData("not-loaded", 0, 50_000, 32_768)]   // loaded with the context asked, at most the model's own
    [InlineData("not-loaded", 0, 20_000, 20_000)]
    [InlineData("loaded", 20_000, 20_000, null)]    // loaded with that much already: left as it is
    [InlineData("loaded", 8_192, 20_000, 20_000)]   // loaded with less: unloaded, then loaded with the context asked
    [InlineData("loaded", 32_768, 50_000, null)]    // at its maximum already
    public async Task LM_Studio_loads_a_model_with_the_context_asked(string state, int loadedWith, int asked, int? expected)
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        using var http = new System.Net.HttpListener { Prefixes = { $"http://127.0.0.1:{port}/" } };
        http.Start();
        var loads = new List<string>();
        _ = Task.Run(async () =>
        {
            while (http.IsListening)
            {
                System.Net.HttpListenerContext ctx;
                try { ctx = await http.GetContextAsync(); } catch (Exception e) when (e is System.Net.HttpListenerException or ObjectDisposedException) { return; }
                var body = await new StreamReader(ctx.Request.InputStream).ReadToEndAsync();
                JsonObject reply = ctx.Request.HttpMethod == "POST"
                    ? new JsonObject { ["status"] = "ok" }
                    : new JsonObject { ["id"] = "m", ["state"] = state, ["max_context_length"] = 32_768, ["loaded_context_length"] = loadedWith };
                if (ctx.Request.HttpMethod == "POST") lock (loads) loads.Add(ctx.Request.Url!.AbsolutePath + " " + body);
                var bytes = System.Text.Encoding.UTF8.GetBytes(reply.ToJsonString());
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        });
        var client = new AiClient(new AiProvider("LM Studio", AiKind.OpenAi, $"http://127.0.0.1:{port}/v1"), null);

        Assert.Equal(expected, await client.LoadWith("m", asked));
        string[] posts = expected is not { } c ? []
            : state == "loaded" ? ["/api/v1/models/unload {\"instance_id\":\"m\"}", $"/api/v1/models/load {{\"model\":\"m\",\"context_length\":{c}}}"]
            : [$"/api/v1/models/load {{\"model\":\"m\",\"context_length\":{c}}}"];
        Assert.Equal(posts, loads);
        foreach (var n in new[] { 9_000, 36_000, 90_001 }) Assert.True(AiText.Budget(AiText.ContextFor(n), 0) >= n);   // the context asked carries the text
    }

    [Theory]
    [InlineData(0, "not-loaded", 0, AiClient.FirstLoad, true)] // automatic, not loaded: LEXIS loads it (LM Studio's own loading may be off, Task 150)
    [InlineData(0, "loaded", 8_192, 8_192, false)]
    [InlineData(200_000, "loaded", 8_192, 200_000, true)]     // set in the AI settings: the model reloaded with it
    [InlineData(300_000, "not-loaded", 0, 262_144, true)]     // at most the model's own
    [InlineData(100_000, "loaded", 131_072, 131_072, false)]  // loaded with more already: left as it is
    public async Task The_context_set_in_the_AI_settings_is_the_one_the_model_is_loaded_with(int set, string state, int loadedWith, int expected, bool loads)
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        using var http = new System.Net.HttpListener { Prefixes = { $"http://127.0.0.1:{port}/" } };
        http.Start();
        var posts = new List<string>();
        _ = Task.Run(async () =>
        {
            while (http.IsListening)
            {
                System.Net.HttpListenerContext ctx;
                try { ctx = await http.GetContextAsync(); } catch (Exception e) when (e is System.Net.HttpListenerException or ObjectDisposedException) { return; }
                var body = await new StreamReader(ctx.Request.InputStream).ReadToEndAsync();
                if (ctx.Request.HttpMethod == "POST") lock (posts) posts.Add(ctx.Request.Url!.AbsolutePath + " " + body);
                var reply = ctx.Request.HttpMethod == "POST" ? new JsonObject { ["status"] = "ok" }
                    : new JsonObject { ["id"] = "m", ["state"] = state, ["max_context_length"] = 262_144, ["loaded_context_length"] = loadedWith };
                var bytes = System.Text.Encoding.UTF8.GetBytes(reply.ToJsonString());
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        });
        var client = new AiClient(new AiProvider("LM Studio", AiKind.OpenAi, $"http://127.0.0.1:{port}/v1"), null) { Context = set };

        Assert.Equal(expected, await client.ContextOf("m"));
        Assert.Equal(loads ? $"/api/v1/models/load {{\"model\":\"m\",\"context_length\":{expected}}}" : null, posts.LastOrDefault());
        Assert.Equal(loads && state == "loaded", posts.Any(p => p.StartsWith("/api/v1/models/unload")));
    }

    [Theory]
    [InlineData("length", 0, true)]        // the context filled up, no model to reload (not LM Studio): the cut is said
    [InlineData("stop", 0, false)]
    [InlineData("length", 4_096, false)]   // LM Studio: reloaded with twice the room, the request again, the whole answer
    [InlineData("length", 262_144, true)]  // at its maximum already: the cut is said
    public async Task An_answer_cut_by_the_context_goes_again_with_more_room_or_says_so(string finish, int loadedWith, bool cut)
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        using var http = new System.Net.HttpListener { Prefixes = { $"http://127.0.0.1:{port}/" } };
        http.Start();
        var calls = new List<string>();
        _ = Task.Run(async () =>
        {
            while (http.IsListening)
            {
                System.Net.HttpListenerContext ctx;
                try { ctx = await http.GetContextAsync(); } catch (Exception e) when (e is System.Net.HttpListenerException or ObjectDisposedException) { return; }
                var path = ctx.Request.Url!.AbsolutePath;
                var body = await new StreamReader(ctx.Request.InputStream).ReadToEndAsync();
                lock (calls) calls.Add(path.EndsWith("/load") ? path + " " + body : path);
                var chats = calls.Count(c => c.EndsWith("/chat/completions"));
                JsonObject? reply = path.EndsWith("/chat/completions")
                    ? new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["content"] = "- [get_chat#1] seen\n-" },
                        ["finish_reason"] = chats == 1 ? finish : "stop" }) }
                    : loadedWith == 0 ? null   // another server: no LM Studio API
                    : path.StartsWith("/api/v0/models") ? new JsonObject { ["id"] = "m", ["state"] = "loaded", ["max_context_length"] = 262_144, ["loaded_context_length"] = loadedWith }
                    : new JsonObject { ["status"] = "ok" };
                ctx.Response.StatusCode = reply is null ? 404 : 200;
                var bytes = System.Text.Encoding.UTF8.GetBytes(reply?.ToJsonString() ?? "{}");
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        });
        var client = new AiClient(new AiProvider("LM Studio", AiKind.OpenAi, $"http://127.0.0.1:{port}/v1"), null);

        var answer = await client.Chat("m", "sys", "user");
        Assert.Equal(cut, answer.EndsWith(AiText.Cut, StringComparison.Ordinal));
        Assert.Empty(AiText.Uncited(answer, new HashSet<string> { "[get_chat#1]" }));   // the notice is not an uncited statement
        if (finish == "length" && !cut)
            Assert.Equal(["/v1/chat/completions", "/api/v0/models/m", "/api/v1/models/unload",
                $"/api/v1/models/load {{\"model\":\"m\",\"context_length\":{2 * AiText.ContextFor(7)}}}", "/v1/chat/completions"], calls);
    }

    [Fact]
    public void Task178_a_block_repeated_over_and_over_at_the_end_is_a_loop_kept_up_to_its_first_copy()
    {
        var intro = "- [get_chat#1] 10:02 the device joined the network.\n";
        var block = "- [get_chat#2] 10:03 the same event, said again.\n";
        Assert.Equal(intro.Length + block.Length, AiText.Looping(intro + string.Concat(Enumerable.Repeat(block, 400))));   // the intro and one copy
        Assert.Null(AiText.Looping(intro + string.Concat(Enumerable.Repeat(block, 50))));   // under 8,000 characters repeated: not yet
        // a long table: rows alike, each its own
        Assert.Null(AiText.Looping(string.Concat(Enumerable.Range(1, 2_000).Select(i => $"| [get_chat#{i}] | 10:{i % 60:00} | sent |\n"))));
        Assert.Equal("Intro text - a\n".Length, AiText.Looping("Intro text " + string.Concat(Enumerable.Repeat("- a\n", 2_000))));   // one copy, not two
        Assert.Null(AiText.Looping(new string('-', 7_999)));
        Assert.Equal(1, AiText.Looping(new string('-', 8_000)));
    }

    [Theory]
    [InlineData(AiKind.OpenAi)]
    [InlineData(AiKind.Ollama)]
    public async Task Task178_a_model_repeating_itself_is_stopped_while_it_writes_and_said_so_not_asked_again(AiKind kind)
    {
        var (http, url, chats, stopped) = Streaming(kind, i => i == 0 ? "- [get_chat#1] seen.\n" : "- [get_chat#1] seen again.\n", "stop");
        using var server = http;
        var client = new AiClient(new AiProvider("model", kind, kind == AiKind.Ollama ? url : url + "/v1"), null);

        var answer = await client.Chat("m", "sys", "user");
        Assert.EndsWith(AiText.Looped, answer, StringComparison.Ordinal);
        Assert.StartsWith("- [get_chat#1] seen.\n- [get_chat#1] seen again.", answer);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(answer, "seen again"));   // the first copy only
        Assert.True(AiText.IsCut(answer));
        Assert.Same(stopped, await Task.WhenAny(stopped, Task.Delay(10_000)));   // the connection closed: the server stops writing
        Assert.Equal(1, chats());   // a model looping at temperature 0 would loop again: not reloaded, not asked again
    }

    [Theory]
    [InlineData(AiKind.OpenAi, "stop", false)]
    [InlineData(AiKind.OpenAi, "length", true)]
    [InlineData(AiKind.Ollama, "stop", false)]
    [InlineData(AiKind.Ollama, "length", true)]
    public async Task Task178_an_answer_written_as_it_goes_is_read_whole_and_a_full_context_still_said(AiKind kind, string finish, bool cut)
    {
        string[] pieces = ["- [get_chat#1] ", "seen ", "at 10:02."];
        var (http, url, _, _) = Streaming(kind, i => i < pieces.Length ? pieces[i] : null, finish);
        using var server = http;
        var client = new AiClient(new AiProvider("model", kind, kind == AiKind.Ollama ? url : url + "/v1"), null);

        var answer = await client.Chat("m", "sys", "user");
        Assert.Equal("- [get_chat#1] seen at 10:02." + (cut ? "\n\n" + AiText.Cut : ""), answer);
    }

    [Theory]
    [InlineData("length", "\n\n" + AiText.Cut)]   // a thinking model that filled its context reasoning, no text: a cut, not an error
    [InlineData("stop", "")]
    public async Task Task178_a_streamed_answer_with_no_text_is_cut_or_empty_not_an_error(string finish, string expected)
    {
        var (http, url, _, _) = Streaming(AiKind.OpenAi, _ => null, finish);
        using var server = http;
        var client = new AiClient(new AiProvider("model", AiKind.OpenAi, url + "/v1"), null);
        Assert.Equal(expected, await client.Chat("m", "sys", "user"));
    }

    /// <summary>A fake model that writes its answer as it goes, as LM Studio (SSE "data:" lines) or Ollama (JSON lines) do: piece
    /// i, until null, then the finish reason. Other requests: 404. Stopped: the client closed the connection before the end.</summary>
    static (System.Net.HttpListener Http, string Url, Func<int> Chats, Task Stopped) Streaming(AiKind kind, Func<int, string?> piece, string finish)
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        var http = new System.Net.HttpListener { Prefixes = { $"http://127.0.0.1:{port}/" } };
        http.Start();
        var (chats, stopped) = (0, new TaskCompletionSource());
        string Line(string text, string? end) => kind == AiKind.Ollama
            ? new JsonObject { ["message"] = new JsonObject { ["content"] = text }, ["done"] = end is not null, ["done_reason"] = end }.ToJsonString() + "\n"
            : "data: " + new JsonObject { ["choices"] = new JsonArray(new JsonObject {   // the last chunk's delta has no content, as llama.cpp's
                ["delta"] = text == "" ? new JsonObject() : new JsonObject { ["content"] = text }, ["finish_reason"] = end }) }.ToJsonString() + "\n\n";
        _ = Task.Run(async () =>
        {
            while (http.IsListening)
            {
                System.Net.HttpListenerContext ctx;
                try { ctx = await http.GetContextAsync(); } catch (Exception e) when (e is System.Net.HttpListenerException or ObjectDisposedException) { return; }
                var path = ctx.Request.Url!.AbsolutePath;
                if (!path.EndsWith("/chat/completions") && path != "/api/chat") { ctx.Response.StatusCode = 404; ctx.Response.Close(); continue; }
                Interlocked.Increment(ref chats);
                ctx.Response.ContentType = kind == AiKind.Ollama ? "application/x-ndjson" : "text/event-stream";
                ctx.Response.SendChunked = true;
                try
                {
                    for (var i = 0; piece(i) is { } p && i < 1_000_000; i++)
                    {
                        await ctx.Response.OutputStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(Line(p, null)));
                        await ctx.Response.OutputStream.FlushAsync();
                    }
                    await ctx.Response.OutputStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(Line("", finish) + (kind == AiKind.Ollama ? "" : "data: [DONE]\n\n")));
                    ctx.Response.Close();
                }
                catch (Exception e) when (e is System.Net.HttpListenerException or IOException or ObjectDisposedException) { stopped.TrySetResult(); }
            }
        });
        return (http, $"http://127.0.0.1:{port}", () => Volatile.Read(ref chats), stopped.Task);
    }

    [Fact]
    public void Items_worked_on_stay_marked_until_every_job_on_them_ends()
    {
        var changed = new List<string>();
        void On(string db, IReadOnlyCollection<string> keys) { if (db == _db) changed.AddRange(keys); }
        AiBusy.Changed += On;
        try
        {
            var first = AiBusy.Mark(_db, ["[chat#1]", "[chat#2]", "[chat#1]"]);
            var second = AiBusy.Mark(_db, ["[chat#2]"]);
            Assert.True(AiBusy.Has(_db, "[chat#1]"));
            Assert.False(AiBusy.Has(_db + "x", "[chat#1]")); // another case's base: not marked
            first.Dispose();
            first.Dispose(); // ended twice (finally after a failure): counted once
            Assert.False(AiBusy.Has(_db, "[chat#1]"));
            Assert.True(AiBusy.Has(_db, "[chat#2]")); // the second job still works on it
            second.Dispose();
            Assert.False(AiBusy.Has(_db, "[chat#2]"));
            Assert.Equal(["[chat#1]", "[chat#2]", "[chat#2]", "[chat#1]", "[chat#2]", "[chat#2]"], changed);
        }
        finally { AiBusy.Changed -= On; }
    }

    [Fact]
    public void A_saved_result_is_announced_with_its_base()
    {
        AiResult? seen = null;
        void On(string db, AiResult r) { if (db == _db) seen = r; }
        AiStore.Saved += On;
        try
        {
            var r = new AiStore(_db).Save(new AiProvider("p", AiKind.OpenAi, "http://localhost:1"), "m", "Summary", "q", "s", "out", ["[chat#1]"], [], 0);
            Assert.Equal(r.Id, seen?.Id);
            Assert.Equal(["[chat#1]"], seen!.Cited);
        }
        finally { AiStore.Saved -= On; }
    }

    [Fact]
    public void Items_sent_are_kept_and_mark_what_the_ai_analysed_alone_or_in_a_group()
    {
        var store = new AiStore(_db);
        var p = new AiProvider("p", AiKind.OpenAi, "http://localhost:1");
        store.Save(p, "m", "Summary", "q", "s", "[chat#1] x", ["[chat#1]"], [], 0, sent: ["[chat#2]", "[chat#1]", "[chat#3]"]);
        store.Save(p, "m", "Translation", "q", "s", "[chat#4]: y\n[chat#5]: z", ["[chat#4]", "[chat#5]"], [], 0);
        store.Save(p, "m", "Image description item", "q", "k", "d", ["[media#a]"], [], 0);
        store.Save(p, "m", "Image description", "q", "1 images", "d", ["[media#a]", "[media#b]"], [], 0); // the batch: its items count
        var gone = store.Save(p, "m", "Explanation", "q", "s", "w", ["[chat#6]"], [], 0);
        store.Revise(gone.Id, AiStore.Exclude);

        Assert.Equal(["[chat#1]", "[chat#2]", "[chat#3]"], store.Results("Summary")[0].Sent);
        Assert.Null(store.Results("Translation")[0].Sent);
        var reach = store.Reach();
        Assert.Equal(AiReach.Group, reach["[chat#2]"]); // sent, not cited: still read
        Assert.Equal(AiReach.Single, reach["[chat#5]"]);
        Assert.Equal(AiReach.Single, reach["[media#a]"]);
        Assert.False(reach.ContainsKey("[media#b]"));
        Assert.False(reach.ContainsKey("[chat#6]")); // excluded by the examiner
    }

    [Fact]
    public void A_base_made_before_the_sent_items_were_kept_still_reads()
    {
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_db};Pooling=False"))
        {
            con.Open();
            con.Exec("""
                CREATE TABLE results(id INTEGER PRIMARY KEY, at INTEGER, kind TEXT, provider TEXT, location TEXT, model TEXT,
                  prompt TEXT, scope TEXT, output TEXT, cited TEXT, unknown TEXT, send_id INTEGER);
                INSERT INTO results VALUES(1, 0, 'Summary', 'p', 'local', 'm', 'q', 's', 'o', '["[chat#1]","[chat#2]"]', '[]', 0);
                """);
        }
        var store = new AiStore(_db);
        Assert.Null(store.Results()[0].Sent);
        Assert.Equal(AiReach.Group, store.Reach()["[chat#2]"]); // included means cited
    }

    [Fact]
    public void Resuming_ten_thousand_batches_checks_them_in_under_a_second()
    {
        var store = new AiStore(_db);
        store.MarkDone("theme|h|p|m|seed"); // the base and its tables
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_db};Pooling=False"))
        {
            con.Open();
            con.Exec("""
                WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM n WHERE i < 9999)
                INSERT INTO done(key, at) SELECT 'theme|h|p|m|get_chat|' || i, 0 FROM n;
                """);
        }
        var keys = Enumerable.Range(0, 10_000).Select(i => $"theme|h|p|m|get_chat|{i}").ToList();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var done = store.DoneKeys("theme|h|p|m|");
        var found = keys.Count(done.Contains);
        sw.Stop();
        Assert.Equal(10_000, found);
        Assert.Contains("theme|h|p|m|seed", done); // every mark of the prefix, read in one query
        Assert.True(sw.ElapsedMilliseconds < 1_000, $"10,000 resume checks took {sw.ElapsedMilliseconds:N0} ms on one thread");
    }

    [Fact]
    public void What_the_ai_read_in_a_video_goes_with_its_file_without_the_frames_list()
    {
        var store = new AiStore(_db);
        var v = store.Save(new AiProvider("p", AiKind.OpenAi, "http://localhost:1"), "m", "Video analysis", "q", "clip.mp4 · 2 frames",
                           "[media#v1] clip.mp4\n00:01 a dog on a beach" + AiText.FramesSent + "2 of 2):\n00:01 abc", ["[media#v1]"], [], 0);
        Assert.Contains(store.MediaResults(), r => r.Id == v.Id);
        var note = Assert.Single(AiText.Notes([v], "[media#v1]"));
        Assert.Equal("Video analysis", note.Name);
        Assert.Contains("a dog on a beach", note.Text);
        Assert.DoesNotContain("Frames sent", note.Text); // kept in the result, with the frames' SHA-256, not in the note
    }

    [Fact]
    public void Each_record_has_its_newest_translation_with_its_language_by_the_ai_or_the_examiner()
    {
        var store = new AiStore(_db);
        var p = new AiProvider("p", AiKind.OpenAi, "http://localhost:1");
        var ai = store.Save(p, "m", "Translation", AiText.PromptOf(AiText.Translate("Italian", "")), "s", "[chat#1]: ciao\n[chat#2]: sì", ["[chat#1]", "[chat#2]"], [], 0);
        Assert.Equal("Italian", AiText.LanguageOf(ai));
        // the examiner corrects the AI's translation of one record of a batch: a new translation of theirs, the AI's kept
        var mine = store.Save(AiProvider.Manual, "examiner", "Translation", AiText.ManualPrompt("Italian", ai.Id), "s",
                              AiText.OneTranslation("[chat#2]", "sì,\ncerto"), ["[chat#2]"], [], 0);
        Assert.True(mine.IsManual);
        store.Save(AiProvider.Manual, "examiner", "Translation", AiText.ManualPrompt("Italian"), "s", AiText.OneTranslation("[chat#9]", "mio"), ["[chat#9]"], [], 0);
        Assert.False(store.Reach().ContainsKey("[chat#9]")); // written by the examiner: not analysed by the AI
        Assert.StartsWith("Translation by the examiner", mine.Label);

        var t = AiText.RecordTranslations(store);
        Assert.Equal(("ciao", ai.Id, "Italian"), (t["[chat#1]"].Text, t["[chat#1]"].Result.Id, t["[chat#1]"].Language));
        Assert.Equal(("sì, certo", mine.Id, "Italian"), (t["[chat#2]"].Text, t["[chat#2]"].Result.Id, t["[chat#2]"].Language));

        store.Revise(mine.Id, AiStore.Edit, "sì, sicuro"); // a later change to their own: a revision
        Assert.Equal("sì, sicuro", AiText.RecordTranslations(store)["[chat#2]"].Text);
        Assert.Equal("ciao", AiText.Translations([ai]).GetValueOrDefault("[chat#1]")); // the AI's text stays on record
    }

    [Fact]
    public void An_item_lists_the_group_analyses_it_was_cited_by_or_only_read_in()
    {
        var store = new AiStore(_db);
        var p = new AiProvider("p", AiKind.OpenAi, "http://localhost:1");
        var sum = store.Save(p, "m", "Summary", "q", "s", "[chat#1] x", ["[chat#1]"], [], 0, sent: ["[chat#1]", "[chat#2]", "[chat#3]"]);
        var ask = store.Save(p, "m", "Question", "q", "s", "[chat#2] y", ["[chat#2]", "[chat#3]"], [], 0);
        store.Save(p, "m", "Explanation", "q", "s", "z", ["[chat#2]"], [], 0); // about the item alone: not a group
        var gone = store.Save(p, "m", "Summary", "q", "s", "w", ["[chat#2]", "[chat#4]"], [], 0);
        store.Revise(gone.Id, AiStore.Exclude);

        var g = AiText.GroupAnalyses(store, ["[chat#2]"]);
        Assert.Equal([ask.Id, sum.Id], g.Select(x => x.Result.Id));
        Assert.True(g[0].Cited);
        Assert.Equal(2, g[0].Items);
        Assert.False(g[1].Cited); // read but not cited
        Assert.Equal(3, g[1].Items);
    }

    [Fact]
    public void An_answer_reads_as_points_each_with_its_sources_under_it()
    {
        var sent = new HashSet<string> { "[chat#1]", "[d1.files#7]", "[chat#2]" };
        var p = AiText.Points("## What happened:\n- 13 Feb 23:13: Anna writes to Marco [chat#1, d1.files#7].\n" +
                              "The phone saved the picture a minute later, d1.files#7\nSources: [chat#2]\n\n⚠ NO SOURCE · A guess", sent);
        Assert.Equal(["What happened", "13 Feb 23:13: Anna writes to Marco.", "The phone saved the picture a minute later", "⚠ NO SOURCE · A guess"],
                     p.Select(x => x.Text));
        Assert.True(p[0].Heading);
        Assert.Equal(["[chat#1]", "[d1.files#7]"], p[1].Keys);
        Assert.Equal(["[d1.files#7]", "[chat#2]"], p[2].Keys);   // a bare key sent counts; a line of sources only goes under the point before
        Assert.Empty(p[3].Keys);
    }

    [Fact]
    public void The_details_show_a_point_citing_many_records_with_one_bracket_of_ranges()
    {
        var cites = string.Join(" ", Enumerable.Range(1, 16).Select(i => $"[get_chat#{i}]"));
        var shown = AiText.Readable(AiText.CaseDataHead + "\nChat: A\n\n- The two talk about a meeting " + cites + " [get_chat#20], [calls#3].\n" +
                                    "- One source [get_chat#4]\n- Grouped already [get_chat#5, get_chat#6, get_chat#7]");
        Assert.Equal(AiText.CaseDataHead + "\nChat: A\n\n- The two talk about a meeting [get_chat #1–16, #20; calls #3].\n" +
                     "- One source [get_chat#4]\n- Grouped already [get_chat #5–7]", shown);
        Assert.Equal("t #1, #2; u #x, #y", AiText.Ranges(["t#2", "t#1", "u#x", "u#y"]));
    }

    [Fact]
    public void Records_a_read_that_fails_midway_counts_what_was_not_sent()
    {
        var db = Path.Combine(_c.Report, "_lava_artifacts.db");
        long pageSize;
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            con.Open();
            con.Exec("""
                INSERT INTO get_contacts(display_name, phone, photo)
                  WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 5000)
                  SELECT 'Synthetic ' || i || ' ' || hex(randomblob(60)), '0', NULL FROM n;
                """);
            using var cmd = con.CreateCommand();
            cmd.CommandText = "PRAGMA page_size";
            pageSize = (long)cmd.ExecuteScalar()!;
        }
        using var s = CaseSession.Open(_c.Report);
        // the file's last page is the newest leaf of get_contacts: garbage there makes reading its rows fail
        using (var f = new FileStream(db, FileMode.Open, FileAccess.Write))
        {
            f.Seek(-pageSize, SeekOrigin.End);
            f.Write(Enumerable.Repeat((byte)0xFF, (int)pageSize).ToArray());
        }
        var contacts = s.Manifest.Artifacts.Single(a => a.TableName == "get_contacts");
        var (_, keys, omitted) = AiText.Records(s, [new AiSelection(contacts)], budget: int.MaxValue);
        Assert.InRange(keys.Count, 1, 5002); // the rows before the damaged page were read
        Assert.True(omitted > 0, $"{keys.Count} sent, {omitted} counted as not sent");
    }

    /// <summary>A fake model server: each request answered by <paramref name="reply"/> (path → status and JSON).</summary>
    static (System.Net.HttpListener Http, string Url) Serve(Func<string, (int Status, string Json)> reply)
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        var http = new System.Net.HttpListener { Prefixes = { $"http://127.0.0.1:{port}/" } };
        http.Start();
        _ = Task.Run(async () =>
        {
            while (http.IsListening)
            {
                System.Net.HttpListenerContext ctx;
                try { ctx = await http.GetContextAsync(); } catch (Exception e) when (e is System.Net.HttpListenerException or ObjectDisposedException) { return; }
                var (status, json) = reply(ctx.Request.Url!.AbsolutePath);
                var bytes = System.Text.Encoding.UTF8.GetBytes(json);
                ctx.Response.StatusCode = status;
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        });
        return (http, $"http://127.0.0.1:{port}");
    }

    [Fact]
    public async Task A_model_no_longer_on_LM_Studio_is_said_so_not_left_to_its_No_models_loaded()
    {
        var (http, url) = Serve(p => (200, p == "/api/v0/models" ? """{"data":[{"id":"other","state":"not-loaded"}]}""" : "{}"));
        using var server = http;
        var client = new AiClient(new AiProvider("LM Studio", AiKind.OpenAi, url + "/v1"), null);
        var e = await Assert.ThrowsAsync<AiException>(() => client.ContextOf("gone"));
        Assert.Contains("\"gone\"", e.Message);
        Assert.Contains("AI settings", e.Message);
    }

    [Fact]
    public async Task Each_send_keeps_its_outcome()
    {
        var answer = (200, """{"message":{"content":"ok"},"done_reason":"stop"}""");
        var (http, url) = Serve(_ => answer);
        using var server = http;
        var db = Path.Combine(Path.GetTempPath(), $"ai-sends-{Guid.NewGuid():N}.db");
        try
        {
            var store = new AiStore(db);
            var p = new AiProvider("ollama", AiKind.Ollama, url);
            var client = new AiClient(p, null);
            store.LogSend(p, "m", "test", "hello");
            Assert.Equal("ok", await client.Chat("m", "sys", "hello"));
            answer = (500, """{"error":"down"}""");
            store.LogSend(p, "m", "test", "hello again");
            await Assert.ThrowsAsync<AiException>(() => client.Chat("m", "sys", "hello again"));
            var sends = store.Sends();
            Assert.Equal((AiStore.Answered, "✓"), (sends[0].State, sends[0].Mark));
            Assert.NotNull(sends[0].Done);
            Assert.Equal(AiStore.Failed, sends[1].State);
            Assert.Contains("500", sends[1].Note);
            Assert.False(store.IsWaiting(sends[1].Id));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(db); }
    }
}
