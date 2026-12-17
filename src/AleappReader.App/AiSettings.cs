using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using AleappReader.Core;

namespace AleappReader.App;

public sealed class AiProviderSetting
{
    public string Name { get; set; } = "";
    [JsonConverter(typeof(JsonStringEnumConverter<AiKind>))] public AiKind Kind { get; set; } = AiKind.OpenAi;
    public string Address { get; set; } = "";
    /// <summary>The API key encrypted with DPAPI for this Windows user (base64), never the key itself.</summary>
    public string? ProtectedKey { get; set; }
    /// <summary>Names, numbers and addresses go as placeholders (<see cref="Pseudonymizer"/>). null: on for a server that
    /// leaves your network, off on this machine and your network.</summary>
    public bool? Pseudonymize { get; set; }

    [JsonIgnore] public AiProvider Provider => new(Name, Kind, Address);
    [JsonIgnore] public bool HasKey => !string.IsNullOrEmpty(ProtectedKey);

    public string? Key()
    {
        if (!HasKey) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ProtectedKey!), Entropy, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException) { return null; } // another user's or machine's settings
    }

    public void SetKey(string? key) =>
        ProtectedKey = string.IsNullOrWhiteSpace(key) ? null
            : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), Entropy, DataProtectionScope.CurrentUser));

    static readonly byte[] Entropy = "LEXIS AI endpoint key"u8.ToArray();

    public AiClient Client() => new(Provider, Key());
}

/// <summary>Whether AI is on, and which jobs have a model, for the AI buttons and menus to bind to
/// ({Binding Text, Source={x:Static local:AiState.Instance}}): a job without a model leaves its buttons disabled. An
/// instance, not a static property: WPF's binding to a static property threw "Value cannot be null (key)" when the main window opened.</summary>
public sealed class AiState : System.ComponentModel.INotifyPropertyChanged
{
    public static AiState Instance { get; } = new();
    public bool Enabled => Settings.Current.Ai.Enabled;
    /// <summary>Translate, summarise, explain, questions.</summary>
    public bool Text => Settings.Current.Ai.Ready(Settings.Current.Ai.Text);
    /// <summary>Describe, classify and read (OCR) images.</summary>
    public bool Vision => Settings.Current.Ai.Ready(Settings.Current.Ai.Vision);
    public bool Audio => Settings.Current.Ai.Ready(Settings.Current.Ai.Transcription);
    /// <summary>Analyse videos: frames to the video model (the vision model when none is set).</summary>
    public bool Video => Settings.Current.Ai.Ready(Settings.Current.Ai.VideoRole);
    /// <summary>The chain of events: its own model, else the text model (Task 115).</summary>
    public bool Coe => Settings.Current.Ai.Ready(Settings.Current.Ai.CoeRole);
    /// <summary>The AI analysis: complete analysis, thematic review, unparsed data; its own model, else the text model.</summary>
    public bool Analysis => Settings.Current.Ai.Ready(Settings.Current.Ai.AnalysisRole);
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public static void Changed() => Instance.PropertyChanged?.Invoke(Instance, new(""));
}

/// <summary>Which provider and model does a job (text, vision, transcription).</summary>
public sealed class AiRole
{
    public string Provider { get; set; } = "";
    public string Model { get; set; } = "";
}

public sealed class AiTheme
{
    public string Name { get; set; } = "";
    public string Indicators { get; set; } = "";
}

/// <summary>AI preferences: off until the examiner turns it on. Ollama and LM Studio are listed by default.</summary>
public sealed class AiSettings
{
    public bool Enabled { get; set; }
    public List<AiProviderSetting> Providers { get; set; } =
    [
        new() { Name = "Ollama", Kind = AiKind.Ollama, Address = "http://localhost:11434" },
        new() { Name = "LM Studio", Kind = AiKind.OpenAi, Address = "http://localhost:1234/v1" },
    ];
    /// <summary>The local engine in use: "Ollama" or "LM Studio" (both kept in <see cref="Providers"/> with their addresses).</summary>
    public string LocalEngine { get; set; } = "";
    public AiRole Text { get; set; } = new();
    public AiRole Vision { get; set; } = new();
    /// <summary>The model the frames of a video go to; empty: the vision model's.</summary>
    public AiRole Video { get; set; } = new();
    [JsonIgnore] public AiRole VideoRole => Or(Video, Vision);
    /// <summary>Task 115: the engine and model of the chain of events; empty: the text model's.</summary>
    public AiRole Coe { get; set; } = new();
    /// <summary>Task 115: the engine and model of the AI analysis (complete analysis, thematic review, unparsed data and its
    /// enrichment); empty: the text model's.</summary>
    public AiRole Analysis { get; set; } = new();
    [JsonIgnore] public AiRole CoeRole => Or(Coe, Text);
    [JsonIgnore] public AiRole AnalysisRole => Or(Analysis, Text);
    /// <summary>A job's own role when it has an engine and a model, else the one it falls back on.</summary>
    public static AiRole Or(AiRole own, AiRole fallback) => own.Provider != "" && own.Model.Trim() != "" ? own : fallback;
    /// <summary>A frame every <see cref="VideoPercent"/> % of the duration, else every <see cref="VideoSeconds"/> s; at most <see cref="VideoMaxFrames"/>.</summary>
    public bool VideoByPercent { get; set; } = true;
    public int VideoPercent { get; set; } = 10;
    public int VideoSeconds { get; set; } = 5;
    public int VideoMaxFrames { get; set; } = 30;
    /// <summary>The video's audio track is transcribed too, when audio has an engine.</summary>
    public bool VideoTranscribe { get; set; } = true;
    /// <summary>whisper.cpp unless another speech-to-text server is chosen.</summary>
    public AiRole Transcription { get; set; } = new() { Provider = WhisperName };
    /// <summary>The Claude CLI executable; it runs only when allowed here and confirmed at each run.</summary>
    public string ClaudePath { get; set; } = "claude";
    /// <summary>A job uses the Claude CLI (set on Save from the jobs): choosing it is the permission.</summary>
    public bool ClaudeAllowed { get; set; }
    /// <summary>"Ask Claude" and the complete analysis's exploration: when the Claude CLI does the text job.</summary>
    [JsonIgnore] public bool ClaudeExplores => ClaudeAllowed && AnalysisRole.Provider == ClaudeName;
    /// <summary>What the Claude CLI is sent and what its MCP tools answer go pseudonymized. On unless turned off (confirmed).</summary>
    public bool PseudoClaude { get; set; } = true;
    /// <summary>What the MCP server inside LEXIS answers other programs goes pseudonymized. On unless turned off (confirmed).</summary>
    public bool PseudoMcp { get; set; } = true;
    /// <summary>whisper.cpp's whisper-cli.exe: transcription on this machine. Empty until the examiner gives it.</summary>
    public string WhisperPath { get; set; } = "";
    /// <summary>The MCP server inside LEXIS is on: other programs (LM Studio, Claude Desktop…) read the case open in
    /// LEXIS through it, read-only, on the loopback only.</summary>
    public bool McpAllowed { get; set; }
    public int McpPort { get; set; } = 47811;
    /// <summary>The secret part of the server's address, made once (the configurations given to other programs keep working),
    /// kept encrypted with DPAPI for this Windows user (base64), as the API keys.</summary>
    public string? ProtectedMcpToken { get; set; }
    /// <summary>Settings written before 2026-12-08 kept the token in clear here: read once, saved encrypted from then on.</summary>
    public string McpToken { get => ""; set { if (!string.IsNullOrEmpty(value) && ProtectedMcpToken is null) (McpSecret, McpTokenWasClear) = (value, true); } }
    [JsonIgnore] public bool McpTokenWasClear { get; set; }
    [JsonIgnore] public string McpSecret
    {
        get
        {
            if (string.IsNullOrEmpty(ProtectedMcpToken)) return "";
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ProtectedMcpToken), McpEntropy, DataProtectionScope.CurrentUser)); }
            catch (Exception e) when (e is CryptographicException or FormatException) { return ""; } // another user's or machine's settings: a new token
        }
        set => ProtectedMcpToken = value == "" ? null
            : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), McpEntropy, DataProtectionScope.CurrentUser));
    }
    static readonly byte[] McpEntropy = "LEXIS MCP token"u8.ToArray();
    [JsonIgnore] public string McpUrl => McpHttpServer.Address(McpPort, McpSecret);
    /// <summary>"Explain" may look up on the web what the app's data format means: only the app, artifact, database file
    /// and column names leave the machine, shown and confirmed at every run. Off unless turned on.</summary>
    public bool ExplainWebLookup { get; set; }
    /// <summary>The details of a message show its translation in a field the examiner can write in, saved as they type.</summary>
    public bool ManualTranslations { get; set; }
    public string WebSearchUrl { get; set; } = WebLookup.DefaultUrl;
    public string TranslateTo { get; set; } = "English";
    /// <summary>Language of the AI's answers (summaries, answers, reasons); the records' own words are quoted as they are.</summary>
    public string AnswerLanguage { get; set; } = "English";
    /// <summary>Most records (messages) sent in one request; a summary over more goes in steps carrying the summary so far.</summary>
    public int MaxRecordsPerRequest { get; set; } = 20;
    /// <summary>COE, "Before and after" on an event (Task 112): the minutes on each side, and whether they are asked each time.</summary>
    public int CoeAroundMinutes { get; set; } = 30;
    public bool CoeAroundAsk { get; set; } = true;
    /// <summary>How the AI reads a COE too large for one request (Task 181): Quick by default.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<Core.Coe.CoeAiMode>))] public Core.Coe.CoeAiMode CoeAiMode { get; set; } = Core.Coe.CoeAiMode.Quick;
    /// <summary>Requests sent to the model at once, for the jobs whose requests are independent (images, audio, the
    /// thematic review, Explain, questions). 1: one after the other.</summary>
    public int ParallelRequests { get; set; } = 1;
    /// <summary>Tokens of context the models are loaded with before a job (LM Studio; Ollama's most); 0: each job sizes it.
    /// A job that needs more still asks for more (the examiner, 2026-11-11).</summary>
    public int ModelContext { get; set; }
    public string VisionCategories { get; set; } =
        "weapons, drugs, identity documents, cash or payment cards, screenshots, vehicles, people, documents, other";
    public List<AiTheme> Themes { get; set; } =
    [
        new()
        {
            Name = "Drug dealing",
            Indicators = """
                - prices together with quantities or weights
                - names or street names of substances
                - arranging a handover: place, time, "the usual place", "outside"
                - payment for goods: cash, transfers, vouchers, crypto
                - care to avoid detection: deleting messages, moving to another app, code words
                """,
        },
    ];

    public const string ClaudeName = "Claude CLI", WhisperName = "whisper.cpp";

    /// <summary>The provider of a job; the Claude CLI only while it is allowed (it is not one of the stored servers).</summary>
    public AiProviderSetting? ProviderOf(AiRole r) => r.Provider switch
    {
        ClaudeName => ClaudeAllowed ? new AiProviderSetting { Name = ClaudeName, Kind = AiKind.ClaudeCli, Address = ClaudePath } : null,
        WhisperName => WhisperPath != "" ? new AiProviderSetting { Name = WhisperName, Kind = AiKind.WhisperCpp, Address = WhisperPath } : null,
        _ => Providers.FirstOrDefault(p => p.Name == r.Provider),
    };

    /// <summary>Whether what goes to this provider is pseudonymized (audio for transcription never is: it is not text).</summary>
    public bool Masks(AiProviderSetting p) => p.Kind switch
    {
        AiKind.ClaudeCli => PseudoClaude,
        AiKind.WhisperCpp => false,
        _ => p.Pseudonymize ?? p.Provider.Where == "remote",
    };

    /// <summary>The client of a provider for a case, pseudonymizing when <see cref="Masks"/> says so.</summary>
    public AiClient Client(AiProviderSetting p, CaseSession s, AiStore store) => Client(p, [s], store);

    /// <summary>The client for a job on several devices (a joint COE): the names of every device are masked.</summary>
    public AiClient Client(AiProviderSetting p, IReadOnlyList<CaseSession> sessions, AiStore store)
    {
        var c = p.Client();
        c.Context = ModelContext;
        if (Masks(p)) c.Mask = Pseudonymizer.For(sessions, store);
        return c;
    }

    /// <summary>AI is on and the job has an engine and a model: its functions are offered.</summary>
    public bool Ready(AiRole r) => Enabled && ProviderOf(r) is not null && r.Model.Trim() != "";
}
