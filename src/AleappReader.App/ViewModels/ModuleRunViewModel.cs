using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AleappReader.Core;
using AleappReader.Core.Modules;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AleappReader.App.ViewModels;

/// <summary>Drives one module run in a modal window: progress, cancel, final status. Reusable by every module.
/// Indeterminate/NotRunning are exposed as bools so the window needs no extra converters.</summary>
public sealed partial class ModuleRunViewModel(ILexisModule module, CaseSession session, ArtifactInfo? artifact) : ObservableObject
{
    readonly CancellationTokenSource _cts = new();

    [ObservableProperty][NotifyPropertyChangedFor(nameof(NotRunning))] private bool running;
    [ObservableProperty] private string status = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Indeterminate))] private double progress;  // 0..1; <0 = indeterminate

    public bool NotRunning => !Running;
    public bool Indeterminate => Progress < 0;
    public bool Succeeded { get; private set; }
    public string Title => module.Manifest.Name;          // the module's own display name

    /// <summary>Started by the window on load. Reports to Status/Progress; swallows cancel into a message.</summary>
    public async Task RunAsync()
    {
        Running = true; Progress = -1; Status = Core.Loc.T("Working…");
        var progress = new Progress<ModuleProgress>(p =>
        {
            Progress = p.Total is > 0 ? (double)p.Done / p.Total.Value : -1;
            Status = p.Note is { } note ? $"{note} {p.Done:N0}/{(p.Total ?? 0):N0}" : $"{p.Done:N0}";
        });
        try
        {
            var ctx = new ModuleContext(session, artifact, new Dictionary<string, string>(), AllowCustom: false);
            var outcome = await module.RunAsync(ctx, progress, _cts.Token);
            Succeeded = outcome.Success;
            Progress = 1;
            Status = outcome.ResultSummary ?? (outcome.Success ? Core.Loc.T("Done.") : Core.Loc.T("No result."));
        }
        catch (OperationCanceledException) { Status = Core.Loc.T("Cancelled."); }
        catch (VaultException e) { Status = e.Message; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = e.Message; }
        finally { Running = false; }
    }

    [RelayCommand] private void Cancel() => _cts.Cancel();
}
