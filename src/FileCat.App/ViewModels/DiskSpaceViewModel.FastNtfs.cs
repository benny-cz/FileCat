using System.Collections.Immutable;
using FileCat.App.Messages;
using FileCat.Core.Analysis;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Elevation;

namespace FileCat.App.ViewModels;

/// <summary>What the status line says about a Fast NTFS scan while it shows no count.</summary>
internal enum FastNtfsScanState { Failed, Declined, Stopped, WaitingForAuthorization, Pausing }

internal sealed record FastNtfsScopeReview(string Selection, string Volume, AnalysisComponentPreset Components);

public sealed partial class DiskSpaceViewModel
{
    internal static LocalizedText FastNtfsFolderExclusionsReason => DiskUsageMsg.FastNtfsReadsWholeVolumeText;
#if FILECAT_FAST_NTFS_QUALIFICATION
    private const bool InstalledFastNtfsQualification = true;
#else
    private const bool InstalledFastNtfsQualification = false;
#endif
    private LocalizedText? _fastHelperProblem = DiskUsageMsg.CheckingNtfsHelperText;
    private bool _fastHelperCheckStarted;
    private bool _fastNtfs;

    private LocalizedText? FastNtfsConfigurationProblem => _services is null ? DiskUsageMsg.OpenNewLiveAnalysisText
        : !OperatingSystem.IsWindows() ? Fmt.Sentences(DiskUsageMsg.FastNtfsRequiresNtfsVolumeText, DiskUsageMsg.UseStandardAnalysisHereText)
        : _services.Paths.IsPortable ? Fmt.Sentences(DiskUsageMsg.FastNtfsRequiresInstalledEditionText, DiskUsageMsg.UseStandardAnalysisHereText)
        : !_indexedStorage && !InstalledFastNtfsQualification ? new AnalysisCapabilities().For(AnalysisVerb.FastNtfs).Reason
        : AnalysisAdmission.Refusal();

    internal LocalizedText? FastNtfsUnavailableReason => FastNtfsConfigurationProblem ?? _fastHelperProblem;
    internal bool FastNtfsInUse => _fastNtfs && _session is not null;
    internal bool CanPause => Running && (_rescanSession ?? _session)?.CanPause == true;

    internal async Task CheckFastNtfsHelperAsync()
    {
        if (_disposed || _services is null || FastNtfsConfigurationProblem is not null || _fastHelperCheckStarted) return;
        _fastHelperCheckStarted = true;
        using var actual = _actualWork.Enter();
        var token = _selectionLifetime.Token;
        LocalizedText? problem;
        try
        {
            problem = await AnalysisIo.Run(_services.Io, PathUtil.GetDeviceKey(AppContext.BaseDirectory), _token =>
                ElevationBroker.LocateNtfsMetadata(_services.Paths.IsPortable, out var reason) is null ? reason : null, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        { problem = Fmt.Sentences(DiskUsageMsg.NtfsHelperNotVerifiedText, DiskUsageMsg.UseStandardAnalysisHereText); }
        if (_disposed) return;
        _fastHelperProblem = problem;
        Changed?.Invoke();
    }

    internal Task StartFastNtfsAsync(IReadOnlyList<string> roots, nint owner,
        Func<FastNtfsScopeReview, CancellationToken, Task<bool>> confirm, ImmutableArray<AnalysisFolderExclusion> exclusions = default, bool usePanelFilter = false) =>
        StartAnalysisAsync(roots, new(owner, confirm), exclusions, usePanelFilter);

    private sealed record FastNtfsRequest(nint Owner, Func<FastNtfsScopeReview, CancellationToken, Task<bool>> Confirm);
}
