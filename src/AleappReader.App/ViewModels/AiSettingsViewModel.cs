using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AleappReader.Core;

namespace AleappReader.App.ViewModels;

public partial class AiProviderRow : ObservableObject
{
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(WhereText), nameof(IsLocal), nameof(CanAudio))] private string name = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(WhereText), nameof(IsLocal), nameof(CanText), nameof(CanAudio))] private AiKind kind = AiKind.OpenAi;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(WhereText), nameof(IsLocal), nameof(Masks))] private string address = "";
    /// <summary>The examiner's choice; null: on for a server that leaves your network.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Masks))] private bool? pseudonymize;
    [ObservableProperty] private string status = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(KeyText))] private string? protectedKey;
    /// <summary>A key typed in this session, saved encrypted; null leaves the stored one.</summary>
    public string? NewKey { get; set; }
    public ObservableCollection<AiModel> Models { get; } = [];

    AiProvider Provider => new(Name, Kind, Address);
    public string WhereText => Provider.WhereText;
    public bool IsLocal => Provider.IsLocal;
    public bool IsRemote => Provider.Where == "remote";
    public string KeyText => string.IsNullOrEmpty(ProtectedKey) ? Core.Loc.T("no key") : Core.Loc.T("key stored, encrypted");
    /// <summary>Chat models: text and images. whisper.cpp only transcribes.</summary>
    public bool CanText => Kind != AiKind.WhisperCpp;
    /// <summary>Offered for audio: whisper.cpp or any model server (the user's choice; one that runs chat models only is
    /// warned about when the audio is sent, see AiViewModel.AudioProblem). Not the Claude CLI, which takes no audio.</summary>
    public bool CanAudio => Kind != AiKind.ClaudeCli;

    /// <summary>Names, numbers and addresses go as placeholders; turning it off for a server that leaves your network is confirmed.</summary>
    public bool Masks
    {
        get => Pseudonymize ?? IsRemote;
        set
        {
            if (!value && IsRemote && !AiSettingsViewModel.ConfirmUnmasked(Name)) { OnPropertyChanged(); return; }
            Pseudonymize = value;
        }
    }

    public AiProviderSetting ToSetting()
    {
        var s = new AiProviderSetting { Name = Name.Trim(), Kind = Kind, Address = Address.Trim(), ProtectedKey = ProtectedKey, Pseudonymize = Pseudonymize };
        if (NewKey is not null) s.SetKey(NewKey.Trim());
        return s;
    }

    [RelayCommand]
    void ForgetKey() { ProtectedKey = null; NewKey = null; }

    /// <summary>A detected model chosen for a job: 0 text, 1 vision, 2 transcription.</summary>
    public event Action<AiProviderRow, AiModel, int>? Use;
    [RelayCommand] void UseForText(AiModel m) => Use?.Invoke(this, m, 0);
    [RelayCommand] void UseForVision(AiModel m) => Use?.Invoke(this, m, 1);
    [RelayCommand] void UseForTranscription(AiModel m) => Use?.Invoke(this, m, 2);

    /// <summary>Old and new name, so the roles that use this provider follow a rename.</summary>
    public event Action<string, string>? Renamed;
    partial void OnNameChanged(string? oldValue, string newValue) => Renamed?.Invoke(oldValue ?? "", newValue);

    /// <summary>The address was changed (committed when the box loses focus): its models are listed again.</summary>
    public event Action<AiProviderRow>? AddressChanged;
    partial void OnAddressChanged(string? oldValue, string newValue)
    {
        // off was chosen for a server on this machine or your network: moved outside it, it is on again until turned
        // off there, which is confirmed (Masks)
        if (Pseudonymize == false && IsRemote && AiProvider.WhereOf(oldValue ?? "") != "remote") Pseudonymize = null;
        AddressChanged?.Invoke(this);
    }
}

public sealed record AiKindChoice(AiKind Kind, string Label);

/// <summary>A job (text, vision, transcription) and the provider and model that does it.</summary>
public partial class AiRoleRow(string title, ObservableCollection<AiProviderRow> providers) : ObservableObject
{
    public string Title { get; } = title;
    public bool IsTranscription { get; init; }
    /// <summary>Empty, the job uses another one's model (video: vision; COE and analysis: text): an engine is not given it.</summary>
    public bool FallsBack { get; init; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Models), nameof(IsWhisper))] private string provider = "";
    /// <summary>whisper.cpp does this job: its setup and models are offered beside it.</summary>
    public bool IsWhisper => IsTranscription && Provider == AiSettings.WhisperName;
    [ObservableProperty] private string model = "";
    [ObservableProperty] private string status = "";
    public IEnumerable<AiModel> Models => providers.FirstOrDefault(p => p.Name == Provider)?.Models ?? [];
    /// <summary>Every engine and endpoint that can do this job, wherever it runs.</summary>
    public IEnumerable<AiProviderRow> Choices => providers.Where(p => IsTranscription ? p.CanAudio : p.CanText);
    public void RefreshModels() { OnPropertyChanged(nameof(Models)); OnPropertyChanged(nameof(Choices)); }
    public AiRole ToRole() => new() { Provider = Provider.Trim(), Model = Model.Trim() };
}

public partial class AiThemeRow : ObservableObject
{
    [ObservableProperty] private string name = "";
    [ObservableProperty] private string indicators = "";
}

/// <summary>AI settings: on or off, the model servers (keys kept encrypted), the model for each job, the Claude CLI,
/// and the prompts of the thematic review.</summary>
public partial class AiSettingsViewModel : ObservableObject
{
    public const string OllamaName = "Ollama", LmStudioName = "LM Studio";
    public AiKindChoice[] Kinds { get; } = [new(AiKind.OpenAi, "OpenAI-compatible"), new(AiKind.Ollama, "Ollama API")];
    /// <summary>Every server: the two local engines and the other endpoints.</summary>
    public ObservableCollection<AiProviderRow> Providers { get; } = [];
    /// <summary>The engines to set up: Ollama and LM Studio (each keeping its own address), the Claude CLI and whisper.cpp.</summary>
    public ObservableCollection<AiProviderRow> Engines { get; } = [];
    public ObservableCollection<AiProviderRow> Endpoints { get; } = [];
    public ObservableCollection<AiRoleRow> Roles { get; } = [];
    public ObservableCollection<AiThemeRow> Themes { get; } = [];

    void RefreshRoles() { foreach (var r in Roles) r.RefreshModels(); }

    /// <summary>whisper.cpp on this machine, for transcription: listed with the models beside it, never stored among the servers.</summary>
    readonly AiProviderRow _whisper = new() { Name = AiSettings.WhisperName, Kind = AiKind.WhisperCpp };
    [ObservableProperty] private string whisperPath = "";

    partial void OnWhisperPathChanged(string value)
    {
        _whisper.Address = value.Trim();
        if (value.Trim() != "") _ = Detect(_whisper);
    }

    [RelayCommand]
    void BrowseWhisper()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Title = Core.Loc.T("whisper.cpp program"), Filter = "whisper-cli.exe|whisper-cli.exe;main.exe|Programs (*.exe)|*.exe" };
        if (d.ShowDialog() != true) return;
        WhisperPath = d.FileName;
        if (Roles[2].Provider is "" or OllamaName or LmStudioName) (Roles[2].Provider, Roles[2].Model) = (AiSettings.WhisperName, "");
    }

    /// <summary>Installs whisper.cpp or manages its models; what it sets up becomes the transcription job's engine.</summary>
    [RelayCommand]
    async Task SetUpWhisper()
    {
        if (Views.WhisperSetupWindow.Run(WhisperPath) is not { } r) return;
        WhisperPath = r.Exe;
        await Detect(_whisper);
        (Roles[2].Provider, Roles[2].Model) = (AiSettings.WhisperName, r.Model ?? "");
    }

    [RelayCommand]
    void OpenWhisperDownloads(string? which) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(which == "models" ? WhisperCpp.ModelDownloads : WhisperCpp.Downloads) { UseShellExecute = true });

    /// <summary>The Claude CLI as a server the jobs can use while it is allowed: listed with its models, never stored
    /// among the servers (its address is the executable).</summary>
    readonly AiProviderRow _claude = new() { Name = AiSettings.ClaudeName, Kind = AiKind.ClaudeCli };

    partial void OnClaudePathChanged(string value) => _claude.Address = value.Trim();
    [ObservableProperty] private bool enabled;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(EngineIsServer), nameof(EngineIsClaude), nameof(EngineIsWhisper))] private AiProviderRow? engine;
    public bool EngineIsServer => Engine?.Kind is AiKind.Ollama or AiKind.OpenAi;
    public bool EngineIsClaude => Engine?.Kind == AiKind.ClaudeCli;
    public bool EngineIsWhisper => Engine?.Kind == AiKind.WhisperCpp;
    [ObservableProperty] private AiProviderRow? selectedProvider;

    // the engine shown is the one being set up: its models are listed at once; jobs keep their own choice (a job with
    // none takes it when it can do that job)
    partial void OnEngineChanged(AiProviderRow? oldValue, AiProviderRow? newValue)
    {
        if (newValue is null) return;
        foreach (var r in Roles.Where(r => r.Provider == "" && !r.FallsBack && (r.IsTranscription ? newValue.CanAudio : newValue.CanText))) (r.Provider, r.Model) = (newValue.Name, "");
        _ = Detect(newValue);
    }
    [ObservableProperty] private AiThemeRow? selectedTheme;
    [ObservableProperty] private string claudePath;
    [ObservableProperty] private bool explainWebLookup;
    [ObservableProperty] private bool manualTranslations;
    [ObservableProperty] private string webSearchUrl = WebLookup.DefaultUrl;
    [ObservableProperty] private bool mcpAllowed;
    [ObservableProperty] private bool pseudoClaude;
    [ObservableProperty] private bool pseudoMcp;
    [ObservableProperty] private string claudeStatus = "";
    [ObservableProperty] private string translateTo;
    [ObservableProperty] private string answerLanguage;
    [ObservableProperty] private string visionCategories;
    [ObservableProperty] private int maxRecordsPerRequest;
    [ObservableProperty] private int coeAroundMinutes;
    [ObservableProperty] private bool coeAroundAsk;
    [ObservableProperty] private int parallelRequests;
    [ObservableProperty] private int modelContext;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(VideoBySeconds))] private bool videoByPercent;
    public bool VideoBySeconds { get => !VideoByPercent; set => VideoByPercent = !value; }
    [ObservableProperty] private int videoPercent;
    [ObservableProperty] private int videoSeconds;
    [ObservableProperty] private int videoMaxFrames;
    [ObservableProperty] private bool videoTranscribe;
    [ObservableProperty] private string message = "";
    public event Action? Done;

    readonly MainViewModel? _main;
    [ObservableProperty] private string mcpState = "";
    public string McpUrl => Settings.Current.Ai.McpUrl;
    /// <summary>What a client that only starts servers itself (on stdio) runs: LEXIS as a bridge to the one open.</summary>
    public string McpBridge => $"\"{Environment.ProcessPath}\" --mcp-bridge";
    public bool HasLmStudio => McpClients.Installed(McpClients.LmStudio);
    public bool HasClaudeDesktop => McpClients.Installed(McpClients.ClaudeDesktop);

    /// <summary>Asked before names, numbers and addresses go to a model outside your network as they are.</summary>
    internal static bool ConfirmUnmasked(string who) =>
        MessageBox.Show(Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow,
            Core.Loc.T("Without pseudonymization the names, phone numbers, e-mail addresses, IBANs and identifiers of the case go to {0} as they are, and leave your network.\n\nTurn it off?", who),
            Core.Loc.T("AI · pseudonymization"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    partial void OnPseudoClaudeChanged(bool value)
    {
        if (!value && !ConfirmUnmasked(AiSettings.ClaudeName)) { pseudoClaude = true; OnPropertyChanged(nameof(PseudoClaude)); }
    }

    // like the server, at once
    partial void OnPseudoMcpChanged(bool value)
    {
        if (!value && !ConfirmUnmasked(Core.Loc.T("the programs that use the MCP server"))) { pseudoMcp = true; OnPropertyChanged(nameof(PseudoMcp)); return; }
        Settings.Current.Ai.PseudoMcp = value;
        Settings.Current.Save(ai: true);
        _main?.UpdateMcp();
    }

    // the switch acts at once, like the server it starts: no Save needed for another program to connect
    partial void OnMcpAllowedChanged(bool value)
    {
        Settings.Current.Ai.McpAllowed = value;
        Settings.Current.Save(ai: true);
        _main?.UpdateMcp();
        McpState = _main?.McpState ?? "";
        OnPropertyChanged(nameof(McpUrl));
    }

    [RelayCommand] void AddToLmStudio() => AddTo("LM Studio", McpClients.LmStudio, McpClients.UrlEntry(McpUrl),
        Core.Loc.T("In LM Studio the lexis tools appear under the chat's integrations (restart LM Studio if they do not)."));

    [RelayCommand] void AddToClaudeDesktop() => AddTo("Claude Desktop", McpClients.ClaudeDesktop, McpClients.BridgeEntry(Environment.ProcessPath ?? "LEXIS.exe"),
        Core.Loc.T("Restart Claude Desktop to load it. Data from the case goes to Anthropic's servers when Claude Desktop reads it."));

    void AddTo(string client, string file, System.Text.Json.Nodes.JsonObject entry, string next)
    {
        if (!McpAllowed) McpAllowed = true;
        if (MessageBox.Show(Core.Loc.T("Add LEXIS as the \"lexis\" MCP server in {0}'s configuration?\n\n{1}\n\nOther settings in it stay as they are; the file as it was is kept beside it (.lexis-backup).",
                            client, file), "MCP", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            var backup = McpClients.Add(file, entry);
            Message = Core.Loc.T("Added to {0}", client) + (backup is null ? "" : " (" + Core.Loc.T("backup: {0}", backup) + ")") + ". " + next;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Message = Core.Loc.T("{0}'s configuration was not changed: {1}", client, e.Message);
        }
    }

    [RelayCommand]
    void CopyMcpConfig()
    {
        if (!McpAllowed) McpAllowed = true;
        Clipboard.SetText(McpServer.Config(Environment.ProcessPath ?? "LEXIS.exe", ["--mcp-bridge"], true));
        Message = Core.Loc.T("mcp.json copied, for a client that starts the server itself: it connects to this LEXIS. A client that takes a URL uses the address above.");
    }

    public AiSettingsViewModel(AiSettings s, MainViewModel? main = null)
    {
        _main = main;
        mcpState = main?.McpState ?? "";
        enabled = s.Enabled;
        foreach (var p in s.Providers) Add(new AiProviderRow { Name = p.Name, Kind = p.Kind, Address = p.Address, ProtectedKey = p.ProtectedKey, Pseudonymize = p.Pseudonymize });
        if (Engines.All(e => e.Name != OllamaName)) Add(new AiProviderRow { Name = OllamaName, Kind = AiKind.Ollama, Address = "http://localhost:11434" });
        if (Engines.All(e => e.Name != LmStudioName)) Add(new AiProviderRow { Name = LmStudioName, Kind = AiKind.OpenAi, Address = "http://localhost:1234/v1" });
        _claude.Address = s.ClaudePath;
        foreach (var p in new[] { _claude, _whisper }) // engines too, but not stored among the servers: Save leaves them out
        {
            Providers.Add(p);
            Engines.Add(p);
            p.Use += (row, m, job) => (Roles[job].Provider, Roles[job].Model, Roles[job].Status) = (row.Name, m.Id, "");
        }
        engine = Engines.FirstOrDefault(e => e.Name == s.LocalEngine) ?? Engines.FirstOrDefault(e => e.Name == s.Text.Provider) ?? Engines[0];
        Roles.Add(new AiRoleRow(Core.Loc.T("Text (summary, questions, translation, explanations)"), Providers) { Provider = s.Text.Provider, Model = s.Text.Model });
        Roles.Add(new AiRoleRow(Core.Loc.T("Vision (image classification)"), Providers) { Provider = s.Vision.Provider, Model = s.Vision.Model });
        // a chat server cannot transcribe whatever model it lists: such a choice from an older LEXIS goes to whisper.cpp
        var audio = Providers.FirstOrDefault(p => p.Name == s.Transcription.Provider) is { CanAudio: true } ? s.Transcription : new AiRole { Provider = AiSettings.WhisperName };
        Roles.Add(new AiRoleRow(Core.Loc.T("Transcription (audio)"), Providers) { Provider = audio.Provider, Model = audio.Model, IsTranscription = true });
        Roles.Add(new AiRoleRow(Core.Loc.T("Video frames (empty: the vision model)"), Providers) { Provider = s.Video.Provider, Model = s.Video.Model, FallsBack = true });
        // Task 115: after the four above, addressed by position (Save)
        Roles.Add(new AiRoleRow(Core.Loc.T("Chain of events (empty: the text model)"), Providers) { Provider = s.Coe.Provider, Model = s.Coe.Model, FallsBack = true });
        Roles.Add(new AiRoleRow(Core.Loc.T("AI analysis: complete analysis, thematic review, unparsed data (empty: the text model)"), Providers)
            { Provider = s.Analysis.Provider, Model = s.Analysis.Model, FallsBack = true });
        (videoByPercent, videoPercent, videoSeconds, videoMaxFrames, videoTranscribe) =
            (s.VideoByPercent, s.VideoPercent, s.VideoSeconds, s.VideoMaxFrames, s.VideoTranscribe);
        foreach (var t in s.Themes) Themes.Add(new AiThemeRow { Name = t.Name, Indicators = t.Indicators });
        (parallelRequests, modelContext) = (s.ParallelRequests, s.ModelContext);
        (claudePath, mcpAllowed, translateTo, answerLanguage, visionCategories, maxRecordsPerRequest) =
            (s.ClaudePath, s.McpAllowed, s.TranslateTo, s.AnswerLanguage, s.VisionCategories, s.MaxRecordsPerRequest);
        (explainWebLookup, webSearchUrl, manualTranslations) = (s.ExplainWebLookup, s.WebSearchUrl, s.ManualTranslations);
        (pseudoClaude, pseudoMcp) = (s.PseudoClaude, s.PseudoMcp);
        (coeAroundMinutes, coeAroundAsk) = (s.CoeAroundMinutes, s.CoeAroundAsk);
        _ = Detect(_claude); // its model list: nothing is sent
        WhisperPath = s.WhisperPath;
        SelectedTheme = Themes.FirstOrDefault();
    }

    [RelayCommand]
    void AddProvider()
    {
        var row = new AiProviderRow { Name = $"Endpoint {Endpoints.Count + 1}", Kind = AiKind.OpenAi, Address = "https://" };
        Add(row);
        SelectedProvider = row;
        RefreshRoles();
    }

    void Add(AiProviderRow row)
    {
        Providers.Add(row);
        (row.Name is OllamaName or LmStudioName ? Engines : Endpoints).Add(row);
        row.Renamed += (old, now) =>
        {
            foreach (var r in Roles.Where(r => r.Provider == old)) r.Provider = now;
            RefreshRoles();
        };
        row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AiProviderRow.Kind)) RefreshRoles(); };
        row.Use += (p, m, job) => (Roles[job].Provider, Roles[job].Model, Roles[job].Status) = (p.Name, m.Id, "");
        row.AddressChanged += p => _ = Detect(p);
    }

    /// <summary>Lists the models of the local engine and of the endpoints on this machine or the network when the window
    /// opens; a remote one when its address is set or on Connect (nothing of a case is sent either way).</summary>
    public async Task DetectLocal()
    {
        foreach (var p in Endpoints.Where(p => !p.IsRemote).Prepend(Engine).OfType<AiProviderRow>().ToList())
            await Detect(p);
    }

    [RelayCommand]
    void RemoveProvider(AiProviderRow? row)
    {
        if ((row ?? SelectedProvider) is not { } p || !Endpoints.Contains(p)) return;
        Providers.Remove(p);
        Endpoints.Remove(p);
        foreach (var r in Roles.Where(r => r.Provider == p.Name)) (r.Provider, r.Model) = ("", "");
        RefreshRoles();
    }

    /// <summary>Connects and lists the server's models: the test that the address (and key) work.</summary>
    [RelayCommand]
    async Task Detect(AiProviderRow? row)
    {
        if (row is null) return;
        if (row.Kind == AiKind.WhisperCpp && row.Address.Trim() == "") { row.Status = Core.Loc.T("Not set up yet: give whisper-cli.exe."); return; }
        row.Status = Core.Loc.T("Connecting…");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var models = await row.ToSetting().Client().Models(cts.Token);
            row.Models.Clear();
            foreach (var m in models) row.Models.Add(m);
            row.Status = models.Count == 0 ? Core.Loc.T("Connected, no models") : Core.Loc.T("Connected · {0} models", models.Count) +
                (row.Kind == AiKind.Ollama ? Core.Loc.T(", {0} with vision", models.Count(m => m.Vision == true)) : row.Kind == AiKind.WhisperCpp ? Core.Loc.T(" for transcription") : row.Kind == AiKind.ClaudeCli ? "" : Core.Loc.T(" (vision not reported by this server)"));
            RefreshRoles();
        }
        catch (Exception e) when (e is AiException or OperationCanceledException or InvalidOperationException or UriFormatException)
        {
            row.Status = Core.Loc.T("Failed: {0}", e is OperationCanceledException ? Core.Loc.T("no answer in 30 s") : e.Message);
        }
    }

    [RelayCommand]
    void CheckClaude() =>
        ClaudeStatus = ClaudeCli.Resolve(ClaudePath.Trim()) is { } found ? Core.Loc.T("Found: {0}", found) : Core.Loc.T("Not found. Give the full path of claude.exe or claude.cmd.");

    [RelayCommand]
    void AddTheme()
    {
        var t = new AiThemeRow { Name = Core.Loc.T("New theme"), Indicators = "- " };
        Themes.Add(t);
        SelectedTheme = t;
    }

    [RelayCommand]
    void RemoveTheme()
    {
        if (SelectedTheme is { } t) Themes.Remove(t);
        SelectedTheme = Themes.FirstOrDefault();
    }

    [RelayCommand]
    void Save()
    {
        var servers = Providers.Where(p => p != _claude && p != _whisper).ToList();
        var names = servers.Select(p => p.Name.Trim()).ToList();
        if (names.Any(n => n == "")) { Message = Core.Loc.T("Every provider needs a name."); return; }
        if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Count || names.Contains(AiSettings.ClaudeName, StringComparer.OrdinalIgnoreCase) ||
            names.Contains(AiSettings.WhisperName, StringComparer.OrdinalIgnoreCase))
        { Message = Core.Loc.T("Two servers have the same name (Ollama and LM Studio are the local engines, Claude CLI is the CLI)."); return; }
        if (servers.FirstOrDefault(p => !Uri.TryCreate(p.Address.Trim(), UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) is { } bad)
        { Message = Core.Loc.T("{0}: the address must start with http:// or https://", bad.Name); return; }
        if (servers.FirstOrDefault(p => AiProvider.IsPlainHttpOutside(p.Address.Trim())) is { } open)
        { Message = Core.Loc.T("{0}: a server outside this computer and your network must use https://", open.Name); return; }
        // on the network plain http is allowed (local servers rarely have TLS), but a key sent that way is asked about first
        if (servers.Select(p => p.ToSetting()).FirstOrDefault(s => s.HasKey && AiProvider.WhereOf(s.Address.Trim()) == "LAN"
                && s.Address.TrimStart().StartsWith("http://", StringComparison.OrdinalIgnoreCase)) is { } lan
            && MessageBox.Show(Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow,
                Core.Loc.T("{0}: its API key travels over your network unencrypted (http://). Use https:// if the server offers it. Save anyway?", lan.Name),
                Core.Loc.T("AI settings"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!WebSearchUrl.Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase) || !WebSearchUrl.Contains("{q}"))
        { Message = Core.Loc.T("Web search address: https://, with {q} where the search words go."); return; }
        if (Enabled && Roles.All(r => r.Provider == "" || r.Model.Trim() == ""))
        { Message = Core.Loc.T("AI is on but no job has a model: choose one for text, images or audio, or turn AI off."); return; }
        var ai = Settings.Current.Ai;
        ai.Enabled = Enabled;
        ai.LocalEngine = Engine?.Name ?? "";
        ai.Providers = [.. servers.Select(p => p.ToSetting())];
        (ai.Text, ai.Vision, ai.Transcription, ai.Video) = (Roles[0].ToRole(), Roles[1].ToRole(), Roles[2].ToRole(), Roles[3].ToRole());
        (ai.Coe, ai.Analysis) = (Roles[4].ToRole(), Roles[5].ToRole());
        (ai.VideoByPercent, ai.VideoPercent, ai.VideoSeconds, ai.VideoMaxFrames, ai.VideoTranscribe) =
            (VideoByPercent, Math.Clamp(VideoPercent, 1, 50), Math.Clamp(VideoSeconds, 1, 3600), Math.Clamp(VideoMaxFrames, 1, 200), VideoTranscribe);
        ai.ClaudePath = ClaudePath.Trim() is { Length: > 0 } c ? c : "claude";
        ai.ClaudeAllowed = Roles.Any(r => r.Provider == AiSettings.ClaudeName);
        ai.WhisperPath = WhisperPath.Trim();
        (ai.ExplainWebLookup, ai.WebSearchUrl, ai.ManualTranslations) = (ExplainWebLookup, WebSearchUrl.Trim(), ManualTranslations);
        ai.McpAllowed = McpAllowed;
        ai.PseudoClaude = PseudoClaude;
        ai.TranslateTo = TranslateTo.Trim() is { Length: > 0 } l ? l : "English";
        ai.AnswerLanguage = AnswerLanguage.Trim() is { Length: > 0 } al ? al : "English";
        ai.MaxRecordsPerRequest = Math.Clamp(MaxRecordsPerRequest, 1, 1000);
        (ai.CoeAroundMinutes, ai.CoeAroundAsk) = (Math.Clamp(CoeAroundMinutes, 1, 10_080), CoeAroundAsk);
        ai.ParallelRequests = Math.Clamp(ParallelRequests, 1, 64);
        ai.ModelContext = Math.Max(0, ModelContext);
        ai.VisionCategories = VisionCategories.Trim();
        ai.Themes = [.. Themes.Where(t => t.Name.Trim() != "").Select(t => new AiTheme { Name = t.Name.Trim(), Indicators = t.Indicators.Trim() })];
        Settings.Current.Save(ai: true);
        Done?.Invoke();
    }
}
